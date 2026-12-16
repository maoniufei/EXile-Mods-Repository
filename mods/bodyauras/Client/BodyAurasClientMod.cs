using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.BodyAuras.Client;

/// <summary>
/// LECE client half of <c>bodyauras</c>. Reads stock PoE weapon &amp; character <c>.epk</c>/<c>.pet</c> files via
/// <see cref="IFileOverlayService.ReadAllText"/> and registers body-adapted player &amp; monster <c>.epk</c>/<c>.pet</c>
/// overlays under <c>Metadata/Effects/Mods/bodyauras/</c> without shipping copyrighted GGG assets.
/// </summary>
public sealed partial class BodyAurasClientMod : IClientMod
{
    private const string OutDir = "Metadata/Effects/Mods/bodyauras";
    private const string CacheVersion = "v1";
    private const string MonsterGroup = "frameupper";
    private const double BodyEmitScale = 1.0;
    private const double BodyRate = 3.0;
    private const double BodySize = 1.4;

    private static readonly string[] PlayerParticles = ["full_L_arm", "full_R_arm", "full_L_leg", "full_R_leg", "bodyfx"];
    private static readonly string[] PlayerTrails = ["Larmfx", "Rarmfx"];

    [GeneratedRegex(@"RenderPasses\s*\{(.*?)\n\}", RegexOptions.Singleline)]
    private static partial Regex RenderPassesRegex();

    [GeneratedRegex(@"^(?<kind>ParticleEffect|TrailEffect|AttachedObject|AttachedObjectEx)\s+""(?<grp>[^""]*)""\s+(?:(?<num>\d+)\s+)?""(?<file>[^""]+)""(?<rest>.*)$", RegexOptions.Multiline)]
    private static partial Regex EpkLineRegex();

    [GeneratedRegex(@"^(?<indent>\s*)(?<name>emit_scale|particles_per_second|scale)\s+(?<args>.*)$")]
    private static partial Regex PetPropRegex();

    [GeneratedRegex(@"^-?[0-9.eE+-]+$")]
    private static partial Regex NumberTokenRegex();

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sw = Stopwatch.StartNew();
        IFileOverlayService files = context.Game.Files;

        string json = ReadEmbeddedResource("bodyauras-client-manifest.json");
        if (string.IsNullOrWhiteSpace(json))
        {
            context.Logger.Warn("bodyauras: embedded bodyauras-client-manifest.json was empty.");
            return;
        }

        string manifestHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16];
        string stamp = $"{CacheVersion}|{context.Manifest.Version}|{manifestHash}";

        string cacheRoot = Path.Combine(context.ModDataDirectory, "overlay-cache");
        string stampFile = Path.Combine(cacheRoot, "stamp.txt");
        string filesDir = Path.Combine(cacheRoot, "files");
        string tempDir = Path.Combine(cacheRoot, "files.tmp");

        try
        {
            if (Directory.Exists(filesDir) && File.Exists(stampFile) && File.ReadAllText(stampFile).Trim() == stamp)
            {
                context.TrackDisposable(files.RegisterDirectory(filesDir, priority: 50));
                context.Logger.Info($"bodyauras: mounted cached overlays via RegisterDirectory in {sw.ElapsedMilliseconds}ms.");
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Logger.Warn($"bodyauras: cache probe failed ({ex.Message}); rebuilding overlays.");
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("auras", out JsonElement aurasEl) || aurasEl.ValueKind != JsonValueKind.Array)
            return;

        var petCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var generated = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        int epkCount = 0;

        string? TryReadText(string path)
        {
            try { return files.ReadAllText(path); }
            catch { return null; }
        }

        string ResolveBodyPet(string srcPet)
        {
            if (petCache.TryGetValue(srcPet, out string? mapped))
                return mapped;

            string? rawPet = TryReadText(srcPet);
            if (string.IsNullOrEmpty(rawPet))
            {
                petCache[srcPet] = srcPet;
                return srcPet;
            }

            string hashHex = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(srcPet)))[..10];
            string fileName = Path.GetFileName(srcPet.Replace('\\', '/'));
            string virtualPath = $"{OutDir}/p_{hashHex}_{fileName}";
            string transformed = TransformPetForBody(rawPet);

            generated[virtualPath] = ClientTextEncoding.EncodeTextForPath(virtualPath, transformed);
            petCache[srcPet] = virtualPath;
            return virtualPath;
        }

        foreach (JsonElement aura in aurasEl.EnumerateArray())
        {
            string kind = aura.GetProperty("kind").GetString() ?? "";
            string sourceEpk = aura.GetProperty("sourceEpk").GetString() ?? "";
            string monsterEpk = aura.GetProperty("monsterEpk").GetString() ?? "";
            string? playerEpk = aura.TryGetProperty("playerEpk", out JsonElement pe) && pe.ValueKind == JsonValueKind.String
                ? pe.GetString() : null;

            string? src = TryReadText(sourceEpk);
            if (string.IsNullOrEmpty(src)) continue;

            string passBlock = ExtractPasses(src, makeFirstMain: true);
            var parsedLines = ParseEpkLines(src);

            if (kind == "weapon" && !string.IsNullOrEmpty(playerEpk))
            {
                var pets = parsedLines.Where(l => l.Kind == "ParticleEffect").Select(l => l.File).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(ResolveBodyPet).ToList();
                var trails = parsedLines.Where(l => l.Kind == "TrailEffect").Select(l => l.File).Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var sbPlayer = new StringBuilder(passBlock);
                foreach (string pet in pets)
                    foreach (string g in PlayerParticles)
                        sbPlayer.Append("ParticleEffect \"").Append(g).Append("\" \"").Append(pet).Append("\"\r\n");
                foreach (string trail in trails)
                    foreach (string g in PlayerTrails)
                        sbPlayer.Append("TrailEffect \"").Append(g).Append("\" \"").Append(trail).Append("\"\r\n");
                generated[playerEpk] = ClientTextEncoding.EncodeTextForPath(playerEpk, sbPlayer.ToString());
                epkCount++;

                var sbMonster = new StringBuilder(passBlock);
                foreach (string pet in pets)
                    sbMonster.Append("ParticleEffect \"").Append(MonsterGroup).Append("\" \"").Append(pet).Append("\"\r\n");
                generated[monsterEpk] = ClientTextEncoding.EncodeTextForPath(monsterEpk, sbMonster.ToString());
                epkCount++;
            }
            else
            {
                var sbMonster = new StringBuilder(passBlock);
                foreach (string pet in parsedLines.Where(l => l.Kind == "ParticleEffect").Select(l => l.File).Distinct(StringComparer.OrdinalIgnoreCase))
                    sbMonster.Append("ParticleEffect \"").Append(MonsterGroup).Append("\" \"").Append(pet).Append("\"\r\n");
                foreach (var line in parsedLines.Where(l => l.Kind is "AttachedObject" or "AttachedObjectEx"))
                {
                    string g = line.Group is "" or "<root>" ? line.Group : MonsterGroup;
                    sbMonster.Append(line.Kind).Append(" \"").Append(g).Append("\" ");
                    if (!string.IsNullOrEmpty(line.Number)) sbMonster.Append(line.Number).Append(' ');
                    sbMonster.Append('"').Append(line.File).Append('"');
                    if (!string.IsNullOrEmpty(line.Rest)) sbMonster.Append(' ').Append(line.Rest);
                    sbMonster.Append("\r\n");
                }
                generated[monsterEpk] = ClientTextEncoding.EncodeTextForPath(monsterEpk, sbMonster.ToString());
                epkCount++;
            }
        }

        try
        {
            Directory.CreateDirectory(cacheRoot);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            Directory.CreateDirectory(tempDir);

            foreach (var (virtualPath, bytes) in generated)
            {
                string rel = virtualPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                string dst = Path.Combine(tempDir, rel);
                string? dir = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(dst, bytes);
            }

            if (Directory.Exists(filesDir)) Directory.Delete(filesDir, recursive: true);
            Directory.Move(tempDir, filesDir);
            File.WriteAllText(stampFile, stamp, Encoding.UTF8);

            context.TrackDisposable(files.RegisterDirectory(filesDir, priority: 50));
            context.Logger.Info($"bodyauras: built and mounted {epkCount} .epk and {petCache.Count} .pet overlays to disk cache in {sw.ElapsedMilliseconds}ms.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Logger.Warn($"bodyauras: disk cache write failed ({ex.Message}); falling back to virtual registrations.");
            foreach (var kv in generated)
                context.TrackDisposable(files.RegisterVirtualFile(kv.Key, kv.Value, priority: 50));
            context.Logger.Info($"bodyauras: registered {epkCount} virtual .epk overlays and {petCache.Count} virtual .pet overlays in {sw.ElapsedMilliseconds}ms.");
        }
    }

    private sealed record EpkEntry(string Kind, string Group, string Number, string File, string Rest);

    private static List<EpkEntry> ParseEpkLines(string source)
    {
        var list = new List<EpkEntry>();
        foreach (Match m in EpkLineRegex().Matches(source))
        {
            list.Add(new EpkEntry(
                m.Groups["kind"].Value,
                m.Groups["grp"].Value,
                m.Groups["num"].Value,
                m.Groups["file"].Value,
                m.Groups["rest"].Value.Trim()));
        }
        return list;
    }

    private static string ExtractPasses(string source, bool makeFirstMain)
    {
        Match m = RenderPassesRegex().Match(source.Replace("\r\n", "\n"));
        if (!m.Success) return "";
        try
        {
            if (JsonNode.Parse("{" + m.Groups[1].Value + "}") is not JsonObject obj) return "";
            if (obj["passes"] is JsonArray passes)
            {
                for (int i = 0; i < passes.Count; i++)
                    if (passes[i] is JsonObject p) p["is_main"] = makeFirstMain && i == 0;
            }
            return ("RenderPasses \n" + obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n")
                .Replace("\n", "\r\n");
        }
        catch { return ""; }
    }

    private static string TransformPetForBody(string text)
    {
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            Match m = PetPropRegex().Match(lines[i]);
            if (!m.Success) continue;
            string name = m.Groups["name"].Value;
            string[] toks = m.Groups["args"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (toks.Length == 0) continue;

            double ScaleVal(double v) => name == "emit_scale" ? BodyEmitScale : v * (name == "particles_per_second" ? BodyRate : BodySize);

            if (toks.All(t => NumberTokenRegex().IsMatch(t)))
            {
                for (int t = 0; t < toks.Length; t++)
                    if (double.TryParse(toks[t], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                        toks[t] = ScaleVal(v).ToString("G", CultureInfo.InvariantCulture);
                lines[i] = m.Groups["indent"].Value + name + " " + string.Join(' ', toks);
            }
            else if (toks.Length >= 5 && toks[0] == "1")
            {
                for (int k = 3; k < toks.Length; k += 3)
                    if (double.TryParse(toks[k], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                        toks[k] = ScaleVal(v).ToString("G", CultureInfo.InvariantCulture);
                lines[i] = m.Groups["indent"].Value + name + " " + string.Join(' ', toks);
            }
        }
        return string.Join("\r\n", lines);
    }

    private static string ReadEmbeddedResource(string logicalName)
    {
        using Stream? stream = typeof(BodyAurasClientMod).Assembly.GetManifestResourceStream(logicalName);
        if (stream is null) return string.Empty;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
