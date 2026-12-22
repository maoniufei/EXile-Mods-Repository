using System.Globalization;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

public sealed partial class QolMod
{
    // Autoloot is deliberately a second, opt-in pickup engine.  Only Loot.Mode chooses which engine runs;
    // neither engine reads the other's switches.
    enum AutoLootCategory
    {
        MagicEquipment, RareEquipment, UniqueEquipment, Flasks, Gems, Currency, Maps, Cards, Fragments, Others, Gold,
        BountyTreasure,
    }

    static readonly HashSet<string> AutoLootCurrencyClasses = new(StringComparer.Ordinal)
    {
        "StackableCurrency", "Currency", "CursedDucat", "DelveStackableSocketableCurrency",
        "DelveSocketableCurrency", "IncubatorStackable", "Incubator", "ExpeditionCurrency", "TaintedCurrency",
    };
    static readonly HashSet<string> AutoLootFragmentClasses = new(StringComparer.Ordinal)
    {
        "MapFragment", "MiscMapItem", "Breachstone", "UniqueFragment", "VaultKey",
    };

    readonly object _autoLootGate = new();
    readonly Dictionary<string, AutoLootChoices> _autoLootProfiles = new(StringComparer.Ordinal);
    string _autoLootProfilesFile = "";
    static readonly JsonSerializerOptions AutoLootJson = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    static string NormalizeLootMode(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "none" or "off" or "无" or "关闭" => "none",
        "autoloot" or "auto" or "走进" or "走近" => "autoloot",
        _ => "qol",
    };

    string LootModeOf(Player player) => NormalizeLootMode(_choices.Loot.Mode);

    static string LootModeName(string mode) => mode switch
    {
        "none" => "无",
        "autoloot" => "Autoloot 拾取",
        _ => "QoL 拾取",
    };

    static string AutoLootKey(Player player) => string.Join("|", new[]
        {
            player.Character.Account ?? "", player.Character.League ?? "Standard", Program.CharacterName(player),
        }.Select(Uri.EscapeDataString));

    AutoLootChoices AutoLootProfileOf(Player player)
    {
        lock (_autoLootGate)
            if (_autoLootProfiles.TryGetValue(AutoLootKey(player), out var profile)) return profile;
        return _choices.Loot.AutoLoot ?? new AutoLootChoices();
    }

    void LoadAutoLootProfiles()
    {
        _autoLootProfilesFile = Path.GetFullPath(Path.Combine("data", "moddata", "qol", "autoloot.json"));
        if (!File.Exists(_autoLootProfilesFile)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, AutoLootChoices>>(
                File.ReadAllText(_autoLootProfilesFile), AutoLootJson);
            if (saved is null) return;
            lock (_autoLootGate)
                foreach (var (key, profile) in saved) _autoLootProfiles[key] = profile;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            _log($"autoloot profiles not read: {e.Message}");
        }
    }

    void SaveAutoLootProfiles()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_autoLootProfilesFile)!);
            string json;
            lock (_autoLootGate) json = JsonSerializer.Serialize(_autoLootProfiles, AutoLootJson);
            string temporary = _autoLootProfilesFile + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, _autoLootProfilesFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"autoloot profiles not saved: {e.Message}");
        }
    }

    void SetAutoLootProfile(Player player, AutoLootChoices profile)
    {
        lock (_autoLootGate) _autoLootProfiles[AutoLootKey(player)] = profile;
        SaveAutoLootProfiles();
    }

    static bool AutoLootSelected(AutoLootCategory category, AutoLootChoices profile) => category switch
    {
        AutoLootCategory.MagicEquipment => profile.MagicEquipment,
        AutoLootCategory.RareEquipment => profile.RareEquipment,
        AutoLootCategory.UniqueEquipment => profile.UniqueEquipment,
        AutoLootCategory.Flasks => profile.Flasks,
        AutoLootCategory.Gems => profile.Gems,
        AutoLootCategory.Currency => profile.Currency,
        AutoLootCategory.Maps => profile.Maps,
        AutoLootCategory.Cards => profile.Cards,
        AutoLootCategory.Fragments => profile.Fragments,
        AutoLootCategory.Others => profile.Others,
        AutoLootCategory.Gold => profile.Gold,
        AutoLootCategory.BountyTreasure => profile.BountyTreasure,
        _ => false,
    };

    // Gold has no "keep in the inventory" mode: a picked pile always becomes stash gold.
    static bool AutoLootStashes(AutoLootCategory category, AutoLootChoices profile) => category switch
    {
        AutoLootCategory.MagicEquipment => profile.MagicEquipmentStash,
        AutoLootCategory.RareEquipment => profile.RareEquipmentStash,
        AutoLootCategory.UniqueEquipment => profile.UniqueEquipmentStash,
        AutoLootCategory.Flasks => profile.FlasksStash,
        AutoLootCategory.Gems => profile.GemsStash,
        AutoLootCategory.Currency => profile.CurrencyStash,
        AutoLootCategory.Maps => profile.MapsStash,
        AutoLootCategory.Cards => profile.CardsStash,
        AutoLootCategory.Fragments => profile.FragmentsStash,
        AutoLootCategory.Others => profile.OthersStash,
        AutoLootCategory.Gold => true,
        AutoLootCategory.BountyTreasure => false,
        _ => true,
    };

    static string AutoLootCategoryName(AutoLootCategory category) => category switch
    {
        AutoLootCategory.MagicEquipment => "魔法装备",
        AutoLootCategory.RareEquipment => "稀有装备",
        AutoLootCategory.UniqueEquipment => "传奇装备",
        AutoLootCategory.Flasks => "药剂",
        AutoLootCategory.Gems => "技能宝石",
        AutoLootCategory.Currency => "通货",
        AutoLootCategory.Maps => "地图",
        AutoLootCategory.Cards => "命运卡",
        AutoLootCategory.Fragments => "碎片",
        AutoLootCategory.Gold => "金币",
        AutoLootCategory.BountyTreasure => "赏金宝藏",
        _ => "其他",
    };

    static AutoLootCategory? AutoLootCategoryOf(ItemCatalog.BaseType type, Item item)
    {
        if (type.Quest is not null || type.Class == "QuestItem" || item.Components.Contains("Quest")) return null;
        if (type.Class == ItemDrops.GoldClass) return AutoLootCategory.Gold;
        // Heist targets / bounty treasures are non-stackable rewards that belong in the backpack, never the stash.
        if (type.Class == "HeistObjective") return AutoLootCategory.BountyTreasure;
        if (AutoLootCurrencyClasses.Contains(type.Class)) return AutoLootCategory.Currency;
        if (AutoLootFragmentClasses.Contains(type.Class)) return AutoLootCategory.Fragments;
        if (type.Class.EndsWith("Flask", StringComparison.Ordinal) || type.Class == "Tincture")
            return AutoLootCategory.Flasks;
        if (type.Class.EndsWith("Gem", StringComparison.Ordinal) || type.Components.Contains("SkillGem"))
            return AutoLootCategory.Gems;
        if (type.Class == "DivinationCard") return AutoLootCategory.Cards;
        if (type.Class is "Map" or "MapKey" or "ExpeditionLogbook" or "LabyrinthMapItem")
            return AutoLootCategory.Maps;
        if (type.MaxStack > 1) return AutoLootCategory.Others;
        return item.Rarity switch
        {
            ItemRarity.Magic => AutoLootCategory.MagicEquipment,
            ItemRarity.Rare => AutoLootCategory.RareEquipment,
            ItemRarity.Unique => AutoLootCategory.UniqueEquipment,
            _ => null,
        };
    }

    static bool AutoLootAllows(AutoLootCategory category, AutoLootChoices profile, Item item) =>
        AutoLootSelected(category, profile)
        || (profile.AllUniques && item.Rarity == ItemRarity.Unique && category != AutoLootCategory.Gold);

    string AutoLootSummary(Player player, AutoLootChoices p) =>
        $"半径 {Math.Clamp(p.Range, 5, 100)}，速度 {Math.Clamp(p.Speed, 0.5, 10).ToString("0.##", CultureInfo.InvariantCulture)}；"
        + "开启：" + string.Join("、", Enum.GetValues<AutoLootCategory>().Where(c =>
        {
            return AutoLootSelected(c, p);
        }).Select(c => $"{AutoLootCategoryName(c)}={(AutoLootStashes(c, p) ? "入仓" : "留背包")}"))
        + (p.AllUniques ? "；所有传奇=开" : "");

    static bool AutoLootActive(Player player) =>
        !player.Closed && !player.LeavingArea && !player.Paused && player.PlayerLife > 0
        && !Game.HardcoreProgressBlocked(player) && GameEvents.AllowsLoot(player)
        && Program.ModulesFor(player).Contains("Game");

    async Task TickAutoLoot(Player player, PlayerState state)
    {
        if (!AutoLootActive(player)) return;
        var ground = player.Instance.Ground;
        if (!ReferenceEquals(state.AutoLootGround, ground))
        {
            state.AutoLootGround = ground;
            state.NextAutoPickupAt = default;
            state.AutoLootRefused.Clear();
            state.LastAutoLootFilterWarning = "";
        }
        var now = DateTime.UtcNow;
        if (now < state.NextAutoPickupAt) return;
        var profile = AutoLootProfileOf(player);
        double interval = 1.0 / (Math.Clamp(profile.Speed, 0.5, 10) * 5);
        bool took = await TakeOneAutoLoot(player, state, profile);
        state.NextAutoPickupAt = now.AddSeconds(took ? interval : Math.Min(Math.Max(interval, 0.05), 0.25));
    }

    bool AutoLootShown(Player player, PlayerState state, ItemCatalog.BaseType type, Item item)
    {
        var filter = Filter(out string why, allowCache: true);
        if (filter is null)
        {
            if (!string.Equals(state.LastAutoLootFilterWarning, why, StringComparison.Ordinal))
            {
                state.LastAutoLootFilterWarning = why;
                _log($"autoloot: filter not loaded ({why})");
                Tell(player, $"Autoloot 需要物品过滤器，但尚未加载（{why}）；可关闭 Autoloot 的“遵守过滤器”设置");
            }
            return false;
        }
        state.LastAutoLootFilterWarning = "";
        var stash = Game.StashOf(player);
        int mapTier = type.Class is "Map" or "MapKey" ? (MapTier(stash, type.Hash) ?? 0) : 0;
        return filter.Shows(FactsOf(player, type, item, AreaLevelOf(player), mapTier));
    }

    async Task<bool> TakeOneAutoLoot(Player player, PlayerState state, AutoLootChoices profile)
    {
        var ground = player.Instance.Ground;
        var catalog = Game.ItemsFor(player);
        var pos = player.Walk.Position(player.Clock.Elapsed.TotalSeconds);
        bool hasPeers = HasPeers(player);
        int range = Math.Clamp(profile.Range, 5, 100);
        foreach (var (id, drop) in ground.Within(pos.X, pos.Y, range, _ => true))
        {
            if (drop.PlayerDropped || IsContraband(drop.Item)) continue;
            if (catalog.ByHash(drop.Item.TypeHash) is not { } type) continue;
            var category = AutoLootCategoryOf(type, drop.Item);
            if (category is not { } cat || !AutoLootAllows(cat, profile, drop.Item)) continue;
            if (!CanAutoTake(ground, player, id, hasPeers)) continue;
            if (profile.RespectFilter && !AutoLootShown(player, state, type, drop.Item)) continue;
            if (await TakeAutoLoot(player, state, id, drop, type, cat, profile)) return true;
        }
        return false;
    }

    void AutoLootRefuse(PlayerState state, uint id, string name, string why)
    {
        if (state.AutoLootRefused.Add(id))
            _log($"autoloot: {name} stays on the ground: {why}");
    }

    async Task<bool> TakeAutoLoot(Player player, PlayerState state, uint id, WorldItemObject ground,
        ItemCatalog.BaseType type, AutoLootCategory category, AutoLootChoices profile)
    {
        if (category == AutoLootCategory.Gold)
        {
            if (Game.TakeGroundStack(player, id, ground) is not { } pickup)
            {
                AutoLootRefuse(state, id, type.Name, "the native gold pickup refused it");
                return false;
            }
            await Game.SendPickup(player, id, pickup);
            return true;
        }
        return AutoLootStashes(category, profile)
            ? await TakeAutoLootIntoStash(player, state, id, ground, type)
            : await TakeAutoLootIntoInventory(player, state, id, ground, type);
    }

    async Task<bool> TakeAutoLootIntoStash(Player player, PlayerState state, uint id, WorldItemObject ground,
        ItemCatalog.BaseType type)
    {
        var groundState = player.Instance.Ground;
        var origin = groundState.Origin(id);
        var allocation = groundState.AllocationOf(id);
        var current = groundState.Get(id);
        if (current is null || !ReferenceEquals(current, ground)) return false;
        var item = ground.Item;

        // QoL's optional Expanded Currencies integration receives the item itself and is allowed to refuse it.
        if (AppDomain.CurrentDomain.GetData("localexile.expandedcurrencies.tryDepositItem") is Func<Player, Item, Task<bool>> expanded
            && groundState.Take(id, ground) is not null)
        {
            bool deposited = false;
            try { deposited = await expanded(player, item); }
            catch (Exception e) { _log($"autoloot expandedcurrencies: {e.Message}"); }
            if (deposited)
            {
                await Game.SendWorldRemoval(player, id, $"qol: autoloot expanded currency 0x{id:x}");
                await NotifyAutoStashedPrices(player, state,
                    [(type, Math.Max(1, (int)item.StackSize), ground.GridX, ground.GridY)]);
                return true;
            }
            groundState.Restore(id, ground, origin.By, origin.Shared, allocation);
        }

        var stash = Game.PersonalStashOf(player);
        var shapeOf = Game.ShapeOf;
        int? tab = stash.FindAffinityTab(item, shapeOf);
        if (tab is null)
            for (int t = 0; t < stash.Count; t++)
                if (stash.CellFor(t, item, shapeOf) is not null) { tab = t; break; }
        if (tab is not { } into)
        {
            AutoLootRefuse(state, id, type.Name, "no tab holds it or has a free cell");
            return false;
        }
        into = stash.UniqueDestination(into, item);
        if (into < 0)
        {
            AutoLootRefuse(state, id, type.Name, "the unique tab has no collection slot for it");
            return false;
        }
        into = stash.MapDestination(into, item, shapeOf);
        if (into < 0)
        {
            AutoLootRefuse(state, id, type.Name, "the map tab has no page for it");
            return false;
        }
        if (groundState.Take(id, ground) is null) return false;
        AccountStash.Stacking? stacked;
        try
        {
            stacked = stash.AddStacked(into, item, shapeOf, out string why);
            if (stacked is null) AutoLootRefuse(state, id, type.Name, why.Length > 0 ? why : "the tab refused it");
        }
        catch (Exception e)
        {
            groundState.Restore(id, ground, origin.By, origin.Shared, allocation);
            AutoLootRefuse(state, id, type.Name, $"saving it failed: {e.Message}");
            throw;
        }
        if (stacked is null)
        {
            groundState.Restore(id, ground, origin.By, origin.Shared, allocation);
            return false;
        }
        int moved = Math.Max(1, (int)item.StackSize) - stacked.Left;
        if (stacked.Left > 0)
        {
            var rest = ground with { Item = item with { StackSize = (ushort)stacked.Left } };
            uint restId = groundState.Redrop(rest, origin.By, origin.Shared, allocation);
            await Game.SendGroundItem(player, restId, rest,
                $"qol autoloot: the rest of {type.Name} (x{stacked.Left}) stays at ({ground.GridX}, {ground.GridY})",
                justDropped: false);
        }
        await Game.SendWorldRemoval(player, id, $"qol: autoloot removed world item 0x{id:x} ({type.Name})");
        if (stacked.Any)
        {
            var changed = stacked.Changed.Concat(stacked.Added).ToList();
            await Game.SendTabChange(player, stash, into,
                [.. stacked.Changed.Select(c => c.Id)], changed,
                $"qol: autoloot {type.Name} x{moved} into stash tab {into}");
        }
        await NotifyAutoStashedPrices(player, state, [(type, moved, ground.GridX, ground.GridY)]);
        return true;
    }

    async Task<bool> TakeAutoLootIntoInventory(Player player, PlayerState state, uint id, WorldItemObject ground,
        ItemCatalog.BaseType type)
    {
        var items = Game.ItemsOf(player);
        var shape = Game.ShapeOf(ground.Item) ?? new PlayerInventories.Shape(1, 1, "");
        if (shape.MaxStack > 1)
        {
            if (Game.TakeGroundStack(player, id, ground) is not { } pickup)
            {
                AutoLootRefuse(state, id, type.Name, "no room for the stack in the inventory");
                return false;
            }
            await Game.SendPickup(player, id, pickup);
            return true;
        }
        if (shape.Width <= 0 || shape.Height <= 0) return false;
        if (items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, Game.ShapeOf) is not { } cell)
        {
            AutoLootRefuse(state, id, type.Name, "no room in the main inventory");
            return false;
        }
        var groundState = player.Instance.Ground;
        var origin = groundState.Origin(id);
        var allocation = groundState.AllocationOf(id);
        if (groundState.Take(id, ground) is null) return false;
        InventoryItem placed;
        try
        {
            placed = items.Put(PlayerInventories.MainInventory,
                new InventoryItem(items.NewItemId(), cell.X, cell.Y, ground.Item));
        }
        catch (Exception e)
        {
            groundState.Restore(id, ground, origin.By, origin.Shared, allocation);
            AutoLootRefuse(state, id, type.Name, $"saving it failed: {e.Message}");
            throw;
        }
        await Game.SendWorldRemoval(player, id, $"qol: autoloot picked {type.Name} into the inventory 0x{id:x}");
        await Program.Send(player,
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                items.NextRevision(PlayerInventories.MainInventory), [], [placed]),
            $"qol autoloot: inventory 1 got {type.Name} (picked up, kept in the inventory)");
        return true;
    }

    static AutoLootCategory? AutoLootCategoryNamed(string word) => word switch
    {
        "magic" or "magics" or "魔法" => AutoLootCategory.MagicEquipment,
        "rare" or "rares" or "稀有" => AutoLootCategory.RareEquipment,
        "unique" or "uniques" or "传奇" => AutoLootCategory.UniqueEquipment,
        "flask" or "flasks" or "药剂" => AutoLootCategory.Flasks,
        "gem" or "gems" or "宝石" or "技能宝石" => AutoLootCategory.Gems,
        "currency" or "通货" => AutoLootCategory.Currency,
        "map" or "maps" or "地图" => AutoLootCategory.Maps,
        "card" or "cards" or "命运卡" => AutoLootCategory.Cards,
        "fragment" or "fragments" or "碎片" => AutoLootCategory.Fragments,
        "other" or "others" or "其他" => AutoLootCategory.Others,
        "gold" or "金币" => AutoLootCategory.Gold,
        "bounty" or "bountytreasure" or "赏金宝藏" or "赏金目标" => AutoLootCategory.BountyTreasure,
        _ => null,
    };

    static AutoLootChoices SwitchAutoLoot(AutoLootCategory category, AutoLootChoices p, bool on) => category switch
    {
        AutoLootCategory.MagicEquipment => p with { MagicEquipment = on },
        AutoLootCategory.RareEquipment => p with { RareEquipment = on },
        AutoLootCategory.UniqueEquipment => p with { UniqueEquipment = on },
        AutoLootCategory.Flasks => p with { Flasks = on },
        AutoLootCategory.Gems => p with { Gems = on },
        AutoLootCategory.Currency => p with { Currency = on },
        AutoLootCategory.Maps => p with { Maps = on },
        AutoLootCategory.Cards => p with { Cards = on },
        AutoLootCategory.Fragments => p with { Fragments = on },
        AutoLootCategory.Gold => p with { Gold = on },
        AutoLootCategory.BountyTreasure => p with { BountyTreasure = on },
        _ => p with { Others = on },
    };

    static AutoLootChoices SwitchAutoLootStash(AutoLootCategory category, AutoLootChoices p, bool on) => category switch
    {
        AutoLootCategory.MagicEquipment => p with { MagicEquipmentStash = on },
        AutoLootCategory.RareEquipment => p with { RareEquipmentStash = on },
        AutoLootCategory.UniqueEquipment => p with { UniqueEquipmentStash = on },
        AutoLootCategory.Flasks => p with { FlasksStash = on },
        AutoLootCategory.Gems => p with { GemsStash = on },
        AutoLootCategory.Currency => p with { CurrencyStash = on },
        AutoLootCategory.Maps => p with { MapsStash = on },
        AutoLootCategory.Cards => p with { CardsStash = on },
        AutoLootCategory.Fragments => p with { FragmentsStash = on },
        AutoLootCategory.Gold => p,
        AutoLootCategory.BountyTreasure => p,
        _ => p with { OthersStash = on },
    };

    static bool AutoLootWordOn(string word) => word is "on" or "开" or "true" or "1";
    static bool AutoLootWordOff(string word) => word is "off" or "关" or "false" or "0";

    void SetLootMode(string mode)
    {
        string normalized = NormalizeLootMode(mode);
        var next = _choices with { Loot = _choices.Loot with { Mode = normalized } };
        _mod.SaveSettings(next);
        _choices = next;
    }

    async Task AutoLootCommand(Player player, PlayerState state, string[] args)
    {
        string action = args.Length == 0 ? "status" : args[0];
        if (action is "status" or "状态")
        {
            var p = AutoLootProfileOf(player);
            await Program.PlayerOf(player).Tell(
                $"QoL：拾取模式：{LootModeName(LootModeOf(player))}；Autoloot：{AutoLootSummary(player, p)}；"
                + $"遵守过滤器={(p.RespectFilter ? "开" : "关")}；所有传奇={(p.AllUniques ? "开" : "关")}");
            return;
        }
        if (action is "mode" or "模式" or "on" or "off")
        {
            string mode = action switch
            {
                "on" => "autoloot",
                "off" => "none",
                _ when args.Length > 1 => args[1],
                _ => "status",
            };
            if (mode == "status")
            {
                await AutoLootCommand(player, state, ["status"]);
                return;
            }
            SetLootMode(mode);
            Tell(player, $"拾取模式：{LootModeName(LootModeOf(player))}");
            return;
        }
        var profile = AutoLootProfileOf(player);
        if (action is "reset" or "重置")
        {
            lock (_autoLootGate) _autoLootProfiles.Remove(AutoLootKey(player));
            SaveAutoLootProfiles();
            Tell(player, "Autoloot 角色配置已重置，跟随 QoL 设置中的默认值");
            return;
        }
        if (action is "nearby" or "附近")
        {
            var catalog = Game.ItemsFor(player);
            var pos = player.Walk.Position(player.Clock.Elapsed.TotalSeconds);
            var lines = new List<string>();
            foreach (var (id, drop) in player.Instance.Ground.Within(pos.X, pos.Y, Math.Clamp(profile.Range, 5, 100), _ => true))
            {
                if (lines.Count >= 12) break;
                if (catalog.ByHash(drop.Item.TypeHash) is not { } type) continue;
                var category = AutoLootCategoryOf(type, drop.Item);
                lines.Add($"{type.Name} x{drop.Item.StackSize}："
                    + (category is { } c
                        ? $"{AutoLootCategoryName(c)}{(AutoLootAllows(c, profile, drop.Item) ? "" : " [关]")}"
                        : "永不拾取"));
            }
            Tell(player, lines.Count == 0 ? "附近没有物品" : string.Join("\n", lines));
            return;
        }
        bool changed = false;
        if ((action is "range" or "半径") && args.Length == 2
            && int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int range)
            && range is >= 5 and <= 100)
        {
            profile = profile with { Range = range };
            changed = true;
        }
        else if ((action is "speed" or "速度") && args.Length == 2
            && double.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double speed)
            && speed is >= 0.5 and <= 10)
        {
            profile = profile with { Speed = speed };
            changed = true;
        }
        else if ((action is "alluniques" or "所有传奇") && args.Length == 2
            && (AutoLootWordOn(args[1]) || AutoLootWordOff(args[1])))
        {
            profile = profile with { AllUniques = AutoLootWordOn(args[1]) };
            changed = true;
        }
        else if ((action is "filter" or "过滤器") && args.Length == 2
            && (AutoLootWordOn(args[1]) || AutoLootWordOff(args[1])))
        {
            profile = profile with { RespectFilter = AutoLootWordOn(args[1]) };
            changed = true;
        }
        else if (AutoLootCategoryNamed(action) is { } named
            && (args.Length is 2 or 3))
        {
            if (args.Length == 2 && (AutoLootWordOn(args[1]) || AutoLootWordOff(args[1])))
            {
                profile = SwitchAutoLoot(named, profile, AutoLootWordOn(args[1]));
                changed = true;
            }
            else if (args.Length == 3 && (args[1] is "stash" or "入仓" or "pick" or "拾取")
                && (AutoLootWordOn(args[2]) || AutoLootWordOff(args[2])))
            {
                if (named == AutoLootCategory.BountyTreasure && (args[1] is "stash" or "入仓"))
                {
                    Tell(player, "赏金宝藏固定只拾取并留在主背包，不入仓");
                    return;
                }
                profile = args[1] is "stash" or "入仓"
                    ? SwitchAutoLootStash(named, profile, AutoLootWordOn(args[2]))
                    : SwitchAutoLoot(named, profile, AutoLootWordOn(args[2]));
                changed = true;
            }
        }
        if (!changed)
        {
            Tell(player, "用法：/qol autoloot [status|mode none|qol|autoloot|on|off|范围 5-100|速度 0.5-10|"
                + "类别 开|关|类别 入仓 开|关|alluniques 开|关|filter 开|关|nearby|reset]");
            return;
        }
        SetAutoLootProfile(player, profile);
        Tell(player, $"Autoloot 已单独保存（{LootModeName(LootModeOf(player))}）：{AutoLootSummary(player, profile)}");
    }
}
