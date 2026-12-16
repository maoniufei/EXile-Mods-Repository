using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using LocalExile.AtlasExpansion;

/// <summary>
/// Atlas Tree Expansion server mod: manages per-preset (I / II / III) expansion node allocations sharing the player's
/// real Atlas Passive Points, refunds with Atlas Respec Points / Orbs of Unmaking, syncs live with
/// <c>atlasexpansion.Client.dll</c> via <c>0x02c9</c>/<c>0x02ca</c> GatewayBus, and exposes
/// <see cref="AtlasExpansionApi"/> so any future mod can add its own outward radial branch.
/// </summary>
public sealed class AtlasExpansionMod : IMod, IDisposable
{
    const string SaveKey = "atlasexpansion.v1";

    internal sealed record KeybindChoices(string Toggle = "Ctrl+Shift+G");

    internal sealed record Choices(
        int CrucibleBaseSpawnChance = 20,
        int ExcitingKeystoneCost = 10,
        int ExcitingModChancePerNode = 18,
        int ExcitingMaxNodesPerTree = 2,
        KeybindChoices? Keybinds = null);

    sealed record SavedExpansion(List<List<string>> Presets);

    Choices _choices = new();
    Action<string> _log = _ => { };
    CrucibleBranch? _crucible;
    IDisposable? _crucibleReg;

    public void Dispose()
    {
        _crucibleReg?.Dispose();
        _crucibleReg = null;
    }

    public void Load(IModContext mod)
    {
        _log = mod.Log;
        _choices = mod.Settings<Choices>();
        string id = mod.Manifest.Id;

        AtlasExpansionApi.ResetRegistry();
        AtlasExpansionApi.AllocatedReader = GetAllocatedSet;
        AtlasExpansionApi.AllocatedByCharacterReader = GetAllocatedSetForCharacter;
        AtlasExpansionApi.ModLoadedChecker = modId => GameEventOwners.Count(modId) > 0;

        // Register built-in Crucible branch (and its 10-point Exciting Items keystone when excitingitems is loaded).
        _crucibleReg?.Dispose();
        _crucible = new CrucibleBranch(_choices, _log);
        _crucibleReg = _crucible.Register(id);

        // Deduct allocated Atlas Expansion points from the shared Atlas Passive Point budget per preset!
        GameEvents.AtlasExtraPointsSpent.Add(id, (player, preset) => SpentPoints(player, preset));

        // Keep client expansion UI synced whenever preset, points, or allocations change.
        GameEvents.AtlasPresetChanged.Add(id, (player, _) =>
        {
            if (AtlasExpansionBus.HasClientPlugin(player))
                Task.Run(() => PushStateAsync(player));
        });
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (AtlasExpansionBus.HasClientPlugin(player))
                await PushStateAsync(player);
        });
        GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            AtlasExpansionBus.Remove(player);
            return Task.CompletedTask;
        });

        // NativeMods GatewayBus (0x02ca -> 0x02c9, HostRulesetId = 0xA0, channel "atlasexpansion").
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, (player, bytes) =>
            AtlasExpansionBus.TryHandleRulesetActionAsync(
                player, bytes,
                PushStateAsync,
                AllocateFromClientAsync,
                RefundFromClientAsync,
                RefundAllFromClientAsync));

        // Full chat fallback + debug command (/atlasexp).
        GameEvents.Command(id, "atlasexp",
            "/atlasexp (status) | /atlasexp list | /atlasexp alloc <nodeId> | /atlasexp refund <nodeId> | /atlasexp reset",
            HandleChatCommandAsync);

        _log($"Atlas Tree Expansion loaded ({AtlasExpansionApi.Branches.Count} branch(es), " +
             $"{AtlasExpansionApi.AllNodes.Count - 1} passive node(s); optional mods checked dynamically)");
    }

    // ---- Persistence (AccountStash, 3 presets matching vanilla Atlas presets I / II / III) ----

    static List<List<string>> LoadPresets(AccountStash stash)
    {
        string? raw = stash.ModuleData(SaveKey);
        List<List<string>> presets = [[], [], []];
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                if (JsonSerializer.Deserialize<SavedExpansion>(raw) is { Presets: { Count: > 0 } loaded })
                {
                    for (int i = 0; i < 3 && i < loaded.Count; i++)
                        presets[i] = [.. loaded[i].Distinct(StringComparer.OrdinalIgnoreCase)];
                }
            }
            catch { }
        }
        return presets;
    }

    static void SavePresets(AccountStash stash, List<List<string>> presets)
    {
        string json = JsonSerializer.Serialize(new SavedExpansion(presets));
        stash.ChangeModuleData(SaveKey, _ => json);
    }

    static IReadOnlySet<string> GetAllocatedSet(Player player, int preset)
    {
        if (preset < 0 || preset >= 3) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var presets = LoadPresets(Game.PersonalStashOf(player));
        return new HashSet<string>(presets[preset], StringComparer.OrdinalIgnoreCase);
    }

    static IReadOnlySet<string> GetAllocatedSetForCharacter(string character, string? league)
    {
        if (string.IsNullOrWhiteSpace(character)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string account = CharacterSaves.AccountOf(character) ?? character;
        var stash = AccountStash.For(AccountStash.Key(account, league), Program.Items);
        IReadOnlyList<IReadOnlyCollection<ushort>> vanillaPresets =
            Game.LoadAccountAtlasPassives(stash) is { Presets.Count: > 0 } ap
                ? ap.Presets
                : CharacterSaves.Load(character)?.AtlasPassivePresets ?? [[], [], []];
        int preset = Game.AtlasActivePreset(stash, vanillaPresets);
        if (preset < 0 || preset >= 3) preset = 0;
        var presets = LoadPresets(stash);
        return new HashSet<string>(presets[preset], StringComparer.OrdinalIgnoreCase);
    }

    static int SpentPoints(Player player, int preset)
    {
        if (preset < 0 || preset >= 3) return 0;
        var set = GetAllocatedSet(player, preset);
        int sum = 0;
        foreach (string nodeId in set)
            if (AtlasExpansionApi.FindNode(nodeId) is { } node && AtlasExpansionApi.IsNodeAvailable(node))
                sum += Math.Max(0, node.Cost);
        return sum;
    }

    static int TotalAtlasBudget(Player player, int preset)
    {
        bool hardMode = Program.LeagueFor(player).HardMode;
        var vanilla = preset >= 0 && preset < player.Character.AtlasPassives.Length
            ? player.Character.AtlasPassives[preset] : [];
        return Game.AtlasPassiveNodes.Budget(player.Character.AtlasPassivePoints, vanilla, hardMode);
    }

    static int AvailableAtlasPoints(Player player, int preset)
    {
        int vanillaCount = preset >= 0 && preset < player.Character.AtlasPassives.Length
            ? player.Character.AtlasPassives[preset].Count : 0;
        return Math.Max(0, TotalAtlasBudget(player, preset) - vanillaCount - SpentPoints(player, preset));
    }

    // ---- Allocation & Refund ----

    async Task<(bool Ok, string Message)> TryAllocateAsync(Player player, string nodeId)
    {
        int preset = Game.AtlasActivePreset(player);
        if (AtlasExpansionApi.FindNode(nodeId) is not { } node || node.Kind == ExpansionNodeKind.Hub)
            return (false, $"Unknown Atlas Expansion node '{nodeId}'.");
        if (!AtlasExpansionApi.IsNodeAvailable(node))
            return (false, $"{node.Name} requires the '{node.RequiresMod}' mod to be installed.");

        var stash = Game.PersonalStashOf(player);
        var presets = LoadPresets(stash);
        var alloc = new HashSet<string>(presets[preset], StringComparer.OrdinalIgnoreCase);
        if (alloc.Contains(node.Id))
            return (false, $"{node.Name} is already allocated.");
        if (!AtlasExpansionApi.CanReach(alloc, node.Id))
            return (false, $"{node.Name} is not connected to your allocated path from the Atlas Nexus.");

        int avail = AvailableAtlasPoints(player, preset);
        if (avail < node.Cost)
            return (false, $"Not enough Atlas Passive Points for {node.Name} (need {node.Cost}, have {avail}).");

        Saves.Atomically(() =>
        {
            presets[preset].Add(node.Id);
            SavePresets(stash, presets);
        });

        await Game.SendAtlasSlots(player, $"Atlas Expansion allocate {node.Name}");
        AtlasExpansionApi.NotifyChanged(player, preset);
        _log($"{player.Character.Name}: allocated Atlas Expansion '{node.Name}' (preset {preset + 1}, cost {node.Cost}, remaining {AvailableAtlasPoints(player, preset)})");
        return (true, $"Allocated {node.Name} (-{node.Cost} Atlas Passive Point{(node.Cost == 1 ? "" : "s")}).");
    }

    async Task<(bool Ok, string Message)> TryRefundAsync(Player player, string nodeId)
    {
        int preset = Game.AtlasActivePreset(player);
        if (AtlasExpansionApi.FindNode(nodeId) is not { } node || node.Kind == ExpansionNodeKind.Hub)
            return (false, $"Cannot refund '{nodeId}'.");

        var stash = Game.PersonalStashOf(player);
        var presets = LoadPresets(stash);
        var alloc = new HashSet<string>(presets[preset], StringComparer.OrdinalIgnoreCase);
        if (!alloc.Contains(node.Id))
            return (false, $"{node.Name} is not allocated.");
        if (!AtlasExpansionApi.StaysConnectedWithout(alloc, node.Id))
            return (false, $"Cannot refund {node.Name}: other allocated nodes depend on it.");

        if (!await ConsumeAtlasRespecPointAsync(player, 1))
            return (false, "Refunding an Atlas Expansion node requires 1 Atlas Respec Point (Orb of Unmaking).");

        Saves.Atomically(() =>
        {
            presets[preset].RemoveAll(x => x.Equals(node.Id, StringComparison.OrdinalIgnoreCase));
            SavePresets(stash, presets);
        });

        await Game.SendAtlasSlots(player, $"Atlas Expansion refund {node.Name}");
        AtlasExpansionApi.NotifyChanged(player, preset);
        _log($"{player.Character.Name}: refunded Atlas Expansion '{node.Name}' (preset {preset + 1}, +{node.Cost} pts)");
        return (true, $"Refunded {node.Name} (+{node.Cost} Atlas Passive Point{(node.Cost == 1 ? "" : "s")}, -1 Orb of Unmaking).");
    }

    async Task<(bool Ok, string Message)> TryRefundAllAsync(Player player)
    {
        int preset = Game.AtlasActivePreset(player);
        var stash = Game.PersonalStashOf(player);
        var presets = LoadPresets(stash);
        int count = presets[preset].Count;
        if (count == 0)
            return (false, "No Atlas Expansion nodes are allocated on this preset.");

        if (!await ConsumeAtlasRespecPointAsync(player, count))
            return (false, $"Refunding all {count} node(s) requires {count} Atlas Respec Point(s) (Orbs of Unmaking).");

        Saves.Atomically(() =>
        {
            presets[preset].Clear();
            SavePresets(stash, presets);
        });

        await Game.SendAtlasSlots(player, "Atlas Expansion refund all");
        AtlasExpansionApi.NotifyChanged(player, preset);
        return (true, $"Refunded all {count} Atlas Expansion node(s) on Preset {preset + 1}.");
    }

    /// <summary>Spends <paramref name="needed"/> Atlas Respec Points, automatically consuming Orbs of Unmaking from
    /// inventory or stash if the player's banked respec pool is short.</summary>
    static async Task<bool> ConsumeAtlasRespecPointAsync(Player player, int needed)
    {
        if (needed <= 0) return true;
        ushort banked = Game.AtlasRespecPoints(player);
        if (banked >= needed)
        {
            Saves.Atomically(() => Game.SetAtlasRespecPoints(player, (ushort)(banked - needed)));
            return true;
        }
        int shortfall = needed - banked;
        var catalog = Game.ItemsFor(player);
        if (catalog.Find(CurrencyEffects.OrbOfUnmaking) is not { } unmaking) return false;

        var items = Game.ItemsOf(player);
        var stash = Game.PersonalStashOf(player);
        bool expanded = Game.ExpandedInventoryGranted(player);
        PlayerInventories.Payment? mainPay = null, expPay = null;
        AccountStash.Payment? stashPay = null;
        bool paid = false;
        Saves.Atomically(() =>
        {
            int fromMain = (int)Math.Min(shortfall, items.Items(PlayerInventories.MainInventory).Where(i => i.Item.TypeHash == unmaking.Hash).Sum(i => (long)i.Item.StackSize));
            int rem = shortfall - fromMain;
            int fromExp = expanded ? (int)Math.Min(rem, items.Items(PlayerInventories.ExpandedInventory).Where(i => i.Item.TypeHash == unmaking.Hash).Sum(i => (long)i.Item.StackSize)) : 0;
            rem -= fromExp;
            if (rem > 0 && stash.CountOf(unmaking.Hash) < rem) return;

            if (fromMain > 0) mainPay = items.Pay(PlayerInventories.MainInventory, unmaking.Hash, fromMain);
            if (fromExp > 0) expPay = items.Pay(PlayerInventories.ExpandedInventory, unmaking.Hash, fromExp);
            if (rem > 0) stashPay = stash.Pay(unmaking.Hash, rem);
            Game.SetAtlasRespecPoints(player, 0);
            paid = true;
        });
        if (!paid) return false;
        if (mainPay is not null && (mainPay.Removed.Count > 0 || mainPay.Changed.Count > 0))
            await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                items.NextRevision(PlayerInventories.MainInventory), [.. mainPay.Removed], [.. mainPay.Changed]), "0x00bf Orb of Unmaking consumed (main)");
        if (expPay is not null && (expPay.Removed.Count > 0 || expPay.Changed.Count > 0))
            await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.ExpandedInventory),
                items.NextRevision(PlayerInventories.ExpandedInventory), [.. expPay.Removed], [.. expPay.Changed]), "0x00bf Orb of Unmaking consumed (expanded)");
        if (stashPay is not null)
            await Game.SendStashPayment(player, stash, stashPay);
        return true;
    }

    static int TotalRespecAvailable(Player player)
    {
        int total = Game.AtlasRespecPoints(player);
        var catalog = Game.ItemsFor(player);
        if (catalog.Find(CurrencyEffects.OrbOfUnmaking) is { } unmaking)
        {
            var items = Game.ItemsOf(player);
            total += (int)items.Items(PlayerInventories.MainInventory).Where(i => i.Item.TypeHash == unmaking.Hash).Sum(i => (long)i.Item.StackSize);
            if (Game.ExpandedInventoryGranted(player))
                total += (int)items.Items(PlayerInventories.ExpandedInventory).Where(i => i.Item.TypeHash == unmaking.Hash).Sum(i => (long)i.Item.StackSize);
            total += Game.PersonalStashOf(player).CountOf(unmaking.Hash);
        }
        return total;
    }

    // ---- NativeMods Client Sync (chunked per branch so payload stays well under 3.29 ruleset packet limit) ----

    async Task PushStateAsync(Player player) => await PushStateAsync(player, "");

    async Task PushStateAsync(Player player, string toast)
    {
        if (player.Closed || player.LeavingArea) return;
        int preset = Game.AtlasActivePreset(player);
        var alloc = GetAllocatedSet(player, preset);
        var hub = AtlasExpansionApi.FindNode(AtlasExpansionApi.HubNodeId)!;
        var branches = AtlasExpansionApi.Branches;

        var summary = new
        {
            preset,
            presetName = Game.AtlasTreeNames(player) is { Length: > 0 } names && preset < names.Length && !string.IsNullOrWhiteSpace(names[preset])
                ? names[preset] : $"Atlas Tree {preset + 1}",
            totalPoints = TotalAtlasBudget(player, preset),
            vanillaSpent = preset < player.Character.AtlasPassives.Length ? player.Character.AtlasPassives[preset].Count : 0,
            expansionSpent = SpentPoints(player, preset),
            availablePoints = AvailableAtlasPoints(player, preset),
            respecPoints = TotalRespecAvailable(player),
            allocated = alloc.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
            branchIds = branches.Select(b => b.Id).ToArray(),
            hubName = hub.Name,
            hubLines = hub.Lines,
            toast,
            toggleKeybind = (_choices.Keybinds?.Toggle ?? "Ctrl+Shift+G").Trim(),
        };
        await AtlasExpansionBus.SendTypedAsync(player, "TreeSummary", summary, "0x02c9 atlasexpansion TreeSummary");

        foreach (var b in branches)
        {
            var visibleNodes = b.Nodes.Where(AtlasExpansionApi.IsNodeAvailable).Select(n => new
            {
                id = n.Id,
                name = n.Name,
                kind = (int)n.Kind,
                cost = n.Cost,
                x = n.X,
                y = n.Y,
                links = n.Links,
                lines = n.Lines,
                accent = n.AccentHex ?? b.AccentHex,
                requiresMod = n.RequiresMod ?? "",
            }).ToArray();

            var bMsg = new
            {
                id = b.Id,
                name = b.Name,
                description = b.Description,
                accent = b.AccentHex,
                nodes = visibleNodes,
            };
            await AtlasExpansionBus.SendTypedAsync(player, "BranchDef", bMsg, $"0x02c9 atlasexpansion BranchDef ({b.Id})");
        }
    }

    async Task AllocateFromClientAsync(Player player, string nodeId)
    {
        var (_, msg) = await TryAllocateAsync(player, nodeId);
        await PushStateAsync(player, msg);
    }

    async Task RefundFromClientAsync(Player player, string nodeId)
    {
        var (_, msg) = await TryRefundAsync(player, nodeId);
        await PushStateAsync(player, msg);
    }

    async Task RefundAllFromClientAsync(Player player)
    {
        var (_, msg) = await TryRefundAllAsync(player);
        await PushStateAsync(player, msg);
    }

    // ---- Chat Commands (/atlasexp) ----

    async Task HandleChatCommandAsync(Player player, string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        int preset = Game.AtlasActivePreset(player);

        if (sub is "alloc" or "allocate" && args.Length >= 2)
        {
            var (_, msg) = await TryAllocateAsync(player, args[1]);
            await Reply(player, msg);
            if (AtlasExpansionBus.HasClientPlugin(player)) await PushStateAsync(player, msg);
            return;
        }
        if (sub is "refund" or "unalloc" && args.Length >= 2)
        {
            var (_, msg) = await TryRefundAsync(player, args[1]);
            await Reply(player, msg);
            if (AtlasExpansionBus.HasClientPlugin(player)) await PushStateAsync(player, msg);
            return;
        }
        if (sub is "reset" or "refundall")
        {
            var (_, msg) = await TryRefundAllAsync(player);
            await Reply(player, msg);
            if (AtlasExpansionBus.HasClientPlugin(player)) await PushStateAsync(player, msg);
            return;
        }
        if (sub == "list")
        {
            var alloc = GetAllocatedSet(player, preset);
            await Reply(player, $"Atlas Tree Expansion (Preset {preset + 1} | {AvailableAtlasPoints(player, preset)} pts available, {TotalRespecAvailable(player)} respec):");
            foreach (var b in AtlasExpansionApi.Branches)
            {
                await Reply(player, $"  [{b.Name}] {b.Description}");
                foreach (var n in b.Nodes.Where(AtlasExpansionApi.IsNodeAvailable))
                {
                    string tag = alloc.Contains(n.Id) ? "[ON]" : AtlasExpansionApi.CanReach(alloc, n.Id) ? "[OPEN]" : "[LOCK]";
                    await Reply(player, $"    {tag} {n.Id} — {n.Name} ({n.Cost} pt{(n.Cost == 1 ? "" : "s")}): {string.Join(" | ", n.Lines)}");
                }
            }
            return;
        }

        // status / help
        var current = GetAllocatedSet(player, preset);
        await Reply(player, $"Atlas Tree Expansion (Preset {preset + 1}): {current.Count} node(s) allocated ({SpentPoints(player, preset)} pts spent, " +
            $"{AvailableAtlasPoints(player, preset)} pts free, {TotalRespecAvailable(player)} Orbs of Unmaking). " +
            $"Commands: /atlasexp list | /atlasexp alloc <id> | /atlasexp refund <id> | /atlasexp reset");
    }

    static Task Reply(Player player, string text) =>
        Program.Send(player, InstanceChat.ChatLine(text), "0x0017 atlasexpansion chat reply");
}
