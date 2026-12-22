using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Quality of life for the private play copy: deposit all, vendor a stash tab, sort the inventory, upgrade maps in the
/// map tab, bring the loot the filter shows to the player's feet, price lines on picking up currency, 65,000 stacks,
/// six sockets on small items, and the unique tab holding copies.
/// <para>The actions are asked for two ways: the LECE native client plugin over <c>HostRuleset</c> (<c>qol</c>
/// channel), or chat commands (<c>/qol ...</c>). They run on the player's next area tick, inside the game's frame, as
/// the game's own moves do.</para>
/// </summary>
public sealed partial class QolMod : IMod, IDisposable
{
    sealed record PriceChoices(bool Enabled = true, double MinimumChaos = 1, bool Standard = false,
        bool Remember = true, string PopupIcon = "orbs");
    sealed record LootChoices(int MaxItems = 250, bool Gold = true, bool AutoCollectGold = false,
        bool AutoRemoveHidden = false, bool AutoRemoveKeepUniques = true, bool AutoRemoveKeepGems = true,
        bool AutoStashCurrency = false, bool AutoStashFilterOnly = true, double AutoLootIntervalSeconds = 1.5,
        bool PlayerDropped = false, int LeaveWithin = 12, string FilterFolder = "", bool IgnoreFilter = false,
        bool MergeStacks = true, string Mode = "qol", AutoLootChoices? AutoLoot = null);
    sealed record AutoLootChoices(
        int Range = 60, double Speed = 4, bool RespectFilter = false, bool AllUniques = false,
        bool MagicEquipment = false, bool MagicEquipmentStash = true,
        bool RareEquipment = false, bool RareEquipmentStash = true,
        bool UniqueEquipment = false, bool UniqueEquipmentStash = true,
        bool Flasks = false, bool FlasksStash = true,
        bool Gems = false, bool GemsStash = true,
        bool Currency = true, bool CurrencyStash = true,
        bool Maps = false, bool MapsStash = true,
        bool Cards = false, bool CardsStash = true,
        bool Fragments = true, bool FragmentsStash = true,
        bool Others = false, bool OthersStash = true,
        bool Gold = true, bool BountyTreasure = true);
    sealed record DepositChoices(string[] Keep, bool ShownTabLast = true, bool ChartLocker = true, bool SulphurToLocker = true,
        bool IncludeRucksack = true);
    sealed record StashOpenChoices(bool DefaultLeftmost = true, bool ShiftOpensCurrency = true, bool CollapseTabList = true);
    // Deposit is the pre-2.3 location of the extra-backpack switch, kept only so an existing user value can be migrated.
    sealed record RucksackChoices(bool Identify = true, bool Deposit = true, bool Sort = true);
    sealed record MapChoices(string[] Rarities, bool Corrupted = false, int Top = 16);
    sealed record KeybindChoices(
        string IdentifyGround = "F4",
        string Loot = "F5",
        string Sort = "F6",
        string Deposit = "F7",
        string Prices = "F11",
        string Hide = "F9",
        string Gems = "F10",
        string Identify = "",
        string IdentifyTab = "",
        string SortTab = "",
        string Vendor = "",
        string Maps = "");
    sealed record Choices(DepositChoices Deposit, LootChoices Loot, PriceChoices Prices, MapChoices Maps,
        int StackSize = 65000, bool UniqueCopies = true, bool VendorConfirm = true,
        RequirementChoices? Requirements = null, bool HarvestPanel = true, bool Toasts = true, bool ToastSounds = true,
        int ToastSeconds = 7, bool FreePortalKey = true,
        StashOpenChoices? StashOpen = null, RucksackChoices? Rucksack = null,
        KeybindChoices? Keybinds = null);

    Choices _choices = new(new(["Portal Scroll", "Scroll of Wisdom"]), new(), new(), new(["normal", "magic", "rare"]));
    IModContext _mod = null!;
    Action<string> _log = _ => { };
    readonly QolNativeBridge _bridge = new();

    readonly ConditionalWeakTable<Player, PlayerState> _states = new();

    sealed class PlayerState
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Asked = new();
        public double LastTick;
        public DateTime LastSeen;
        public string Message = "";
        public DateTime MessageAt;
        public DateTime VendorArmedUntil;
        public int VendorArmedTab = -1;
        public bool Prices = true;
        public long PendingGold;
        public int SawGroundGold;
        public object? AutoLootGround;
        public uint AutoLootSeenId;
        public string AutoLootFilterKey = "";
        public string LastFilterWarning = "";
        public DateTime NextAutoLootSweep;
        public DateTime NextAutoPickupAt;
        public readonly HashSet<uint> AutoLootRefused = [];
        public string LastAutoLootFilterWarning = "";
        public DateTime LastPortalAt;
        public bool Busy;
        public DateTime NextWatch;
        // Pop-ups other mods ask for (localexile.qol.toast): the newest one shows, with its sound.
        public readonly object ToastLock = new();
        public string Toast = "";
        public string ToastSound = "";
        public DateTime ToastAt;
        public int ToastId;
    }

    // The Player object is new in every area, so the price switch is kept by character name (and saved, unless the
    // settings say otherwise): it no longer goes back to its default on each area change.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _pricesOn = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _autoGoldOn = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _autoRemoveHiddenOn = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _autoStashCurrencyOn = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _rucksackIdentifyOn = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _rucksackDepositOn = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _rucksackSortOn = new(StringComparer.OrdinalIgnoreCase);
    string _pricesFile = "";

    bool RucksackIdentifyOn(Player player) =>
        _rucksackIdentifyOn.TryGetValue(player.Character.Name ?? "", out bool on) ? on : (_choices.Rucksack?.Identify ?? true);

    bool RucksackDepositOn(Player player) =>
        _rucksackDepositOn.TryGetValue(player.Character.Name ?? "", out bool on) ? on : _choices.Deposit.IncludeRucksack;

    bool RucksackSortOn(Player player) =>
        _rucksackSortOn.TryGetValue(player.Character.Name ?? "", out bool on) ? on : (_choices.Rucksack?.Sort ?? true);

    PlayerState StateOf(Player player) => _states.GetValue(player, p =>
        new() { Prices = _pricesOn.TryGetValue(p.Character.Name ?? "", out bool on) ? on : _choices.Prices.Enabled });

    void SetPrices(Player player, PlayerState state, bool on)
    {
        state.Prices = on;
        _pricesOn[player.Character.Name ?? ""] = on;
        if (!_choices.Prices.Remember || _pricesFile.Length == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_pricesFile)!);
            File.WriteAllText(_pricesFile, JsonSerializer.Serialize(_pricesOn.ToDictionary(k => k.Key, k => k.Value)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log($"price switches not saved: {e.Message}"); }
    }

    void LoadPrices()
    {
        // Outside the mod's folder: a file changing there reloads the mod.
        _pricesFile = Path.GetFullPath(Path.Combine("data", "moddata", "qol", "prices.json"));
        if (!_choices.Prices.Remember || !File.Exists(_pricesFile)) return;
        try
        {
            if (JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(_pricesFile)) is { } saved)
                foreach (var (name, on) in saved) _pricesOn[name] = on;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { _log($"price switches not read: {e.Message}"); }
    }

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _choices = mod.Settings<Choices>();
        _mod = mod;
        _log = mod.Log;
        MigrateRucksackDepositSetting();
        LoadPrices();
        LoadAutoLootProfiles();
        GameEvents.AreaTick.Add(id, GameEvents.Always(Tick));
        HookStashOpen(id);
        HookAutoGold(id);
        HookPriceWatch(id);
        // Any mod can show a toast in the LECE HUD: (player, text, virtual .ogg path or null).
        Action<Player, string, string?> toastHandler = (player, text, sound) =>
        {
            if (!_choices.Toasts) return;
            var state = StateOf(player);
            lock (state.ToastLock)
            {
                state.Toast = text;
                state.ToastSound = _choices.ToastSounds ? sound ?? "" : "";
                state.ToastAt = DateTime.UtcNow;
                state.ToastId++;
            }
            _bridge.InvalidateLastPush(player);
        };
        AppDomain.CurrentDomain.SetData("localexile.qol.toast", toastHandler);
        mod.Lifetime.Own(new Cleanup(() =>
        {
            if (ReferenceEquals(AppDomain.CurrentDomain.GetData("localexile.qol.toast"), toastHandler))
                AppDomain.CurrentDomain.SetData("localexile.qol.toast", null);
        }));
        GameEvents.Command(id, "qol",
            "/qol deposit | vendor | sort | sorttab | id | idtab | idground | maps | loot | filter | portal | open | recipes | rucksack [deposit|sort|id] [on|off] | autogold [on|off] | autohide [on|off] | autostash [on|off] | prices [on|off] | autoloot [status|mode none|qol|autoloot|范围|速度|类别 开|关|类别 入仓 开|关|alluniques 开|关|filter 开|关|nearby|reset] | status (生活质量；LECE 面板提供相同操作)",
            async (player, args) =>
            {
                string what = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
                if (what == "autoloot")
                {
                    string rest = string.Join(" ", args.Skip(1));
                    Ask(player, rest.Length == 0 ? "autoloot" : "autoloot " + rest);
                    await Task.CompletedTask;
                    return;
                }
                if (what == "rucksack" && args.Length > 1)
                {
                    what = args.Length > 2
                        ? $"rucksack-{args[1].ToLowerInvariant()}-{args[2].ToLowerInvariant()}"
                        : $"rucksack-{args[1].ToLowerInvariant()}";
                }
                else if (what is "prices" or "autogold" or "autohide" or "autostash" && args.Length > 1)
                {
                    what = what + "-" + args[1].ToLowerInvariant();
                }
                Ask(player, what);
                await Task.CompletedTask;
            });
        GameEvents.Command(id, "open",
            "/open [map | <exact item name>] (通过 QoL 激活地图装置中的非异界地图物品)",
            (player, args) => ActivateMapDeviceAsync(player, args), "map");
        GameEvents.Command(id, "openmap",
            "/openmap [<exact item name>] (通过 QoL 激活地图装置中的非异界地图物品)",
            (player, args) => ActivateMapDeviceAsync(player, args));
        try { WriteStackPack(id, mod.Folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { mod.Log($"stack pack / overlay error: {e.Message}"); }
        LoadRequirements(mod);
        mod.Lifetime.Own(new Cleanup(CleanupOnUnload));
        Client.OnRuleset(id, QolNativeBridge.HostRulesetId, (channel, payload) =>
            _bridge.TryHandleRulesetAsync(channel, payload, Ask, (player, st, ch) =>
                _bridge.SendStateIfChangedAsync(st, ch, BuildStateJson(player, st.Prefs?.WantGems ?? false, st.Prefs?.WantCrafts ?? false))));
        GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            _bridge.RemovePlayer(player);
            return Task.CompletedTask;
        });
        mod.Log($"native LECE bridge + chat fallback ready, stacks {_choices.StackSize}, loot mode {NormalizeLootMode(_choices.Loot.Mode)}");
    }

    void MigrateRucksackDepositSetting()
    {
        // Older versions kept this switch under rucksack.deposit. Move an explicit "off" to the new
        // deposit.includeRucksack setting and restore the legacy value so it cannot win on a later reload.
        if (_choices.Rucksack?.Deposit is false)
        {
            var next = _choices with
            {
                Deposit = _choices.Deposit with { IncludeRucksack = false },
                Rucksack = _choices.Rucksack with { Deposit = true },
            };
            _mod.SaveSettings(next);
            _choices = next;
        }
    }

    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    void CleanupOnUnload()
    {
        DisposeRequirements();
        _bridge.Clear();
        _states.Clear();
        _watches.Clear();
    }

    public void Dispose() => CleanupOnUnload();

    void Ask(Player player, string what) => StateOf(player).Asked.Enqueue(what);

    void Tell(Player player, string text)
    {
        var state = StateOf(player);
        state.Message = text;
        state.MessageAt = DateTime.UtcNow;
        _ = Program.PlayerOf(player).Tell("QoL：" + text);
    }

    async Task ActivateMapDeviceAsync(Player player, string[]? args)
    {
        if (typeof(GameEvents).GetMethod("RequestMapDeviceActivation", [typeof(Player), typeof(string[])]) is { } reqOpen)
        {
            if (reqOpen.Invoke(null, [player, args]) is Task<bool> activated && !await activated)
                Tell(player, "地图装置中没有可开启的非异界地图物品");
            return;
        }
        if (AppDomain.CurrentDomain.GetData("localexile.portals.openMap") is Func<Player, Task> openMapAction)
        {
            await openMapAction(player);
            return;
        }
        Tell(player, "开启地图需要服务器支持 /open；请更新并重启服务器");
    }

    async Task Tick(Player player, double now)
    {
        if (!player.HasClient) return;
        var state = StateOf(player);
        state.LastSeen = DateTime.UtcNow;
        state.LastTick = now;
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        if (Interlocked.Read(ref state.PendingGold) > 0 || Volatile.Read(ref state.SawGroundGold) != 0)
            await FlushAutoGold(player, state);
        // The watches run ten times a second at most; the asked actions on every tick.
        var nowUtc = DateTime.UtcNow;
        if (nowUtc >= state.NextWatch)
        {
            state.NextWatch = nowUtc.AddMilliseconds(100);
            if (LootModeOf(player) == "qol" && nowUtc >= state.NextAutoLootSweep
                && (AutoRemoveHiddenOn(player) || AutoStashCurrencyOn(player)))
            {
                double secs = Math.Clamp(_choices.Loot.AutoLootIntervalSeconds, 0.5, 10.0);
                state.NextAutoLootSweep = nowUtc.AddSeconds(secs);
                await SweepAutoLoot(player, state);
            }
            await WatchPrices(player, state);
            await RefillUniques(player);
        }
        if (LootModeOf(player) == "autoloot")
            await TickAutoLoot(player, state);
        if (!state.Busy)
        {
            while (state.Asked.TryDequeue(out string? what))
            {
                state.Busy = true;
                try { await Run(player, state, what); }
                catch (Exception e)
                {
                    _log($"{what} failed: {e}");
                    Tell(player, $"操作失败（{what}）：{e.Message}");
                }
                finally { state.Busy = false; }
            }
        }
        if (_bridge.TryGetState(player, out var bridgeState) && bridgeState.Channel is { } channel)
            await _bridge.SendStateIfChangedAsync(bridgeState, channel,
                BuildStateJson(player, bridgeState.Prefs?.WantGems ?? false, bridgeState.Prefs?.WantCrafts ?? false));
    }

    async Task Run(Player player, PlayerState state, string what)
    {
        int? tabOverride = null;
        int q = what.IndexOf('?');
        if (q >= 0)
        {
            string query = what[(q + 1)..];
            what = what[..q].ToLowerInvariant();
            foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.StartsWith("tab=", StringComparison.OrdinalIgnoreCase) && int.TryParse(part[4..], out int parsed))
                    tabOverride = parsed;
            }
        }
        else
        {
            what = what.ToLowerInvariant();
        }
        if (what == "autoloot" || what.StartsWith("autoloot ", StringComparison.Ordinal))
        {
            await AutoLootCommand(player, state, what.Length > 9 ? what[9..].Split(' ', StringSplitOptions.RemoveEmptyEntries) : []);
            return;
        }
        switch (what)
        {
            case "deposit": await DepositAll(player, tabOverride); break;
            case "vendor": await VendorTab(player, state, tabOverride); break;
            case "sort": await SortInventory(player); break;
            case "sorttab": await SortTab(player, tabOverride); break;
            case "id":
            case "identify":
            case "idinv":
                await IdentifyInventory(player);
                break;
            case "idtab":
            case "identifytab":
                await IdentifyTab(player, tabOverride);
                break;
            case "idground":
            case "idloot":
            case "identifyground":
                await IdentifyGround(player);
                break;
            case "maps": await UpgradeMaps(player); break;
            case "loot": await BringLoot(player); break;
            case "filter":
            {
                var f = Filter(out string why, allowCache: false);
                state.AutoLootSeenId = 0;
                state.NextAutoLootSweep = default;
                Tell(player, f is not null
                    ? $"过滤器已启用：{Path.GetFileName(f.Path)}（{f.BlockCount} 个规则块，正在重新扫描地面物品）"
                    : $"当前没有启用的过滤器：{why}");
                break;
            }
            case "portal": await OpenFreePortal(player, state); break;
            case "open":
            case "openmap":
                await ActivateMapDeviceAsync(player, null);
                break;
            case "recipes":
            case "unlockrecipes":
            case "crafts":
            case "unlock":
                await UnlockAllCraftingRecipes(player);
                break;
            case "autogold":
            {
                bool next = !AutoCollectGoldOn(player);
                _autoGoldOn[player.Character.Name ?? ""] = next;
                if (next) Volatile.Write(ref state.SawGroundGold, 1);
                Tell(player, $"自动拾取金币：{(next ? "开启" : "关闭")}");
                break;
            }
            case "autogold-on":
                _autoGoldOn[player.Character.Name ?? ""] = true;
                Volatile.Write(ref state.SawGroundGold, 1);
                Tell(player, "自动拾取金币：已开启");
                break;
            case "autogold-off":
                _autoGoldOn[player.Character.Name ?? ""] = false;
                Tell(player, "自动拾取金币：已关闭");
                break;
            case "autohide":
            {
                bool next = !AutoRemoveHiddenOn(player);
                _autoRemoveHiddenOn[player.Character.Name ?? ""] = next;
                if (next) { state.AutoLootSeenId = 0; state.NextAutoLootSweep = default; }
                Tell(player, $"自动移除隐藏掉落物：{(next ? "开启" : "关闭")}");
                break;
            }
            case "autohide-on":
                _autoRemoveHiddenOn[player.Character.Name ?? ""] = true;
                state.AutoLootSeenId = 0;
                state.NextAutoLootSweep = default;
                Tell(player, "自动移除隐藏掉落物：已开启");
                break;
            case "autohide-off":
                _autoRemoveHiddenOn[player.Character.Name ?? ""] = false;
                Tell(player, "自动移除隐藏掉落物：已关闭");
                break;
            case "autostash":
            {
                bool next = !AutoStashCurrencyOn(player);
                _autoStashCurrencyOn[player.Character.Name ?? ""] = next;
                if (next) { state.AutoLootSeenId = 0; state.NextAutoLootSweep = default; }
                Tell(player, $"自动存放通货：{(next ? "开启" : "关闭")}");
                break;
            }
            case "autostash-on":
                _autoStashCurrencyOn[player.Character.Name ?? ""] = true;
                state.AutoLootSeenId = 0;
                state.NextAutoLootSweep = default;
                Tell(player, "自动存放通货：已开启");
                break;
            case "autostash-off":
                _autoStashCurrencyOn[player.Character.Name ?? ""] = false;
                Tell(player, "自动存放通货：已关闭");
                break;
            case "rucksack":
            {
                bool next = !(RucksackDepositOn(player) || RucksackSortOn(player));
                string ch = player.Character.Name ?? "";
                _rucksackDepositOn[ch] = next;
                _rucksackSortOn[ch] = next;
                Tell(player, $"背包存放与整理：{(next ? "开启" : "关闭")}");
                break;
            }
            case "rucksack-on":
            {
                string ch = player.Character.Name ?? "";
                _rucksackDepositOn[ch] = true;
                _rucksackSortOn[ch] = true;
                Tell(player, "背包存放与整理：已开启");
                break;
            }
            case "rucksack-off":
            {
                string ch = player.Character.Name ?? "";
                _rucksackDepositOn[ch] = false;
                _rucksackSortOn[ch] = false;
                Tell(player, "背包存放与整理：已关闭");
                break;
            }
            case "rucksack-deposit":
            {
                bool next = !RucksackDepositOn(player);
                _rucksackDepositOn[player.Character.Name ?? ""] = next;
                Tell(player, $"背包存放：{(next ? "开启" : "关闭")}");
                break;
            }
            case "rucksack-deposit-on":
                _rucksackDepositOn[player.Character.Name ?? ""] = true;
                Tell(player, "背包存放：已开启");
                break;
            case "rucksack-deposit-off":
                _rucksackDepositOn[player.Character.Name ?? ""] = false;
                Tell(player, "背包存放：已关闭");
                break;
            case "rucksack-sort":
            {
                bool next = !RucksackSortOn(player);
                _rucksackSortOn[player.Character.Name ?? ""] = next;
                Tell(player, $"背包整理：{(next ? "开启" : "关闭")}");
                break;
            }
            case "rucksack-sort-on":
                _rucksackSortOn[player.Character.Name ?? ""] = true;
                Tell(player, "背包整理：已开启");
                break;
            case "rucksack-sort-off":
                _rucksackSortOn[player.Character.Name ?? ""] = false;
                Tell(player, "背包整理：已关闭");
                break;
            case "rucksack-id":
            {
                bool next = !RucksackIdentifyOn(player);
                _rucksackIdentifyOn[player.Character.Name ?? ""] = next;
                Tell(player, $"背包鉴定：{(next ? "开启" : "关闭")}");
                break;
            }
            case "rucksack-id-on":
                _rucksackIdentifyOn[player.Character.Name ?? ""] = true;
                Tell(player, "背包鉴定：已开启");
                break;
            case "rucksack-id-off":
                _rucksackIdentifyOn[player.Character.Name ?? ""] = false;
                Tell(player, "背包鉴定：已关闭");
                break;
            case "prices": SetPrices(player, state, !state.Prices); Tell(player, $"价格弹窗：{(state.Prices ? "开启" : "关闭")}"); break;
            case "prices-on": SetPrices(player, state, true); Tell(player, "价格弹窗：已开启"); break;
            case "prices-off": SetPrices(player, state, false); Tell(player, "价格弹窗：已关闭"); break;
            case "status":
            {
                var activeFilter = Filter(out string filterWhy, allowCache: false);
                string filterInfo = activeFilter is not null ? Path.GetFileName(activeFilter.Path) : $"无（{filterWhy}）";
                Tell(player, $"仓库：{(player.StashOpen ? "已打开" : "已关闭")}；价格弹窗：{(state.Prices ? "开启" : "关闭")}；" +
                    $"拾取模式：{LootModeName(LootModeOf(player))}；Autoloot 设置：{AutoLootSummary(player, AutoLootProfileOf(player))}；" +
                    $"QoL 自动拾取金币：{(AutoCollectGoldOn(player) ? "开启" : "关闭")}；" +
                    $"自动移除隐藏掉落物：{(AutoRemoveHiddenOn(player) ? "开启" : "关闭")}；" +
                    $"自动存放通货：{(AutoStashCurrencyOn(player) ? "开启" : "关闭")}（仅处理过滤器显示的物品={_choices.Loot.AutoStashFilterOnly}）；" +
                    $"背包（鉴定：{(RucksackIdentifyOn(player) ? "开启" : "关闭")}，存放：{(RucksackDepositOn(player) ? "开启" : "关闭")}，整理：{(RucksackSortOn(player) ? "开启" : "关闭")}）；" +
                    $"过滤器：{filterInfo}；LECE：{(_bridge.TryGetState(player, out _) ? "已连接" : "未连接")}");
                break;
            }
            case var hc when hc.StartsWith("hc:", StringComparison.Ordinal):
                // A Harvest craft from the LECE Harvest panel, run by the harvestcrafts mod as /hc would.
                if (AppDomain.CurrentDomain.GetData("localexile.harvest.run") is Func<Player, string[], Task> craft)
                    await craft(player, hc[3..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                else Tell(player, "harvestcrafts 模组未加载");
                break;
            default: Tell(player, $"未知操作“{what}”"); break;
        }
    }

    string BuildStateJson(Player player, bool wantGems, bool wantCrafts)
    {
        var state = StateOf(player);
        string tabType = "";
        if (player.StashOpen && !player.TradeStashOpen && !player.GuildStashOpen && player.Shop is null && player.Sale is null)
        {
            try
            {
                var stash = Game.PersonalStashOf(player);
                tabType = stash.TypeOf(stash.LastTab);
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
        }
        bool fresh = DateTime.UtcNow - state.MessageAt < TimeSpan.FromSeconds(6);
        bool toastFresh = DateTime.UtcNow - state.ToastAt < TimeSpan.FromSeconds(Math.Max(1, _choices.ToastSeconds));
        // The Harvest panel: the station holds an item (harvestcrafts), and the crafts once the panel asks (wantCrafts).
        bool station = _choices.HarvestPanel && AppDomain.CurrentDomain.GetData("localexile.harvest.station") is Func<Player, bool> atStation && atStation(player);
        string crafts = station && wantCrafts && AppDomain.CurrentDomain.GetData("localexile.harvest.crafts") is string[] menu
            ? string.Join("\n", menu) : "";
        // The gem panel's text, only while it is open (wantGems): Exciting Items' alternate quality gems.
        string gems = "";
        if (wantGems)
            gems = AppDomain.CurrentDomain.GetData("localexile.altgems") is Func<Player, string[]> altGems
                ? (altGems(player) is { Length: > 0 } lines ? string.Join("\n", lines) : "物品栏或插槽中没有异质宝石。")
                : "未加载惊喜装备（含其遗产恢复部分），因此无法显示异质宝石。";
        // Non-Atlas Map Device item ready to open via /open (e.g. invitation, Black Barya, Reliquary Key in scarab slots).
        string openMap = typeof(GameEvents).GetMethod("ResolveMapDeviceOpenableLabel", [typeof(Player)]) is { } resolveLabel
            ? resolveLabel.Invoke(null, [player]) as string ?? ""
            : AppDomain.CurrentDomain.GetData("localexile.portals.openMapReady") is Func<Player, string?> openReady
                ? openReady(player) ?? "" : "";

        var kb = _choices.Keybinds ?? new KeybindChoices();
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteBoolean("connected", true);
            w.WriteBoolean("prices", state.Prices);
            w.WriteBoolean("freePortalKey", _choices.FreePortalKey);
            w.WriteBoolean("collapseTabList", (_choices.StashOpen ?? new()).CollapseTabList);
            w.WriteString("tabType", tabType);
            w.WriteBoolean("vendorArmed", DateTime.UtcNow < state.VendorArmedUntil);
            w.WriteString("message", fresh ? state.Message : "");
            w.WriteString("toast", toastFresh ? state.Toast : "");
            w.WriteString("toastSound", toastFresh ? state.ToastSound : "");
            w.WriteNumber("toastId", state.ToastId);
            w.WriteString("gems", gems);
            w.WriteBoolean("harvest", station);
            w.WriteString("crafts", crafts);
            w.WriteString("openMap", openMap);
            w.WriteStartObject("keybinds");
            w.WriteString("identifyground", (kb.IdentifyGround ?? "F4").Trim());
            w.WriteString("loot", (kb.Loot ?? "F5").Trim());
            w.WriteString("sort", (kb.Sort ?? "F6").Trim());
            w.WriteString("deposit", (kb.Deposit ?? "F7").Trim());
            w.WriteString("prices", (kb.Prices ?? "F11").Trim());
            w.WriteString("hide", (kb.Hide ?? "F9").Trim());
            w.WriteString("gems", (kb.Gems ?? "F10").Trim());
            w.WriteString("identify", (kb.Identify ?? "").Trim());
            w.WriteString("identifytab", (kb.IdentifyTab ?? "").Trim());
            w.WriteString("sorttab", (kb.SortTab ?? "").Trim());
            w.WriteString("vendor", (kb.Vendor ?? "").Trim());
            w.WriteString("maps", (kb.Maps ?? "").Trim());
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
