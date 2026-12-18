using System.Globalization;
using System.Reflection;
using System.Text;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.UniqueEmporium;

namespace LocalExile.UniqueEmporium.Client;

public sealed class OuroborosWheelPlugin : IClientMod
{
    const int PageRows = 12;

    IClientContext? _ctx;
    OuroborosStateDto? _state;
    IUiWindow? _window;
    IDisposable? _uiFileReg;
    nint _parentHandle;
    bool _dirty;
    bool _failed;
    bool _unloading;
    int _seq;
    string _baseUi = "";

    ILabel? _statusLabel, _pageLabel, _searchTextLabel;
    IUiControl? _searchBoxControl;
    UiRect _searchBoxRect;
    IButton? _filterAllBtn, _filterNotablesBtn, _filterSmallBtn, _filterSelectedBtn;
    readonly IButton?[] _selButtons = new IButton?[OuroborosWheelProtocol.MaxSelectedNodes];
    readonly IButton?[] _rowButtons = new IButton?[PageRows];
    readonly ILabel?[] _rowDescLabels = new ILabel?[PageRows];
    readonly ushort[] _selIds = new ushort[OuroborosWheelProtocol.MaxSelectedNodes];
    readonly ushort[] _rowIds = new ushort[PageRows];

    bool _searchFocused;
    string _searchPending = "";
    double _searchTimer;
    bool _searchDirty;
    string? _lastSyncedToggleKey;

    const string EmporiumSymbolTexturePath = "Art/2DArt/Mods/uniqueemporium/EmporiumSymbol.dds";
    const string EmporiumSymbolSpritePath = "Art/2DArt/UIImages/InGame/LocalExileEmporiumSymbol";

    sealed class GroundSymbolPair(IPicture left, IPicture right)
    {
        public IPicture Left { get; } = left;
        public IPicture Right { get; } = right;
        public float LastLeftX = float.NaN;
        public float LastRightX = float.NaN;
        public float LastY = float.NaN;
        public float LastSize = float.NaN;
    }

    readonly Dictionary<uint, MegalomaniaMirrorInfoDto> _mirrorJewels = [];
    readonly Dictionary<uint, MonolithInfoDto> _monolithJewels = [];
    readonly Dictionary<uint, GroundSymbolItemDto> _groundEmporiumItems = [];
    readonly List<GroundSymbolPair> _groundSymbolPool = [];
    bool _groundSymbolsEnabled = true;
    bool _hasNativeItemSymbol;
    nint _groundSymbolParentHandle;

    public void Load(IClientContext context)
    {
        _ctx = context;
        _unloading = false;
        _failed = false;
        _lastSyncedToggleKey = null;
        _baseUi = ReadEmbedded("OuroborosWheel.ui");

        if (KeyChord.TryParse("Ctrl+Shift+O", out var chord))
        {
            context.TrackDisposable(context.Game.Input.Keybinds.Register(
                "uniqueemporium.ouroboros_wheel",
                "Unique Emporium: Toggle Ouroboros Wheel Picker",
                chord,
                () => SendAction(new OuroborosActionDto("toggle_visible")),
                allowWhenTextInputFocused: false,
                suppressGameInput: true));
        }

        context.TrackDisposable(context.Game.Input.OnKey(OnKey, priority: -100, allowWhenTextInputFocused: true));
        context.TrackDisposable(context.Game.Input.OnMouse(OnMouse, priority: 20, allowWhenTextInputFocused: false));

        context.TrackDisposable(context.Net.On<OuroborosStateDto>(
            push => context.Scheduler.RunOnGameThread(() =>
            {
                if (_unloading || push is null) return;
                if (_ctx is { } ctx)
                    SyncKeybind(ctx.Game.Input.Keybinds, "uniqueemporium.ouroboros_wheel", "Ctrl+Shift+O", push.ToggleKeybind, ref _lastSyncedToggleKey, ctx.Logger);
                _state = push;
                if (!_searchFocused && !_searchDirty)
                    _searchPending = push.Search ?? "";
                _dirty = true;
            }),
            OuroborosWheelProtocol.StatePushType));

        context.TrackDisposable(context.Net.On<MegalomaniaMirrorStateDto>(
            push => context.Scheduler.RunOnGameThread(() =>
            {
                if (_unloading || push?.Jewels is null) return;
                _mirrorJewels.Clear();
                foreach (var j in push.Jewels)
                    _mirrorJewels[j.ItemId] = j;
            }),
            OuroborosWheelProtocol.MirrorPushType));

        context.TrackDisposable(context.Net.On<MonolithStateDto>(
            push => context.Scheduler.RunOnGameThread(() =>
            {
                if (_unloading || push?.Jewels is null) return;
                _monolithJewels.Clear();
                foreach (var j in push.Jewels)
                    _monolithJewels[j.ItemId] = j;
            }),
            OuroborosWheelProtocol.MonolithPushType));

        context.TrackDisposable(context.Net.On<GroundSymbolsStateDto>(
            push => context.Scheduler.RunOnGameThread(() =>
            {
                if (_unloading || push is null) return;
                _groundSymbolsEnabled = push.Enabled;
                _groundEmporiumItems.Clear();
                if (push.Items is not null)
                {
                    foreach (var it in push.Items)
                        _groundEmporiumItems[it.EntityId] = it;
                }
            }),
            OuroborosWheelProtocol.GroundSymbolsPushType));

        TryRegisterEmporiumItemSymbol(context);
        context.TrackDisposable(context.Game.Tooltips.RegisterItemTooltipAugmenter(AugmentEmporiumTooltips, priority: 20));
        RegisterEmporiumStatDescriptions(context);

        context.Game.Frame += OnFrame;
        context.Game.Lifecycle.AreaEntered += OnAreaEntered;
        context.Game.Lifecycle.AreaLeft += OnAreaLeft;
        context.Game.Lifecycle.Disconnected += OnDisconnected;

        context.Logger.Info("uniqueemporium.Client: Ouroboros Wheel UI plugin loaded (Ctrl+Shift+O or /emporium wheel).");
    }

    public void Unload()
    {
        _unloading = true;
        _searchFocused = false;
        _searchDirty = false;
        _lastSyncedToggleKey = null;
        if (_ctx is { } ctx)
        {
            ctx.Game.Frame -= OnFrame;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Game.Lifecycle.Disconnected -= OnDisconnected;
        }
        CloseWindow();
        DestroyGroundSymbols();
        _groundEmporiumItems.Clear();
        _ctx = null;
    }

    void OnAreaEntered(AreaEventArgs _)
    {
        _failed = false;
        _groundEmporiumItems.Clear();
        DestroyGroundSymbols();
        try { _ctx?.Net.Send(new { Poll = true }, OuroborosWheelProtocol.PollType); } catch { }
    }

    void OnAreaLeft(string? _)
    {
        _searchFocused = false;
        _searchDirty = false;
        _groundEmporiumItems.Clear();
        DestroyGroundSymbols();
        CloseWindow();
    }

    void OnDisconnected(string? _)
    {
        _searchFocused = false;
        _searchDirty = false;
        _state = null;
        _groundEmporiumItems.Clear();
        DestroyGroundSymbols();
        CloseWindow();
    }

    bool IsWindowOpen => _state is { Visible: true } && _window is { IsOpen: true };

    void OnFrame(float dt)
    {
        if (_unloading || _ctx is not { } ctx) return;

        if (_searchDirty)
        {
            _searchTimer -= dt;
            if (_searchTimer <= 0)
            {
                _searchDirty = false;
                SendSearchNow();
            }
        }

        UpdateGroundSymbols(ctx);

        if (_state is not { } st) return;
        if (st.Visible && _window is { IsOpen: true })
            RefreshSearchRect();

        if (!_dirty && (_window is { IsOpen: true } w && w.Visible == st.Visible)) return;
        _dirty = false;

        if (!st.Visible)
        {
            _searchFocused = false;
            CloseWindow();
            return;
        }

        EnsureWindow(ctx);
        if (_window is not { IsOpen: true } win) return;

        UpdateControls(st);
        try { win.Visible = true; } catch { }
        RefreshSearchRect();
    }

    void EnsureWindow(IClientContext ctx)
    {
        if (_failed) return;
        IUiControl? hud = null;
        try { hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud); } catch { }
        if (hud is null || hud.NativeHandle == 0 || hud.Rect.Width <= 100f || hud.Rect.Height <= 100f) return;

        if (_window is { IsOpen: true } && _parentHandle != hud.NativeHandle)
            CloseWindow();

        if (_window is { IsOpen: true }) return;

        try
        {
            int seq = ++_seq;
            string rootId = $"ouroboros_wheel_root_p{seq}";
            string freshPath = $"Metadata/UI/Mods/UniqueEmporium/p{seq}/OuroborosWheel.ui";
            string uiText = _baseUi.Replace("ouroboros_wheel_root", rootId);

            ReplaceReg(ref _uiFileReg, ctx.Game.Files.RegisterVirtualTextFile(freshPath, uiText, priority: 60));

            var win = ctx.Game.Ui.CreateWindowInto(hud, freshPath, rootId);
            if (win.NativeHandle == 0)
            {
                try { win.Close(); } catch { }
                ReplaceReg(ref _uiFileReg, null);
                _failed = true;
                return;
            }

            _window = win;
            _parentHandle = hud.NativeHandle;

            win.Closed += () =>
            {
                if (ReferenceEquals(_window, win))
                {
                    _searchFocused = false;
                    ForgetWindowRefs();
                    if (_state is { Visible: true } cur)
                        _state = cur with { Visible = false };
                }
            };

            _statusLabel = win.Find<ILabel>("status_label");
            _pageLabel = win.Find<ILabel>("page_label");
            _searchBoxControl = win.Find("search_box");
            _searchTextLabel = win.Find<ILabel>("search_text");

            _filterAllBtn = win.Find<IButton>("filter_all");
            _filterNotablesBtn = win.Find<IButton>("filter_notables");
            _filterSmallBtn = win.Find<IButton>("filter_small");
            _filterSelectedBtn = win.Find<IButton>("filter_selected");

            if (win.Find<IButton>("close_button") is { } closeBtn)
                closeBtn.Clicked += RequestClose;
            if (_filterAllBtn is not null)
                _filterAllBtn.Clicked += () => SendAction(new OuroborosActionDto("filter", Filter: "all"));
            if (_filterNotablesBtn is not null)
                _filterNotablesBtn.Clicked += () => SendAction(new OuroborosActionDto("filter", Filter: "notables"));
            if (_filterSmallBtn is not null)
                _filterSmallBtn.Clicked += () => SendAction(new OuroborosActionDto("filter", Filter: "small"));
            if (_filterSelectedBtn is not null)
                _filterSelectedBtn.Clicked += () => SendAction(new OuroborosActionDto("filter", Filter: "selected"));
            if (win.Find<IButton>("search_clear_button") is { } searchClearBtn)
            {
                searchClearBtn.Clicked += () =>
                {
                    _searchDirty = false;
                    _searchPending = "";
                    UpdateSearchDisplay();
                    SendSearchNow();
                };
            }
            if (win.Find<IButton>("clear_button") is { } clrBtn)
                clrBtn.Clicked += () => SendAction(new OuroborosActionDto("clear"));
            if (win.Find<IButton>("prev_button") is { } prevBtn)
                prevBtn.Clicked += () => SendAction(new OuroborosActionDto("page", Page: Math.Max(0, (_state?.Page ?? 0) - 1)));
            if (win.Find<IButton>("next_button") is { } nextBtn)
                nextBtn.Clicked += () => SendAction(new OuroborosActionDto("page", Page: (_state?.Page ?? 0) + 1));

            for (int i = 0; i < OuroborosWheelProtocol.MaxSelectedNodes; i++)
            {
                int slotIdx = i;
                _selButtons[i] = win.Find<IButton>($"sel_{i}");
                if (_selButtons[i] is { } sb)
                {
                    sb.Clicked += () =>
                    {
                        ushort gid = _selIds[slotIdx];
                        if (gid != 0) SendAction(new OuroborosActionDto("toggle_node", GraphId: gid));
                    };
                }
            }

            for (int i = 0; i < PageRows; i++)
            {
                int rowIdx = i;
                _rowButtons[i] = win.Find<IButton>($"row_{i}");
                _rowDescLabels[i] = win.Find<ILabel>($"row_desc_{i}");
                if (_rowButtons[i] is { } rb)
                {
                    rb.Clicked += () =>
                    {
                        ushort gid = _rowIds[rowIdx];
                        if (gid != 0) SendAction(new OuroborosActionDto("toggle_node", GraphId: gid));
                    };
                }
            }

            RefreshSearchRect();
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"uniqueemporium.Client: could not create Ouroboros Wheel UI ({ex.Message})");
            CloseWindow();
            _failed = true;
        }
    }

    void RequestClose()
    {
        _searchFocused = false;
        _searchDirty = false;
        if (_state is { Visible: true } st)
            _state = st with { Visible = false };
        CloseWindow();
        SendAction(new OuroborosActionDto("close"));
    }

    void UpdateControls(OuroborosStateDto st)
    {
        if (_statusLabel is not null) _statusLabel.Text = st.StatusText;
        if (_pageLabel is not null) _pageLabel.Text = $"Page {st.Page + 1} / {st.TotalPages} ({st.TotalMatches} matches)";

        string activeFilter = (st.Filter ?? "notables").ToLowerInvariant();
        if (_filterAllBtn is not null)
            _filterAllBtn.Text = activeFilter == "all" ? "[All]" : "All";
        if (_filterNotablesBtn is not null)
            _filterNotablesBtn.Text = activeFilter == "notables" ? "[Notables]" : "Notables";
        if (_filterSmallBtn is not null)
            _filterSmallBtn.Text = activeFilter == "small" ? "[Small Passives]" : "Small Passives";
        if (_filterSelectedBtn is not null)
            _filterSelectedBtn.Text = activeFilter == "selected" ? "[Linked (3 max)]" : "Linked (3 max)";

        UpdateSearchDisplay();

        for (int i = 0; i < OuroborosWheelProtocol.MaxSelectedNodes; i++)
        {
            if (i < st.SelectedNodes.Count)
            {
                var sn = st.SelectedNodes[i];
                _selIds[i] = sn.GraphId;
                if (_selButtons[i] is { } sb) sb.Text = $"[X] {sn.Name}";
            }
            else
            {
                _selIds[i] = 0;
                if (_selButtons[i] is { } sb) sb.Text = $"Slot {i + 1}: (empty)";
            }
        }

        for (int i = 0; i < PageRows; i++)
        {
            if (i < st.Candidates.Count)
            {
                var cn = st.Candidates[i];
                _rowIds[i] = cn.GraphId;
                string mark = cn.Selected ? "[LINKED] " : "";
                if (_rowButtons[i] is { } rb) rb.Text = $"{mark}{cn.Name} ({cn.Kind})";
                if (_rowDescLabels[i] is { } dl) dl.Text = cn.Summary;
            }
            else
            {
                _rowIds[i] = 0;
                if (_rowButtons[i] is { } rb) rb.Text = "-";
                if (_rowDescLabels[i] is { } dl) dl.Text = "";
            }
        }
    }

    void RefreshSearchRect()
    {
        if (_searchBoxControl is { NativeHandle: not 0 } sb)
        {
            try
            {
                UiRect sr = sb.Rect;
                if (sr.Width > 10f && sr.Height > 10f)
                    _searchBoxRect = sr;
            }
            catch { }
        }
    }

    (float X, float Y) PixelsToUi(float x, float y)
    {
        if (_ctx is { } ctx)
        {
            try
            {
                var cam = ctx.Game.Camera.GetState();
                if (cam.TryScreenToUiPosition(x, y, out float ux, out float uy))
                    return (ux, uy);
                if (cam.ViewportHeight >= 200f)
                {
                    float s = 1600f / cam.ViewportHeight;
                    return (x * s, y * s);
                }
            }
            catch { }
        }
        return (x * (1600f / 1080f), y * (1600f / 1080f));
    }

    bool HitTestSearchBox(float mouseX, float mouseY)
    {
        RefreshSearchRect();
        UiRect r = _searchBoxRect;
        if (r.Width <= 10f || r.Height <= 10f) return false;
        var (mx, my) = PixelsToUi(mouseX, mouseY);
        return mx >= r.X && my >= r.Y && mx < r.X + r.Width && my < r.Y + r.Height;
    }

    void UpdateSearchDisplay()
    {
        if (_searchTextLabel is null) return;
        string text = _searchFocused
            ? $"{_searchPending}|"
            : string.IsNullOrEmpty(_searchPending)
                ? "Click or Ctrl+F to search by name or stat..."
                : _searchPending;
        if (_searchTextLabel.Text != text)
            _searchTextLabel.Text = text;
    }

    void ScheduleSearchUpdate()
    {
        UpdateSearchDisplay();
        _searchTimer = 0.18;
        _searchDirty = true;
    }

    void SendSearchNow()
    {
        _searchDirty = false;
        SendAction(new OuroborosActionDto("search", Search: _searchPending));
    }

    static bool IsModifierVirtualKey(int vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0x14 or (>= 0xA0 and <= 0xA5);

    static bool TryMapVirtualKeyToChar(int vk, bool shift, out char ch)
    {
        if (vk == 0x20) { ch = ' '; return true; }
        if (vk is >= 0x41 and <= 0x5A)
        {
            ch = (char)(shift ? vk : vk + 32);
            return true;
        }
        if (vk is >= 0x30 and <= 0x39)
        {
            if (!shift) { ch = (char)vk; return true; }
            ch = (vk - 0x30) switch
            {
                0 => ')',
                1 => '!',
                2 => '@',
                3 => '#',
                4 => '$',
                5 => '%',
                6 => '^',
                7 => '&',
                8 => '*',
                9 => '(',
                _ => '\0',
            };
            return ch != '\0';
        }
        if (vk is >= 0x60 and <= 0x69) { ch = (char)('0' + (vk - 0x60)); return true; }
        ch = vk switch
        {
            0x6B => '+',
            0x6D => '-',
            0x6E => '.',
            0x6F => '/',
            0xBA => shift ? ':' : ';',
            0xBB => shift ? '+' : '=',
            0xBC => shift ? '<' : ',',
            0xBD => shift ? '_' : '-',
            0xBE => shift ? '>' : '.',
            0xBF => shift ? '?' : '/',
            0xDE => shift ? '"' : '\'',
            _ => '\0',
        };
        return ch != '\0';
    }

    void OnMouse(MouseEventArgs e)
    {
        if (_unloading || !IsWindowOpen) return;
        if (e.Kind != InputEventKind.Down || e.IsTextInputFocused) return;
        if (e.Button != MouseButton.Left && e.Button != MouseButton.Right) return;

        if (e.Button == MouseButton.Left && HitTestSearchBox(e.X, e.Y))
        {
            _searchFocused = true;
            e.Handled = true;
            UpdateSearchDisplay();
            return;
        }

        if (_searchFocused)
        {
            _searchFocused = false;
            UpdateSearchDisplay();
        }
    }

    void OnKey(KeyEventArgs e)
    {
        if (_unloading) return;

        if (!IsWindowOpen)
        {
            _searchFocused = false;
            return;
        }

        bool ctrl = (e.Modifiers & KeyModifiers.Control) != 0;
        bool alt = (e.Modifiers & KeyModifiers.Alt) != 0;
        bool shift = (e.Modifiers & KeyModifiers.Shift) != 0;

        if (!_searchFocused)
        {
            if (e.IsDown && !e.IsRepeat && !e.IsTextInputFocused && e.VirtualKey == 0x46 && ctrl && !alt && !shift)
            {
                e.Handled = true;
                _searchFocused = true;
                UpdateSearchDisplay();
                return;
            }
            if (e.IsDown && !e.IsRepeat && !e.IsTextInputFocused && e.VirtualKey == 0x1B && !ctrl && !alt && !shift)
            {
                e.Handled = true;
                RequestClose();
            }
            return;
        }

        if (IsModifierVirtualKey(e.VirtualKey)) return;

        e.Handled = true;
        if (!e.IsDown) return;

        int vk = e.VirtualKey;
        if (vk == 0x1B) // Escape: exit search cleanly without closing window
        {
            _searchFocused = false;
            UpdateSearchDisplay();
            return;
        }

        if (vk == 0x0D) // Enter: commit search now and exit search
        {
            _searchFocused = false;
            UpdateSearchDisplay();
            SendSearchNow();
            return;
        }

        if (vk == 0x08) // Backspace (Ctrl+Backspace clears all)
        {
            if (ctrl)
                _searchPending = "";
            else if (_searchPending.Length > 0)
                _searchPending = _searchPending[..^1];
            ScheduleSearchUpdate();
            return;
        }

        if (vk == 0x2E) // Delete: clear search
        {
            _searchPending = "";
            ScheduleSearchUpdate();
            return;
        }

        if (ctrl && !alt)
        {
            if (vk == 0x56) // Ctrl+V paste
            {
                try
                {
                    string? clip = _ctx?.Game.Clipboard.GetText();
                    if (!string.IsNullOrEmpty(clip))
                    {
                        var sb = new StringBuilder(_searchPending, 64);
                        for (int i = 0; i < clip.Length && sb.Length < 64; i++)
                        {
                            char c = clip[i];
                            if (c is >= ' ' and <= '~')
                                sb.Append(c);
                        }
                        _searchPending = sb.ToString();
                        ScheduleSearchUpdate();
                    }
                }
                catch { }
            }
            else if (vk == 0x43 && _searchPending.Length > 0) // Ctrl+C copy
            {
                try { _ctx?.Game.Clipboard.SetText(_searchPending); } catch { }
            }
            else if (vk == 0x58 && _searchPending.Length > 0) // Ctrl+X cut
            {
                try { _ctx?.Game.Clipboard.SetText(_searchPending); } catch { }
                _searchPending = "";
                ScheduleSearchUpdate();
            }
            return;
        }

        if (alt) return;

        if (_searchPending.Length < 64 && TryMapVirtualKeyToChar(vk, shift, out char ch))
        {
            _searchPending += ch;
            ScheduleSearchUpdate();
        }
    }

    void SendAction(OuroborosActionDto action)
    {
        if (_unloading || _ctx is null) return;
        try { _ctx.Net.Send(action, OuroborosWheelProtocol.ActionType); }
        catch { }
    }

    static void SyncKeybind(
        IKeybindRegistry keybinds,
        string bindId,
        string defaultChordText,
        string? serverChordText,
        ref string? lastSynced,
        IModLogger log)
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
            log.Warn($"uniqueemporium.Client: invalid keybind '{trimmed}' for {bindId}; keeping existing binding.");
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

    static void ReplaceReg(ref IDisposable? slot, IDisposable? next)
    {
        var old = slot;
        slot = next;
        try { old?.Dispose(); } catch { }
    }

    void ForgetWindowRefs()
    {
        _window = null;
        _parentHandle = 0;
        _statusLabel = _pageLabel = _searchTextLabel = null;
        _searchBoxControl = null;
        _searchBoxRect = default;
        _filterAllBtn = _filterNotablesBtn = _filterSmallBtn = _filterSelectedBtn = null;
        Array.Clear(_selButtons);
        Array.Clear(_rowButtons);
        Array.Clear(_rowDescLabels);
        Array.Clear(_selIds);
        Array.Clear(_rowIds);
        ReplaceReg(ref _uiFileReg, null);
    }

    void CloseWindow()
    {
        var old = _window;
        ForgetWindowRefs();
        if (old is not null)
        {
            try { old.Visible = false; } catch { }
            try { old.Close(); } catch { }
        }
    }

    IReadOnlyList<TooltipSection> AugmentEmporiumTooltips(ItemTooltipContext ctx)
    {
        if (ctx.Item.Rarity != ItemRarity.Unique) return [];

        if (string.Equals(ctx.Item.MetadataPath, "Metadata/Items/Jewels/JewelPassiveTreeExpansionLarge", StringComparison.OrdinalIgnoreCase))
        {
            MegalomaniaMirrorInfoDto? info = null;
            if (ctx.Item.ItemId != 0)
                _mirrorJewels.TryGetValue(ctx.Item.ItemId, out info);
            else if (ctx.Item.InventoryId != 0 && ctx.Item.GridX >= 0)
                info = _mirrorJewels.Values.FirstOrDefault(v =>
                    v.InventoryId == ctx.Item.InventoryId && v.GridX == ctx.Item.GridX && v.GridY == ctx.Item.GridY);
            if (info is null) return [];

            var lines = new List<TooltipLine>
            {
                new($"Small Passives Replaced by 50%-Power Notables ({info.ActiveEchoes}/{info.MaxEchoes} echoes active):", "rgb(235, 190, 110)")
            };
            foreach (string l in info.Lines)
                lines.Add(new TooltipLine($"  {l}", "rgb(136, 136, 255)"));
            lines.Add(new TooltipLine("  (Small nodes still display 'Nothingness' on the tree UI, stats apply at 50%.)", "rgb(160, 160, 160)"));
            return [new TooltipSection(lines, PrependSeparator: true)];
        }

        bool isJewelStr = string.Equals(ctx.Item.MetadataPath, "Metadata/Items/Jewels/JewelStr", StringComparison.OrdinalIgnoreCase);
        bool isJewelInt = string.Equals(ctx.Item.MetadataPath, "Metadata/Items/Jewels/JewelInt", StringComparison.OrdinalIgnoreCase);
        if (isJewelStr || isJewelInt)
        {
            MonolithInfoDto? info = null;
            if (ctx.Item.ItemId != 0)
                _monolithJewels.TryGetValue(ctx.Item.ItemId, out info);
            else if (ctx.Item.InventoryId != 0 && ctx.Item.GridX >= 0)
                info = _monolithJewels.Values.FirstOrDefault(v =>
                    v.InventoryId == ctx.Item.InventoryId && v.GridX == ctx.Item.GridX && v.GridY == ctx.Item.GridY);
            if (info is null) return [];

            string header = info.ScalePct == 40
                ? $"{info.Title} Transformations ({info.TransformedCount} Minor Passive(s) -> 40% nearest scalable Notable):"
                : $"{info.Title} Transformations ({info.TransformedCount} Minor Passive(s) -> {info.ScalePct}% socket-nearest Notable):";
            var lines = new List<TooltipLine>
            {
                new(header, "rgb(235, 190, 110)")
            };
            foreach (string l in info.Lines)
            {
                string color = l.StartsWith("Total Gained:", StringComparison.Ordinal)
                    ? "rgb(120, 235, 160)"
                    : l.StartsWith("Replaced:", StringComparison.Ordinal)
                        ? "rgb(235, 150, 130)"
                        : "rgb(136, 136, 255)";
                lines.Add(new TooltipLine($"  {l}", color));
            }
            return [new TooltipSection(lines, PrependSeparator: true)];
        }

        return [];
    }

    void TryRegisterEmporiumItemSymbol(IClientContext context)
    {
        try
        {
            ITooltipService? tooltips = context.Game.Tooltips;
            if (tooltips is null) return;

            MethodInfo? register =
                typeof(ITooltipService).GetMethod("RegisterItemSymbol", [typeof(string), typeof(string)]) ??
                tooltips.GetType().GetMethod("RegisterItemSymbol", [typeof(string), typeof(string)]);
            if (register is null) return;

            if (register.Invoke(tooltips, ["LocalExileEmporiumMarker", EmporiumSymbolSpritePath]) is IDisposable handle)
            {
                context.TrackDisposable(handle);
                _hasNativeItemSymbol = true;
                context.Logger.Info("uniqueemporium.Client: registered LocalExileEmporiumMarker ground emblem.");
            }
        }
        catch
        {
            // Fallback Picture label overlay handles ground symbols on hosts without RegisterItemSymbol.
        }
    }

    void UpdateGroundSymbols(IClientContext ctx)
    {
        if (!_groundSymbolsEnabled || _hasNativeItemSymbol || _groundEmporiumItems.Count == 0)
        {
            HideAllGroundSymbols();
            return;
        }

        try
        {
            if (ctx.Game.Screens.IsPanelOpen(GamePanel.PassiveTree) || ctx.Game.Screens.IsPanelOpen(GamePanel.AtlasPassiveTree))
            {
                HideAllGroundSymbols();
                return;
            }

            IUiControl? hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud);
            if (hud is null || hud.NativeHandle == 0 || hud.Rect.Width <= 100f || hud.Rect.Height <= 100f)
            {
                DestroyGroundSymbols();
                return;
            }

            if (_groundSymbolParentHandle != hud.NativeHandle)
            {
                DestroyGroundSymbols();
                _groundSymbolParentHandle = hud.NativeHandle;
            }

            int used = 0;
            foreach (uint entityId in _groundEmporiumItems.Keys)
            {
                ItemFilterResult res = ctx.Game.ItemFilter.GetWorldItemResult(entityId);
                if (!res.IsVisible || res.LabelRect is not { Width: > 4f, Height: > 4f } rect)
                    continue;
                if (rect.X + rect.Width < -40f || rect.Y + rect.Height < -40f || rect.Y > 1680f || rect.X > 4600f)
                    continue;

                GroundSymbolPair pair;
                if (used < _groundSymbolPool.Count)
                {
                    pair = _groundSymbolPool[used];
                }
                else
                {
                    var left = (IPicture)ctx.Game.Ui.CreateControl(hud, UiControlKind.Picture, $"emp_gsym_{used}_l");
                    left.SetTexture(EmporiumSymbolTexturePath, resizeToImage: false);
                    var right = (IPicture)ctx.Game.Ui.CreateControl(hud, UiControlKind.Picture, $"emp_gsym_{used}_r");
                    right.SetTexture(EmporiumSymbolTexturePath, resizeToImage: false);
                    pair = new GroundSymbolPair(left, right);
                    _groundSymbolPool.Add(pair);
                }

                float size = Math.Clamp(rect.Height * 0.92f, 20f, 44f);
                float y = rect.Y + (rect.Height - size) * 0.5f;
                float leftX = rect.X - size - 4f;
                float rightX = rect.X + rect.Width + 4f;

                if (!pair.Left.Visible) pair.Left.Visible = true;
                if (!pair.Right.Visible) pair.Right.Visible = true;

                if (float.IsNaN(pair.LastSize) || MathF.Abs(pair.LastSize - size) > 0.25f)
                {
                    pair.Left.SetSize(size, size);
                    pair.Right.SetSize(size, size);
                    pair.LastSize = size;
                }

                if (float.IsNaN(pair.LastY) || float.IsNaN(pair.LastLeftX)
                    || MathF.Abs(pair.LastLeftX - leftX) > 1.0f || MathF.Abs(pair.LastY - y) > 1.0f)
                {
                    pair.Left.MoveTo(leftX, y);
                    pair.LastLeftX = leftX;
                }

                if (float.IsNaN(pair.LastY) || float.IsNaN(pair.LastRightX)
                    || MathF.Abs(pair.LastRightX - rightX) > 1.0f || MathF.Abs(pair.LastY - y) > 1.0f)
                {
                    pair.Right.MoveTo(rightX, y);
                    pair.LastRightX = rightX;
                }

                pair.LastY = y;
                used++;
            }

            for (int i = used; i < _groundSymbolPool.Count; i++)
            {
                var p = _groundSymbolPool[i];
                if (p.Left.Visible) p.Left.Visible = false;
                if (p.Right.Visible) p.Right.Visible = false;
            }
        }
        catch
        {
            HideAllGroundSymbols();
        }
    }

    void HideAllGroundSymbols()
    {
        for (int i = 0; i < _groundSymbolPool.Count; i++)
        {
            var p = _groundSymbolPool[i];
            try { if (p.Left.Visible) p.Left.Visible = false; } catch { }
            try { if (p.Right.Visible) p.Right.Visible = false; } catch { }
        }
    }

    void DestroyGroundSymbols()
    {
        for (int i = 0; i < _groundSymbolPool.Count; i++)
        {
            var p = _groundSymbolPool[i];
            try { p.Left.Destroy(); } catch { }
            try { p.Right.Destroy(); } catch { }
        }
        _groundSymbolPool.Clear();
        _groundSymbolParentHandle = 0;
    }

    static string ReadEmbedded(string logicalName)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"Missing embedded UI resource: {logicalName}");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    static void RegisterEmporiumStatDescriptions(IClientContext context)
    {
        const string statDescPath = "Metadata/StatDescriptions/stat_descriptions.txt";
        const string anchor = "2 display_cast_word_of_reflection_on_kill_% display_cast_word_of_force_on_hit_%";
        const string oldVarunastraText = "\"Counts as all One Handed Melee Weapon Types\"";
        const string newAllMeleeText = "\"Counts as all Melee Weapon Types\"";
        try
        {
            IFileOverlayService files = context.Game.Files;
            string? source = files.ReadAllText(statDescPath);
            if (string.IsNullOrEmpty(source))
            {
                context.Logger.Warn($"uniqueemporium.Client: '{statDescPath}' unavailable; skipping custom stat descriptions.");
                return;
            }

            string updatedSource = source.Replace(oldVarunastraText, newAllMeleeText, StringComparison.OrdinalIgnoreCase);
            bool replacedVarunastra = !string.Equals(updatedSource, source, StringComparison.Ordinal);

            if (updatedSource.Contains(anchor, StringComparison.Ordinal))
            {
                if (replacedVarunastra)
                {
                    context.TrackDisposable(files.RegisterVirtualTextFile(statDescPath, updatedSource, priority: 60));
                    context.Logger.Info("uniqueemporium.Client: updated stat_descriptions.txt (allMeleeLabel=True).");
                }
                return;
            }

            string appendText = ReadEmbedded("emporium_stat_descriptions_append.txt");
            if (string.IsNullOrWhiteSpace(appendText))
            {
                if (replacedVarunastra)
                {
                    context.TrackDisposable(files.RegisterVirtualTextFile(statDescPath, updatedSource, priority: 60));
                    context.Logger.Info("uniqueemporium.Client: updated stat_descriptions.txt (allMeleeLabel=True).");
                }
                return;
            }

            string trimmedSource = updatedSource.TrimEnd('\r', '\n');
            string normalizedAppend = appendText.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("\r", "\n", StringComparison.Ordinal)
                .Replace("\n", "\r\n", StringComparison.Ordinal);
            string merged = trimmedSource + "\r\n\r\n" + normalizedAppend.TrimStart('\r', '\n');
            context.TrackDisposable(files.RegisterVirtualTextFile(statDescPath, merged, priority: 60));
            context.Logger.Info($"uniqueemporium.Client: registered 40 custom modifier descriptions in stat_descriptions.txt (allMeleeLabel={replacedVarunastra}).");
        }
        catch (Exception ex)
        {
            context.Logger.Warn($"uniqueemporium.Client: failed to register stat descriptions ({ex.Message}).");
        }
    }
}
