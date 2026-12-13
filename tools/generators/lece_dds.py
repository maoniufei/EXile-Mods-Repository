"""Shared pure-Python helpers for building LECE client-assets packs (.dds / .dds.header, .it, JSONC)."""

from __future__ import annotations

import base64
import json
import re
import struct
import zlib
from pathlib import Path

DDS_MAGIC = 0x20534444
DX10_FOURCC = 0x30315844
DX10_HEADER_SIZE = 148
LEGACY_HEADER_SIZE = 128
POE_HEADER_PREFIX_SIZE = 28
POE_HEADER_VERSION = 3
DXGI_FORMAT_RGBA8_UNORM = 28
POE_HEADER_FORMAT_RGBA8 = 21


def load_jsonc(path: Path) -> dict:
    """Loads a JSONC file (stripping // full-line comments and trailing commas)."""
    lines = [
        line
        for line in path.read_text(encoding="utf-8").splitlines()
        if not line.lstrip().startswith("//")
    ]
    cleaned = re.sub(r",(\s*[}\]])", r"\1", "\n".join(lines))
    return json.loads(cleaned)


def decode_png_rgba8(png_bytes: bytes) -> tuple[int, int, bytes]:
    """Decodes an 8-bit non-interlaced RGB or RGBA PNG byte buffer into (width, height, rgba_bytes)."""
    if png_bytes[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("Input is not a valid PNG signature.")

    pos = 8
    width = height = bit_depth = color_type = interlace = 0
    idat_chunks: list[bytes] = []

    while pos + 8 <= len(png_bytes):
        length, chunk_type = struct.unpack(">I4s", png_bytes[pos : pos + 8])
        data_start = pos + 8
        data_end = data_start + length
        chunk_data = png_bytes[data_start:data_end]
        pos = data_end + 4  # skip CRC32

        if chunk_type == b"IHDR":
            width, height, bit_depth, color_type, comp, filt, interlace = struct.unpack(
                ">IIBBBBB", chunk_data
            )
            if bit_depth != 8 or comp != 0 or filt != 0 or interlace != 0:
                raise ValueError(
                    f"Unsupported PNG format: bit_depth={bit_depth}, color_type={color_type}, interlace={interlace}"
                )
            if color_type not in (2, 6):
                raise ValueError(f"Unsupported PNG color_type={color_type}; expected 2 (RGB) or 6 (RGBA).")
        elif chunk_type == b"IDAT":
            idat_chunks.append(chunk_data)
        elif chunk_type == b"IEND":
            break

    bpp = 4 if color_type == 6 else 3
    stride = width * bpp
    raw = zlib.decompress(b"".join(idat_chunks))
    expected_len = height * (1 + stride)
    if len(raw) != expected_len:
        raise ValueError(f"Decompressed PNG size mismatch: got {len(raw)}, expected {expected_len}")

    def paeth(a: int, b: int, c: int) -> int:
        p = a + b - c
        pa = abs(p - a)
        pb = abs(p - b)
        pc = abs(p - c)
        if pa <= pb and pa <= pc:
            return a
        return b if pb <= pc else c

    rgba = bytearray(width * height * 4)
    prev_row = bytearray(stride)
    in_pos = 0

    for y in range(height):
        filt_type = raw[in_pos]
        in_pos += 1
        scan = raw[in_pos : in_pos + stride]
        in_pos += stride
        cur_row = bytearray(stride)

        for x in range(stride):
            val = scan[x]
            left = cur_row[x - bpp] if x >= bpp else 0
            up = prev_row[x]
            up_left = prev_row[x - bpp] if x >= bpp else 0
            if filt_type == 0:
                cur_row[x] = val
            elif filt_type == 1:
                cur_row[x] = (val + left) & 0xFF
            elif filt_type == 2:
                cur_row[x] = (val + up) & 0xFF
            elif filt_type == 3:
                cur_row[x] = (val + ((left + up) >> 1)) & 0xFF
            elif filt_type == 4:
                cur_row[x] = (val + paeth(left, up, up_left)) & 0xFF
            else:
                raise ValueError(f"Unknown PNG filter type {filt_type}")

        dst_base = y * width * 4
        if bpp == 4:
            rgba[dst_base : dst_base + width * 4] = cur_row
        else:
            for px in range(width):
                si = px * 3
                di = dst_base + px * 4
                rgba[di : di + 3] = cur_row[si : si + 3]
                rgba[di + 3] = 255
        prev_row = cur_row

    return width, height, bytes(rgba)


def _downsample_half(w: int, h: int, pixels: bytes) -> tuple[int, int, bytes]:
    next_w = max(1, w >> 1)
    next_h = max(1, h >> 1)
    dst = bytearray(next_w * next_h * 4)

    for y in range(next_h):
        sy0 = min(y * 2, h - 1)
        sy1 = min(y * 2 + 1, h - 1)
        for x in range(next_w):
            sx0 = min(x * 2, w - 1)
            sx1 = min(x * 2 + 1, w - 1)

            p00 = ((sy0 * w) + sx0) * 4
            p10 = ((sy0 * w) + sx1) * 4
            p01 = ((sy1 * w) + sx0) * 4
            p11 = ((sy1 * w) + sx1) * 4

            a00 = pixels[p00 + 3]
            a10 = pixels[p10 + 3]
            a01 = pixels[p01 + 3]
            a11 = pixels[p11 + 3]
            sum_a = a00 + a10 + a01 + a11
            di = ((y * next_w) + x) * 4

            if sum_a == 0:
                continue
            if a00 == 255 and a10 == 255 and a01 == 255 and a11 == 255:
                for c in range(3):
                    s = pixels[p00 + c] + pixels[p10 + c] + pixels[p01 + c] + pixels[p11 + c]
                    dst[di + c] = (s + 2) >> 2
                dst[di + 3] = 255
            else:
                for c in range(3):
                    w_sum = (
                        pixels[p00 + c] * a00
                        + pixels[p10 + c] * a10
                        + pixels[p01 + c] * a01
                        + pixels[p11 + c] * a11
                    )
                    dst[di + c] = min(255, max(0, (w_sum + (sum_a >> 1)) // sum_a))
                dst[di + 3] = (sum_a + 2) >> 2

    return next_w, next_h, bytes(dst)


def _generate_mip_chain(w: int, h: int, pixels: bytes) -> list[tuple[int, int, bytes]]:
    mips = [(w, h, pixels)]
    cw, ch, cp = w, h, pixels
    while cw > 1 or ch > 1:
        cw, ch, cp = _downsample_half(cw, ch, cp)
        mips.append((cw, ch, cp))
    return mips


def _build_dx10_rgba8_dds(mips: list[tuple[int, int, bytes]]) -> bytes:
    w, h, _ = mips[0]
    total_payload = sum(len(m[2]) for m in mips)
    out = bytearray(DX10_HEADER_SIZE + total_payload)
    struct.pack_into("<8I", out, 0, DDS_MAGIC, 124, 0x00021007, h, w, 0, 1, len(mips))
    struct.pack_into("<3I", out, 76, 32, 0x4, DX10_FOURCC)
    struct.pack_into("<I", out, 108, 0x00401008 if len(mips) > 1 else 0x00001000)
    struct.pack_into("<5I", out, 128, DXGI_FORMAT_RGBA8_UNORM, 3, 0, 1, 0)

    off = DX10_HEADER_SIZE
    for _, _, px in mips:
        out[off : off + len(px)] = px
        off += len(px)
    return bytes(out)


def _build_legacy_rgba8_dds(mips: list[tuple[int, int, bytes]]) -> bytes:
    w, h, _ = mips[0]
    total_payload = sum(len(m[2]) for m in mips)
    out = bytearray(LEGACY_HEADER_SIZE + total_payload)
    struct.pack_into("<8I", out, 0, DDS_MAGIC, 124, 0x0002100F, h, w, w * 4, 1, len(mips))
    struct.pack_into(
        "<2I4x5I",
        out,
        76,
        32,
        0x41,
        32,
        0x000000FF,
        0x0000FF00,
        0x00FF0000,
        0xFF000000,
    )
    struct.pack_into("<I", out, 108, 0x00401008 if len(mips) > 1 else 0x00001000)

    off = LEGACY_HEADER_SIZE
    for _, _, px in mips:
        out[off : off + len(px)] = px
        off += len(px)
    return bytes(out)


def build_poe_dds_pair_from_png_base64(image_base64: str) -> tuple[bytes, bytes]:
    """Converts a base64-encoded PNG into PoE 3.29 (DX10 RGBA8 .dds, 28B+.dds.header) bytes."""
    png_bytes = base64.b64decode(image_base64)
    w, h, rgba = decode_png_rgba8(png_bytes)
    mips = _generate_mip_chain(w, h, rgba)
    dds_bytes = _build_dx10_rgba8_dds(mips)

    start_mip = 0
    for i, (mw, mh, _) in enumerate(mips):
        start_mip = i
        if max(mw, mh) <= 20:
            break
    embedded = _build_legacy_rgba8_dds(mips[start_mip:])
    header = bytearray(POE_HEADER_PREFIX_SIZE + len(embedded))
    struct.pack_into(
        "<7I",
        header,
        0,
        POE_HEADER_VERSION,
        w,
        h,
        len(mips),
        POE_HEADER_FORMAT_RGBA8,
        len(embedded),
        len(dds_bytes),
    )
    header[POE_HEADER_PREFIX_SIZE:] = embedded
    return dds_bytes, bytes(header)


def write_utf16le_bom_crlf(path: Path, text: str) -> None:
    """Writes PoE .it / text overlay in UTF-16LE with FF FE BOM and CRLF endings."""
    path.parent.mkdir(parents=True, exist_ok=True)
    normalized = text.replace("\r\n", "\n").replace("\r", "\n").replace("\n", "\r\n")
    path.write_bytes(b"\xff\xfe" + normalized.encode("utf-16-le"))
