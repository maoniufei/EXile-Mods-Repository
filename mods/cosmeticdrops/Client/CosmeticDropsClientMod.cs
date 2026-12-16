using System.Text;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.CosmeticDrops.Client;

public sealed record UnlockToastDto(
    string Heading,
    string Name,
    string Detail,
    string Icon,
    bool IsUiImage,
    string Sound,
    double DurationSec = 6.0);

public sealed record SanctumOfferDto(
    bool Available,
    string Heading,
    string Name,
    string Icon,
    bool IsUiImage,
    int Price,
    int Aureus);

public sealed record SanctumBuyRequestDto(int Price);

/// <summary>
/// Native LECE HUD reward toast and Sanctum Divinia Merchant purchase button for Cosmetic Drops.
/// </summary>
public sealed class CosmeticDropsClientMod : IClientMod
{
    const string DefaultIcon = "Art/2DItems/Currency/Mods/cosmeticdrops/SealedCosmetic.dds";
    const int MaxQueueSize = 24;
    const int MerchantBarW = 540;
    const int MerchantBarH = 78;

    readonly Queue<UnlockToastDto> _queue = new();
    IClientContext? _ctx;
    UnlockToastDto? _active;
    double _remainingSec;
    bool _soundPlayed;
    bool _unloading;
    bool _failedThisArea;
    int _seq;

    IUiWindow? _window;
    IDisposable? _uiFileReg;
    nint _parentHandle;
    float _lastHudWidth;

    SanctumOfferDto? _sanctumOffer;
    bool _merchantUiDirty;
    bool _merchantFailedThisArea;
    bool _buyPending;
    float _buyPendingTimer;
    float _merchantScanCooldown;
    nint _cachedMerchantHandle;
    nint _merchantParentHandle;
    int _lastBtnX;
    int _lastBtnY;
    int _merchantSeq;
    IUiWindow? _merchantWin;
    IDisposable? _merchantUiReg;

    public void Load(IClientContext context)
    {
        _ctx = context;
        _unloading = false;
        _failedThisArea = false;

        context.TrackDisposable(context.Net.On<UnlockToastDto>(
            dto => context.Scheduler.RunOnGameThread(() =>
            {
                if (_unloading || dto is null) return;
                EnqueueToast(dto);
            }),
            "UnlockToast"));

        context.TrackDisposable(context.Net.On<SanctumOfferDto>(
            dto => context.Scheduler.RunOnGameThread(() =>
            {
                if (_unloading) return;
                OnSanctumOffer(dto);
            }),
            "SanctumOffer"));

        context.Game.Frame += OnFrame;
        context.Game.Lifecycle.AreaEntered += OnAreaEntered;
        context.Game.Lifecycle.AreaLeft += OnAreaLeft;
        context.Game.Lifecycle.Disconnected += OnDisconnected;

        context.Logger.Info("cosmeticdrops.Client: Native cosmetic reward toast and Sanctum merchant plugin loaded.");
    }

    public void Unload()
    {
        _unloading = true;
        if (_ctx is { } ctx)
        {
            ctx.Game.Frame -= OnFrame;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Game.Lifecycle.Disconnected -= OnDisconnected;
        }
        CloseToastWindow();
        CloseMerchantButtonWindow();
        lock (_queue) _queue.Clear();
        _active = null;
        _sanctumOffer = null;
        _cachedMerchantHandle = 0;
        _ctx = null;
    }

    void EnqueueToast(UnlockToastDto dto)
    {
        lock (_queue)
        {
            while (_queue.Count >= MaxQueueSize)
                _queue.Dequeue();
            _queue.Enqueue(dto);
        }
    }

    void OnSanctumOffer(SanctumOfferDto? dto)
    {
        _buyPending = false;
        _buyPendingTimer = 0f;
        if (dto is null || !dto.Available || dto.Price <= 0)
        {
            _sanctumOffer = null;
            _cachedMerchantHandle = 0;
            CloseMerchantButtonWindow();
            return;
        }
        _sanctumOffer = dto;
        _merchantUiDirty = true;
        _merchantScanCooldown = 0f;
    }

    void OnAreaEntered(AreaEventArgs _)
    {
        _failedThisArea = false;
        _merchantFailedThisArea = false;
    }

    void OnAreaLeft(string? _)
    {
        CloseToastWindow();
        CloseMerchantButtonWindow();
        _sanctumOffer = null;
        _cachedMerchantHandle = 0;
        _buyPending = false;
    }

    void OnDisconnected(string? _)
    {
        CloseToastWindow();
        CloseMerchantButtonWindow();
        lock (_queue) _queue.Clear();
        _active = null;
        _sanctumOffer = null;
        _cachedMerchantHandle = 0;
        _buyPending = false;
    }

    void OnFrame(float dt)
    {
        if (_unloading || _ctx is not { } ctx) return;

        UpdateUnlockToast(ctx, dt);
        UpdateSanctumMerchantButton(ctx, dt);
    }

    void UpdateUnlockToast(IClientContext ctx, float dt)
    {

        if (_active is null)
        {
            lock (_queue)
            {
                if (_queue.Count > 0)
                {
                    _active = _queue.Dequeue();
                    _remainingSec = Math.Clamp(_active.DurationSec > 0 ? _active.DurationSec : 6.0, 2.0, 20.0);
                    _soundPlayed = false;
                }
            }
            if (_active is null)
            {
                if (_window is { IsOpen: true }) CloseToastWindow();
                return;
            }
        }

        _remainingSec -= dt;
        if (_remainingSec <= 0)
        {
            AdvanceToast();
            return;
        }

        IUiControl? hud = null;
        try { hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud); } catch { }
        if (hud is null || hud.NativeHandle == 0) return;

        UiRect hudRect;
        try { hudRect = hud.Rect; } catch { return; }
        if (hudRect.Width <= 200f || hudRect.Height <= 200f) return;

        if (_window is { IsOpen: true } && (_parentHandle != hud.NativeHandle || Math.Abs(hudRect.Width - _lastHudWidth) > 4f))
            CloseToastWindow();

        if (_window is not { IsOpen: true })
            MountToastWindow(ctx, hud, hudRect, _active);

        if (!_soundPlayed)
        {
            _soundPlayed = true;
            PlayToastSound(ctx, _active.Sound);
        }
    }

    void UpdateSanctumMerchantButton(IClientContext ctx, float dt)
    {
        if (_buyPending)
        {
            _buyPendingTimer -= dt;
            if (_buyPendingTimer <= 0f)
            {
                _buyPending = false;
                _merchantUiDirty = true;
            }
        }

        if (_sanctumOffer is not { Available: true } offer || _merchantFailedThisArea)
        {
            CloseMerchantButtonWindow();
            return;
        }

        IUiControl? hud = null;
        try { hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud); } catch { }
        if (hud is null || hud.NativeHandle == 0)
        {
            CloseMerchantButtonWindow();
            return;
        }

        UiRect hudRect;
        try { hudRect = hud.Rect; } catch { return; }
        if (hudRect.Width <= 200f || hudRect.Height <= 200f)
        {
            CloseMerchantButtonWindow();
            return;
        }

        if (!TryGetSanctumMerchantAnchor(ctx, hud, hudRect, dt, out UiRect anchorRect))
        {
            CloseMerchantButtonWindow();
            return;
        }

        int x = (int)Math.Round(Math.Clamp(
            anchorRect.X + (anchorRect.Width - MerchantBarW) * 0.5f,
            24f,
            Math.Max(24f, hudRect.Width - MerchantBarW - 24f)));
        int y = (int)Math.Round(Math.Clamp(
            anchorRect.Y + anchorRect.Height + 14f,
            24f,
            Math.Max(24f, hudRect.Height - MerchantBarH - 24f)));

        bool needRebuild = _merchantWin is null
            || !_merchantWin.IsOpen
            || _merchantUiDirty
            || _merchantParentHandle != hud.NativeHandle
            || Math.Abs(x - _lastBtnX) > 4
            || Math.Abs(y - _lastBtnY) > 4;

        if (needRebuild)
            MountMerchantButtonWindow(ctx, hud, offer, x, y);
    }

    bool TryGetSanctumMerchantAnchor(IClientContext ctx, IUiControl hud, UiRect hudRect, float dt, out UiRect anchorRect)
    {
        anchorRect = default;

        if (_cachedMerchantHandle != 0)
        {
            try
            {
                var cached = ctx.Game.Ui.WrapControl(_cachedMerchantHandle);
                if (cached is { NativeHandle: not 0, Visible: true } && TryExtractMerchantRect(cached, hudRect, out anchorRect))
                    return true;
            }
            catch { }
            _cachedMerchantHandle = 0;
        }

        _merchantScanCooldown -= dt;
        if (_merchantScanCooldown > 0f) return false;
        _merchantScanCooldown = 0.10f;

        var skipHandles = CollectUnrelatedPanelHandles(ctx, hud.NativeHandle);
        if (ScanContainerForMerchant(hud, hudRect, skipHandles, out nint matched, out anchorRect))
        {
            _cachedMerchantHandle = matched;
            return true;
        }

        try
        {
            if (ctx.Game.Ui.GetRootControl() is { NativeHandle: not 0 } root
                && ScanContainerForMerchant(root, hudRect, skipHandles, out matched, out anchorRect))
            {
                _cachedMerchantHandle = matched;
                return true;
            }
        }
        catch { }

        return false;
    }

    static HashSet<nint> CollectUnrelatedPanelHandles(IClientContext ctx, nint hudHandle)
    {
        var set = new HashSet<nint>();
        ReadOnlySpan<GamePanel> panels =
        [
            GamePanel.Inventory, GamePanel.Stash, GamePanel.GuildStash, GamePanel.TradeStash,
            GamePanel.PassiveTree, GamePanel.AtlasPassiveTree, GamePanel.Vendor,
            GamePanel.VendorBuy, GamePanel.VendorSell, GamePanel.NpcDialogue, GamePanel.PlayerTrade,
            GamePanel.EscapeMenu, GamePanel.DeathScreen, GamePanel.CharacterSheet, GamePanel.MapDevice,
            GamePanel.CraftingBench, GamePanel.TradeMarket, GamePanel.CurrencyExchange, GamePanel.Minimap,
            GamePanel.ChatBox, GamePanel.LeftSide, GamePanel.RightSide, GamePanel.MapReceptacle,
            GamePanel.DynamicCraftingBench, GamePanel.MercenaryEncounter,
        ];
        foreach (var p in panels)
        {
            try
            {
                var c = ctx.Game.Screens.GetPanelControl(p);
                if (c is { NativeHandle: not 0 } && c.NativeHandle != hudHandle)
                    set.Add(c.NativeHandle);
            }
            catch { }
        }
        return set;
    }

    static bool IsForeignModControl(IUiControl c)
    {
        string id = c.Id ?? "";
        return id.StartsWith("cosmeticdrops_", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("qol_", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("ec_", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("atlasexpansion_", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("deathrecap_", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("stashqol_", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("emporium_", StringComparison.OrdinalIgnoreCase);
    }

    static bool ScanContainerForMerchant(IUiControl parent, UiRect hudRect, HashSet<nint> skipHandles, out nint matchedHandle, out UiRect anchorRect)
    {
        matchedHandle = 0;
        anchorRect = default;
        IReadOnlyList<IUiControl> children;
        try { children = parent.GetChildren(); } catch { return false; }

        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            if (c.NativeHandle == 0 || !c.Visible || skipHandles.Contains(c.NativeHandle) || IsForeignModControl(c))
                continue;
            if (TryExtractMerchantRect(c, hudRect, out anchorRect))
            {
                matchedHandle = c.NativeHandle;
                return true;
            }
        }
        return false;
    }

    sealed class MerchantScanState
    {
        public bool HasMerchantTitle;
        public bool HasPurchaseButton;
        public bool HasBoonLabel;
        public bool HasOtherSelection;
        public bool HasSanctumVendorId;
        public float MinX = float.MaxValue, MinY = float.MaxValue, MaxX = float.MinValue, MaxY = float.MinValue;
        public bool HasCardsBounds;
        public UiRect TightInnerFrame;
        public bool HasTightInnerFrame;

        public void IncludeCardRect(UiRect r)
        {
            if (r.Width <= 4f || r.Height <= 4f) return;
            HasCardsBounds = true;
            if (r.X < MinX) MinX = r.X;
            if (r.Y < MinY) MinY = r.Y;
            if (r.X + r.Width > MaxX) MaxX = r.X + r.Width;
            if (r.Y + r.Height > MaxY) MaxY = r.Y + r.Height;
        }
    }

    static bool TryExtractMerchantRect(IUiControl root, UiRect hudRect, out UiRect anchorRect)
    {
        anchorRect = default;
        var state = new MerchantScanState();
        WalkMerchantTree(root, root.Parent, hudRect, depth: 8, state);

        if (state.HasOtherSelection) return false;
        bool isMerchant = state.HasPurchaseButton
            || (state.HasMerchantTitle && state.HasBoonLabel)
            || state.HasSanctumVendorId;
        if (!isMerchant) return false;

        if (state.HasTightInnerFrame)
        {
            anchorRect = state.TightInnerFrame;
            return anchorRect.Width >= 240f && anchorRect.Height >= 140f;
        }

        if (state.HasCardsBounds)
        {
            float w = state.MaxX - state.MinX;
            float h = state.MaxY - state.MinY;
            if (w >= 200f && h >= 80f)
            {
                anchorRect = new UiRect(state.MinX, state.MinY, w, h);
                return true;
            }
        }

        try
        {
            UiRect rr = root.Rect;
            if (rr.Width >= 240f && rr.Height >= 140f && rr.Width <= hudRect.Width * 0.92f && rr.Height <= hudRect.Height * 0.88f)
            {
                anchorRect = rr;
                return true;
            }
        }
        catch { }

        return false;
    }

    static void WalkMerchantTree(IUiControl node, IUiControl? parent, UiRect hudRect, int depth, MerchantScanState state)
    {
        if (depth < 0 || node.NativeHandle == 0 || !node.Visible || IsForeignModControl(node)) return;

        string id = node.Id ?? "";
        if (!string.IsNullOrEmpty(id))
        {
            if (id.Contains("sanctum", StringComparison.OrdinalIgnoreCase)
                && (id.Contains("merchant", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("vendor", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("selection", StringComparison.OrdinalIgnoreCase)))
                state.HasSanctumVendorId = true;
        }

        string text = "";
        try { text = (node.Text ?? "").Trim(); } catch { }
        if (text.Length > 0)
        {
            if (text.Equals("Accursed Pact", StringComparison.OrdinalIgnoreCase)
                || text.Equals("Accept Pact", StringComparison.OrdinalIgnoreCase)
                || text.Equals("Offer", StringComparison.OrdinalIgnoreCase))
            {
                state.HasOtherSelection = true;
                return;
            }
            if (text.Equals("Merchant", StringComparison.OrdinalIgnoreCase))
            {
                state.HasMerchantTitle = true;
                ConsiderAnchorCandidate(parent ?? node, hudRect, state);
            }
            else if (text.Equals("Purchase", StringComparison.OrdinalIgnoreCase))
            {
                state.HasPurchaseButton = true;
                try
                {
                    if (parent is { NativeHandle: not 0, Visible: true })
                    {
                        var pr = parent.Rect;
                        if (pr.Width >= 140f && pr.Width <= 560f && pr.Height >= 140f && pr.Height <= 720f)
                            state.IncludeCardRect(pr);
                        else
                            state.IncludeCardRect(node.Rect);
                    }
                    else
                    {
                        state.IncludeCardRect(node.Rect);
                    }
                }
                catch { }
            }
            else if (text.Equals("Boon", StringComparison.OrdinalIgnoreCase)
                || text.Equals("Major Boon", StringComparison.OrdinalIgnoreCase)
                || text.Equals("Relic", StringComparison.OrdinalIgnoreCase))
            {
                state.HasBoonLabel = true;
            }
        }

        IReadOnlyList<IUiControl> children;
        try { children = node.GetChildren(); } catch { return; }
        for (int i = 0; i < children.Count; i++)
            WalkMerchantTree(children[i], node, hudRect, depth - 1, state);
    }

    static void ConsiderAnchorCandidate(IUiControl c, UiRect hudRect, MerchantScanState state)
    {
        for (IUiControl? cur = c; cur is not null && cur.NativeHandle != 0; cur = cur.Parent)
        {
            UiRect r;
            try { r = cur.Rect; } catch { continue; }
            if (r.Width >= 320f && r.Width <= hudRect.Width * 0.90f
                && r.Height >= 220f && r.Height <= hudRect.Height * 0.85f)
            {
                // Prefer the widest non-fullscreen Sanctum window container up to ~75% of screen height.
                if (!state.HasTightInnerFrame || r.Width * r.Height > state.TightInnerFrame.Width * state.TightInnerFrame.Height)
                {
                    state.TightInnerFrame = r;
                    state.HasTightInnerFrame = true;
                }
            }
        }
    }

    void MountMerchantButtonWindow(IClientContext ctx, IUiControl hud, SanctumOfferDto offer, int x, int y)
    {
        if (_merchantFailedThisArea) return;
        CloseMerchantButtonWindow();
        try
        {
            int seq = ++_merchantSeq;
            string rootId = $"cosmeticdrops_sanctum_p{seq}";
            string vpath = $"Metadata/UI/Mods/CosmeticDrops/m{seq}/SanctumMerchantButton.ui";
            string uiText = BuildSanctumMerchantButtonUi(rootId, offer, x, y, _buyPending, ctx.Game.Files);

            ReplaceReg(ref _merchantUiReg, ctx.Game.Files.RegisterVirtualTextFile(vpath, uiText, priority: 60));

            var win = ctx.Game.Ui.CreateWindowInto(hud, vpath, rootId);
            if (win.NativeHandle == 0)
            {
                try { win.Close(); } catch { }
                ReplaceReg(ref _merchantUiReg, null);
                _merchantFailedThisArea = true;
                return;
            }

            _merchantWin = win;
            _merchantParentHandle = hud.NativeHandle;
            _lastBtnX = x;
            _lastBtnY = y;
            _merchantUiDirty = false;

            win.Closed += () =>
            {
                if (ReferenceEquals(_merchantWin, win))
                {
                    _merchantWin = null;
                    _merchantParentHandle = 0;
                    ReplaceReg(ref _merchantUiReg, null);
                }
            };

            if (win.Find<IButton>("sanctum_buy_button") is { } buyBtn)
            {
                bool canBuy = !_buyPending && offer.Aureus >= offer.Price;
                buyBtn.Enabled = canBuy;
                buyBtn.Clicked += () =>
                {
                    if (_unloading || _buyPending || _sanctumOffer is not { Available: true } cur || cur.Aureus < cur.Price)
                        return;
                    _buyPending = true;
                    _buyPendingTimer = 2.0f;
                    _merchantUiDirty = true;
                    try { buyBtn.Enabled = false; } catch { }
                    try { ctx.Net.Send(new SanctumBuyRequestDto(cur.Price), "SanctumBuy"); }
                    catch { _buyPending = false; }
                };
            }

            try { win.Visible = true; } catch { }
        }
        catch (Exception ex)
        {
            _merchantFailedThisArea = true;
            ReplaceReg(ref _merchantUiReg, null);
            ctx.Logger.Warn($"cosmeticdrops.Client: failed to mount Sanctum Merchant button ({ex.Message}).");
        }
    }

    static string BuildSanctumMerchantButtonUi(string rootId, SanctumOfferDto offer, int x, int y, bool buyPending, IFileOverlayService files)
    {
        bool canAfford = offer.Aureus >= offer.Price;
        string borderColour = canAfford ? "rgb( 198, 156, 78 )" : "rgb( 128, 92, 64 )";
        string heading = EscapeUi(string.IsNullOrWhiteSpace(offer.Heading) ? "DIVINIA'S SEALED COSMETIC" : offer.Heading);
        string name = EscapeUi(Truncate(offer.Name, 32));
        string rawIcon = offer.Icon;
        if (!offer.IsUiImage && (string.IsNullOrWhiteSpace(rawIcon) || !SafeFileExists(files, rawIcon)))
            rawIcon = DefaultIcon;
        string icon = EscapeUi(string.IsNullOrWhiteSpace(rawIcon) ? DefaultIcon : rawIcon);
        string btnText = buyPending ? "Purchasing..."
            : canAfford ? $"Purchase ({offer.Price})"
            : $"{offer.Aureus} / {offer.Price}";

        var sb = new StringBuilder(1024);
        sb.Append("// CosmeticDrops Sanctum Merchant\r\n<DEFINITIONS>\r\n\r\n");
        sb.Append("begin Frame\r\n");
        sb.Append($"\tid = {rootId};\r\n");
        sb.Append($"\tlocation = {x}, {y};\r\n");
        sb.Append($"\tsize = {MerchantBarW}, {MerchantBarH};\r\n");
        sb.Append("\tvisible = true;\r\n");
        sb.Append("\tmouse_enabled = true;\r\n");
        sb.Append("\tpropagate_properties = false;\r\n");
        sb.Append("\tbackground_colour = argb( 242, 16, 13, 10 );\r\n");
        sb.Append($"\tpixel_border_colour = {borderColour};\r\n");

        sb.Append("\tbegin Frame\r\n");
        sb.Append("\t\tid = sanctum_icon_frame;\r\n");
        sb.Append("\t\tlocation = 11, 11;\r\n");
        sb.Append("\t\tsize = 56, 56;\r\n");
        sb.Append("\t\tbackground_colour = argb( 235, 22, 20, 18 );\r\n");
        sb.Append("\t\tpixel_border_colour = rgb( 168, 130, 66 );\r\n");
        if (offer.IsUiImage)
        {
            sb.Append("\t\tbegin Frame\r\n");
            sb.Append("\t\t\tid = sanctum_icon_art;\r\n");
            sb.Append("\t\t\tlocation = 2, 2;\r\n");
            sb.Append("\t\t\tsize = 52, 52;\r\n");
            sb.Append($"\t\t\tbackground = \"{icon}\", stretch;\r\n");
            sb.Append("\t\tend\r\n");
        }
        else
        {
            sb.Append("\t\tbegin Picture\r\n");
            sb.Append("\t\t\tid = sanctum_icon;\r\n");
            sb.Append($"\t\t\tsource_texture = \"{icon}\";\r\n");
            sb.Append("\t\t\tlocation = 2, 2;\r\n");
            sb.Append("\t\t\tsize = 52, 52;\r\n");
            sb.Append("\t\tend\r\n");
        }
        sb.Append("\tend\r\n");

        sb.Append("\tbegin Label\r\n");
        sb.Append("\t\tid = sanctum_heading;\r\n");
        sb.Append("\t\tlocation = 78, 11;\r\n");
        sb.Append("\t\tsize = 278, 22;\r\n");
        sb.Append("\t\tauto_size = false;\r\n");
        sb.Append("\t\ttext_align = MiddleLeft;\r\n");
        sb.Append("\t\tfont = Fonts.NormalSC;\r\n");
        sb.Append("\t\tforeground_colour = rgb( 232, 188, 96 );\r\n");
        sb.Append("\t\toutline_colour = rgb( 0, 0, 0 );\r\n");
        sb.Append($"\t\ttext = \"{heading}\";\r\n");
        sb.Append("\tend\r\n");

        sb.Append("\tbegin Label\r\n");
        sb.Append("\t\tid = sanctum_name;\r\n");
        sb.Append("\t\tlocation = 78, 35;\r\n");
        sb.Append("\t\tsize = 278, 32;\r\n");
        sb.Append("\t\tauto_size = false;\r\n");
        sb.Append("\t\ttext_align = MiddleLeft;\r\n");
        sb.Append("\t\tfont = Fonts.Normal;\r\n");
        sb.Append("\t\tforeground_colour = rgb( 250, 242, 224 );\r\n");
        sb.Append("\t\toutline_colour = rgb( 0, 0, 0 );\r\n");
        sb.Append($"\t\ttext = \"{name}\";\r\n");
        sb.Append("\tend\r\n");

        sb.Append("\tbegin Button\r\n");
        sb.Append("\t\tid = sanctum_buy_button;\r\n");
        sb.Append("\t\tlocation = 364, 15;\r\n");
        sb.Append("\t\tsize = 164, 48;\r\n");
        sb.Append($"\t\ttext = \"{EscapeUi(btnText)}\";\r\n");
        sb.Append("\tend\r\n");

        sb.Append("end\r\n");
        return sb.ToString();
    }

    void CloseMerchantButtonWindow()
    {
        var w = _merchantWin;
        _merchantWin = null;
        _merchantParentHandle = 0;
        if (w is not null)
        {
            try { if (w.IsOpen) w.Close(); } catch { }
        }
        ReplaceReg(ref _merchantUiReg, null);
    }

    void AdvanceToast()
    {
        CloseToastWindow();
        _active = null;
        _soundPlayed = false;
        _remainingSec = 0;
    }

    void MountToastWindow(IClientContext ctx, IUiControl hud, UiRect hudRect, UnlockToastDto dto)
    {
        if (_failedThisArea) return;
        try
        {
            int seq = ++_seq;
            string rootId = $"cosmeticdrops_toast_p{seq}";
            string vpath = $"Metadata/UI/Mods/CosmeticDrops/p{seq}/UnlockToast.ui";
            string uiText = BuildToastUi(rootId, dto, hudRect, ctx.Game.Files);

            ReplaceReg(ref _uiFileReg, ctx.Game.Files.RegisterVirtualTextFile(vpath, uiText, priority: 60));

            var win = ctx.Game.Ui.CreateWindowInto(hud, vpath, rootId);
            if (win.NativeHandle == 0)
            {
                try { win.Close(); } catch { }
                ReplaceReg(ref _uiFileReg, null);
                _failedThisArea = true;
                return;
            }

            _window = win;
            _parentHandle = hud.NativeHandle;
            _lastHudWidth = hudRect.Width;

            win.Closed += () =>
            {
                if (ReferenceEquals(_window, win))
                {
                    _window = null;
                    _parentHandle = 0;
                    ReplaceReg(ref _uiFileReg, null);
                }
            };

            if (win.Find<IButton>("close_button") is { } closeBtn)
                closeBtn.Clicked += AdvanceToast;

            try { win.Visible = true; } catch { }
        }
        catch (Exception ex)
        {
            _failedThisArea = true;
            ReplaceReg(ref _uiFileReg, null);
            ctx.Logger.Warn($"cosmeticdrops.Client: failed to show unlock toast ({ex.Message}).");
        }
    }

    static string BuildToastUi(string rootId, UnlockToastDto dto, UiRect hudRect, IFileOverlayService files)
    {
        const int toastW = 580;
        const int toastH = 142;
        int x = Math.Max(32, (int)Math.Round(hudRect.Width - toastW - 28f));
        const int y = 240;

        string heading = EscapeUi(string.IsNullOrWhiteSpace(dto.Heading) ? "COSMETIC UNLOCKED" : dto.Heading.ToUpperInvariant());
        string name = EscapeUi(Truncate(dto.Name, 44));
        string detail = EscapeUi(Truncate(dto.Detail, 56));
        string rawIcon = dto.Icon;
        if (!dto.IsUiImage && (string.IsNullOrWhiteSpace(rawIcon) || !SafeFileExists(files, rawIcon)))
            rawIcon = DefaultIcon;
        string icon = EscapeUi(string.IsNullOrWhiteSpace(rawIcon) ? DefaultIcon : rawIcon);

        var sb = new StringBuilder(1024);
        sb.Append("// CosmeticDrops Unlock Toast\r\n<DEFINITIONS>\r\n\r\n");
        sb.Append("begin Frame\r\n");
        sb.Append($"\tid = {rootId};\r\n");
        sb.Append($"\tlocation = {x}, {y};\r\n");
        sb.Append($"\tsize = {toastW}, {toastH};\r\n");
        sb.Append("\tvisible = true;\r\n");
        sb.Append("\tmouse_enabled = true;\r\n");
        sb.Append("\tpropagate_properties = false;\r\n");
        sb.Append("\tbackground_colour = argb( 242, 14, 12, 10 );\r\n");
        sb.Append("\tpixel_border_colour = rgb( 198, 156, 78 );\r\n");

        // Left gold-framed icon box
        sb.Append("\tbegin Frame\r\n");
        sb.Append("\t\tid = toast_icon_frame;\r\n");
        sb.Append("\t\tlocation = 16, 21;\r\n");
        sb.Append("\t\tsize = 100, 100;\r\n");
        sb.Append("\t\tbackground_colour = argb( 235, 22, 20, 18 );\r\n");
        sb.Append("\t\tpixel_border_colour = rgb( 168, 130, 66 );\r\n");
        if (dto.IsUiImage)
        {
            sb.Append("\t\tbegin Frame\r\n");
            sb.Append("\t\t\tid = toast_icon_art;\r\n");
            sb.Append("\t\t\tlocation = 4, 4;\r\n");
            sb.Append("\t\t\tsize = 92, 92;\r\n");
            sb.Append($"\t\t\tbackground = \"{icon}\", stretch;\r\n");
            sb.Append("\t\tend\r\n");
        }
        else
        {
            sb.Append("\t\tbegin Picture\r\n");
            sb.Append("\t\t\tid = toast_icon;\r\n");
            sb.Append($"\t\t\tsource_texture = \"{icon}\";\r\n");
            sb.Append("\t\t\tlocation = 4, 4;\r\n");
            sb.Append("\t\t\tsize = 92, 92;\r\n");
            sb.Append("\t\tend\r\n");
        }
        sb.Append("\tend\r\n");

        // Top accent bar & heading
        sb.Append("\tbegin Label\r\n");
        sb.Append("\t\tid = toast_heading;\r\n");
        sb.Append("\t\tlocation = 132, 16;\r\n");
        sb.Append("\t\tsize = 396, 26;\r\n");
        sb.Append("\t\tauto_size = false;\r\n");
        sb.Append("\t\ttext_align = MiddleLeft;\r\n");
        sb.Append("\t\tfont = Fonts.NormalSC;\r\n");
        sb.Append("\t\tforeground_colour = rgb( 232, 188, 96 );\r\n");
        sb.Append("\t\toutline_colour = rgb( 0, 0, 0 );\r\n");
        sb.Append($"\t\ttext = \"{heading}\";\r\n");
        sb.Append("\tend\r\n");

        sb.Append("\tbegin Frame\r\n");
        sb.Append("\t\tid = toast_divider;\r\n");
        sb.Append("\t\tlocation = 132, 44;\r\n");
        sb.Append("\t\tsize = 424, 2;\r\n");
        sb.Append("\t\tbackground_colour = argb( 200, 148, 114, 62 );\r\n");
        sb.Append("\tend\r\n");

        sb.Append("\tbegin Label\r\n");
        sb.Append("\t\tid = toast_name;\r\n");
        sb.Append("\t\tlocation = 132, 52;\r\n");
        sb.Append("\t\tsize = 428, 36;\r\n");
        sb.Append("\t\tauto_size = false;\r\n");
        sb.Append("\t\ttext_align = MiddleLeft;\r\n");
        sb.Append("\t\tfont = Fonts.NormalSC;\r\n");
        sb.Append("\t\tforeground_colour = rgb( 252, 244, 224 );\r\n");
        sb.Append("\t\toutline_colour = rgb( 0, 0, 0 );\r\n");
        sb.Append($"\t\ttext = \"{name}\";\r\n");
        sb.Append("\tend\r\n");

        sb.Append("\tbegin Label\r\n");
        sb.Append("\t\tid = toast_detail;\r\n");
        sb.Append("\t\tlocation = 132, 92;\r\n");
        sb.Append("\t\tsize = 428, 30;\r\n");
        sb.Append("\t\tauto_size = false;\r\n");
        sb.Append("\t\ttext_align = MiddleLeft;\r\n");
        sb.Append("\t\tfont = Fonts.SmallNormal;\r\n");
        sb.Append("\t\tforeground_colour = rgb( 192, 182, 160 );\r\n");
        sb.Append("\t\toutline_colour = rgb( 0, 0, 0 );\r\n");
        sb.Append($"\t\ttext = \"{detail}\";\r\n");
        sb.Append("\tend\r\n");

        sb.Append("\tbegin BasicButton\r\n");
        sb.Append("\t\tid = close_button;\r\n");
        sb.Append($"\t\tlocation = {toastW - 44}, 10;\r\n");
        sb.Append("\t\tsize = 34, 34;\r\n");
        sb.Append("\t\tmouse_enabled = true;\r\n");
        sb.Append("\t\tbackground = \"Art/2DArt/UIImages/Common/ButtonCloseNormal\", stretch;\r\n");
        sb.Append("\tend\r\n");

        sb.Append("end\r\n");
        return sb.ToString();
    }

    static void PlayToastSound(IClientContext ctx, string soundPath)
    {
        if (string.IsNullOrWhiteSpace(soundPath)) return;
        try
        {
            if (ctx.Game.Files.Exists(soundPath))
                ctx.Game.Audio.PlaySoundFile(soundPath, 1.0f);
        }
        catch { }
    }

    static bool SafeFileExists(IFileOverlayService files, string path)
    {
        try { return files.Exists(path); }
        catch { return false; }
    }

    void CloseToastWindow()
    {
        var w = _window;
        _window = null;
        _parentHandle = 0;
        if (w is not null)
        {
            try { if (w.IsOpen) w.Close(); } catch { }
        }
        ReplaceReg(ref _uiFileReg, null);
    }

    static void ReplaceReg(ref IDisposable? slot, IDisposable? next)
    {
        var old = Interlocked.Exchange(ref slot, next);
        try { old?.Dispose(); } catch { }
    }

    static string Truncate(string? text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Length <= maxLen ? text : text[..(maxLen - 3)] + "...";
    }

    static string EscapeUi(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "/").Replace("\"", "'").Replace("\r", " ").Replace("\n", " ");
    }
}
