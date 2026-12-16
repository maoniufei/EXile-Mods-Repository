using System.Globalization;
using System.Text;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.AtlasExpansion.Client;

/// <summary>
/// Atlas Tree Expansion LECE NativeMods client UI:
/// <list type="bullet">
///   <item>Attaches an <b>Atlas Expansion</b> button directly onto the native Atlas Passive Tree screen (<see cref="GamePanel.AtlasPassiveTree"/>) and registers <c>Ctrl+Shift+G</c> to open/close anytime.</item>
///   <item>Renders a single persistent center-hub radial passive tree window (<c>Atlas Nexus</c> at the center with outward branches registered dynamically from the server) that updates in-place on allocate/refund/inspect/pan/zoom/close with zero native UI leaks.</item>
///   <item>Communicates natively with the <c>atlasexpansion</c> server mod over <see cref="INetChannel"/> (<c>0x02c9</c>/<c>0x02ca</c> GatewayBus).</item>
/// </list>
/// </summary>
public sealed class AtlasExpansionClientMod : IClientMod
{
    const float BaseScaleX = 2.45f;
    const float BaseScaleY = 2.10f;
    const float HeaderH = 104f;
    const float FooterH = 214f;
    const int MaxInspectorLines = 6;

    IClientContext? _ctx;
    bool _unloading;
    bool _open;
    bool _refundMode;
    bool _refundAllArmed;
    float _panX, _panY;
    float _zoom = 1.0f;
    string _selectedNodeId = "atlas_core";

    volatile bool _areaTransition;
    volatile bool _dirtyScreen = true;
    volatile bool _dirtyState;
    volatile bool _dirtyTransform;
    volatile bool _dirtyBranches;
    nint _hudPanelHandle;
    nint _treeParentHandle;
    int _settle = 15;
    int _gen;
    int _hudBtnSeq;
    int _winSeq;
    bool _uiFailed;
    bool _atlasScreenVisible;
    bool _loggedAtlasDetection;
    float _hudBtnSetX = float.NaN;
    float _hudBtnSetY = float.NaN;
    double _sinceTick;

    IUiWindow? _hudBtnWin;
    IButton? _hudBtnFace;
    IUiWindow? _treeWin;
    string _builtBranchSignature = "";
    readonly List<IDisposable> _tooltipHandles = [];
    readonly HashSet<string> _registeredPaths = [];

    // Cached references inside the persistent tree window so clicks/allocations/pan/zoom update in-place
    // without ever destroying or recreating native controls on GamePanel.Hud.
    IUiControl? _canvasCtrl;
    ILabel? _statsLabel;
    IButton? _modeBtn;
    IButton? _refundAllBtn;
    IButton? _zoomResetBtn;
    ILabel? _selHeaderLabel;
    ILabel? _hintLabel;
    readonly ILabel?[] _selLineLabels = new ILabel?[MaxInspectorLines];
    string? _lastSyncedToggleKey;
    float _canvasW, _canvasH, _baseMidX, _baseMidY;
    float _baseScaleX = BaseScaleX, _baseScaleY = BaseScaleY;
    float _posScaleX = 1f, _posScaleY = 1f;
    bool _posCentered = true;

    sealed class NodeView
    {
        public required NodeDefMsg Node;
        public required string BranchName;
        public required float Size;
        public required float WrapBaseX;
        public required float WrapBaseY;
        public required float WrapW;
        public required float WrapH;
        public IUiControl? Wrap;
        public IUiControl? SelRing;
        public IUiControl? AllocRing;
        public IUiControl? ReachRing;
        public IButton? Button;
    }

    sealed class EdgeDotView
    {
        public required float BaseX;
        public required float BaseY;
        public required float WorldX;
        public required float WorldY;
        public IUiControl? BaseCtrl;
        public IUiControl? LitCtrl;
    }

    sealed class EdgeView
    {
        public required string AId;
        public required string BId;
        public required List<EdgeDotView> Dots;
    }

    readonly Dictionary<string, NodeView> _nodeViews = new(StringComparer.OrdinalIgnoreCase);
    readonly List<EdgeView> _edgeViews = [];
    readonly Dictionary<string, HashSet<string>> _adj = new(StringComparer.OrdinalIgnoreCase);

    // Synced state from server over INetChannel
    readonly object _stateLock = new();
    TreeSummaryMsg _summary = new();
    readonly Dictionary<string, BranchDefMsg> _branches = new(StringComparer.OrdinalIgnoreCase);

    sealed class TreeSummaryMsg
    {
        public int Preset { get; set; }
        public string PresetName { get; set; } = "Atlas Tree 1";
        public int TotalPoints { get; set; }
        public int VanillaSpent { get; set; }
        public int ExpansionSpent { get; set; }
        public int AvailablePoints { get; set; }
        public int RespecPoints { get; set; }
        public string[] Allocated { get; set; } = [];
        public string[] BranchIds { get; set; } = [];
        public string HubName { get; set; } = "Atlas Nexus";
        public string[] HubLines { get; set; } = [];
        public string Toast { get; set; } = "";
        public string? ToggleKeybind { get; set; }
    }

    sealed class BranchDefMsg
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Accent { get; set; } = "D4AF37";
        public NodeDefMsg[] Nodes { get; set; } = [];
    }

    sealed class NodeDefMsg
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public int Kind { get; set; }
        public int Cost { get; set; } = 1;
        public float X { get; set; }
        public float Y { get; set; }
        public string[] Links { get; set; } = [];
        public string[] Lines { get; set; } = [];
        public string Accent { get; set; } = "D4AF37";
        public string RequiresMod { get; set; } = "";
    }

    sealed record NodeActionMsg(string NodeId);
    sealed record EmptyMsg();

    public void Load(IClientContext context)
    {
        _ctx = context;
        _unloading = false;
        _lastSyncedToggleKey = null;
        var game = context.Game;

        // Subscribe to server state pushes on our native INetChannel ("atlasexpansion")
        context.TrackDisposable(context.Net.On<TreeSummaryMsg>(OnTreeSummary, "TreeSummary"));
        context.TrackDisposable(context.Net.On<BranchDefMsg>(OnBranchDef, "BranchDef"));

        // Register Ctrl+Shift+G shortcut to open/close Atlas Tree Expansion anytime in-game
        if (KeyChord.TryParse("Ctrl+Shift+G", out var chord))
        {
            context.TrackDisposable(game.Input.Keybinds.Register(
                "atlasexpansion.toggle",
                "Atlas Tree Expansion: Open / Close",
                chord,
                ToggleTreeWindow,
                allowWhenTextInputFocused: false,
                suppressGameInput: false));
        }

        game.Frame += OnFrame;
        game.Screens.ScreenChanged += OnScreenChanged;
        game.Lifecycle.AreaLeft += OnAreaChanged;
        game.Lifecycle.AreaEntered += OnAreaEntered;
        context.Logger.Info("Atlas Tree Expansion client UI loaded (button on Atlas Passive Tree + Ctrl+Shift+G)");
    }

    void OnScreenChanged(ScreenChangedEventArgs args)
    {
        if (_unloading) return;
        if (args.Panel is GamePanel.AtlasPassiveTree or GamePanel.Hud or GamePanel.EscapeMenu)
            _dirtyScreen = true;
    }

    void OnAreaChanged(string _)
    {
        _areaTransition = true;
        _dirtyScreen = true;
    }

    void OnAreaEntered(AreaEventArgs _)
    {
        _areaTransition = true;
        _dirtyScreen = true;
    }

    public void Unload()
    {
        _unloading = true;
        if (_ctx is { } ctx)
        {
            ctx.Game.Frame -= OnFrame;
            ctx.Game.Screens.ScreenChanged -= OnScreenChanged;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaChanged;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
        }
        DisposeTreeWindow();
        try { _hudBtnWin?.Close(); } catch { }
        _hudBtnWin = null;
        _hudBtnFace = null;
        _registeredPaths.Clear();
        _lastSyncedToggleKey = null;
        _ctx = null;
    }

    void OnTreeSummary(TreeSummaryMsg msg)
    {
        lock (_stateLock)
        {
            _summary = msg;
        }
        _dirtyState = true;
        _dirtyScreen = true;
        if (_ctx is { } ctx)
        {
            if (!string.IsNullOrWhiteSpace(msg.Toast))
            {
                try { ctx.Game.Toasts.Show("Atlas Expansion", msg.Toast, ToastSeverity.Info, TimeSpan.FromSeconds(4)); }
                catch { }
            }
            string? toggleKeybind = msg.ToggleKeybind;
            ctx.Scheduler.RunOnGameThread(() =>
            {
                if (_unloading || _ctx is not { } currentCtx) return;
                SyncKeybind(currentCtx.Game.Input.Keybinds, "atlasexpansion.toggle", "Ctrl+Shift+G", toggleKeybind, ref _lastSyncedToggleKey, currentCtx.Logger);
                _dirtyState = true;
            });
        }
    }

    static void SyncKeybind(IKeybindRegistry keybinds, string bindId, string defaultChordText, string? serverChordText, ref string? lastSynced, IModLogger log)
    {
        if (serverChordText is null) return;
        string trimmed = serverChordText.Trim();
        if (lastSynced is not null && string.Equals(lastSynced, trimmed, StringComparison.OrdinalIgnoreCase))
            return;

        KeyChord desired;
        if (trimmed.Length == 0)
        {
            desired = KeyChord.None;
        }
        else if (!KeyChord.TryParse(trimmed, out desired))
        {
            log.Warn($"atlasexpansion: key '{trimmed}' for {bindId} is not a valid keybind");
            lastSynced = trimmed;
            return;
        }

        bool isFirst = lastSynced is null;
        lastSynced = trimmed;
        if (isFirst && string.Equals(trimmed, defaultChordText, StringComparison.OrdinalIgnoreCase))
            return;

        if (keybinds.GetBinding(bindId) != desired)
            keybinds.Rebind(bindId, desired, out _);
    }

    void OnBranchDef(BranchDefMsg msg)
    {
        if (string.IsNullOrWhiteSpace(msg.Id)) return;
        string sig;
        lock (_stateLock)
        {
            _branches[msg.Id] = msg;
            sig = ComputeBranchSignatureLocked();
        }
        if (!string.Equals(sig, _builtBranchSignature, StringComparison.Ordinal))
            _dirtyBranches = true;
        _dirtyState = true;
    }

    string ComputeBranchSignatureLocked()
    {
        var sb = new StringBuilder(128);
        foreach (string id in _branches.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(id).Append(':');
            foreach (var n in _branches[id].Nodes)
                sb.Append(n.Id).Append(',');
            sb.Append(';');
        }
        return sb.ToString();
    }

    void ToggleTreeWindow()
    {
        if (_ctx is null || !_ctx.Game.Screens.IsInGame) return;
        _open = !_open;
        _refundAllArmed = false;
        _dirtyScreen = true;
        if (_open)
        {
            RequestServerState();
            _dirtyState = true;
            _dirtyTransform = true;
        }
        else
        {
            HideTreeWindow();
        }
    }

    void RequestServerState()
    {
        try { _ctx?.Net.Send(new EmptyMsg(), "RequestState"); }
        catch { }
    }

    void OnFrame(float dt)
    {
        if (_unloading || _ctx is null) return;
        // Strict event-driven fast path: zero native calls when idle (both closed AND open).
        if (!_areaTransition && !_dirtyScreen && !_dirtyState && !_dirtyTransform && !_dirtyBranches && _settle <= 0)
            return;
        _sinceTick += dt;
        if (_sinceTick < 0.06) return;
        _sinceTick = 0;
        try { Tick(); }
        catch (Exception ex) { _ctx.Logger.Warn("atlasexpansion UI: " + ex.Message); }
    }

    void Tick()
    {
        var ctx = _ctx!;
        if (_areaTransition)
        {
            _areaTransition = false;
            _settle = Math.Max(_settle, 15);
            // Hide (do NOT destroy) the modal tree popup on area change; PoE reuses GamePanel.Hud across areas.
            if (_open)
                HideTreeWindow();
        }

        if (!ctx.Game.Screens.IsInGame)
        {
            _settle = Math.Max(_settle, 15);
            return;
        }

        IUiControl? hud = null;
        try { hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud); } catch { }
        if (hud is null || hud.NativeHandle == 0 || hud.Rect.Width <= 100f || hud.Rect.Height <= 100f)
        {
            _settle = Math.Max(_settle, 15);
            return;
        }
        if (_hudPanelHandle != 0 && _hudPanelHandle != hud.NativeHandle)
        {
            ForgetUi("HUD panel recreated");
        }

        if (_settle > 0)
        {
            _settle--;
            return;
        }

        if (_dirtyScreen)
        {
            _dirtyScreen = false;
            _atlasScreenVisible = IsAtlasScreenOpen(ctx);
            bool escapeOpen = false;
            try { escapeOpen = ctx.Game.Screens.IsPanelOpen(GamePanel.EscapeMenu); } catch { }
            UpdateAtlasToggleButton(ctx, hud, _atlasScreenVisible && !_open && !escapeOpen);
        }

        if (!_open)
        {
            _dirtyState = false;
            _dirtyTransform = false;
            if (_treeWin is { IsOpen: true, Visible: true } hiddenWin)
                try { hiddenWin.Visible = false; } catch { }
            return;
        }

        bool needCreate = _treeWin is not { IsOpen: true }
            || _treeParentHandle != hud.NativeHandle
            || _dirtyBranches;

        if (needCreate)
        {
            _dirtyBranches = false;
            _dirtyState = false;
            _dirtyTransform = false;
            BuildPersistentTreeWindow(ctx, hud);
            RefreshTreeStateInPlace();
            RefreshTreeTransformInPlace();
            return;
        }

        if (_treeWin is { IsOpen: true } win && !win.Visible)
        {
            try { win.Visible = true; } catch { }
        }

        if (_dirtyState)
        {
            _dirtyState = false;
            RefreshTreeStateInPlace();
        }

        if (_dirtyTransform)
        {
            _dirtyTransform = false;
            RefreshTreeTransformInPlace();
        }
    }

    void ForgetUi(string why)
    {
        _gen++;
        _settle = 15;
        _hudBtnWin = null;
        _hudBtnFace = null;
        _hudBtnSetX = _hudBtnSetY = float.NaN;
        _hudPanelHandle = 0;
        _uiFailed = false;
        _atlasScreenVisible = false;
        _loggedAtlasDetection = false;
        _dirtyScreen = true;
        ClearTreeReferences();
        _treeWin = null;
        _treeParentHandle = 0;
        _builtBranchSignature = "";
        _open = false;
        _ctx?.Logger.Info($"atlasexpansion UI reset ({why})");
    }

    void ClearTooltips()
    {
        foreach (var h in _tooltipHandles)
            try { h.Dispose(); } catch { }
        _tooltipHandles.Clear();
    }

    void ClearTreeReferences()
    {
        ClearTooltips();
        _canvasCtrl = null;
        _statsLabel = null;
        _modeBtn = null;
        _refundAllBtn = null;
        _zoomResetBtn = null;
        _selHeaderLabel = null;
        _hintLabel = null;
        Array.Clear(_selLineLabels);
        _nodeViews.Clear();
        _edgeViews.Clear();
        _adj.Clear();
    }

    void HideTreeWindow()
    {
        _open = false;
        _refundAllArmed = false;
        _dirtyScreen = true;
        if (_treeWin is { IsOpen: true } w)
        {
            try { w.Visible = false; } catch { }
        }
    }

    void DisposeTreeWindow()
    {
        ClearTreeReferences();
        if (_treeWin is { IsOpen: true } w)
        {
            bool stillOwned = false;
            try
            {
                var hud = _ctx?.Game.Screens.GetPanelControl(GamePanel.Hud);
                stillOwned = hud is not null && hud.NativeHandle != 0 && hud.NativeHandle == _treeParentHandle;
            }
            catch { }
            try { w.Visible = false; } catch { }
            if (stillOwned)
                try { w.Close(); } catch { }
        }
        _treeWin = null;
        _treeParentHandle = 0;
        _builtBranchSignature = "";
        _open = false;
        _refundAllArmed = false;
    }

    // ---- Atlas Passive Tree Context Detection (O(1), event-driven, no UI tree scanning) ----

    bool IsAtlasScreenOpen(IClientContext ctx)
    {
        try
        {
            if (ctx.Game.Screens.IsPanelOpen(GamePanel.AtlasPassiveTree))
            {
                LogAtlasDetected(ctx, "Screens.IsPanelOpen(AtlasPassiveTree)");
                return true;
            }
            if (ctx.Game.Screens.GetPanelControl(GamePanel.AtlasPassiveTree) is { NativeHandle: not 0, Visible: true })
            {
                LogAtlasDetected(ctx, "GetPanelControl(AtlasPassiveTree).Visible");
                return true;
            }
        }
        catch { }
        return false;
    }

    void LogAtlasDetected(IClientContext ctx, string via)
    {
        if (_loggedAtlasDetection) return;
        _loggedAtlasDetection = true;
        ctx.Logger.Info($"atlasexpansion: Atlas UI detected ({via})");
    }

    float ScreenWidth()
    {
        try
        {
            if (_ctx is { } ctx)
            {
                var cam = ctx.Game.Camera.GetState();
                if (cam.ViewportWidth >= 320f && cam.ViewportHeight >= 200f)
                    return 1600f * cam.ViewportWidth / cam.ViewportHeight;
            }
        }
        catch { }
        return 1600f * (16f / 9f);
    }

    void UpdateAtlasToggleButton(IClientContext ctx, IUiControl hud, bool shouldShow)
    {
        if (_uiFailed) return;

        if (_hudBtnWin is { IsOpen: true } && _hudPanelHandle != hud.NativeHandle)
        {
            _hudBtnWin = null;
            _hudBtnFace = null;
            _hudBtnSetX = _hudBtnSetY = float.NaN;
            _hudPanelHandle = 0;
        }

        if (!shouldShow)
        {
            if (_hudBtnWin is { IsOpen: true } hidden && hidden.Visible)
                try { hidden.Visible = false; } catch { }
            return;
        }

        const float bw = 220f, bh = 42f;
        if (_hudBtnWin is not { IsOpen: true })
        {
            try
            {
                int seq = ++_hudBtnSeq;
                string path = $"Metadata/UI/Mods/AtlasExpansion/HudBtn_p{seq}.ui";
                string ui = string.Create(CultureInfo.InvariantCulture, $"""
                    // Atlas Tree Expansion toggle button (shown only on Atlas & Atlas Passive Tree screens)
                    <DEFINITIONS>

                    begin Frame
                    	id = ae_hud_frame_p{seq};
                    	size = {bw}, {bh};
                    	location = 0, 0;
                    	visible = false;
                    	mouse_enabled = true;
                    	propagate_properties = false;
                    	background_colour = argb( 242, 26, 18, 12 );
                    	pixel_border_colour = rgb( 212, 175, 55 );

                    	begin Button
                    		id = btn;
                    		location = 0, 0;
                    		size = {bw}, {bh};
                    		text = "Atlas Expansion";
                    	end
                    end

                    """);
                if (_registeredPaths.Add(path))
                    ctx.TrackDisposable(ctx.Game.Files.RegisterVirtualTextFile(path, ui, priority: 50));

                var win = ctx.Game.Ui.CreateWindowInto(hud, path, $"ae_hud_p{seq}");
                var btn = win.Find<IButton>("btn");
                if (win.NativeHandle == 0 || btn is null)
                {
                    try { win.Close(); } catch { }
                    _uiFailed = true;
                    ctx.Logger.Warn("atlasexpansion: failed to attach Atlas toggle button (stopping UI creation until HUD rebuild)");
                    return;
                }
                btn.Clicked += ToggleTreeWindow;
                _hudBtnWin = win;
                _hudBtnFace = btn;
                _hudPanelHandle = hud.NativeHandle;
                RequestServerState();
            }
            catch (Exception ex)
            {
                _uiFailed = true;
                ctx.Logger.Warn("atlasexpansion: failed to attach Atlas toggle button: " + ex.Message);
                return;
            }
        }

        if (_hudBtnWin is { IsOpen: true } hw)
        {
            float screenW = ScreenWidth();
            const float screenH = 1600f;
            float x = screenW - 484.4f;
            float cx = x - (screenW - bw) / 2f;
            float cy = 112f - (screenH - bh) / 2f;
            if (!(Math.Abs(_hudBtnSetX - cx) < 0.5f && Math.Abs(_hudBtnSetY - cy) < 0.5f))
            {
                hw.SetPosition(cx, cy);
                _hudBtnSetX = cx;
                _hudBtnSetY = cy;
            }
            if (_hudBtnFace is { } face)
            {
                int avail;
                lock (_stateLock) avail = _summary.AvailablePoints;
                string label = avail > 0 ? $"Atlas+ ({avail} pts)" : "Atlas Expansion";
                if (face.Text != label) face.Text = label;
            }
            if (!hw.Visible) hw.Visible = true;
        }
    }

    // ---- Persistent Center-Hub Radial Tree Window (Built Once, Updated In-Place) ----

    static string Clean(string s) => (s ?? "").Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ');

    static (int R, int G, int B) ParseHex(string? hex, int dr, int dg, int db)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length < 6) return (dr, dg, db);
        string h = hex.TrimStart('#');
        if (h.Length < 6) return (dr, dg, db);
        if (int.TryParse(h[..2], NumberStyles.HexNumber, null, out int r)
            && int.TryParse(h[2..4], NumberStyles.HexNumber, null, out int g)
            && int.TryParse(h[4..6], NumberStyles.HexNumber, null, out int b))
            return (r, g, b);
        return (dr, dg, db);
    }

    void BuildPersistentTreeWindow(IClientContext ctx, IUiControl hud)
    {
        DisposeTreeWindow();
        _open = true;

        float hudW = hud.Rect.Width;
        float hudH = hud.Rect.Height;
        float winW = MathF.Round(Math.Clamp(hudW - 80f, 1800f, 2480f));
        float winH = MathF.Round(Math.Clamp(hudH - 246f, 1100f, 1348f));
        const float pad = 16f;
        float canvasX = pad;
        float canvasY = pad + HeaderH + 10f;
        float canvasW = winW - pad * 2f;
        float canvasH = winH - canvasY - FooterH - pad - 10f;
        _canvasW = canvasW;
        _canvasH = canvasH;

        TreeSummaryMsg summary;
        List<BranchDefMsg> branches;
        string branchSig;
        lock (_stateLock)
        {
            summary = _summary;
            branches = [.. _branches.Values];
            branchSig = ComputeBranchSignatureLocked();
        }
        _builtBranchSignature = branchSig;

        var allNodes = new Dictionary<string, (NodeDefMsg Node, string BranchName)>(StringComparer.OrdinalIgnoreCase);
        var hub = new NodeDefMsg
        {
            Id = "atlas_core",
            Name = string.IsNullOrWhiteSpace(summary.HubName) ? "Atlas Nexus" : summary.HubName,
            Kind = 0,
            Cost = 0,
            X = 0f,
            Y = 0f,
            Links = [],
            Lines = summary.HubLines.Length > 0 ? summary.HubLines : ["The center of the Expanded Atlas.", "Branches radiate outward from here."],
            Accent = "D4AF37",
        };
        allNodes[hub.Id] = (hub, "Core");
        foreach (var b in branches)
            foreach (var n in b.Nodes)
                allNodes[n.Id] = (n, b.Name);

        _adj.Clear();
        foreach (string id in allNodes.Keys) _adj[id] = new(StringComparer.OrdinalIgnoreCase);
        var edges = new List<(string A, string B)>();
        var edgeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (node, _) in allNodes.Values)
        {
            foreach (string target in node.Links)
            {
                if (!allNodes.ContainsKey(target)) continue;
                _adj[node.Id].Add(target);
                _adj[target].Add(node.Id);
                string key = string.Compare(node.Id, target, StringComparison.OrdinalIgnoreCase) < 0
                    ? $"{node.Id}|{target}" : $"{target}|{node.Id}";
                if (edgeKeys.Add(key)) edges.Add((node.Id, target));
            }
        }

        // Compute base layout at zoom=1.0, pan=(0,0)
        float minX = 0f, maxX = 0f, minY = 0f, maxY = 0f;
        foreach (var (node, _) in allNodes.Values)
        {
            if (node.X < minX) minX = node.X;
            if (node.X > maxX) maxX = node.X;
            if (node.Y < minY) minY = node.Y;
            if (node.Y > maxY) maxY = node.Y;
        }
        _baseMidX = (minX + maxX) * 0.5f;
        _baseMidY = (minY + maxY) * 0.5f;
        float spanX = MathF.Max(1f, maxX - minX);
        float spanY = MathF.Max(1f, maxY - minY);
        _baseScaleX = MathF.Min(BaseScaleX, MathF.Max(0.75f, (canvasW - 340f) / spanX));
        _baseScaleY = MathF.Min(BaseScaleY, MathF.Max(0.75f, (canvasH - 220f) / spanY));
        float baseOriginX = canvasW * 0.50f - _baseMidX * _baseScaleX;
        float baseOriginY = canvasH * 0.47f - _baseMidY * _baseScaleY;

        int seq = ++_winSeq;
        var sb = new StringBuilder(16384);
        sb.AppendLine("// Atlas Tree Expansion Persistent Radial Window (updated in-place)");
        sb.AppendLine("<DEFINITIONS>");
        sb.AppendLine();
        sb.AppendLine("begin Frame");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\tid = ae_root_w{seq};");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\tsize = {winW:0}, {winH:0};");
        sb.AppendLine("\tlocation = 0, 0;");
        sb.AppendLine("\tvisible = true;");
        sb.AppendLine("\tmouse_enabled = true;");
        sb.AppendLine("\tpropagate_properties = false;");
        sb.AppendLine("\tbackground_colour = argb( 248, 10, 9, 13 );");
        sb.AppendLine("\tborder = normal,");
        sb.AppendLine("\t\t\"Art/2DArt/UIImages/Common/OrnateTopLeft\", \"Art/2DArt/UIImages/Common/OrnateTop\", \"Art/2DArt/UIImages/Common/OrnateTopRight\",");
        sb.AppendLine("\t\t\"Art/2DArt/UIImages/Common/OrnateLeft\", \"Art/2DArt/UIImages/Common/OrnateRight\",");
        sb.AppendLine("\t\t\"Art/2DArt/UIImages/Common/OrnateBottomLeft\", \"Art/2DArt/UIImages/Common/OrnateBottom\", \"Art/2DArt/UIImages/Common/OrnateBottomRight\";");
        sb.AppendLine("\tborder_position = outside;");
        sb.AppendLine();

        // Header bar
        float headerW = winW - pad * 2f;
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine("\t\tid = ae_header;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\tlocation = {pad:0}, {pad:0};");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\tsize = {headerW:0}, {HeaderH:0};");
        sb.AppendLine("\t\tbackground_colour = argb( 240, 20, 16, 14 );");
        sb.AppendLine("\t\tpixel_border_colour = rgb( 138, 104, 58 );");
        sb.AppendLine();
        sb.AppendLine("\t\tbegin Label");
        sb.AppendLine("\t\t\tid = ae_title;");
        sb.AppendLine("\t\t\tlocation = 24, 10;");
        sb.AppendLine("\t\t\tsize = 900, 42;");
        sb.AppendLine("\t\t\tauto_size = false;");
        sb.AppendLine("\t\t\ttext_align = MiddleLeft;");
        sb.AppendLine("\t\t\tfont = Fonts.LargeSC;");
        sb.AppendLine("\t\t\tforeground_colour = rgb( 238, 202, 130 );");
        sb.AppendLine("\t\t\toutline_colour = rgb( 0, 0, 0 );");
        sb.AppendLine("\t\t\ttext = \"ATLAS TREE EXPANSION\";");
        sb.AppendLine("\t\tend");
        sb.AppendLine();
        float statsW = MathF.Max(800f, headerW - 720f);
        sb.AppendLine("\t\tbegin Label");
        sb.AppendLine("\t\t\tid = ae_stats;");
        sb.AppendLine("\t\t\tlocation = 24, 58;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tsize = {statsW:0}, 32;");
        sb.AppendLine("\t\t\tauto_size = false;");
        sb.AppendLine("\t\t\ttext_align = MiddleLeft;");
        sb.AppendLine("\t\t\tfont = Fonts.Normal;");
        sb.AppendLine("\t\t\tforeground_colour = rgb( 218, 208, 188 );");
        sb.AppendLine("\t\t\toutline_colour = rgb( 0, 0, 0 );");
        sb.AppendLine("\t\t\ttext = \"\";");
        sb.AppendLine("\t\tend");
        sb.AppendLine();

        AppendButton(sb, "ae_btn_mode", headerW - 686f, 28f, 290f, 48f, "Mode: ALLOCATE",
            "argb( 240, 28, 44, 34 )", "rgb( 148, 188, 132 )");
        AppendButton(sb, "ae_btn_refund_all", headerW - 382f, 28f, 218f, 48f, "Refund All",
            "argb( 240, 44, 22, 18 )", "rgb( 172, 98, 72 )");
        AppendButton(sb, "ae_btn_close", headerW - 150f, 28f, 130f, 48f, "Close",
            "argb( 240, 38, 28, 22 )", "rgb( 182, 140, 80 )");
        sb.AppendLine("\tend");
        sb.AppendLine();

        // Radial Canvas frame
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine("\t\tid = ae_canvas;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\tlocation = {canvasX:0}, {canvasY:0};");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\tsize = {canvasW:0}, {canvasH:0};");
        sb.AppendLine("\t\tbackground_colour = argb( 236, 7, 7, 11 );");
        sb.AppendLine("\t\tpixel_border_colour = rgb( 108, 84, 48 );");
        sb.AppendLine();

        // Compact connecting paths: spaced every ~42px, capped at 7 dots per edge (~6x fewer native controls).
        var pendingEdges = new List<(string AId, string BId, List<(string BaseId, string LitId, float Bx, float By, float Wx, float Wy)> Dots)>();
        int edgeIdx = 0;
        foreach (var (aId, bId) in edges)
        {
            var a = allNodes[aId].Node;
            var b = allNodes[bId].Node;
            float ax = baseOriginX + a.X * _baseScaleX;
            float ay = baseOriginY + a.Y * _baseScaleY;
            float bx = baseOriginX + b.X * _baseScaleX;
            float by = baseOriginY + b.Y * _baseScaleY;
            float dist = MathF.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            int steps = Math.Clamp((int)(dist / 42f), 2, 8);
            var dotDefs = new List<(string, string, float, float, float, float)>(steps - 1);
            for (int s = 1; s < steps; s++)
            {
                float t = s / (float)steps;
                float wx = a.X + (b.X - a.X) * t;
                float wy = a.Y + (b.Y - a.Y) * t;
                float px = MathF.Round(ax + (bx - ax) * t - 4f);
                float py = MathF.Round(ay + (by - ay) * t - 4f);
                string baseId = $"ae_ed_{edgeIdx}_{s}";
                string litId = $"ae_edl_{edgeIdx}_{s}";
                sb.AppendLine("\t\tbegin Frame");
                sb.AppendLine($"\t\t\tid = {baseId};");
                sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tlocation = {px:0}, {py:0};");
                sb.AppendLine("\t\t\tsize = 8, 8;");
                sb.AppendLine("\t\t\tmouse_enabled = false;");
                sb.AppendLine("\t\t\tbackground_colour = argb( 210, 92, 88, 106 );");
                sb.AppendLine("\t\tend");
                sb.AppendLine("\t\tbegin Frame");
                sb.AppendLine($"\t\t\tid = {litId};");
                sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tlocation = {px - 1:0}, {py - 1:0};");
                sb.AppendLine("\t\t\tsize = 10, 10;");
                sb.AppendLine("\t\t\tvisible = false;");
                sb.AppendLine("\t\t\tmouse_enabled = false;");
                sb.AppendLine("\t\t\tbackground_colour = argb( 255, 240, 192, 74 );");
                sb.AppendLine("\t\tend");
                dotDefs.Add((baseId, litId, px, py, wx, wy));
            }
            pendingEdges.Add((aId, bId, dotDefs));
            edgeIdx++;
        }

        // Render each node inside one movable wrapper Frame (medallion + state rings + nameplate).
        var pendingNodes = new List<(string Id, NodeDefMsg Node, string BranchName, float Sz, float WrapX, float WrapY, float WrapW, float WrapH)>();
        foreach (var (node, branchName) in allNodes.Values)
        {
            float sz = NodeMedallionSize(node.Kind);
            string plateText = node.Cost > 1 ? Clean($"{node.Name} ({node.Cost} pts)") : Clean(node.Name);
            float plateW = MathF.Round(Math.Clamp(plateText.Length * 10.6f + 20f, 108f, 286f));
            const float plateH = 26f;
            float wrapW = MathF.Max(sz + 14f, plateW);
            float wrapH = sz + 14f + plateH;
            float cx = baseOriginX + node.X * _baseScaleX;
            float cy = baseOriginY + node.Y * _baseScaleY;
            float wrapX = MathF.Round(cx - wrapW * 0.5f);
            float wrapY = MathF.Round(cy - sz * 0.5f - 6f);
            float medX = MathF.Round((wrapW - sz) * 0.5f);
            const float medY = 6f;
            float plateX = MathF.Round((wrapW - plateW) * 0.5f);
            float plateY = MathF.Round(medY + sz + 6f);

            var (ar, ag, ab) = ParseHex(node.Accent, 212, 175, 55);
            string allocBg = $"argb( 248, {Math.Min(145, ar / 2 + 34)}, {Math.Min(115, ag / 2 + 22)}, {Math.Min(85, ab / 3 + 14)} )";
            string allocBorder = $"rgb( {Math.Min(255, ar + 35)}, {Math.Min(255, ag + 35)}, {Math.Min(255, ab + 25)} )";
            string reachBorder = $"rgb( {ar}, {ag}, {ab} )";

            sb.AppendLine("\t\tbegin Frame");
            sb.AppendLine($"\t\t\tid = ae_nw_{node.Id};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tlocation = {wrapX:0}, {wrapY:0};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tsize = {wrapW:0}, {wrapH:0};");
            sb.AppendLine("\t\t\tmouse_enabled = true;");
            sb.AppendLine("\t\t\tpropagate_properties = false;");
            sb.AppendLine("\t\t\tbackground_colour = argb( 0, 0, 0, 0 );");

            // Selection halo (toggled in-place)
            sb.AppendLine("\t\t\tbegin Frame");
            sb.AppendLine($"\t\t\t\tid = ae_selring_{node.Id};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\t\tlocation = {medX - 5:0}, {medY - 5:0};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\t\tsize = {sz + 10:0}, {sz + 10:0};");
            sb.AppendLine("\t\t\t\tvisible = false;");
            sb.AppendLine("\t\t\t\tmouse_enabled = false;");
            sb.AppendLine("\t\t\t\tbackground_colour = argb( 95, 255, 226, 140 );");
            sb.AppendLine("\t\t\t\tpixel_border_colour = rgb( 255, 232, 160 );");
            sb.AppendLine("\t\t\tend");

            // Reachable highlight ring (toggled in-place)
            sb.AppendLine("\t\t\tbegin Frame");
            sb.AppendLine($"\t\t\t\tid = ae_reachring_{node.Id};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\t\tlocation = {medX - 2:0}, {medY - 2:0};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\t\tsize = {sz + 4:0}, {sz + 4:0};");
            sb.AppendLine("\t\t\t\tvisible = false;");
            sb.AppendLine("\t\t\t\tmouse_enabled = false;");
            sb.AppendLine("\t\t\t\tbackground_colour = argb( 120, 34, 28, 36 );");
            sb.AppendLine($"\t\t\t\tpixel_border_colour = {reachBorder};");
            sb.AppendLine("\t\t\tend");

            // Allocated glow ring (toggled in-place)
            sb.AppendLine("\t\t\tbegin Frame");
            sb.AppendLine($"\t\t\t\tid = ae_allocring_{node.Id};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\t\tlocation = {medX - 3:0}, {medY - 3:0};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\t\tsize = {sz + 6:0}, {sz + 6:0};");
            sb.AppendLine("\t\t\t\tvisible = false;");
            sb.AppendLine("\t\t\t\tmouse_enabled = false;");
            sb.AppendLine($"\t\t\t\tbackground_colour = {allocBg};");
            sb.AppendLine($"\t\t\t\tpixel_border_colour = {allocBorder};");
            sb.AppendLine("\t\t\tend");

            // Medallion clickable button
            string btnBg = node.Kind == 0 ? "argb( 245, 58, 42, 16 )" : "argb( 236, 22, 20, 28 )";
            string btnBorder = node.Kind == 0 ? "rgb( 245, 206, 98 )" : "rgb( 98, 92, 108 )";
            AppendButton(sb, $"ae_node_{node.Id}", medX + 3f, medY + 3f, sz - 6f, sz - 6f, NodeBadge(node, false), btnBg, btnBorder, indent: "\t\t\t");

            // Nameplate pill directly below medallion
            sb.AppendLine("\t\t\tbegin Frame");
            sb.AppendLine($"\t\t\t\tid = ae_lblbg_{node.Id};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\t\tlocation = {plateX:0}, {plateY:0};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\t\tsize = {plateW:0}, {plateH:0};");
            sb.AppendLine("\t\t\t\tmouse_enabled = false;");
            sb.AppendLine("\t\t\t\tbackground_colour = argb( 218, 12, 11, 16 );");
            sb.AppendLine("\t\t\t\tpixel_border_colour = rgb( 98, 86, 68 );");
            sb.AppendLine("\t\t\t\tbegin Label");
            sb.AppendLine($"\t\t\t\t\tid = ae_lbl_{node.Id};");
            sb.AppendLine("\t\t\t\t\tlocation = 10, 2;");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\t\t\tsize = {plateW - 14:0}, {plateH - 4:0};");
            sb.AppendLine("\t\t\t\t\tauto_size = false;");
            sb.AppendLine("\t\t\t\t\ttext_align = MiddleLeft;");
            sb.AppendLine("\t\t\t\t\tfont = Fonts.Normal;");
            sb.AppendLine("\t\t\t\t\tforeground_colour = rgb( 236, 222, 192 );");
            sb.AppendLine("\t\t\t\t\toutline_colour = rgb( 0, 0, 0 );");
            sb.AppendLine($"\t\t\t\t\ttext = \"{plateText}\";");
            sb.AppendLine("\t\t\t\tend");
            sb.AppendLine("\t\t\tend");
            sb.AppendLine("\t\tend");

            pendingNodes.Add((node.Id, node, branchName, sz, wrapX, wrapY, wrapW, wrapH));
        }

        // Hint text in bottom-left of canvas
        sb.AppendLine("\t\tbegin Label");
        sb.AppendLine("\t\t\tid = ae_hint;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tlocation = 18, {canvasH - 36:0};");
        sb.AppendLine("\t\t\tsize = 980, 26;");
        sb.AppendLine("\t\t\tauto_size = false;");
        sb.AppendLine("\t\t\ttext_align = MiddleLeft;");
        sb.AppendLine("\t\t\tfont = Fonts.Normal;");
        sb.AppendLine("\t\t\tforeground_colour = rgb( 150, 144, 136 );");
        sb.AppendLine("\t\t\toutline_colour = rgb( 0, 0, 0 );");
        sb.AppendLine($"\t\t\ttext = \"{Clean(BuildHintText())}\";");
        sb.AppendLine("\t\tend");

        // Zoom + Pan toolbar cleanly aligned in bottom-right of canvas
        float tbY = canvasH - 46f;
        AppendButton(sb, "ae_zoom_out", canvasW - 498f, tbY, 40f, 36f, "-", "argb( 230, 24, 20, 18 )", "rgb( 132, 102, 62 )", indent: "\t\t");
        AppendButton(sb, "ae_zoom_reset", canvasW - 452f, tbY, 74f, 36f, "100%", "argb( 230, 24, 20, 18 )", "rgb( 132, 102, 62 )", indent: "\t\t");
        AppendButton(sb, "ae_zoom_in", canvasW - 372f, tbY, 40f, 36f, "+", "argb( 230, 24, 20, 18 )", "rgb( 132, 102, 62 )", indent: "\t\t");
        AppendButton(sb, "ae_pan_center", canvasW - 314f, tbY, 96f, 36f, "Center", "argb( 230, 24, 20, 18 )", "rgb( 132, 102, 62 )", indent: "\t\t");
        AppendButton(sb, "ae_pan_left", canvasW - 206f, tbY, 44f, 36f, "<", "argb( 230, 24, 20, 18 )", "rgb( 132, 102, 62 )", indent: "\t\t");
        AppendButton(sb, "ae_pan_up", canvasW - 156f, tbY, 44f, 36f, "^", "argb( 230, 24, 20, 18 )", "rgb( 132, 102, 62 )", indent: "\t\t");
        AppendButton(sb, "ae_pan_down", canvasW - 106f, tbY, 44f, 36f, "v", "argb( 230, 24, 20, 18 )", "rgb( 132, 102, 62 )", indent: "\t\t");
        AppendButton(sb, "ae_pan_right", canvasW - 56f, tbY, 44f, 36f, ">", "argb( 230, 24, 20, 18 )", "rgb( 132, 102, 62 )", indent: "\t\t");
        sb.AppendLine("\tend");
        sb.AppendLine();

        // Bottom Inspector Panel with 6 pre-allocated stat labels updated in-place
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine("\t\tid = ae_footer;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\tlocation = {canvasX:0}, {canvasY + canvasH + 10:0};");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\tsize = {canvasW:0}, {FooterH:0};");
        sb.AppendLine("\t\tbackground_colour = argb( 242, 18, 15, 16 );");
        sb.AppendLine("\t\tpixel_border_colour = rgb( 138, 104, 58 );");
        sb.AppendLine();
        sb.AppendLine("\t\tbegin Label");
        sb.AppendLine("\t\t\tid = ae_sel_header;");
        sb.AppendLine("\t\t\tlocation = 24, 12;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tsize = {canvasW - 48:0}, 30;");
        sb.AppendLine("\t\t\tauto_size = false;");
        sb.AppendLine("\t\t\ttext_align = MiddleLeft;");
        sb.AppendLine("\t\t\tfont = Fonts.NormalSC;");
        sb.AppendLine("\t\t\tforeground_colour = rgb( 238, 202, 130 );");
        sb.AppendLine("\t\t\toutline_colour = rgb( 0, 0, 0 );");
        sb.AppendLine("\t\t\ttext = \"\";");
        sb.AppendLine("\t\tend");
        sb.AppendLine();
        sb.AppendLine("\t\tbegin Frame");
        sb.AppendLine("\t\t\tid = ae_sel_divider;");
        sb.AppendLine("\t\t\tlocation = 24, 46;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tsize = {canvasW - 48:0}, 2;");
        sb.AppendLine("\t\t\tmouse_enabled = false;");
        sb.AppendLine("\t\t\tbackground_colour = argb( 160, 148, 114, 64 );");
        sb.AppendLine("\t\tend");

        for (int i = 0; i < MaxInspectorLines; i++)
        {
            sb.AppendLine("\t\tbegin Label");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tid = ae_sel_line_{i};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tlocation = 28, {56 + i * 25};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"\t\t\tsize = {canvasW - 56:0}, 23;");
            sb.AppendLine("\t\t\tauto_size = false;");
            sb.AppendLine("\t\t\ttext_align = MiddleLeft;");
            sb.AppendLine("\t\t\tfont = Fonts.Normal;");
            sb.AppendLine("\t\t\tforeground_colour = rgb( 182, 212, 255 );");
            sb.AppendLine("\t\t\toutline_colour = rgb( 0, 0, 0 );");
            sb.AppendLine("\t\t\ttext = \"\";");
            sb.AppendLine("\t\tend");
        }
        sb.AppendLine("\tend");
        sb.AppendLine("end");

        string path = $"Metadata/UI/Mods/AtlasExpansion/Tree_g{_gen}_w{seq}.ui";
        if (_registeredPaths.Add(path))
            ctx.TrackDisposable(ctx.Game.Files.RegisterVirtualTextFile(path, sb.ToString(), priority: 50));

        var win = ctx.Game.Ui.CreateWindowInto(hud, path, $"ae_tree_g{_gen}_w{seq}");
        if (win.NativeHandle == 0)
        {
            try { win.Close(); } catch { }
            ctx.Logger.Warn("atlasexpansion: failed to create tree window in GamePanel.Hud");
            return;
        }
        float winCy = 26f - (hudH - winH) / 2f;
        win.SetPosition(0f, winCy);
        win.Visible = true;
        _treeWin = win;
        _treeParentHandle = hud.NativeHandle;

        // Cache persistent header, canvas, & footer controls
        _canvasCtrl = win.Find<IUiControl>("ae_canvas");
        _statsLabel = win.Find<ILabel>("ae_stats");
        _modeBtn = win.Find<IButton>("ae_btn_mode_btn");
        _refundAllBtn = win.Find<IButton>("ae_btn_refund_all_btn");
        _zoomResetBtn = win.Find<IButton>("ae_zoom_reset_btn");
        _selHeaderLabel = win.Find<ILabel>("ae_sel_header");
        _hintLabel = win.Find<ILabel>("ae_hint");
        for (int i = 0; i < MaxInspectorLines; i++)
            _selLineLabels[i] = win.Find<ILabel>($"ae_sel_line_{i}");

        // Wire persistent header, zoom, & pan buttons (zero rebuilds on click!)
        if (win.Find<IButton>("ae_btn_close_btn") is { } closeBtn)
            closeBtn.Clicked += HideTreeWindow;
        if (_modeBtn is { } modeBtn)
            modeBtn.Clicked += () => { _refundMode = !_refundMode; _refundAllArmed = false; _dirtyState = true; };
        if (_refundAllBtn is { } refAllBtn)
            refAllBtn.Clicked += () =>
            {
                if (!_refundAllArmed) { _refundAllArmed = true; _dirtyState = true; }
                else { _refundAllArmed = false; _dirtyState = true; SendAction("RefundAll", new EmptyMsg()); }
            };
        if (win.Find<IButton>("ae_zoom_out_btn") is { } zo) zo.Clicked += () => { _zoom = Math.Clamp(_zoom - 0.15f, 0.50f, 1.80f); _dirtyTransform = true; };
        if (win.Find<IButton>("ae_zoom_in_btn") is { } zi) zi.Clicked += () => { _zoom = Math.Clamp(_zoom + 0.15f, 0.50f, 1.80f); _dirtyTransform = true; };
        if (_zoomResetBtn is { } zr) zr.Clicked += () => { _zoom = 1.0f; _dirtyTransform = true; };
        if (win.Find<IButton>("ae_pan_left_btn") is { } pl) pl.Clicked += () => { _panX += 180f; _dirtyTransform = true; };
        if (win.Find<IButton>("ae_pan_right_btn") is { } pr) pr.Clicked += () => { _panX -= 180f; _dirtyTransform = true; };
        if (win.Find<IButton>("ae_pan_up_btn") is { } pu) pu.Clicked += () => { _panY += 140f; _dirtyTransform = true; };
        if (win.Find<IButton>("ae_pan_down_btn") is { } pd) pd.Clicked += () => { _panY -= 140f; _dirtyTransform = true; };
        if (win.Find<IButton>("ae_pan_center_btn") is { } pc) pc.Clicked += () => { _panX = 0f; _panY = 0f; _zoom = 1.0f; _dirtyTransform = true; };

        // Cache edge dot controls
        _edgeViews.Clear();
        foreach (var (aId, bId, dotDefs) in pendingEdges)
        {
            var dots = new List<EdgeDotView>(dotDefs.Count);
            foreach (var (baseId, litId, bx, by, wx, wy) in dotDefs)
            {
                dots.Add(new EdgeDotView
                {
                    BaseX = bx,
                    BaseY = by,
                    WorldX = wx,
                    WorldY = wy,
                    BaseCtrl = win.Find<IUiControl>(baseId),
                    LitCtrl = win.Find<IUiControl>(litId),
                });
            }
            _edgeViews.Add(new EdgeView { AId = aId, BId = bId, Dots = dots });
        }

        // Cache node controls & attach live dynamic tooltips ONCE
        _nodeViews.Clear();
        foreach (var (id, node, branchName, sz, wrapX, wrapY, wrapW, wrapH) in pendingNodes)
        {
            var nv = new NodeView
            {
                Node = node,
                BranchName = branchName,
                Size = sz,
                WrapBaseX = wrapX,
                WrapBaseY = wrapY,
                WrapW = wrapW,
                WrapH = wrapH,
                Wrap = win.Find<IUiControl>($"ae_nw_{id}"),
                SelRing = win.Find<IUiControl>($"ae_selring_{id}"),
                AllocRing = win.Find<IUiControl>($"ae_allocring_{id}"),
                ReachRing = win.Find<IUiControl>($"ae_reachring_{id}"),
                Button = win.Find<IButton>($"ae_node_{id}_btn"),
            };
            _nodeViews[id] = nv;

            if (nv.Button is { } nbtn)
            {
                string capturedId = id;
                nbtn.Clicked += () => OnNodeClicked(capturedId);
                try
                {
                    var tt = ctx.Game.Tooltips.AttachTooltip(nbtn, () => BuildNodeTooltipLive(capturedId));
                    _tooltipHandles.Add(tt);
                }
                catch { }
            }
        }

        CalibrateCanvasTransform();
    }

    void CalibrateCanvasTransform()
    {
        // PoE's Control::SetPosition sets position directly relative to the parent's center (NOT a delta from .ui location).
        // Empirically verify both center-vs-top-left anchor and exact SetPosition-units-per-layout-unit scale once per window.
        _posCentered = true;
        _posScaleX = 1f;
        _posScaleY = 1f;
        if (_canvasCtrl is not { } cc || _canvasW <= 0f || _canvasH <= 0f) return;
        var probe = _nodeViews.Values.FirstOrDefault(v => v.Wrap is not null);
        if (probe?.Wrap is not { } wrap) return;

        var cr = cc.Rect;
        if (cr.Width <= 100f || cr.Height <= 100f) return;

        try
        {
            wrap.SetPosition(0f, 0f);
            var r0 = wrap.Rect;
            wrap.SetPosition(100f, 100f);
            var r100 = wrap.Rect;

            float stepX = r100.X - r0.X;
            float stepY = r100.Y - r0.Y;
            if (stepX > 10f && stepY > 10f)
            {
                _posScaleX = (cr.Width / _canvasW) * (100f / stepX);
                _posScaleY = (cr.Height / _canvasH) * (100f / stepY);
                float relX = r0.X - cr.X;
                float centeredRelX = (cr.Width - r0.Width) * 0.5f;
                _posCentered = MathF.Abs(relX - centeredRelX) <= MathF.Abs(relX);
            }
        }
        catch { }
    }

    HashSet<string> GetAllocatedSet(TreeSummaryMsg summary) =>
        new(summary.Allocated, StringComparer.OrdinalIgnoreCase) { "atlas_core" };

    bool IsReachable(string id, HashSet<string> allocated) =>
        _adj.TryGetValue(id, out var nbrs) && nbrs.Any(allocated.Contains);

    string BuildHintText()
    {
        KeyChord? chord = _ctx?.Game.Input.Keybinds.GetBinding("atlasexpansion.toggle");
        return chord is { IsEmpty: false } active
            ? $"Click any node to Allocate / Inspect  |  Hover for full tooltip  |  {active} to toggle"
            : "Click any node to Allocate / Inspect  |  Hover for full tooltip";
    }

    void RefreshTreeStateInPlace()
    {
        if (_treeWin is not { IsOpen: true }) return;

        TreeSummaryMsg summary;
        lock (_stateLock) summary = _summary;
        var allocated = GetAllocatedSet(summary);

        if (_hintLabel is { } hl)
        {
            string hintText = BuildHintText();
            if (hl.Text != hintText) hl.Text = hintText;
        }

        if (_statsLabel is { } sl)
        {
            string statusText = Clean($"{summary.PresetName}   |   Available Atlas Points: {summary.AvailablePoints}   |   Expansion Spent: {summary.ExpansionSpent}   |   Orbs of Unmaking: {summary.RespecPoints}");
            if (sl.Text != statusText) sl.Text = statusText;
        }
        if (_modeBtn is { } mb)
        {
            string modeLabel = _refundMode ? "Mode: REFUND (-1 Unmaking)" : "Mode: ALLOCATE";
            if (mb.Text != modeLabel) mb.Text = modeLabel;
        }
        if (_refundAllBtn is { } rb)
        {
            string refLabel = _refundAllArmed ? "Confirm Refund All?" : "Refund All";
            if (rb.Text != refLabel) rb.Text = refLabel;
        }

        // Update edge highlight dots in-place
        foreach (var edge in _edgeViews)
        {
            bool lit = allocated.Contains(edge.AId) && allocated.Contains(edge.BId);
            foreach (var d in edge.Dots)
            {
                bool baseVis = d.BaseCtrl is { Visible: true };
                if (d.LitCtrl is { } lc && lc.Visible != (lit && baseVis))
                    lc.Visible = lit && baseVis;
            }
        }

        // Update node rings & badges in-place
        foreach (var (id, nv) in _nodeViews)
        {
            bool isAlloc = allocated.Contains(id);
            bool isReach = !isAlloc && IsReachable(id, allocated);
            bool isSelected = string.Equals(id, _selectedNodeId, StringComparison.OrdinalIgnoreCase);

            if (nv.SelRing is { } sr && sr.Visible != isSelected) sr.Visible = isSelected;
            if (nv.AllocRing is { } ar && ar.Visible != isAlloc) ar.Visible = isAlloc;
            if (nv.ReachRing is { } rr && rr.Visible != isReach) rr.Visible = isReach;
            if (nv.Button is { } btn)
            {
                string badge = NodeBadge(nv.Node, isAlloc);
                if (btn.Text != badge) btn.Text = badge;
            }
        }

        // Update footer inspector in-place
        if (_nodeViews.TryGetValue(_selectedNodeId, out var selView) || _nodeViews.TryGetValue("atlas_core", out selView))
        {
            var sel = selView.Node;
            bool selAlloc = allocated.Contains(sel.Id);
            bool selReach = !selAlloc && IsReachable(sel.Id, allocated);
            string selKindName = sel.Kind switch { 0 => "Hub", 2 => "Notable", 3 => "Keystone", _ => "Passive" };
            string selStatus = sel.Kind == 0 ? "Origin"
                : selAlloc ? (_refundMode ? "Allocated - Click to REFUND (-1 Orb of Unmaking)" : "Allocated")
                : selReach ? (summary.AvailablePoints >= sel.Cost ? $"Available - Click to ALLOCATE (-{sel.Cost} pt{(sel.Cost == 1 ? "" : "s")})" : $"Need {sel.Cost} Atlas Passive Points (have {summary.AvailablePoints})")
                : "Locked - Allocate a connected node first";

            if (_selHeaderLabel is { } sh)
            {
                string hdr = Clean($"{sel.Name}   [{selView.BranchName} {selKindName}]   -   {selStatus}");
                if (sh.Text != hdr) sh.Text = hdr;
            }
            for (int i = 0; i < MaxInspectorLines; i++)
            {
                if (_selLineLabels[i] is not { } ll) continue;
                if (i < sel.Lines.Length)
                {
                    string txt = Clean(sel.Lines[i]);
                    if (ll.Text != txt) ll.Text = txt;
                    if (!ll.Visible) ll.Visible = true;
                }
                else
                {
                    if (ll.Visible) ll.Visible = false;
                }
            }
        }
    }

    void PlaceInCanvas(IUiControl ctrl, float topLeftX, float topLeftY, float width, float height)
    {
        float x = _posCentered ? topLeftX - (_canvasW - width) * 0.5f : topLeftX;
        float y = _posCentered ? topLeftY - (_canvasH - height) * 0.5f : topLeftY;
        ctrl.SetPosition(x * _posScaleX, y * _posScaleY);
    }

    void RefreshTreeTransformInPlace()
    {
        if (_treeWin is not { IsOpen: true }) return;

        if (_zoomResetBtn is { } zr)
        {
            string zoomPct = $"{MathF.Round(_zoom * 100f):0}%";
            if (zr.Text != zoomPct) zr.Text = zoomPct;
        }

        float scaleX = _baseScaleX * _zoom;
        float scaleY = _baseScaleY * _zoom;
        float originX = _canvasW * 0.50f - _baseMidX * scaleX + _panX;
        float originY = _canvasH * 0.47f - _baseMidY * scaleY + _panY;

        TreeSummaryMsg summary;
        lock (_stateLock) summary = _summary;
        var allocated = GetAllocatedSet(summary);

        // Move & clip node wrappers in-place using absolute canvas-relative positions
        foreach (var nv in _nodeViews.Values)
        {
            if (nv.Wrap is not { } wrap) continue;
            float cx = originX + nv.Node.X * scaleX;
            float cy = originY + nv.Node.Y * scaleY;
            float nx = MathF.Round(cx - nv.WrapW * 0.5f);
            float ny = MathF.Round(cy - nv.Size * 0.5f - 6f);
            bool inBounds = nx >= 6f && ny >= 6f && (nx + nv.WrapW) <= (_canvasW - 6f) && (ny + nv.WrapH) <= (_canvasH - 48f);
            if (wrap.Visible != inBounds) wrap.Visible = inBounds;
            if (inBounds)
                PlaceInCanvas(wrap, nx, ny, nv.WrapW, nv.WrapH);
        }

        // Move & clip edge dots in-place using absolute canvas-relative positions
        foreach (var edge in _edgeViews)
        {
            bool lit = allocated.Contains(edge.AId) && allocated.Contains(edge.BId);
            foreach (var d in edge.Dots)
            {
                float px = MathF.Round(originX + d.WorldX * scaleX - 4f);
                float py = MathF.Round(originY + d.WorldY * scaleY - 4f);
                bool inBounds = px >= 6f && py >= 6f && (px + 10f) <= (_canvasW - 6f) && (py + 10f) <= (_canvasH - 48f);
                if (d.BaseCtrl is { } bc)
                {
                    if (bc.Visible != inBounds) bc.Visible = inBounds;
                    if (inBounds) PlaceInCanvas(bc, px, py, 8f, 8f);
                }
                if (d.LitCtrl is { } lc)
                {
                    bool showLit = lit && inBounds;
                    if (lc.Visible != showLit) lc.Visible = showLit;
                    if (showLit) PlaceInCanvas(lc, px - 1f, py - 1f, 10f, 10f);
                }
            }
        }
    }

    void OnNodeClicked(string nodeId)
    {
        _selectedNodeId = nodeId;
        _refundAllArmed = false;
        _dirtyState = true;

        if (nodeId.Equals("atlas_core", StringComparison.OrdinalIgnoreCase))
            return;

        bool isAllocated;
        lock (_stateLock)
            isAllocated = _summary.Allocated.Any(a => string.Equals(a, nodeId, StringComparison.OrdinalIgnoreCase));

        if (_refundMode)
        {
            if (isAllocated) SendAction("RefundNode", new NodeActionMsg(nodeId));
        }
        else
        {
            if (!isAllocated) SendAction("AllocateNode", new NodeActionMsg(nodeId));
        }
    }

    void SendAction<T>(string messageType, T payload)
    {
        try { _ctx?.Net.Send(payload, messageType); }
        catch (Exception ex) { _ctx?.Logger.Warn($"atlasexpansion send {messageType} failed: {ex.Message}"); }
    }

    TooltipContent BuildNodeTooltipLive(string nodeId)
    {
        if (!_nodeViews.TryGetValue(nodeId, out var nv))
            return TooltipContent.FromLines(nodeId, [], ItemRarity.Normal);

        TreeSummaryMsg summary;
        lock (_stateLock) summary = _summary;
        var allocated = GetAllocatedSet(summary);
        bool reachable = IsReachable(nodeId, allocated);
        return BuildNodeTooltip(nv.Node, nv.BranchName, allocated, summary, reachable);
    }

    TooltipContent BuildNodeTooltip(NodeDefMsg node, string branchName, HashSet<string> allocated, TreeSummaryMsg summary, bool reachable)
    {
        bool isAlloc = allocated.Contains(node.Id);
        string kindName = node.Kind switch { 0 => "Atlas Hub", 2 => "Notable", 3 => "Keystone", _ => "Small Passive" };
        var lines = new List<TooltipLine>
        {
            new($"{branchName} — {kindName}  |  Cost: {node.Cost} Atlas Passive Point{(node.Cost == 1 ? "" : "s")}", "#D8B878"),
        };
        foreach (string line in node.Lines)
            lines.Add(new TooltipLine(line, "#AACCFF"));

        if (node.Kind == 0)
            lines.Add(new TooltipLine("Always allocated (center hub).", "#D4AF37"));
        else if (isAlloc)
            lines.Add(new TooltipLine(_refundMode ? "Click to Refund (-1 Orb of Unmaking)" : "Allocated (switch to Refund mode to unallocate)", "#80E080"));
        else if (reachable && summary.AvailablePoints >= node.Cost)
            lines.Add(new TooltipLine($"Click to Allocate (-{node.Cost} Atlas Passive Point{(node.Cost == 1 ? "" : "s")})", "#FFD86B"));
        else if (reachable)
            lines.Add(new TooltipLine($"Need {node.Cost} Atlas Passive Points (have {summary.AvailablePoints})", "#FF7070"));
        else
            lines.Add(new TooltipLine("Locked — allocate a connected passive first.", "#A0A0A8"));

        ItemRarity rarity = node.Kind switch
        {
            3 => ItemRarity.Unique,
            2 => ItemRarity.Rare,
            0 => ItemRarity.Unique,
            _ => ItemRarity.Magic,
        };
        return TooltipContent.FromLines(node.Name, lines, rarity);
    }

    static float NodeMedallionSize(int kind) => kind switch
    {
        0 => 84f, // Core Hub
        2 => 68f, // Notable
        3 => 86f, // Capstone Keystone
        _ => 52f, // Small Passive
    };

    static string NodeBadge(NodeDefMsg node, bool isAlloc)
    {
        if (node.Kind == 0) return "HUB";
        if (node.Kind == 3) return isAlloc ? "KEY*" : $"{node.Cost} PT";
        if (node.Kind == 2) return isAlloc ? "[*]" : (node.Cost > 1 ? $"{node.Cost} PT" : "+");
        if (isAlloc) return "*";
        string n = node.Name ?? "";
        if (n.EndsWith(" III", StringComparison.Ordinal)) return "III";
        if (n.EndsWith(" II", StringComparison.Ordinal)) return "II";
        if (n.EndsWith(" I", StringComparison.Ordinal)) return "I";
        return node.Cost > 1 ? $"{node.Cost}" : "+";
    }

    static void AppendButton(StringBuilder sb, string id, float x, float y, float w, float h, string text, string bg, string border, string indent = "\t\t")
    {
        sb.AppendLine($"{indent}begin Frame");
        sb.AppendLine($"{indent}\tid = {id};");
        sb.AppendLine(CultureInfo.InvariantCulture, $"{indent}\tlocation = {x:0}, {y:0};");
        sb.AppendLine(CultureInfo.InvariantCulture, $"{indent}\tsize = {w:0}, {h:0};");
        sb.AppendLine($"{indent}\tmouse_enabled = true;");
        sb.AppendLine($"{indent}\tpropagate_properties = false;");
        sb.AppendLine($"{indent}\tbackground_colour = {bg};");
        sb.AppendLine($"{indent}\tpixel_border_colour = {border};");
        sb.AppendLine($"{indent}\tbegin Button");
        sb.AppendLine($"{indent}\t\tid = {id}_btn;");
        sb.AppendLine($"{indent}\t\tlocation = 0, 0;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"{indent}\t\tsize = {w:0}, {h:0};");
        sb.AppendLine($"{indent}\t\ttext = \"{Clean(text)}\";");
        sb.AppendLine($"{indent}\tend");
        sb.AppendLine($"{indent}end");
    }
}
