using System.Globalization;
using System.Text;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.DynamicWeather.Client;

/// <summary>
/// Native PoE LECE UI for <c>dynamicweather</c> (<c>Ctrl+Shift+W</c> or <c>/weather ui</c>):
/// browse, preview live, create, edit, and delete per-area and global tag-filtered custom weather/time/particle presets.
/// </summary>
public sealed class DynamicWeatherClientMod : IClientMod
{
    const string PanelUiPath = "Metadata/UI/Mods/DynamicWeather/Studio.ui";
    const int PageRows = 5;

    static readonly (int Bit, string Label)[] VibeChips =
    [
        (1 << 0, "Indoor"),
        (1 << 1, "Outdoor"),
        (1 << 2, "Cold"),
        (1 << 3, "Hot"),
        (1 << 4, "Normal"),
        (1 << 6, "Relax"),
        (1 << 5, "Wild"),
    ];

    IClientContext? _ctx;
    bool _unloading;
    bool _showPanel;
    bool _dirty = true;
    bool _panelFailed;
    int _settle = 15;
    int _seq;
    int _retryTicks;
    nint _hudHandle;

    IUiWindow? _panelWin;
    IDisposable? _panelFileReg;
    readonly DynamicWeatherAssetSanitizer _sanitizer = new();

    // Static in-place controls (no window teardown when clicking controls or typing)
    ILabel? _areaLabel;
    ILabel? _pageLabel;
    ILabel? _nameText;
    IUiControl? _nameBoxControl;
    IButton? _tabAreaBtn;
    IButton? _tabGlobalBtn;
    IButton? _tabAllBtn;
    IButton? _scopeBtn;
    IButton? _enabledBtn;
    IButton? _timeValBtn;
    IButton? _weatherValBtn;
    IButton? _aoValBtn;
    ILabel? _chanceLabel;
    ILabel? _weightLabel;
    ILabel? _statusLabel;
    ILabel? _hintLabel;
    string? _lastSyncedToggleKey;

    readonly ILabel?[] _rowTitles = new ILabel?[PageRows];
    readonly IButton?[] _rowUseBtns = new IButton?[PageRows];
    readonly IButton?[] _rowEditBtns = new IButton?[PageRows];
    readonly IButton?[] _rowDelBtns = new IButton?[PageRows];
    readonly IButton?[] _tagBtns = new IButton?[VibeChips.Length];

    readonly object _dataLock = new();
    WeatherStateSync? _state;
    string _toastStatus = "";

    // Preset browser state
    int _filterTab; // 0 = This Area, 1 = Global, 2 = All
    int _page;
    readonly CustomWeatherPreset?[] _visibleRows = new CustomWeatherPreset?[PageRows];

    // Editor draft state
    bool _draftInitialized;
    bool _nameFocused;
    string _draftId = "";
    string _draftName = "New Weather";
    string _draftScope = "area";
    string _draftAreaId = "";
    string _draftAreaName = "";
    string _draftTimeKey = "";
    string _draftWeatherKey = "";
    string _draftAoKey = "";
    int _draftTags = (1 << 0) | (1 << 1) | (1 << 4);
    int _draftChancePct = 100;
    int _draftWeight = 100;
    bool _draftEnabled = true;

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _ctx = context;
        _unloading = false;
        _lastSyncedToggleKey = null;

        IGameServices game = context.Game;

        if (KeyChord.TryParse("Ctrl+Shift+W", out var chord))
        {
            context.TrackDisposable(game.Input.Keybinds.Register(
                "dynamicweather.toggle",
                "Dynamic Weather Studio: Toggle GUI",
                chord,
                TogglePanel,
                allowWhenTextInputFocused: false,
                suppressGameInput: false));
        }

        context.TrackDisposable(game.Input.OnKey(OnKey, priority: -100, allowWhenTextInputFocused: true));
        context.TrackDisposable(game.Input.OnMouse(OnMouse, priority: 20, allowWhenTextInputFocused: false));

        context.TrackDisposable(context.Net.On<WeatherStateSync>(
            sync => context.Scheduler.RunOnGameThread(() => OnStateSync(sync)),
            DynamicWeatherProtocol.StateSyncType));

        context.TrackDisposable(context.Net.On<WeatherToastNotice>(
            toast => context.Scheduler.RunOnGameThread(() => OnToastNotice(toast)),
            DynamicWeatherProtocol.ToastNoticeType));

        game.Frame += OnFrame;
        game.Screens.ScreenChanged += OnScreenChanged;
        game.Lifecycle.AreaLeft += OnAreaLeft;
        game.Lifecycle.AreaEntered += OnAreaEntered;
        game.Lifecycle.Disconnected += OnDisconnected;

        if (!string.IsNullOrEmpty(game.Lifecycle.CurrentAreaId))
            SendAction("sync");

        _sanitizer.TryInstall(context);
        context.Logger.Info("dynamicweather: client UI loaded (Ctrl+Shift+W or /weather ui).");
    }

    public void Unload()
    {
        _unloading = true;
        _showPanel = false;
        _nameFocused = false;
        if (_ctx is { } ctx)
        {
            ctx.Game.Frame -= OnFrame;
            ctx.Game.Screens.ScreenChanged -= OnScreenChanged;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Lifecycle.Disconnected -= OnDisconnected;
        }
        ClosePanel();
        _sanitizer.Dispose();
        _lastSyncedToggleKey = null;
        _ctx = null;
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
            log.Warn($"dynamicweather: key '{trimmed}' for {bindId} is not a valid keybind");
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
        try { old?.Dispose(); } catch (Exception) { }
    }

    void TogglePanel()
    {
        if (_unloading || _ctx is null || !_ctx.Game.Screens.IsInGame) return;
        _showPanel = !_showPanel;
        if (_showPanel)
        {
            _panelFailed = false;
            _dirty = true;
            SendAction("sync");
        }
        else
        {
            _nameFocused = false;
            ClosePanel();
        }
    }

    void OnScreenChanged(ScreenChangedEventArgs args)
    {
        if (_unloading) return;
        if (args.Panel is GamePanel.EscapeMenu or GamePanel.Hud)
            _dirty = true;
    }

    void OnAreaLeft(string _)
    {
        _nameFocused = false;
        _hudHandle = 0;
        _settle = 15;
        ClosePanel();
    }

    void OnAreaEntered(AreaEventArgs _)
    {
        if (_ctx is { } ctx && !_sanitizer.IsInstalled)
            _sanitizer.TryInstall(ctx);
        _hudHandle = 0;
        _settle = 15;
        _dirty = true;
        SendAction("sync");
    }

    void OnDisconnected(string? _)
    {
        _showPanel = false;
        _nameFocused = false;
        _hudHandle = 0;
        ClosePanel();
    }

    void OnStateSync(WeatherStateSync sync)
    {
        if (_ctx is { } ctx)
            SyncKeybind(ctx.Game.Input.Keybinds, "dynamicweather.toggle", "Ctrl+Shift+W", sync.ToggleKeybind, ref _lastSyncedToggleKey, ctx.Logger);

        lock (_dataLock)
        {
            _state = sync;
            if (!_draftInitialized)
                InitDraftFromArea(sync, scope: "area");
        }
        if (sync.OpenPanel && !_showPanel)
        {
            _showPanel = true;
            _panelFailed = false;
        }
        _dirty = true;
    }

    void OnToastNotice(WeatherToastNotice toast)
    {
        _toastStatus = string.IsNullOrEmpty(toast.Message) ? toast.Title : toast.Message;
        _dirty = true;
    }

    void InitDraftFromArea(WeatherStateSync sync, string scope)
    {
        _draftInitialized = true;
        _draftId = "";
        _draftName = scope == "area"
            ? $"Custom {Truncate(sync.AreaName, 18)}"
            : "Global Custom Preset";
        _draftScope = scope;
        _draftAreaId = scope == "area" ? sync.AreaId : "";
        _draftAreaName = scope == "area" ? sync.AreaName : "";
        _draftTimeKey = sync.ActiveTimeKey;
        _draftWeatherKey = sync.ActiveWeatherKey;
        _draftAoKey = sync.ActiveAoKey;
        _draftTags = DefaultTagsFor(sync, scope);
        _draftChancePct = scope == "area" ? 100 : 50;
        _draftWeight = 100;
        _draftEnabled = true;
    }

    static int DefaultTagsFor(WeatherStateSync sync, string scope)
    {
        if (scope != "area")
            return (1 << 0) | (1 << 1) | (1 << 4); // Indoor | Outdoor | Normal
        int t = sync.AreaIsIndoor ? (1 << 0) : (1 << 1);
        if (string.Equals(sync.AreaClimate, "Cold", StringComparison.OrdinalIgnoreCase)) t |= 1 << 2;
        else if (string.Equals(sync.AreaClimate, "Hot", StringComparison.OrdinalIgnoreCase)) t |= 1 << 3;
        else t |= 1 << 4;
        return t;
    }

    void LoadPresetIntoDraft(CustomWeatherPreset p)
    {
        _draftInitialized = true;
        _draftId = p.Id;
        _draftName = p.Name;
        _draftScope = string.Equals(p.Scope, "area", StringComparison.OrdinalIgnoreCase) ? "area" : "global";
        _draftAreaId = p.AreaId;
        _draftAreaName = p.AreaName;
        _draftTimeKey = p.TimeKey;
        _draftWeatherKey = p.WeatherKey;
        _draftAoKey = p.AoKey;
        _draftTags = p.Tags;
        _draftChancePct = Math.Clamp(p.ChancePct, 0, 100);
        _draftWeight = Math.Clamp(p.Weight, 1, 500);
        _draftEnabled = p.Enabled;
        _toastStatus = $"Editing '{p.Name}'";
        _dirty = true;
    }

    void SendAction(string action, string? presetId = null, CustomWeatherPreset? preset = null)
    {
        if (_ctx is not { } ctx) return;
        try
        {
            var req = new WeatherActionRequest(
                Action: action,
                PresetId: presetId,
                TimeKey: _draftTimeKey,
                WeatherKey: _draftWeatherKey,
                AoKey: _draftAoKey,
                Preset: preset);
            ctx.Net.Send(req, DynamicWeatherProtocol.ActionRequestType);
        }
        catch (Exception ex)
        {
            _toastStatus = $"Send failed: {ex.Message}";
            _dirty = true;
        }
    }

    void OnFrame(float dt)
    {
        if (_unloading || _ctx is not { } ctx) return;

        if (!_sanitizer.IsInstalled && ctx.Game.Screens.IsInGame)
            _sanitizer.TryInstall(ctx);

        if (!_showPanel || !ctx.Game.Screens.IsInGame)
        {
            if (_panelWin is not null) ClosePanel();
            return;
        }

        if (_settle > 0) { _settle--; return; }

        bool escapeOpen = false;
        try { escapeOpen = ctx.Game.Screens.IsPanelOpen(GamePanel.EscapeMenu); } catch (Exception) { }
        if (escapeOpen)
        {
            if (_panelWin is { IsOpen: true } pw && pw.Visible)
                try { pw.Visible = false; } catch (Exception) { }
            return;
        }

        IUiControl? hud = null;
        try { hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud); } catch (Exception) { }
        if (hud is null || hud.NativeHandle == 0)
            return;

        if (_hudHandle != hud.NativeHandle)
        {
            _hudHandle = hud.NativeHandle;
            _dirty = true;
            if (_panelWin is not null) ClosePanel();
        }

        if (_panelFailed)
        {
            if (_retryTicks > 0) { _retryTicks--; return; }
            _panelFailed = false;
            _dirty = true;
        }

        if (_panelWin is not { IsOpen: true })
        {
            if (!MountPanel(hud)) return;
            _dirty = true;
        }

        if (_panelWin is { IsOpen: true } w && !w.Visible)
            try { w.Visible = true; } catch (Exception) { }

        if (_dirty)
        {
            _dirty = false;
            RefreshControls();
        }
    }

    bool MountPanel(IUiControl hud)
    {
        if (_ctx is null) return false;
        ClosePanel();

        try
        {
            int seq = ++_seq;
            string uiText = BuildPanelUi();
            string path = FreshPanel(PanelUiPath, uiText, seq, ref _panelFileReg);
            var w = _ctx.Game.Ui.CreateWindowInto(hud, path, $"dw_studio_p{seq}");
            if (w.NativeHandle == 0)
            {
                try { w.Close(); } catch (Exception) { }
                ReplaceReg(ref _panelFileReg, null);
                _panelFailed = true;
                _retryTicks = 60;
                return false;
            }

            _panelWin = w;
            w.Closed += () =>
            {
                if (ReferenceEquals(_panelWin, w))
                {
                    _panelWin = null;
                    ReplaceReg(ref _panelFileReg, null);
                }
            };

            BindControls(w);
            return true;
        }
        catch (Exception ex)
        {
            _ctx.Logger.Warn($"dynamicweather: failed to open studio UI: {ex.Message}");
            _panelFailed = true;
            _retryTicks = 90;
            return false;
        }
    }

    void ClosePanel()
    {
        _nameFocused = false;
        var w = _panelWin;
        _panelWin = null;
        if (w is not null)
            try { w.Close(); } catch (Exception) { }
        ReplaceReg(ref _panelFileReg, null);
        _areaLabel = null;
        _pageLabel = null;
        _nameText = null;
        _nameBoxControl = null;
        _tabAreaBtn = null;
        _tabGlobalBtn = null;
        _tabAllBtn = null;
        _scopeBtn = null;
        _enabledBtn = null;
        _timeValBtn = null;
        _weatherValBtn = null;
        _aoValBtn = null;
        _chanceLabel = null;
        _weightLabel = null;
        _statusLabel = null;
        _hintLabel = null;
        Array.Clear(_rowTitles);
        Array.Clear(_rowUseBtns);
        Array.Clear(_rowEditBtns);
        Array.Clear(_rowDelBtns);
        Array.Clear(_tagBtns);
    }

    void BindControls(IUiWindow w)
    {
        _areaLabel = w.Find<ILabel>("area_label");
        _pageLabel = w.Find<ILabel>("page_label");
        _nameText = w.Find<ILabel>("name_text");
        _nameBoxControl = w.Find("name_box");
        _chanceLabel = w.Find<ILabel>("ch_val");
        _weightLabel = w.Find<ILabel>("wt_val");
        _statusLabel = w.Find<ILabel>("status_label");
        _hintLabel = w.Find<ILabel>("hint_label");

        if (w.Find<IButton>("close_button") is { } closeBtn)
            closeBtn.Clicked += () => { _showPanel = false; ClosePanel(); };

        if (w.Find<IButton>("roll_btn") is { } rBtn) rBtn.Clicked += () => SendAction("roll");
        if (w.Find<IButton>("force_btn") is { } fBtn) fBtn.Clicked += () => SendAction("roll_force");
        if (w.Find<IButton>("clear_btn") is { } cBtn) cBtn.Clicked += () =>
        {
            _draftTimeKey = _draftWeatherKey = _draftAoKey = "";
            SendAction("clear");
        };
        if (w.Find<IButton>("sync_btn") is { } syBtn) syBtn.Clicked += () => SendAction("sync");

        if (w.Find<IButton>("new_area_btn") is { } naBtn) naBtn.Clicked += () =>
        {
            WeatherStateSync? s;
            lock (_dataLock) s = _state;
            if (s is not null) InitDraftFromArea(s, "area");
            _toastStatus = "Drafting new area preset.";
            _dirty = true;
        };
        if (w.Find<IButton>("new_global_btn") is { } ngBtn) ngBtn.Clicked += () =>
        {
            WeatherStateSync? s;
            lock (_dataLock) s = _state;
            if (s is not null) InitDraftFromArea(s, "global");
            _toastStatus = "Drafting new global preset (select matching area tags below).";
            _dirty = true;
        };

        _tabAreaBtn = w.Find<IButton>("tab_area");
        _tabGlobalBtn = w.Find<IButton>("tab_global");
        _tabAllBtn = w.Find<IButton>("tab_all");
        if (_tabAreaBtn is not null) _tabAreaBtn.Clicked += () => { _filterTab = 0; _page = 0; _dirty = true; };
        if (_tabGlobalBtn is not null) _tabGlobalBtn.Clicked += () => { _filterTab = 1; _page = 0; _dirty = true; };
        if (_tabAllBtn is not null) _tabAllBtn.Clicked += () => { _filterTab = 2; _page = 0; _dirty = true; };

        if (w.Find<IButton>("prev_btn") is { } prevB) prevB.Clicked += () => { if (_page > 0) { _page--; _dirty = true; } };
        if (w.Find<IButton>("next_btn") is { } nextB) nextB.Clicked += () => { _page++; _dirty = true; };

        for (int i = 0; i < PageRows; i++)
        {
            int idx = i;
            _rowTitles[i] = w.Find<ILabel>($"row_title_{i}");
            _rowUseBtns[i] = w.Find<IButton>($"row_use_{i}");
            _rowEditBtns[i] = w.Find<IButton>($"row_edit_{i}");
            _rowDelBtns[i] = w.Find<IButton>($"row_del_{i}");

            if (_rowUseBtns[i] is { } ub) ub.Clicked += () =>
            {
                if (_visibleRows[idx] is { } p) SendAction("apply_preset", presetId: p.Id);
            };
            if (_rowEditBtns[i] is { } eb) eb.Clicked += () =>
            {
                if (_visibleRows[idx] is { } p) LoadPresetIntoDraft(p);
            };
            if (_rowDelBtns[i] is { } db) db.Clicked += () =>
            {
                if (_visibleRows[idx] is { } p)
                {
                    if (string.Equals(_draftId, p.Id, StringComparison.OrdinalIgnoreCase)) _draftId = "";
                    SendAction("delete_preset", presetId: p.Id);
                }
            };
        }

        _scopeBtn = w.Find<IButton>("scope_btn");
        if (_scopeBtn is not null) _scopeBtn.Clicked += () =>
        {
            WeatherStateSync? s;
            lock (_dataLock) s = _state;
            if (_draftScope == "area")
            {
                _draftScope = "global";
                _draftAreaId = "";
                _draftAreaName = "";
            }
            else
            {
                _draftScope = "area";
                if (s is not null)
                {
                    _draftAreaId = s.AreaId;
                    _draftAreaName = s.AreaName;
                }
            }
            _dirty = true;
        };

        _enabledBtn = w.Find<IButton>("enabled_btn");
        if (_enabledBtn is not null) _enabledBtn.Clicked += () => { _draftEnabled = !_draftEnabled; _dirty = true; };

        _timeValBtn = w.Find<IButton>("time_val");
        _weatherValBtn = w.Find<IButton>("weather_val");
        _aoValBtn = w.Find<IButton>("ao_val");

        if (w.Find<IButton>("time_prev") is { } tp) tp.Clicked += () => StepOption(0, -1);
        if (w.Find<IButton>("time_next") is { } tn) tn.Clicked += () => StepOption(0, +1);
        if (_timeValBtn is not null) _timeValBtn.Clicked += () => StepOption(0, +1);
        if (w.Find<IButton>("time_none") is { } tx) tx.Clicked += () => { _draftTimeKey = ""; PreviewDraft(); };

        if (w.Find<IButton>("weather_prev") is { } wp) wp.Clicked += () => StepOption(1, -1);
        if (w.Find<IButton>("weather_next") is { } wn) wn.Clicked += () => StepOption(1, +1);
        if (_weatherValBtn is not null) _weatherValBtn.Clicked += () => StepOption(1, +1);
        if (w.Find<IButton>("weather_none") is { } wx) wx.Clicked += () => { _draftWeatherKey = ""; PreviewDraft(); };

        if (w.Find<IButton>("ao_prev") is { } ap) ap.Clicked += () => StepOption(2, -1);
        if (w.Find<IButton>("ao_next") is { } an) an.Clicked += () => StepOption(2, +1);
        if (_aoValBtn is not null) _aoValBtn.Clicked += () => StepOption(2, +1);
        if (w.Find<IButton>("ao_none") is { } ax) ax.Clicked += () => { _draftAoKey = ""; PreviewDraft(); };

        for (int i = 0; i < VibeChips.Length; i++)
        {
            int bit = VibeChips[i].Bit;
            _tagBtns[i] = w.Find<IButton>($"tag_{i}");
            if (_tagBtns[i] is { } tb) tb.Clicked += () =>
            {
                _draftTags ^= bit;
                _dirty = true;
            };
        }

        if (w.Find<IButton>("ch_m10") is { } cm10) cm10.Clicked += () => AdjustChance(-10);
        if (w.Find<IButton>("ch_m5") is { } cm5) cm5.Clicked += () => AdjustChance(-5);
        if (w.Find<IButton>("ch_p5") is { } cp5) cp5.Clicked += () => AdjustChance(+5);
        if (w.Find<IButton>("ch_p10") is { } cp10) cp10.Clicked += () => AdjustChance(+10);
        if (w.Find<IButton>("wt_m25") is { } wm25) wm25.Clicked += () => AdjustWeight(-25);
        if (w.Find<IButton>("wt_p25") is { } wp25) wp25.Clicked += () => AdjustWeight(+25);

        if (w.Find<IButton>("preview_btn") is { } pv) pv.Clicked += PreviewDraft;
        if (w.Find<IButton>("save_btn") is { } sv) sv.Clicked += () => SaveDraft(asNew: false);
        if (w.Find<IButton>("save_new_btn") is { } sn) sn.Clicked += () => SaveDraft(asNew: true);
        if (w.Find<IButton>("use_area_btn") is { } ua) ua.Clicked += () =>
        {
            WeatherStateSync? s;
            lock (_dataLock) s = _state;
            if (s is not null)
            {
                _draftScope = "area";
                _draftAreaId = s.AreaId;
                _draftAreaName = s.AreaName;
                _dirty = true;
            }
        };
    }

    void AdjustChance(int delta)
    {
        _draftChancePct = Math.Clamp(_draftChancePct + delta, 0, 100);
        _dirty = true;
    }

    void AdjustWeight(int delta)
    {
        _draftWeight = Math.Clamp(_draftWeight + delta, 25, 500);
        _dirty = true;
    }

    void StepOption(int kind, int delta)
    {
        WeatherStateSync? s;
        lock (_dataLock) s = _state;
        if (s is null) return;

        List<WeatherPresetOption> list = kind switch
        {
            0 => s.Times,
            1 => s.Weathers,
            _ => s.Aos,
        };
        if (list.Count == 0) return;

        string current = kind switch
        {
            0 => _draftTimeKey,
            1 => _draftWeatherKey,
            _ => _draftAoKey,
        };

        // Include empty ("") slot at index 0
        int curIdx = string.IsNullOrEmpty(current)
            ? 0
            : list.FindIndex(o => string.Equals(o.Key, current, StringComparison.OrdinalIgnoreCase)) + 1;
        if (curIdx < 0) curIdx = 0;

        int total = list.Count + 1;
        int nextIdx = (curIdx + delta % total + total) % total;
        string nextKey = nextIdx == 0 ? "" : list[nextIdx - 1].Key;

        if (kind == 0) _draftTimeKey = nextKey;
        else if (kind == 1) _draftWeatherKey = nextKey;
        else _draftAoKey = nextKey;

        PreviewDraft();
    }

    void PreviewDraft()
    {
        SendAction("preview");
        _dirty = true;
    }

    void SaveDraft(bool asNew)
    {
        WeatherStateSync? s;
        lock (_dataLock) s = _state;
        string id = asNew || string.IsNullOrWhiteSpace(_draftId)
            ? Guid.NewGuid().ToString("N")[..8]
            : _draftId;
        _draftId = id;

        string areaId = _draftScope == "area"
            ? (string.IsNullOrWhiteSpace(_draftAreaId) ? (s?.AreaId ?? "") : _draftAreaId)
            : "";
        string areaName = _draftScope == "area"
            ? (string.IsNullOrWhiteSpace(_draftAreaName) ? (s?.AreaName ?? areaId) : _draftAreaName)
            : "";

        var preset = new CustomWeatherPreset(
            Id: id,
            Name: string.IsNullOrWhiteSpace(_draftName) ? "Custom Preset" : _draftName.Trim(),
            Scope: _draftScope,
            AreaId: areaId,
            AreaName: areaName,
            TimeKey: _draftTimeKey,
            WeatherKey: _draftWeatherKey,
            AoKey: _draftAoKey,
            Tags: _draftTags == 0 ? (1 << 0) | (1 << 1) | (1 << 4) : _draftTags,
            ChancePct: Math.Clamp(_draftChancePct, 0, 100),
            Weight: Math.Clamp(_draftWeight, 1, 500),
            Enabled: _draftEnabled);

        SendAction("save_preset", preset: preset);
    }

    void RefreshControls()
    {
        WeatherStateSync? s;
        lock (_dataLock) s = _state;

        if (_areaLabel is not null)
        {
            _areaLabel.Text = s is null
                ? "Waiting for server sync..."
                : $"{s.AreaName} ({(s.AreaIsIndoor ? "Indoor" : "Outdoor")}, {s.AreaClimate})";
        }

        if (_tabAreaBtn is not null) _tabAreaBtn.Text = _filterTab == 0 ? "[This Area]" : "This Area";
        if (_tabGlobalBtn is not null) _tabGlobalBtn.Text = _filterTab == 1 ? "[Global]" : "Global";
        if (_tabAllBtn is not null) _tabAllBtn.Text = _filterTab == 2 ? "[All Saved]" : "All Saved";

        var filtered = new List<CustomWeatherPreset>();
        if (s is not null)
        {
            foreach (var p in s.Presets)
            {
                if (_filterTab == 0 && !(string.Equals(p.Scope, "area", StringComparison.OrdinalIgnoreCase) && string.Equals(p.AreaId, s.AreaId, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (_filterTab == 1 && !string.Equals(p.Scope, "global", StringComparison.OrdinalIgnoreCase))
                    continue;
                filtered.Add(p);
            }
        }

        int totalPages = Math.Max(1, (filtered.Count + PageRows - 1) / PageRows);
        if (_page >= totalPages) _page = totalPages - 1;
        if (_page < 0) _page = 0;

        if (_pageLabel is not null)
            _pageLabel.Text = $"Page {_page + 1}/{totalPages} ({filtered.Count})";

        int start = _page * PageRows;
        for (int i = 0; i < PageRows; i++)
        {
            int idx = start + i;
            if (idx < filtered.Count)
            {
                var p = filtered[idx];
                _visibleRows[i] = p;
                string tagSummary = p.Scope == "area"
                    ? $"Area: {Truncate(p.AreaName, 22)} | {p.ChancePct}%"
                    : $"Global [{FormatTagsShort(p.Tags)}] | {p.ChancePct}%";
                string onStr = p.Enabled ? "" : " (OFF)";
                if (_rowTitles[i] is { } rt) rt.Text = $"{Truncate(p.Name, 30)}  ({tagSummary}){onStr}";
                if (_rowUseBtns[i] is { } ub) { ub.Visible = true; ub.Text = "Apply"; }
                if (_rowEditBtns[i] is { } eb) { eb.Visible = true; eb.Text = "Edit"; }
                if (_rowDelBtns[i] is { } db) { db.Visible = true; db.Text = "Del"; }
            }
            else
            {
                _visibleRows[i] = null;
                if (_rowTitles[i] is { } rt) rt.Text = i == 0 && filtered.Count == 0 ? "(No presets in this filter yet — configure below and click Save)" : "";
                if (_rowUseBtns[i] is { } ub) ub.Visible = false;
                if (_rowEditBtns[i] is { } eb) eb.Visible = false;
                if (_rowDelBtns[i] is { } db) db.Visible = false;
            }
        }

        if (_nameText is not null)
            _nameText.Text = _nameFocused ? $"{_draftName}|" : (string.IsNullOrEmpty(_draftName) ? "(click to name preset)" : _draftName);

        if (_scopeBtn is not null)
        {
            string aLabel = string.IsNullOrEmpty(_draftAreaName) ? (s?.AreaName ?? "Current Area") : _draftAreaName;
            _scopeBtn.Text = _draftScope == "area" ? $"Scope: Area ({Truncate(aLabel, 24)})" : "Scope: Global Pool";
        }
        if (_enabledBtn is not null) _enabledBtn.Text = _draftEnabled ? "Enabled: On" : "Enabled: Off";

        if (_timeValBtn is not null) _timeValBtn.Text = OptionName(s?.Times, _draftTimeKey);
        if (_weatherValBtn is not null) _weatherValBtn.Text = OptionName(s?.Weathers, _draftWeatherKey);
        if (_aoValBtn is not null) _aoValBtn.Text = OptionName(s?.Aos, _draftAoKey);

        for (int i = 0; i < VibeChips.Length; i++)
        {
            if (_tagBtns[i] is { } tb)
            {
                bool on = (_draftTags & VibeChips[i].Bit) != 0;
                tb.Text = on ? $"[{VibeChips[i].Label}]" : VibeChips[i].Label;
            }
        }

        if (_chanceLabel is not null) _chanceLabel.Text = $"{_draftChancePct}%";
        if (_weightLabel is not null) _weightLabel.Text = _draftWeight.ToString(CultureInfo.InvariantCulture);

        if (_statusLabel is not null)
        {
            string active = s?.ActiveSummary ?? "None";
            _statusLabel.Text = string.IsNullOrEmpty(_toastStatus) ? $"Active now: {active}" : $"{_toastStatus}  |  Active: {active}";
        }
        if (_hintLabel is not null)
        {
            KeyChord? chord = _ctx?.Game.Input.Keybinds.GetBinding("dynamicweather.toggle");
            string prefix = chord is { IsEmpty: false } activeChord ? $"{activeChord} or " : "";
            _hintLabel.Text = $"{prefix}/weather ui to toggle  |  Area presets use Chance %; Global presets roll in areas matching checked Tags";
        }
    }

    static string OptionName(List<WeatherPresetOption>? list, string key)
    {
        if (string.IsNullOrEmpty(key)) return "<None / Default>";
        var found = list?.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase));
        return found is not null ? found.Name : key;
    }

    static string FormatTagsShort(int tags)
    {
        var parts = new List<string>(4);
        foreach (var (bit, label) in VibeChips)
            if ((tags & bit) != 0) parts.Add(label);
        return parts.Count == 0 ? "Any" : string.Join(",", parts.Take(4));
    }

    static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + ".";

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
            catch (Exception) { }
        }
        return (x * (1600f / 1080f), y * (1600f / 1080f));
    }

    bool HitTestNameBox(float mouseX, float mouseY)
    {
        if (_nameBoxControl is not { NativeHandle: not 0 } nb) return false;
        try
        {
            UiRect r = nb.Rect;
            if (r.Width <= 5f || r.Height <= 5f) return false;
            var (mx, my) = PixelsToUi(mouseX, mouseY);
            return mx >= r.X && my >= r.Y && mx < r.X + r.Width && my < r.Y + r.Height;
        }
        catch (Exception) { return false; }
    }

    void OnMouse(MouseEventArgs e)
    {
        if (_unloading || !_showPanel || _panelWin is not { IsOpen: true }) return;
        if (e.Kind == InputEventKind.Down && !e.IsTextInputFocused && e.Button == MouseButton.Left)
        {
            bool hit = HitTestNameBox(e.X, e.Y);
            if (hit)
            {
                _nameFocused = true;
                e.Handled = true;
                _dirty = true;
            }
            else if (_nameFocused)
            {
                _nameFocused = false;
                _dirty = true;
            }
        }
    }

    void OnKey(KeyEventArgs e)
    {
        if (_unloading || !_showPanel || _panelWin is not { IsOpen: true })
        {
            _nameFocused = false;
            return;
        }

        if (!_nameFocused)
        {
            if (e.IsDown && !e.IsRepeat && !e.IsTextInputFocused && e.VirtualKey == 0x1B)
            {
                e.Handled = true;
                _showPanel = false;
                ClosePanel();
            }
            return;
        }

        int vk = e.VirtualKey;
        if (vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5)
            return;

        e.Handled = true;
        if (!e.IsDown) return;

        bool ctrl = (e.Modifiers & KeyModifiers.Control) != 0;
        bool alt = (e.Modifiers & KeyModifiers.Alt) != 0;
        bool shift = (e.Modifiers & KeyModifiers.Shift) != 0;

        if (vk is 0x1B or 0x0D)
        {
            _nameFocused = false;
            _dirty = true;
            return;
        }
        if (vk == 0x08)
        {
            if (ctrl) _draftName = "";
            else if (_draftName.Length > 0) _draftName = _draftName[..^1];
            _dirty = true;
            return;
        }
        if (vk == 0x2E)
        {
            _draftName = "";
            _dirty = true;
            return;
        }
        if (!ctrl && !alt && _draftName.Length < 40 && TryMapVirtualKeyToChar(vk, shift, out char ch))
        {
            _draftName += ch;
            _dirty = true;
        }
    }

    static bool TryMapVirtualKeyToChar(int vk, bool shift, out char ch)
    {
        ch = '\0';
        if (vk is >= 0x41 and <= 0x5A)
        {
            ch = (char)(vk + (shift ? 0 : 32));
            return true;
        }
        if (vk is >= 0x30 and <= 0x39)
        {
            const string shiftedDigits = ")!@#$%^&*(";
            ch = shift ? shiftedDigits[vk - 0x30] : (char)vk;
            return true;
        }
        if (vk is >= 0x60 and <= 0x69)
        {
            ch = (char)('0' + (vk - 0x60));
            return true;
        }
        ch = vk switch
        {
            0x20 => ' ',
            0xBD => shift ? '_' : '-',
            0xBE => '.',
            0xBF => '/',
            0xDE => '\'',
            _ => '\0',
        };
        return ch != '\0';
    }

    string FreshPanel(string virtualPath, string text, int seq, ref IDisposable? regSlot)
    {
        string seqText = seq.ToString(CultureInfo.InvariantCulture);
        string body = text.Replace("__SEQ__", seqText, StringComparison.Ordinal);
        string path = virtualPath.Replace(".ui", $"_{seqText}.ui", StringComparison.OrdinalIgnoreCase);
        var reg = _ctx!.Game.Files.RegisterVirtualTextFile(path, body, priority: 60);
        ReplaceReg(ref regSlot, reg);
        return path;
    }

    static string BuildPanelUi()
    {
        var sb = new StringBuilder(12288);
        sb.Append("// Dynamic Weather Studio\r\n<DEFINITIONS>\r\n\r\n");
        sb.Append("begin Frame\r\n");
        sb.Append("\tid = dw_studio_p__SEQ__;\r\n");
        sb.Append("\taspect_mode = scaley;\r\n");
        sb.Append("\tsize = 1280, 1040;\r\n");
        sb.Append("\tfloat = centre;\r\n");
        sb.Append("\ty = 160;\r\n");
        sb.Append("\tvisible = true;\r\n");
        sb.Append("\taccepts_focus = true;\r\n");
        sb.Append("\tmouse_enabled = true;\r\n");
        sb.Append("\tkeyboard_enabled = true;\r\n");
        sb.Append("\tpropagate_properties = false;\r\n");
        sb.Append("\tbackground_colour = argb( 244, 12, 13, 18 );\r\n");
        sb.Append("\tpixel_border_colour = rgb( 152, 114, 68 );\r\n\r\n");
        sb.Append("\tbegin StackLayout\r\n");
        sb.Append("\t\tid = dw_body;\r\n");
        sb.Append("\t\tauto_size = true, true;\r\n");
        sb.Append("\t\tmargin = 28, 22, 28, 22;\r\n");
        sb.Append("\t\tfloat = centre;\r\n\r\n");

        // Header
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_hdr;\r\n\t\t\tsize = 1224, 48;\r\n");
        sb.Append("\t\t\tbegin Label\r\n\t\t\t\tid = title_label;\r\n\t\t\t\tlocation = 0, 0;\r\n\t\t\t\tsize = 520, 48;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleLeft;\r\n\t\t\t\tfont = Fonts.LargeSC;\r\n\t\t\t\tforeground_colour = rgb( 236, 202, 142 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"Dynamic Weather Studio\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin Label\r\n\t\t\t\tid = area_label;\r\n\t\t\t\tlocation = 530, 0;\r\n\t\t\t\tsize = 636, 48;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleRight;\r\n\t\t\t\tfont = Fonts.Normal;\r\n\t\t\t\tforeground_colour = rgb( 186, 212, 228 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"Area\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin BasicButton\r\n\t\t\t\tid = close_button;\r\n\t\t\t\tlocation = 1180, 4;\r\n\t\t\t\tsize = 44, 44;\r\n\t\t\t\tmouse_enabled = true;\r\n\t\t\t\tbackground = \"Art/2DArt/UIImages/Common/ButtonCloseNormal\", stretch;\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        Spacer(sb, "dw_sp1", 10);
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_div1;\r\n\t\t\tsize = 1224, 2;\r\n\t\t\tbackground_colour = rgb( 132, 98, 58 );\r\n\t\tend\r\n");
        Spacer(sb, "dw_sp2", 14);

        // Quick action bar
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_quick;\r\n\t\t\tsize = 1224, 44;\r\n");
        Btn(sb, "roll_btn", 0, 1, 186, 42, "Roll Area");
        Btn(sb, "force_btn", 198, 1, 196, 42, "Force Roll");
        Btn(sb, "clear_btn", 406, 1, 224, 42, "Area Default");
        Btn(sb, "new_area_btn", 642, 1, 198, 42, "New Area");
        Btn(sb, "new_global_btn", 852, 1, 224, 42, "New Global");
        Btn(sb, "sync_btn", 1088, 1, 136, 42, "Sync");
        sb.Append("\t\tend\r\n");

        Spacer(sb, "dw_sp3", 14);

        // Saved presets browser tabs + pager
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_tabs;\r\n\t\t\tsize = 1224, 42;\r\n");
        Btn(sb, "tab_area", 0, 1, 216, 40, "[This Area]");
        Btn(sb, "tab_global", 228, 1, 196, 40, "Global");
        Btn(sb, "tab_all", 436, 1, 224, 40, "All Saved");
        Btn(sb, "prev_btn", 876, 1, 68, 40, "<");
        Lbl(sb, "page_label", 952, 1, 196, 40, "MiddleCentre", "Fonts.Normal", "212, 198, 168", "Page 1/1 (0)");
        Btn(sb, "next_btn", 1156, 1, 68, 40, ">");
        sb.Append("\t\tend\r\n");

        Spacer(sb, "dw_sp4", 10);

        // Saved presets list box (5 fixed rows)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_list;\r\n\t\t\tsize = 1224, 248;\r\n\t\t\tbackground_colour = argb( 226, 8, 10, 15 );\r\n\t\t\tpixel_border_colour = rgb( 96, 76, 54 );\r\n");
        for (int i = 0; i < PageRows; i++)
        {
            int y = 10 + i * 46;
            Lbl(sb, $"row_title_{i}", 14, y, 830, 40, "MiddleLeft", "Fonts.Normal", "232, 224, 206", "");
            Btn(sb, $"row_use_{i}", 858, y + 1, 118, 38, "Apply");
            Btn(sb, $"row_edit_{i}", 986, y + 1, 110, 38, "Edit");
            Btn(sb, $"row_del_{i}", 1106, y + 1, 104, 38, "Del");
        }
        sb.Append("\t\tend\r\n");

        Spacer(sb, "dw_sp5", 14);
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_div2;\r\n\t\t\tsize = 1224, 2;\r\n\t\t\tbackground_colour = rgb( 132, 98, 58 );\r\n\t\tend\r\n");
        Spacer(sb, "dw_sp6", 14);

        // Editor Row 1: Preset Name + Enabled
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_ed_1;\r\n\t\t\tsize = 1224, 44;\r\n");
        Lbl(sb, "name_lbl", 0, 1, 148, 42, "MiddleLeft", "Fonts.Normal", "227, 194, 146", "Preset Name:");
        sb.Append("\t\t\tbegin Frame\r\n\t\t\t\tid = name_box;\r\n\t\t\t\tlocation = 156, 2;\r\n\t\t\t\tsize = 824, 40;\r\n\t\t\t\tbackground_colour = argb( 235, 8, 9, 13 );\r\n\t\t\t\tpixel_border_colour = rgb( 148, 118, 78 );\r\n");
        Lbl(sb, "name_text", 12, 0, 800, 40, "MiddleLeft", "Fonts.Normal", "245, 245, 245", "New Weather");
        sb.Append("\t\t\tend\r\n");
        Btn(sb, "enabled_btn", 996, 2, 228, 40, "Enabled: On");
        sb.Append("\t\tend\r\n");

        Spacer(sb, "dw_sp7", 10);

        // Editor Row 2: Dedicated Scope & Area
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_ed_scope;\r\n\t\t\tsize = 1224, 44;\r\n");
        Lbl(sb, "scope_lbl", 0, 1, 148, 42, "MiddleLeft", "Fonts.Normal", "227, 194, 146", "Target Scope:");
        Btn(sb, "scope_btn", 156, 2, 680, 40, "Scope: Area");
        Btn(sb, "use_area_btn", 852, 2, 372, 40, "Set to Current Area");
        sb.Append("\t\tend\r\n");

        Spacer(sb, "dw_sp7b", 12);

        // Editor Rows 3-5: Time, Weather, Particles
        LayerRow(sb, "dw_ed_2", "Lighting:", "time", 0);
        Spacer(sb, "dw_sp8", 8);
        LayerRow(sb, "dw_ed_3", "Weather:", "weather", 0);
        Spacer(sb, "dw_sp9", 8);
        LayerRow(sb, "dw_ed_4", "Particles:", "ao", 0);

        Spacer(sb, "dw_sp10", 12);

        // Editor Row 6: Tags (proportional widths with 10px gaps)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_ed_5;\r\n\t\t\tsize = 1224, 44;\r\n");
        Lbl(sb, "tags_lbl", 0, 1, 148, 42, "MiddleLeft", "Fonts.Normal", "227, 194, 146", "Area Tags:");
        int[] tagX = [156, 322, 506, 646, 772, 938, 1090];
        int[] tagW = [156, 174, 130, 116, 156, 142, 134];
        for (int i = 0; i < VibeChips.Length; i++)
            Btn(sb, $"tag_{i}", tagX[i], 2, tagW[i], 40, VibeChips[i].Label);
        sb.Append("\t\tend\r\n");

        Spacer(sb, "dw_sp11", 12);

        // Editor Row 7: Chance % & Roll Weight
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_ed_6;\r\n\t\t\tsize = 1224, 44;\r\n");
        Lbl(sb, "ch_lbl", 0, 1, 148, 42, "MiddleLeft", "Fonts.Normal", "227, 194, 146", "Use Chance:");
        Btn(sb, "ch_m10", 156, 2, 84, 40, "-10");
        Btn(sb, "ch_m5", 248, 2, 74, 40, "-5");
        Lbl(sb, "ch_val", 328, 1, 104, 42, "MiddleCentre", "Fonts.Normal", "245, 224, 160", "100%");
        Btn(sb, "ch_p5", 438, 2, 74, 40, "+5");
        Btn(sb, "ch_p10", 520, 2, 84, 40, "+10");
        Lbl(sb, "wt_lbl", 676, 1, 136, 42, "MiddleLeft", "Fonts.Normal", "227, 194, 146", "Roll Weight:");
        Btn(sb, "wt_m25", 818, 2, 96, 40, "-25");
        Lbl(sb, "wt_val", 922, 1, 104, 42, "MiddleCentre", "Fonts.Normal", "245, 224, 160", "100");
        Btn(sb, "wt_p25", 1034, 2, 96, 40, "+25");
        sb.Append("\t\tend\r\n");

        Spacer(sb, "dw_sp12", 14);

        // Action footer
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_ed_7;\r\n\t\t\tsize = 1224, 48;\r\n");
        Btn(sb, "preview_btn", 0, 1, 360, 46, "Preview Live");
        Btn(sb, "save_btn", 378, 1, 414, 46, "Save Preset");
        Btn(sb, "save_new_btn", 810, 1, 414, 46, "Save as New Preset");
        sb.Append("\t\tend\r\n");

        Spacer(sb, "dw_sp13", 14);

        // Status / hint box
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = dw_status_box;\r\n\t\t\tsize = 1224, 76;\r\n\t\t\tbackground_colour = argb( 228, 14, 16, 23 );\r\n\t\t\tpixel_border_colour = rgb( 92, 74, 52 );\r\n");
        Lbl(sb, "status_label", 14, 8, 1196, 28, "MiddleLeft", "Fonts.SmallNormal", "242, 212, 142", "Active now: Area Default");
        Lbl(sb, "hint_label", 14, 40, 1196, 28, "MiddleLeft", "Fonts.SmallNormal", "150, 208, 162", "Ctrl+Shift+W or /weather ui to toggle  |  Area presets use Chance %; Global presets roll in areas matching checked Tags");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tend\r\n");
        sb.Append("end\r\n");
        return sb.ToString();
    }

    static void Spacer(StringBuilder sb, string id, int h) =>
        sb.Append($"\t\tbegin Frame\r\n\t\t\tid = {id};\r\n\t\t\tsize = 10, {h};\r\n\t\tend\r\n");

    static void LayerRow(StringBuilder sb, string frameId, string label, string prefix, int yOffset)
    {
        sb.Append($"\t\tbegin Frame\r\n\t\t\tid = {frameId};\r\n\t\t\tsize = 1224, 44;\r\n");
        Lbl(sb, $"{prefix}_lbl", 0, yOffset + 1, 148, 42, "MiddleLeft", "Fonts.Normal", "227, 194, 146", label);
        Btn(sb, $"{prefix}_prev", 156, yOffset + 2, 68, 40, "<");
        Btn(sb, $"{prefix}_val", 232, yOffset + 2, 744, 40, "<None / Default>");
        Btn(sb, $"{prefix}_next", 984, yOffset + 2, 68, 40, ">");
        Btn(sb, $"{prefix}_none", 1064, yOffset + 2, 160, 40, "Clear");
        sb.Append("\t\tend\r\n");
    }

    static void Btn(StringBuilder sb, string id, int x, int y, int w, int h, string text) =>
        sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = {id};\r\n\t\t\t\tlocation = {x}, {y};\r\n\t\t\t\tsize = {w}, {h};\r\n\t\t\t\ttext = \"{text}\";\r\n\t\t\tend\r\n");

    static void Lbl(StringBuilder sb, string id, int x, int y, int w, int h, string align, string font, string rgb, string text) =>
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = {id};\r\n\t\t\t\tlocation = {x}, {y};\r\n\t\t\t\tsize = {w}, {h};\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = {align};\r\n\t\t\t\tfont = {font};\r\n\t\t\t\tforeground_colour = rgb( {rgb} );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{text}\";\r\n\t\t\tend\r\n");
}
