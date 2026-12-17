using GameServer.Core.Protocol.Instance;

public sealed partial class QolMod
{
    LootFilter? _filter;
    DateTime _filterCheckedAt;
    string _filterWhy = "";

    /// <summary>The filter the client has chosen (production_Config.ini's item_filter, in the LocalExile config folder),
    /// cached for 5 seconds so periodic sweeps do zero disk I/O, and re-read when the choice or file changes.</summary>
    LootFilter? Filter(out string why, bool allowCache = false)
    {
        if (allowCache && DateTime.UtcNow - _filterCheckedAt < TimeSpan.FromSeconds(5))
        {
            why = _filterWhy;
            return _filter;
        }
        _filterCheckedAt = DateTime.UtcNow;
        why = _filterWhy = "";
        string documents = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile");
        string root = _choices.Loot.FilterFolder.Trim().Length > 0 ? _choices.Loot.FilterFolder.Trim() : documents;
        string? chosen = null;
        foreach (string config in new[] { Path.Combine(root, "LocalExile", "production_Config.ini"), Path.Combine(root, "production_Config.ini") })
        {
            if (!File.Exists(config)) continue;
            string[] lines = File.ReadAllLines(config);
            foreach (string key in new[] { "item_filter=", "hard_mode_item_filter=", "item_filter_loaded_successfully=" })
            {
                string? val = lines.Select(l => l.Trim())
                    .Where(l => l.StartsWith(key, StringComparison.Ordinal))
                    .Select(l => l[key.Length..].Trim().Trim('"'))
                    .FirstOrDefault(v => !string.IsNullOrEmpty(v));
                if (!string.IsNullOrEmpty(val)) { chosen = val; break; }
            }
            if (!string.IsNullOrEmpty(chosen)) break;
        }
        if (string.IsNullOrEmpty(chosen)) { why = _filterWhy = "no loot filter is chosen in the game's options"; return _filter = null; }
        string name = chosen;
        int pipe = name.IndexOf('|');
        if (pipe >= 0) name = name[(pipe + 1)..].Trim();
        var names = name.EndsWith(".filter", StringComparison.OrdinalIgnoreCase)
            ? new[] { name }
            : new[] { name, name + ".filter" };
        var candidates = new List<string>();
        foreach (string n in names)
        {
            if (Path.IsPathRooted(n)) candidates.Add(n);
            else
            {
                candidates.Add(Path.Combine(root, n));
                candidates.Add(Path.Combine(root, "LocalExile", n));
                candidates.Add(Path.Combine(root, "OnlineFilters", n));
                candidates.Add(Path.Combine(root, "LocalExile", "OnlineFilters", n));
            }
        }
        string? path = candidates.FirstOrDefault(File.Exists);
        if (path is null) { why = _filterWhy = $"the chosen filter \"{chosen}\" is not in {root}"; return _filter = null; }
        if (_filter is { } known && known.Path == path && known.Written == File.GetLastWriteTimeUtc(path)) return known;
        try { return _filter = LootFilter.Read(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = _filterWhy = $"the filter cannot be read: {e.Message}"; return _filter = null; }
    }

    static int AreaLevelOf(Player player)
    {
        if (Game.MapRunOf(player)?.Area is { } mapArea)
            return mapArea.Level > 0 ? mapArea.Level : 67 + Math.Min(Math.Max(0, mapArea.Tier), 17);
        int played = ServerLevels.PlayedLevel(player.Layout.Id, player.Seed);
        return played > 0 ? played : ServerLevels.AreaLevel(player.Layout.Id);
    }

    LootFilter.Facts FactsOf(Player player, ItemCatalog.BaseType type, Item item, int areaLevel, int mapTier)
    {
        IReadOnlyList<string> groups = Array.Empty<string>();
        int maxLinks = 0;
        if (item.Sockets.Count > 0)
        {
            var g = new List<string>(item.Sockets.Count);
            int at = 0;
            static string Letter(ItemSocket s) => s.Colour switch
            {
                SocketColour.Red => "R", SocketColour.Green => "G", SocketColour.Blue => "B", SocketColour.White => "W",
                SocketColour.Abyss => "A", SocketColour.Delve => "D", _ => "",
            };
            foreach (byte size in item.Links ?? [])
            {
                string grp = string.Concat(item.Sockets.Skip(at).Take(size).Select(Letter));
                g.Add(grp);
                if (grp.Length > maxLinks) maxLinks = grp.Length;
                at += size;
            }
            if (at < item.Sockets.Count)
            {
                for (int i = at; i < item.Sockets.Count; i++)
                {
                    string grp = Letter(item.Sockets[i]);
                    g.Add(grp);
                    if (grp.Length > maxLinks) maxLinks = grp.Length;
                }
            }
            groups = g;
        }
        IReadOnlyList<string> explicitMods = Array.Empty<string>();
        IReadOnlyList<string> implicitMods = Array.Empty<string>();
        IReadOnlyList<string> enchantMods = Array.Empty<string>();
        bool anyEnchant = false;
        if (item.Mods.Count > 0)
        {
            var mods = Game.ItemsFor(player).Mods;
            List<string>? exp = null, imp = null, enc = null;
            for (int i = 0; i < item.Mods.Count; i++)
            {
                var m = item.Mods[i];
                if (m.Section == ModSection.Explicit) (exp ??= []).Add(mods.ByHash(m.Hash)?.Name ?? "");
                else if (m.Section == ModSection.Implicit) (imp ??= []).Add(mods.ByHash(m.Hash)?.Name ?? "");
                else if (m.Section == ModSection.Enchant) { anyEnchant = true; (enc ??= []).Add(mods.ByHash(m.Hash)?.Name ?? ""); }
            }
            if (exp is not null) explicitMods = exp;
            if (imp is not null) implicitMods = imp;
            if (enc is not null) enchantMods = enc;
        }
        var catalog = Game.ItemsFor(player);
        int gemLevel = type.Components.Contains("SkillGem") ? catalog.GemLevel(item) : 0;
        int corruptedMods = item.Corrupted ? item.Mods.Count(m => m.Section == ModSection.Implicit) : 0;
        return new(ClassName(type.Class), type.Name, item.Rarity, item.ItemLevel, type.DropLevel, areaLevel, item.StackSize,
            item.Quality, item.Identified, item.Corrupted, item.Mirrored, item.FracturedCount > 0, item.Synthesised, item.Vestigial,
            item.Sockets.Count, maxLinks, groups, type.Width, type.Height, mapTier,
            item.Influences, explicitMods, anyEnchant, item.MemoryStrands, implicitMods, enchantMods,
            Foulborn: item.Foulborn, GemLevel: gemLevel, CorruptedMods: corruptedMods, BaseDefencePercentile: item.DefenceBaseRoll);
    }

    static bool HasPeers(Player player) => player.Instance.Presence.PlayersExcept(player.Id).Any();

    static bool CanAutoTake(InstanceGround ground, Player player, uint id, bool hasPeers)
    {
        var (by, shared) = ground.Origin(id);
        if (!shared && !ReferenceEquals(by, player)) return false;
        if (ground.AllocatedToOther(id, player)) return false;
        if (hasPeers && shared)
            return ground.AllocationOf(id) is { Released: false } alloc && ReferenceEquals(alloc.Owner, player);
        return true;
    }

    // ---- bring the loot the filter shows to the player's feet ----

    sealed record BringCandidate(uint Id, WorldItemObject Lying, object? By, bool Shared, GroundAllocation? Alloc, bool Near);

    sealed class StackBucket(BringCandidate first, int maxStack)
    {
        public BringCandidate Representative { get; } = first;
        public int MaxStack { get; } = maxStack;
        public object? AllocOwner => Representative.Alloc?.Owner;
        public bool Shared => Representative.Shared;
        public bool PlayerDropped => Representative.Lying.PlayerDropped;
        public List<BringCandidate> Entries { get; } = [first];

        public bool Matches(BringCandidate candidate) =>
            Shared == candidate.Shared
            && ReferenceEquals(AllocOwner, candidate.Alloc?.Owner)
            && PlayerDropped == candidate.Lying.PlayerDropped
            && Representative.Lying.Item.HeaderFlags == candidate.Lying.Item.HeaderFlags
            && PlayerInventories.CanStackTogether(Representative.Lying.Item, candidate.Lying.Item);
    }

    async Task BringLoot(Player player)
    {
        string why = "";
        var filter = _choices.Loot.IgnoreFilter ? null : Filter(out why);
        if (filter is null && !_choices.Loot.IgnoreFilter) { Tell(player, why + ": nothing brought (set ignoreFilter to bring everything)"); return; }
        var ground = player.Instance.Ground;
        var catalog = Game.ItemsFor(player);
        var stash = Game.StashOf(player);
        var me = Program.PlayerOf(player).Position;
        int areaLevel = AreaLevelOf(player);
        var rng = Game.AreaRng(player);
        bool hasPeers = HasPeers(player);
        double leaveSq = (double)_choices.Loot.LeaveWithin * _choices.Loot.LeaveWithin;

        var buckets = new List<StackBucket>();
        var singles = new List<BringCandidate>();
        int hidden = 0;

        foreach (var (id, lying) in ground.All())
        {
            if (catalog.ByHash(lying.Item.TypeHash) is not { } type) continue;
            if (!CanAutoTake(ground, player, id, hasPeers)) continue;
            var (by, shared) = ground.Origin(id);
            if (lying.PlayerDropped && !_choices.Loot.PlayerDropped) continue;
            bool gold = type.Class == ItemDrops.GoldClass;
            if (gold && !_choices.Loot.Gold) continue;
            double dx = lying.GridX - me.X, dy = lying.GridY - me.Y;
            bool near = dx * dx + dy * dy <= leaveSq;

            if (filter is not null && !filter.Shows(FactsOf(player, type, lying.Item, areaLevel, MapTier(stash, type.Hash) ?? 0)))
            {
                if (!near) hidden++;
                continue;
            }

            int rawCap = gold ? Math.Max((int)type.MaxStack, (int)ushort.MaxValue) : (int)type.MaxStack;
            int mergeCap = type.FullStackRow >= 0 && rawCap > 1
                ? Math.Min(rawCap - 1, (int)ushort.MaxValue)
                : Math.Min(rawCap, (int)ushort.MaxValue);
            bool canMerge = _choices.Loot.MergeStacks && mergeCap > 1
                && lying.Item.Reservation is null && !lying.Item.Corrupted && !lying.Item.Mirrored
                && lying.Item.Quality == 0 && lying.Item.Mods.Count == 0 && lying.Item.Sockets.Count == 0
                && PlayerInventories.CanStackTogether(lying.Item, lying.Item);

            var alloc = ground.AllocationOf(id);
            var candidate = new BringCandidate(id, lying, by, shared, alloc, near);
            if (!canMerge)
            {
                if (!near) singles.Add(candidate);
                continue;
            }

            var match = buckets.FirstOrDefault(b => b.Matches(candidate));
            if (match is not null) match.Entries.Add(candidate);
            else buckets.Add(new StackBucket(candidate, mergeCap));
        }

        var spawned = new List<(uint NewId, WorldItemObject Item)>();
        var removed = new List<uint>();
        int mergedSources = 0, mergedOutputs = 0;

        foreach (var bucket in buckets)
        {
            if (spawned.Count >= _choices.Loot.MaxItems) break;

            var far = bucket.Entries.Where(e => !e.Near).ToList();
            var nearPartial = bucket.Entries.Where(e => e.Near && Math.Max(1, (int)e.Lying.Item.StackSize) < bucket.MaxStack).ToList();
            var toTake = new List<BringCandidate>(far);
            if (far.Count > 0 || nearPartial.Count >= 2)
                toTake.AddRange(nearPartial);
            if (toTake.Count == 0) continue;

            var taken = new List<BringCandidate>(toTake.Count);
            foreach (var entry in toTake)
            {
                if (ground.Take(entry.Id, entry.Lying) is not null)
                    taken.Add(entry);
            }
            if (taken.Count == 0) continue;

            foreach (var entry in taken)
                removed.Add(entry.Id);

            if (taken.Count == 1)
            {
                var only = taken[0];
                var (x, y) = Game.ScatterDropPosition(player, me, rng);
                var there = only.Lying with { GridX = x, GridY = y };
                uint newId = ground.Redrop(there, only.By, only.Shared, only.Alloc);
                spawned.Add((newId, there));
                continue;
            }

            long total = 0;
            string? note = null;
            foreach (var entry in taken)
            {
                total += Math.Max(1, (int)entry.Lying.Item.StackSize);
                note = PlayerInventories.CombineStackNotes(note, entry.Lying.Item.Note);
            }
            var first = taken[0];
            var baseItem = first.Lying.Item with { Note = note };
            int chunksEmitted = 0;
            while (total > 0)
            {
                ushort chunk = (ushort)Math.Min(total, bucket.MaxStack);
                total -= chunk;
                var (x, y) = Game.ScatterDropPosition(player, me, rng);
                var there = first.Lying with { GridX = x, GridY = y, Item = baseItem with { StackSize = chunk } };
                uint newId = ground.Redrop(there, first.By, first.Shared, first.Alloc);
                spawned.Add((newId, there));
                chunksEmitted++;
            }
            mergedSources += taken.Count;
            mergedOutputs += chunksEmitted;
        }

        foreach (var entry in singles)
        {
            if (spawned.Count >= _choices.Loot.MaxItems) break;
            if (ground.Take(entry.Id, entry.Lying) is null) continue;
            var (x, y) = Game.ScatterDropPosition(player, me, rng);
            var there = entry.Lying with { GridX = x, GridY = y };
            uint newId = ground.Redrop(there, entry.By, entry.Shared, entry.Alloc);
            removed.Add(entry.Id);
            spawned.Add((newId, there));
        }

        foreach (var (newId, there) in spawned)
            await Game.SendGroundItem(player, newId, there, $"qol: loot -> 0x{newId:x} at the player's feet", justDropped: true);
        foreach (uint oldId in removed)
            await Game.SendWorldRemoval(player, oldId, $"qol: loot 0x{oldId:x} brought to the player");

        string hiddenNote = hidden > 0 ? $" ({hidden} hidden by the filter)" : "";
        string mergeNote = mergedSources > mergedOutputs ? $" (merged {mergedSources} stacks into {mergedOutputs})" : "";
        Tell(player, spawned.Count == 0
            ? "no loot to bring" + hiddenNote
            : $"brought {spawned.Count} item(s){mergeNote}" + (hidden > 0 ? $", left {hidden} the filter hides" : ""));
    }

    // ---- identify all filter-shown unidentified items on the ground in the current area/map ----

    async Task IdentifyGround(Player player)
    {
        string why = "";
        var filter = _choices.Loot.IgnoreFilter ? null : Filter(out why);
        if (filter is null && !_choices.Loot.IgnoreFilter) { Tell(player, why + ": nothing identified (set ignoreFilter to identify everything)"); return; }
        var ground = player.Instance.Ground;
        var catalog = Game.ItemsFor(player);
        var stash = Game.StashOf(player);
        int areaLevel = AreaLevelOf(player);
        bool hasPeers = HasPeers(player);
        var replaced = new List<(uint Old, uint New, WorldItemObject Item)>();
        int hidden = 0;
        foreach (var (id, lying) in ground.All())
        {
            if (!CanIdentify(lying.Item)) continue;
            if (catalog.ByHash(lying.Item.TypeHash) is not { } type) continue;
            if (!CanAutoTake(ground, player, id, hasPeers)) continue;
            var (by, shared) = ground.Origin(id);
            if (filter is not null && !filter.Shows(FactsOf(player, type, lying.Item, areaLevel, MapTier(stash, type.Hash) ?? 0)))
            {
                hidden++;
                continue;
            }
            var alloc = ground.AllocationOf(id);
            if (ground.Take(id, lying) is null) continue;
            var updated = lying with { Item = lying.Item with { Identified = true } };
            // Solo: keep private to the player so Exciting Items' ground scanner will not re-roll it as a fresh drop
            // while BringLoot (F5) still sees it; in a party area, preserve shared visibility and allocation.
            uint newId = ground.Redrop(updated, hasPeers ? by : player, shared: hasPeers && shared, alloc);
            replaced.Add((id, newId, updated));
        }
        foreach (var (old, newId, updated) in replaced)
        {
            await Game.SendGroundItem(player, newId, updated, $"qol: identified ground item 0x{old:x} -> 0x{newId:x}", justDropped: false);
            await Game.SendWorldRemoval(player, old, $"qol: replaced unidentified ground item 0x{old:x}");
        }
        Tell(player, replaced.Count == 0
            ? "no unidentified ground items shown by your filter" + (hidden > 0 ? $" ({hidden} hidden)" : "")
            : $"identified {replaced.Count} ground item(s)" + (hidden > 0 ? $", left {hidden} hidden by the filter" : ""));
    }

    // ---- auto-collect gold upon spawning (no ground drops) ----

    bool AutoCollectGoldOn(Player player) =>
        _autoGoldOn.TryGetValue(player.Character.Name ?? "", out bool on) ? on : _choices.Loot.AutoCollectGold;

    void HookAutoGold(string id)
    {
        GameEvents.Drops.Add(id, d =>
        {
            if (!AutoCollectGoldOn(d.Player) || !GameEvents.AllowsLoot(d.Player) || HasPeers(d.Player)) return;
            d.AddTransform(drops => InterceptGoldDrops(d.Player, drops));
        });
        GameEvents.ChestDrops.Add(id, (player, _, _, drops) =>
        {
            if (!AutoCollectGoldOn(player) || !GameEvents.AllowsLoot(player) || HasPeers(player)) return;
            InterceptGoldDrops(player, drops);
        });
        GameEvents.GroundItemPreparing.Add(id, (player, item) =>
        {
            if (AutoCollectGoldOn(player) && Game.ItemsFor(player).ByHash(item.TypeHash)?.Class == ItemDrops.GoldClass)
                Volatile.Write(ref StateOf(player).SawGroundGold, 1);
            return item;
        });
        GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            FlushPendingGoldSilent(player);
            return Task.CompletedTask;
        });
    }

    void InterceptGoldDrops(Player player, List<ItemDrops.Drop> drops)
    {
        if (player.Closed || Game.HardcoreProgressBlocked(player)) return;
        long collected = 0;
        for (int i = drops.Count - 1; i >= 0; i--)
        {
            if (drops[i].Type.Class != ItemDrops.GoldClass || IsContraband(drops[i].Item)) continue;
            collected += Math.Max(1, (int)drops[i].Item.StackSize);
            drops.RemoveAt(i);
        }
        if (collected > 0) Interlocked.Add(ref StateOf(player).PendingGold, collected);
    }

    void FlushPendingGoldSilent(Player player)
    {
        if (!_states.TryGetValue(player, out var state)) return;
        long pending = Interlocked.Exchange(ref state.PendingGold, 0);
        if (pending <= 0 || Game.HardcoreProgressBlocked(player)) return;
        try { Game.PersonalStashOf(player).AddGold(pending); }
        catch (Exception e) { _log($"auto-gold: failed to save {pending} gold on area leave: {e.Message}"); }
    }

    async Task FlushAutoGold(Player player, PlayerState state)
    {
        if (player.Closed || player.LeavingArea || Game.HardcoreProgressBlocked(player) || !GameEvents.AllowsLoot(player)) return;
        long added = 0;
        if (Interlocked.Exchange(ref state.SawGroundGold, 0) != 0 && AutoCollectGoldOn(player) && player.PlayerLife > 0)
        {
            // Only runs on the rare tick when gold was added directly to InstanceGround outside Drops/ChestDrops.
            var ground = player.Instance.Ground;
            bool hasPeers = HasPeers(player);
            List<uint>? removed = null;
            foreach (var (id, lying) in ground.All())
            {
                if (lying.PlayerDropped || IsContraband(lying.Item) || !Game.IsGold(lying)) continue;
                if (!CanAutoTake(ground, player, id, hasPeers)) continue;
                if (ground.Take(id, lying) is null) continue;
                added += Math.Max(1, (int)lying.Item.StackSize);
                (removed ??= []).Add(id);
            }
            if (removed is not null)
                foreach (uint id in removed)
                    await Game.SendWorldRemoval(player, id, $"qol: auto-collected ground gold 0x{id:x}");
        }
        added += Interlocked.Exchange(ref state.PendingGold, 0);
        if (added <= 0) return;
        uint total = Game.PersonalStashOf(player).AddGold(added);
        var here = player.Walk.Position(Game.AreaTime(player));
        int popupAmount = (int)Math.Min(added, int.MaxValue);
        byte[] packet =
        [
            .. InstanceEntities.Gold(total),
            .. InstanceEntities.WorldPopupIcon(here.X, here.Y, player.Id, Game.WorldPopupGoldCoin, popupAmount),
        ];
        await Program.Send(player, packet, $"qol: auto-collected {added} gold (total {total})");
    }

    // ---- auto-stash currency-style drops & auto-remove filter-hidden ground loot (except gold) ----

    bool AutoRemoveHiddenOn(Player player) =>
        _autoRemoveHiddenOn.TryGetValue(player.Character.Name ?? "", out bool on) ? on : _choices.Loot.AutoRemoveHidden;

    bool AutoStashCurrencyOn(Player player) =>
        _autoStashCurrencyOn.TryGetValue(player.Character.Name ?? "", out bool on) ? on : _choices.Loot.AutoStashCurrency;

    bool KeepFromAutoRemove(ItemCatalog.BaseType type, Item item) =>
        (_choices.Loot.AutoRemoveKeepUniques && item.Rarity == ItemRarity.Unique)
        || (_choices.Loot.AutoRemoveKeepGems && (type.Class is "Active Skill Gem" or "Support Skill Gem" || type.Components.Contains("SkillGem")));

    static bool IsContraband(Item item) => item.Stolen || (item.HeaderFlags & 2) != 0;

    static bool IsAutoStashCurrencyStyle(ItemCatalog.BaseType type, Item item)
    {
        if (IsContraband(item) || type.Class == ItemDrops.GoldClass || type.Class == "QuestItem" || item.Components.Contains("Quest"))
            return false;
        return type.Class is
            "StackableCurrency"
            or "Currency"
            or "CursedDucat"
            or "DelveStackableSocketableCurrency"
            or "DelveSocketableCurrency"
            or "MapFragment"
            or "MiscMapItem"
            or "Breachstone"
            or "DivinationCard"
            or "IncubatorStackable"
            or "Incubator"
            or "VaultKey"
            or "UniqueFragment";
    }

    List<int> AutoStashCandidateTabs(AccountStash stash, IReadOnlyList<InstanceStash.Tab> tabs, ItemCatalog.BaseType type)
    {
        var affinities = AffinitiesOf(stash, type.Hash);
        var order = new List<int>();
        foreach (var t in tabs)
            if (!IsGridType(t.Type) && t.Type is not (4 or 5) && stash.Holds(t.Index, type.Hash) && !order.Contains(t.Index))
                order.Add(t.Index);
        foreach (var t in tabs)
            if (IsGridType(t.Type) && t.Type != 2 && affinities.Any(a => a < 32 && (t.Affinities & (1u << a)) != 0) && !order.Contains(t.Index))
                order.Add(t.Index);
        foreach (var t in tabs)
            if (IsGridType(t.Type) && t.Type != 2 && NameHolds(t.Name, type.Class) && !order.Contains(t.Index))
                order.Add(t.Index);
        return order;
    }

    sealed class TabMutation
    {
        public readonly HashSet<uint> Gone = [];
        public readonly HashSet<uint> AddedIds = [];
        public readonly Dictionary<uint, InventoryItem> Now = [];
    }

    static void RecordTabMutation(int tabIndex, AccountStash.Stacking stacking, Dictionary<int, TabMutation> mutations)
    {
        if (!mutations.TryGetValue(tabIndex, out var mut)) mutations[tabIndex] = mut = new();
        foreach (var item in stacking.Added)
        {
            mut.AddedIds.Add(item.Id);
            mut.Now[item.Id] = item;
        }
        foreach (var item in stacking.Changed)
        {
            if (!mut.AddedIds.Contains(item.Id)) mut.Gone.Add(item.Id);
            mut.Now[item.Id] = item;
        }
    }

    async Task SweepAutoLoot(Player player, PlayerState state)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || Game.HardcoreProgressBlocked(player) || !GameEvents.AllowsLoot(player))
            return;
        var ground = player.Instance.Ground;
        if (!ReferenceEquals(state.AutoLootGround, ground))
        {
            state.AutoLootGround = ground;
            state.AutoLootSeenId = 0;
        }
        bool removeHidden = AutoRemoveHiddenOn(player);
        bool stashCurrency = AutoStashCurrencyOn(player);
        if (!removeHidden && !stashCurrency) return;

        bool respectFilterForStash = _choices.Loot.AutoStashFilterOnly || removeHidden;
        string filterWhy = "";
        LootFilter? filter = (removeHidden || respectFilterForStash) ? Filter(out filterWhy, allowCache: true) : null;
        if ((removeHidden || respectFilterForStash) && filter is null)
        {
            if (!string.Equals(state.LastFilterWarning, filterWhy, StringComparison.Ordinal))
            {
                state.LastFilterWarning = filterWhy;
                _log($"auto-loot: loot filter not loaded ({filterWhy})");
                if (removeHidden || _choices.Loot.AutoStashFilterOnly)
                    Tell(player, $"loot filter not loaded ({filterWhy}); auto-remove/filter-only auto-stash paused until a filter is active (/qol filter)");
            }
            if (!stashCurrency || respectFilterForStash) return;
        }
        else if (filter is not null)
        {
            state.LastFilterWarning = "";
            string filterKey = $"{filter.Path}|{filter.Written.Ticks}";
            if (!string.Equals(state.AutoLootFilterKey, filterKey, StringComparison.Ordinal))
            {
                state.AutoLootFilterKey = filterKey;
                state.AutoLootSeenId = 0;
            }
        }

        var all = ground.All();
        if (all.Count == 0) return;
        uint prevSeen = state.AutoLootSeenId;
        uint maxId = 0;
        for (int i = 0; i < all.Count; i++)
            if (all[i].Id > prevSeen && all[i].Id > maxId) maxId = all[i].Id;
        if (maxId == 0) return;

        var catalog = Game.ItemsFor(player);
        var stash = Game.PersonalStashOf(player);
        int areaLevel = AreaLevelOf(player);
        List<InstanceStash.Tab>? tabs = stashCurrency
            ? stash.Records(null).Where(t => !t.Hidden && t.HiddenKey == 0 && t.Type != 16).ToList()
            : null;
        var candidateCache = stashCurrency ? new Dictionary<uint, List<int>>() : null;
        var depositExpandedItem = stashCurrency
            ? AppDomain.CurrentDomain.GetData("localexile.expandedcurrencies.tryDepositItem") as Func<Player, Item, Task<bool>>
            : null;
        bool hasPeers = HasPeers(player);

        uint seenMax = maxId;
        var tabMutations = new Dictionary<int, TabMutation>();
        var removed = new List<uint>();
        var replaced = new List<(uint OldId, uint NewId, WorldItemObject Remaining)>();
        var priceEvents = new List<(ItemCatalog.BaseType Type, int Stack, int X, int Y)>();
        var toStash = new List<(uint Id, WorldItemObject Lying, object? By, bool Shared, GroundAllocation? Allocation, ItemCatalog.BaseType Type, List<int> Tabs)>();

        for (int i = 0; i < all.Count; i++)
        {
            var (id, lying) = all[i];
            if (id <= prevSeen) continue;
            if (lying.PlayerDropped) continue;
            if (catalog.ByHash(lying.Item.TypeHash) is not { } type) continue;
            if (type.Class == ItemDrops.GoldClass) continue;
            if (type.Class == "QuestItem" || lying.Item.Components.Contains("Quest")) continue;
            var (by, shared) = ground.Origin(id);
            if (!shared && !ReferenceEquals(by, player)) continue;
            if (ground.AllocatedToOther(id, player)) continue;

            bool? shown = null;
            bool IsShown()
            {
                if (shown.HasValue) return shown.Value;
                if (filter is null) return (shown = !respectFilterForStash).Value;
                int mapTier = type.Class is "Map" or "MapKey" ? (MapTier(stash, type.Hash) ?? 0) : 0;
                return (shown = filter.Shows(FactsOf(player, type, lying.Item, areaLevel, mapTier))).Value;
            }

            if (stashCurrency && IsAutoStashCurrencyStyle(type, lying.Item)
                && CanAutoTake(ground, player, id, hasPeers)
                && (!respectFilterForStash || IsShown()))
            {
                var alloc = ground.AllocationOf(id);
                if (depositExpandedItem is not null && ground.Take(id, lying) is not null)
                {
                    bool deposited = false;
                    try { deposited = await depositExpandedItem(player, lying.Item); }
                    catch (Exception e) { _log($"auto-stash expandedcurrencies: {e.Message}"); }
                    if (deposited)
                    {
                        removed.Add(id);
                        priceEvents.Add((type, Math.Max(1, (int)lying.Item.StackSize), lying.GridX, lying.GridY));
                        continue;
                    }
                    ground.Restore(id, lying, by, shared, alloc);
                }

                if (!candidateCache!.TryGetValue(type.Hash, out var candidateTabs))
                    candidateCache[type.Hash] = candidateTabs = AutoStashCandidateTabs(stash, tabs!, type);

                if (candidateTabs.Count > 0 && ground.Take(id, lying) is not null)
                {
                    toStash.Add((id, lying, by, shared, alloc, type, candidateTabs));
                    continue;
                }
            }

            if (removeHidden && filter is not null
                && (!hasPeers || !shared)
                && lying.Item.Reservation is null
                && !KeepFromAutoRemove(type, lying.Item)
                && !IsShown())
            {
                if (ground.Take(id, lying) is not null)
                    removed.Add(id);
            }
        }

        // Batch ALL auto-stash deposits into ONE single SQLite transaction so a burst of drops never stalls the tick thread.
        if (toStash.Count > 0)
        {
            var leftCounts = new int[toStash.Count];
            Saves.Atomically(() =>
            {
                for (int i = 0; i < toStash.Count; i++)
                {
                    var entry = toStash[i];
                    int left = Math.Max(1, (int)entry.Lying.Item.StackSize);
                    for (int t = 0; t < entry.Tabs.Count && left > 0; t++)
                    {
                        int tabIndex = entry.Tabs[t];
                        if (stash.AddStacked(tabIndex, entry.Lying.Item with { StackSize = (ushort)left }, Game.ShapeOf, out _) is not { Any: true } added)
                            continue;
                        left = added.Left;
                        RecordTabMutation(tabIndex, added, tabMutations);
                    }
                    leftCounts[i] = left;
                }
            });
            for (int i = 0; i < toStash.Count; i++)
            {
                var (id, lying, by, shared, alloc, type, _) = toStash[i];
                int totalStack = Math.Max(1, (int)lying.Item.StackSize);
                int left = leftCounts[i];
                if (left == 0)
                {
                    removed.Add(id);
                    priceEvents.Add((type, totalStack, lying.GridX, lying.GridY));
                }
                else if (left < totalStack)
                {
                    var rest = lying with { Item = lying.Item with { StackSize = (ushort)left } };
                    uint newId = ground.Redrop(rest, by, shared, alloc);
                    if (newId > seenMax) seenMax = newId;
                    replaced.Add((id, newId, rest));
                    priceEvents.Add((type, totalStack - left, lying.GridX, lying.GridY));
                }
                else
                {
                    // All matching tabs full: restore original item with same id (or remove if hidden by filter in solo).
                    if (removeHidden && filter is not null
                        && (!hasPeers || !shared)
                        && !KeepFromAutoRemove(type, lying.Item)
                        && !filter.Shows(FactsOf(player, type, lying.Item, areaLevel, 0)))
                        removed.Add(id);
                    else
                        ground.Restore(id, lying, by, shared, alloc);
                }
            }
        }

        state.AutoLootSeenId = seenMax;

        foreach (var (tabIndex, mut) in tabMutations)
        {
            if (mut.Now.Count == 0) continue;
            if (!player.StashOpen && !player.Connection.StashTabsSent.Contains(tabIndex)) continue;
            await Game.SendTabChange(player, stash, tabIndex, [.. mut.Gone], [.. mut.Now.Values],
                $"qol: auto-stashed dropped currency into tab {tabIndex}");
        }

        foreach (var (oldId, newId, rest) in replaced)
        {
            await Game.SendGroundItem(player, newId, rest, $"qol: partial auto-stash remainder 0x{oldId:x} -> 0x{newId:x}", justDropped: false);
            await Game.SendWorldRemoval(player, oldId, $"qol: auto-stashed part of 0x{oldId:x}");
        }

        foreach (uint id in removed)
            await Game.SendWorldRemoval(player, id, $"qol: auto-loot cleared 0x{id:x}");

        if (priceEvents.Count > 0)
            await NotifyAutoStashedPrices(player, state, priceEvents);
    }

    // ---- open a portal without requiring a Portal Scroll ----

    async Task OpenFreePortal(Player player, PlayerState state)
    {
        if (!_choices.FreePortalKey) return;
        if (player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return;
        var now = DateTime.UtcNow;
        if (now - state.LastPortalAt < TimeSpan.FromMilliseconds(400)) return;
        state.LastPortalAt = now;
        var pos = Program.PlayerOf(player).Position;
        await GameEvents.RequestPortal(player, pos.X, pos.Y, "QoL portal keybind");
    }
}
