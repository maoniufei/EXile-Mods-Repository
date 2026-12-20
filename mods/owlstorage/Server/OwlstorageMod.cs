using System.Buffers.Binary;
using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Program;

namespace GameServer.Mods.Owlstorage;

/// <summary>
/// Owlstorage: /owlstorage &lt;currency&gt; applies one currency from the personal stash to the nearest strongbox or
/// essence monolith, through the same world-object currency handler a client click uses. The handler still decides
/// whether the currency is allowed and rolls its effect; the mod only supplies the stash stack as its payment source.
/// </summary>
public sealed class OwlstorageMod : IMod, IDisposable
{
    const string CommandName = "owlstorage";
    const string Usage = "/owlstorage <currency> — use one currency from your personal stash on the nearest strongbox, essence monolith or Vaal side area entrance (for example: /owlstorage Chaos Orb)";
    static readonly byte[] BagRows = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory];

    sealed class Pending
    {
        public required uint TargetId { get; init; }
        public required uint InventoryId { get; init; }
        public required uint ItemId { get; init; }
        public required AccountStash Stash { get; init; }
        public required int Tab { get; init; }
        public required InventoryItem Stack { get; init; }
        public bool Consumed { get; set; }
    }

    readonly ConcurrentDictionary<Player, Pending> pending = new();
    readonly HashSet<Player> preloaded = [];
    IModContext mod = null!;

    public void Load(IModContext context)
    {
        mod = context;
        GameEvents.WorldObjectCurrencySources.Add(mod.Manifest.Id, FindSource);
        GameEvents.BeforeEnterMessages.Add(mod.Manifest.Id, BeforeEnter);
        // AreaTick re-checks its subscribers when the event revision changes, so this also tops up a player whose
        // area was already loaded when the mod was (re)loaded or enabled.
        GameEvents.AreaTick.Add(mod.Manifest.Id, GameEvents.Always(EnsurePreloaded));
        GameEvents.Command(mod.Manifest.Id, CommandName, Usage, Run, "currency");
    }

    public void Dispose()
    {
        pending.Clear();
        lock (preloaded) preloaded.Clear();
    }

    WorldObjectCurrencySource? FindSource(WorldObjectCurrencySourceContext context)
    {
        if (pending.TryGetValue(context.Player, out var p)
            && context.TargetObjectId == p.TargetId && context.InventoryId == p.InventoryId && context.ItemId == p.ItemId)
        {
            return new()
            {
                InventoryId = p.InventoryId,
                Stack = p.Stack,
                Consume = description =>
                {
                    // Still the request this command made, and still a tab the player may take from.
                    if (!pending.TryGetValue(context.Player, out var current) || !ReferenceEquals(current, p)
                        || !p.Stash.IsShownTab(p.Tab) || p.Stash.TabType(p.Tab) is StashRules.Trade or StashRules.Folder
                        || p.Stash.PayOne(p.Tab, p.Stack, allowPublic: true) is not { } paid)
                        return null;
                    p.Consumed = true;
                    return () => Game.SendStashPayment(context.Player, p.Stash, paid);
                },
            };
        }

        // The client's own quick-use buttons work from the inventories it has been sent. On entering an area we send
        // the personal tabs that hold stackable currency (see BeforeEnter), so a button can name either the exact stack
        // (0x74: tab inventory id and item id) or the currency type (0x79). Only tabs this connection has actually
        // been sent are used here.
        var player = context.Player;
        var stash = Game.PersonalStashOf(player);
        if (stash.IsTrade || stash.IsGuild) return null;
        var catalog = Game.ItemsFor(player);
        if (context.InventoryId != 0 && context.ItemId != 0)
        {
            int tab = stash.TabOf(context.InventoryId) ?? -1;
            if (tab < 0 || !Game.HasTabSent(player, stash, tab) || !stash.IsShownTab(tab)
                || stash.TabType(tab) is StashRules.Trade or StashRules.Folder) return null;
            var entry = stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == context.ItemId);
            if (entry is null || entry.Item.StackSize == 0
                || catalog.ByHash(entry.Item.TypeHash) is not { Class: "StackableCurrency" }) return null;
            return Payable(player, stash, tab, entry);
        }
        if (context.CurrencyTypeHash != 0)
        {
            foreach (var tab in StashTabs(stash))
            {
                if (!Game.HasTabSent(player, stash, tab)) continue;
                var entry = stash.Inventory(tab).Items.FirstOrDefault(i =>
                    i.Item.TypeHash == context.CurrencyTypeHash && i.Item.StackSize > 0);
                if (entry is not null) return Payable(player, stash, tab, entry);
            }
        }
        return null;
    }

    static IEnumerable<ushort> StashTabs(AccountStash stash) => stash.Records(null)
        .Where(t => stash.IsShownTab(t.Index) && t.Type != StashRules.Trade && t.Type != StashRules.Folder)
        .OrderByDescending(t => t.Type == StashRules.Currency).ThenBy(t => t.Index)
        .Select(t => t.Index);

    static WorldObjectCurrencySource Payable(Player player, AccountStash stash, int tab, InventoryItem stack) => new()
    {
        InventoryId = stash.InventoryOf(tab),
        Stack = stack,
        Consume = description =>
        {
            if (!stash.IsShownTab(tab) || stash.TabType(tab) is StashRules.Trade or StashRules.Folder
                || stash.PayOne(tab, stack, allowPublic: true) is not { } paid) return null;
            return () => Game.SendStashPayment(player, stash, paid);
        },
    };

    // The client's strongbox quick-use buttons scan the inventories it knows about. Give it the personal tabs that
    // contain stackable currency before 0x21 enters the area; the same early 0xc0 rows price checks use in hubs. The
    // tab is marked as loaded, so opening the stash later sends only its 0xc8 loaded marker. Tabs without such an
    // item are left to the normal stash panel (0xc7). No gameplay rule is changed here: the target handlers still
    // accept or refuse each currency as before, and the payment source above is the only way a closed stash is spent.
    async Task EnsurePreloaded(Player player, double _)
    {
        bool first;
        lock (preloaded) first = preloaded.Add(player);
        if (!first) return;
        foreach (var (log, message) in PreloadMessages(player))
            await Send(player, message, log);
    }

    IEnumerable<(string Log, byte[] Message)> BeforeEnter(Player player) => PreloadMessages(player);

    IEnumerable<(string Log, byte[] Message)> PreloadMessages(Player player)
    {
        if (player.Closed || player.LeavingArea) yield break;
        var stash = Game.PersonalStashOf(player);
        if (stash.IsTrade || stash.IsGuild) yield break;
        var catalog = Game.ItemsFor(player);
        for (int tab = 0; tab < stash.Count; tab++)
        {
            if (!stash.IsShownTab(tab) || stash.TabType(tab) is StashRules.Trade or StashRules.Folder) continue;
            var (slot, inside) = stash.Inventory(tab);
            if (!inside.Any(i => catalog.ByHash(i.Item.TypeHash) is { Class: "StackableCurrency" })) continue;
            if (!Game.MarkTabSent(player, stash, tab)) continue;
            player.Connection.StashTabsPreloadedOnly.Add(tab);
            yield return ($"0x00c0 stash tab {tab} inventory {stash.InventoryOf(tab)}: {inside.Count} item(s) (Owlstorage quick use)",
                InstanceInventories.AddInventory(stash.InventoryOf(tab), slot, 0, inside,
                    flags: (byte)(slot.Flags | InstanceInventories.FlagAccount)));
        }
    }

    async Task Run(Player player, string[] args)
    {
        if (!mod.Lifetime.IsActive || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        string query = string.Join(" ", args).Trim().Trim('"').Trim();
        if (query.Length == 0)
        {
            await player.Commands!.Reply(Usage);
            return;
        }
        if (pending.ContainsKey(player))
        {
            await player.Commands!.Reply("/owlstorage is already handling a request.");
            return;
        }

        var catalog = Game.ItemsFor(player);
        var items = Game.ItemsOf(player);
        var stash = Game.PersonalStashOf(player);
        if (stash is null || stash.IsTrade || stash.IsGuild)
        {
            await player.Commands!.Reply("/owlstorage needs your personal stash.");
            return;
        }

        // The Currency tab comes first, then the other tabs in stash order. Hidden and non-panel pages are not read.
        var tabs = stash.Records(null)
            .Where(t => stash.IsShownTab(t.Index) && t.Type != StashRules.Trade && t.Type != StashRules.Folder)
            .OrderByDescending(t => t.Type == StashRules.Currency).ThenBy(t => t.Index)
            .ToList();
        var stacks = new List<(ItemCatalog.BaseType Type, int Tab, InventoryItem Entry)>();
        foreach (var tab in tabs)
            foreach (var entry in stash.Inventory(tab.Index).Items)
                if (entry.Item.StackSize > 0 && catalog.ByHash(entry.Item.TypeHash) is { Class: "StackableCurrency" } type)
                    stacks.Add((type, tab.Index, entry));
        var bags = new List<(ItemCatalog.BaseType Type, byte Row, InventoryItem Entry)>();
        foreach (byte row in BagRows)
            foreach (var entry in items.Items(row))
                if (entry.Item.StackSize > 0 && !entry.Item.Stolen && !items.IsOffered(entry.Id)
                    && catalog.ByHash(entry.Item.TypeHash) is { Class: "StackableCurrency" } type)
                    bags.Add((type, row, entry));

        var available = stacks.Select(s => s.Type).Concat(bags.Select(b => b.Type)).DistinctBy(t => t.Hash).ToList();
        var exact = available.Where(t => t.Name.Equals(query, StringComparison.OrdinalIgnoreCase)
            || t.Id.Equals(query, StringComparison.OrdinalIgnoreCase)).ToList();
        var matches = exact.Count > 0
            ? exact
            : available.Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0)
        {
            await player.Commands!.Reply($"No currency matching \"{query}\" is in your bags or personal stash; nothing was used.");
            return;
        }
        if (matches.Count > 1)
        {
            await player.Commands!.Reply($"More than one currency matches \"{query}\": "
                + string.Join(", ", matches.Take(8).Select(t => t.Name)) + ". Use a full name.");
            return;
        }

        var currency = matches[0];
        var carried = bags.LastOrDefault(b => b.Type.Hash == currency.Hash);
        if (!TryNearestTarget(player, out uint targetId, out TargetKind kind))
        {
            await player.Commands!.Reply("No currency-modifiable strongbox, essence monolith or Vaal side area entrance is within the normal interaction range.");
            return;
        }

        if (carried.Entry is not null)
        {
            uint bagInventory = PlayerInventories.InventoryId(carried.Row);
            bool handled = await UseOnTarget(player, kind, bagInventory, carried.Entry.Id, targetId);
            bool used = !Game.ItemsOf(player).Items(carried.Row)
                .Any(i => i.Id == carried.Entry.Id && i.Item.StackSize >= carried.Entry.Item.StackSize);
            await player.Commands!.Reply(!handled
                ? "The target could not handle the currency; nothing was used."
                : used
                    ? $"Used 1 {currency.Name} from your bags on the nearest {TargetName(kind)}."
                    : "No currency was used.");
            return;
        }

        var source = stacks.First(s => s.Type.Hash == currency.Hash);
        var request = new Pending
        {
            TargetId = targetId, InventoryId = stash.InventoryOf(source.Tab), ItemId = source.Entry.Id,
            Stash = stash, Tab = source.Tab, Stack = source.Entry,
        };
        if (!pending.TryAdd(player, request))
        {
            await player.Commands!.Reply("/owlstorage is already handling a request.");
            return;
        }
        try
        {
            bool handled = await UseOnTarget(player, kind, request.InventoryId, request.ItemId, request.TargetId);
            if (!handled)
                await player.Commands!.Reply("The target could not handle the currency; nothing was used.");
            else if (request.Consumed)
                await player.Commands!.Reply($"Used 1 {currency.Name} from your stash on the nearest {TargetName(kind)}.");
            else
                await player.Commands!.Reply("No currency was used.");
        }
        finally
        {
            pending.TryRemove(player, out _);
        }
    }

    enum TargetKind { Strongbox, Essence, VaalSideArea }

    static string TargetName(TargetKind kind) => kind switch
    {
        TargetKind.Essence => "essence monolith",
        TargetKind.VaalSideArea => "Vaal side area entrance",
        _ => "strongbox",
    };

    /// <summary>The same C→S 0x74 request an explicit currency click sends: inventory id, item id, target object id.</summary>
    static async Task<bool> UseOnTarget(Player player, TargetKind kind, uint inventoryId, uint itemId, uint targetId)
    {
        var message = new byte[InstanceItems.UseItemOnObjectLength];
        BinaryPrimitives.WriteUInt16BigEndian(message, InstanceItems.UseItemOnObjectId);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(2), inventoryId);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(6), itemId);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(10), targetId);
        return kind == TargetKind.Essence
            ? await MapEssences.UseItemOn(player, message)
            : kind == TargetKind.VaalSideArea
                ? await VaalSideAreas.UseOrb(player, message)
                : await MapStrongboxes.UseItemOn(player, message);
    }

    /// <summary>The nearest strongbox, essence monolith or Vaal side area entrance whose position is in reach.
    /// The handler re-checks the target's state, ownership, distance and currency rules.</summary>
    static bool TryNearestTarget(Player player, out uint targetId, out TargetKind kind)
    {
        targetId = 0;
        kind = TargetKind.Strongbox;
        var boxes = StrongboxCatalog.All.Select(t => InstanceEntities.ObjectTypeHash(t.Id)).ToHashSet();
        uint essenceType = InstanceEntities.ObjectTypeHash(MapEssences.Type);
        var (px, py) = player.Walk.Position(Game.AreaTime(player));
        int best = int.MaxValue;
        foreach (var (id, typeHash, blob) in player.Area.Objects.SnapshotCreates())
        {
            bool isBox = boxes.Contains(typeHash);
            if (!isBox && typeHash != essenceType || blob.Length < 10) continue;
            // Both strongboxes (QuestObject) and the main monolith start their blob with two base-data bytes, then
            // Positioned's X and Y (little-endian). The normal interaction range is the same 20 cells the handler uses.
            int x = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(2));
            int y = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(6));
            if (!PlayerWalk.InWalkUpRange((px, py), (x, y), 20)) continue;
            int dx = x - px, dy = y - py, distance = dx * dx + dy * dy;
            if (distance >= best) continue;
            best = distance;
            targetId = id;
            kind = isBox ? TargetKind.Strongbox : TargetKind.Essence;
        }
        // Vaal side area entrances are area transitions (not retained object creates), and currency changes their
        // ObjectMagicProperties just as it changes a box's. Their own handler still checks the map mod and ownership.
        foreach (var (id, gate) in player.Layout.AreaTransitions)
        {
            if (gate.Kind != 2 || !AreaTransitionCatalog.IsVaalSideArea(gate.DestinationHash16)) continue;
            if (!PlayerWalk.InWalkUpRange((px, py), (gate.GridX, gate.GridY), 20)) continue;
            int dx = gate.GridX - px, dy = gate.GridY - py, distance = dx * dx + dy * dy;
            if (distance >= best) continue;
            best = distance;
            targetId = id;
            kind = TargetKind.VaalSideArea;
        }
        return targetId != 0;
    }
}
