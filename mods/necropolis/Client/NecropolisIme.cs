using System.Runtime.InteropServices;

namespace Necropolis.Client;

/// <summary>
/// Reads the Windows IME state of the game window for a focused necropolis search box.
/// LECE feeds ImGui only from WM_CHAR / WM_UNICODE and lets WM_IME_* fall through to the
/// game window procedure, so an IME commit never reaches an overlay InputText.  This local
/// workaround polls the IME composition and result strings on the game thread (the owner
/// thread of the window); committed text is then sent back through LECE's public
/// <c>IOverlayDraw.SendSyntheticInput(OverlaySyntheticInputKind.Char)</c>.
/// </summary>
internal static class NecropolisIme
{
    const int GcsCompStr = 0x0008;
    const int GcsResultStr = 0x0800;
    const int CfsForcePosition = 0x0020;
    const int CfsCandidatePos = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CompositionForm
    {
        public int Style;
        public NativePoint CurrentPos;
        public NativeRect Area;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CandidateForm
    {
        public int Index;
        public int Style;
        public NativePoint CurrentPos;
        public NativeRect Area;
    }

    [DllImport("imm32.dll", EntryPoint = "ImmGetContext", ExactSpelling = true)]
    static extern nint ImmGetContext(nint hwnd);

    [DllImport("imm32.dll", EntryPoint = "ImmReleaseContext", ExactSpelling = true)]
    static extern int ImmReleaseContext(nint hwnd, nint himc);

    [DllImport("imm32.dll", EntryPoint = "ImmCreateContext", ExactSpelling = true)]
    static extern nint ImmCreateContext();

    [DllImport("imm32.dll", EntryPoint = "ImmAssociateContext", ExactSpelling = true)]
    static extern nint ImmAssociateContext(nint hwnd, nint himc);

    [DllImport("imm32.dll", EntryPoint = "ImmDestroyContext", ExactSpelling = true)]
    static extern int ImmDestroyContext(nint himc);

    [DllImport("imm32.dll", EntryPoint = "ImmGetCompositionStringW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int ImmGetCompositionString(nint himc, int index, [Out] char[]? buffer, int byteCount);

    [DllImport("imm32.dll", EntryPoint = "ImmSetCompositionWindow", ExactSpelling = true)]
    static extern int ImmSetCompositionWindow(nint himc, ref CompositionForm form);

    [DllImport("imm32.dll", EntryPoint = "ImmSetCandidateWindow", ExactSpelling = true)]
    static extern int ImmSetCandidateWindow(nint himc, ref CandidateForm form);

    [DllImport("user32.dll", EntryPoint = "GetCursorPos", ExactSpelling = true)]
    static extern int GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", EntryPoint = "ScreenToClient", ExactSpelling = true)]
    static extern int ScreenToClient(nint hwnd, ref NativePoint point);

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId", ExactSpelling = true)]
    static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId", ExactSpelling = true)]
    static extern uint GetCurrentThreadId();

    /// <summary>Native ids for diagnostics: compare the calling thread with the window's owner thread.</summary>
    public static bool TryGetThreadInfo(nint hwnd, out uint currentThreadId, out uint windowThreadId)
    {
        currentThreadId = 0;
        windowThreadId = 0;
        if (!OperatingSystem.IsWindows() || hwnd == 0)
            return false;
        currentThreadId = GetCurrentThreadId();
        windowThreadId = GetWindowThreadProcessId(hwnd, out _);
        return windowThreadId != 0;
    }

    /// <summary>Reads the current composition and result strings; false when no IME context exists.</summary>
    public static bool TryRead(nint hwnd, out string composition, out string result)
    {
        composition = string.Empty;
        result = string.Empty;
        if (!OperatingSystem.IsWindows() || hwnd == 0)
            return false;

        nint himc = ImmGetContext(hwnd);
        if (himc == 0)
            return false;
        try
        {
            composition = ReadString(himc, GcsCompStr);
            result = ReadString(himc, GcsResultStr);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            ImmReleaseContext(hwnd, himc);
        }
    }

    /// <summary>
    /// Makes sure the game window has an IME context. The game appears to detach IME input
    /// (ImmGetContext returns NULL even on the window thread in the foreground), which blocks
    /// every IME from delivering composition to the window. Return an already present context
    /// untouched; otherwise associate our existing context again (the game can detach it after
    /// a focus/area change), or create one and remember the previous association so Unload can
    /// restore it.
    /// </summary>
    public static bool TryEnsureContext(nint hwnd, ref nint ownContext, ref nint previousContext)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0)
            return false;
        try
        {
            nint existing = ImmGetContext(hwnd);
            if (existing != 0)
            {
                ImmReleaseContext(hwnd, existing);
                return true;
            }

            bool createdNew = ownContext == 0;
            nint candidate = createdNew ? ImmCreateContext() : ownContext;
            if (candidate == 0)
                return false;
            nint previous = ImmAssociateContext(hwnd, candidate);
            nint verify = ImmGetContext(hwnd);
            if (verify == 0)
            {
                if (createdNew)
                    ImmDestroyContext(candidate);
                return false;
            }
            ImmReleaseContext(hwnd, verify);
            if (createdNew)
            {
                ownContext = candidate;
                previousContext = previous;
            }
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Restores the IME association that existed before TryEnsureContext created one.</summary>
    public static void RestoreContext(nint hwnd, nint ownContext, nint previousContext)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0 || ownContext == 0)
            return;
        try
        {
            nint current = ImmGetContext(hwnd);
            bool ours = current == ownContext;
            if (current != 0)
                ImmReleaseContext(hwnd, current);
            if (ours)
                ImmAssociateContext(hwnd, previousContext);
            ImmDestroyContext(ownContext);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    static string ReadString(nint himc, int index)
    {
        int bytes = ImmGetCompositionString(himc, index, null, 0);
        if (bytes <= 0)
            return string.Empty;
        var buffer = new char[(bytes + 1) / 2];
        int copied = ImmGetCompositionString(himc, index, buffer, bytes);
        return copied > 0 ? new string(buffer, 0, copied / 2) : string.Empty;
    }

    /// <summary>Places the IME composition and candidate windows at a client-pixel position.</summary>
    public static bool TryPlace(nint hwnd, int x, int y)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0)
            return false;

        nint himc = ImmGetContext(hwnd);
        if (himc == 0)
            return false;
        try
        {
            var composition = new CompositionForm
            {
                Style = CfsForcePosition,
                CurrentPos = new NativePoint { X = x, Y = y },
            };
            var candidate = new CandidateForm
            {
                Index = 0,
                Style = CfsCandidatePos,
                CurrentPos = new NativePoint { X = x, Y = y },
            };
            ImmSetCompositionWindow(himc, ref composition);
            ImmSetCandidateWindow(himc, ref candidate);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            ImmReleaseContext(hwnd, himc);
        }
    }

    /// <summary>Gets the pointer position in the game window's client pixels as an IME anchor.</summary>
    public static bool TryGetCursorClientPosition(nint hwnd, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (!OperatingSystem.IsWindows() || hwnd == 0)
            return false;
        try
        {
            if (GetCursorPos(out NativePoint point) == 0)
                return false;
            if (ScreenToClient(hwnd, ref point) == 0)
                return false;
            x = point.X;
            y = point.Y;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
