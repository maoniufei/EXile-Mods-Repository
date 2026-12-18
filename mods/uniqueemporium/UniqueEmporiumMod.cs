using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

public sealed partial class UniqueEmporiumMod : IMod
{
    internal const string ModId = "uniqueemporium";

    static readonly ConditionalWeakTable<Item, object> SkipAnyUniqueMarker = new();
    internal static IModContext? ModContext;
    internal static Action<string> Log = _ => { };
    internal static EmporiumSettings Settings = new();

    public sealed class EmporiumSettings
    {
        public DropSettings Drops { get; set; } = new();
        public LootFilterSettings LootFilter { get; set; } = new();
        public KeybindSettings Keybinds { get; set; } = new();
    }

    public sealed class LootFilterSettings
    {
        public bool BypassLootFilter { get; set; } = true;
        public bool ShowGroundSymbol { get; set; } = true;
        public string FilterFolder { get; set; } = "";
    }

    public sealed class KeybindSettings
    {
        public string OuroborosWheel { get; set; } = "Ctrl+Shift+O";
    }

    public sealed class DropSettings
    {
        public bool Enabled { get; set; } = true;
        public double DropRateMultiplier { get; set; } = 1.0;
        public double DirectChaseChance { get; set; } = 0.0012;
        public int MinAreaLevel { get; set; } = 68;
        public bool UnidentifiedOnDrop { get; set; } = true;
    }

    internal static void ReloadSettings()
    {
        if (ModContext is null) return;
        try
        {
            var loaded = ModContext.Settings<EmporiumSettings>();
            Settings = loaded ?? new EmporiumSettings();
            Settings.Drops ??= new DropSettings();
            Settings.LootFilter ??= new LootFilterSettings();
            Settings.Keybinds ??= new KeybindSettings();
            Settings.LootFilter.FilterFolder ??= "";
            Settings.Drops.DropRateMultiplier = Math.Clamp(Settings.Drops.DropRateMultiplier, 0.0, 100.0);
            Settings.Drops.DirectChaseChance = Math.Clamp(Settings.Drops.DirectChaseChance, 0.0, 1.0);
            Settings.Drops.MinAreaLevel = Math.Clamp(Settings.Drops.MinAreaLevel, 1, 100);
        }
        catch (Exception ex)
        {
            Log($"uniqueemporium: failed to load settings ({ex.Message}); using defaults.");
            Settings = new EmporiumSettings();
        }
        ReregisterDropWeights(ModContext.Manifest.Id);
        Log(SyncLootFilters());
        LastGroundSymbolSignature.Clear();
    }

    public void Load(IModContext mod)
    {
        ModContext = mod;
        Log = mod.Log;
        string owner = mod.Manifest.Id;

        ReloadSettings();
        RegisterVisualsAndUniques(owner);
        RegisterStatsHooks(owner);
        RegisterCombatHooks(owner);
        RegisterCompanionHooks(owner);
        RegisterLeagueContentHooks(owner);
        RegisterOuroborosUiHooks(owner);
        RegisterCommands(owner);
        Log(SyncLootFilters());

        Log($"LootSloots Wonderous Community Unique Antiques Emporium loaded ({AllEntries.Count} T1-T0 uniques registered via UniqueCatalog overlays, drop mult={Settings.Drops.DropRateMultiplier:F2}x).");
    }

    internal static void Tell(Player player, string message)
    {
        try
        {
            _ = Program.PlayerOf(player).Tell(message);
        }
        catch
        {
            // Ignore disconnected/closing player chat errors.
        }
    }

    internal static string? EmporiumNameOf(Item? item)
    {
        if (item is null || item.Rarity != ItemRarity.Unique) return null;
        if (item.CustomName is { Length: > 0 } cn && ByName.ContainsKey(cn))
            return cn;
        if (item.NameWords.Count > 0 && ByWordHash.TryGetValue(item.NameWords[0], out var def))
            return def.Name;
        return null;
    }

    internal static bool HasEmporiumItem(Player player, string name, out InventoryItem? found)
    {
        var inv = Game.ItemsOf(player);
        foreach (byte row in AllOwnedRows)
        {
            foreach (var entry in inv.Items(row))
            {
                if (string.Equals(EmporiumNameOf(entry.Item), name, StringComparison.OrdinalIgnoreCase))
                {
                    found = entry;
                    return true;
                }
            }
        }
        found = null;
        return false;
    }

    internal static int CountEmporiumEquipped(Player player, string name)
    {
        var inv = Game.ItemsOf(player);
        int count = 0;
        foreach (byte row in ActiveEquipmentAndJewelRows)
        {
            foreach (var entry in inv.Items(row))
            {
                if (row == PlayerInventories.Weapon2 || row == PlayerInventories.Offhand2) continue;
                if (string.Equals(EmporiumNameOf(entry.Item), name, StringComparison.OrdinalIgnoreCase))
                    count++;
            }
        }
        return count;
    }

    internal static bool HasEquippedEmporium(Player player, string name) =>
        CountEmporiumEquipped(player, name) > 0;

    internal static bool IsMapOrStrandArea(Player player)
    {
        if (Game.InTown(player) || player.Layout is null) return false;
        return Game.MapRunOf(player) is not null
            || Game.MapDevices.IsMapArea(player.Layout.Hash)
            || player.Layout.Id.StartsWith("MapWorlds", StringComparison.OrdinalIgnoreCase)
            || player.Layout.Id.Contains("Strand", StringComparison.OrdinalIgnoreCase);
    }

    internal static MapMods? ActiveMapModsOf(Player player)
    {
        if (Game.MapModsOf(player) is { } mm) return mm;
        if (!IsMapOrStrandArea(player)) return null;
        if (player.Instance?.KeptAreaStats is { Count: > 0 } kept)
            return new MapMods(kept);
        if (Game.MapRunOf(player) is { } run)
            return run.Mods;
        return MapMods.None;
    }

    static readonly HashSet<uint> NonExplicitMapMetadataStats =
    [
        Stat.MapRarity,
        Stat.MapIsCorrupted,
        Stat.MapActiveAtlasPassiveTreeIndex,
        Stat.MapNumberOfExplicitMods,
        Stat.TotalNumberOfMapMods,
        Stat.MapNumFragments,
        Stat.MapTotalScarabTiers,
        Stat.MapItemDropQuantityPlusPct,
        Stat.MapItemDropRarityPlusPct,
        Stat.MapPackSizePlusPct,
        Stat.MapImplicitItemDropQuantityPlusPct,
        Stat.MapImplicitItemDropRarityPlusPct,
        Stat.MapImplicitPackSizePlusPct,
        Stat.MapUnscaledItemDropQuantityPlusPct,
        Stat.MapUnscaledItemDropRarityPlusPct,
        Stat.MapUnscaledPackSizePlusPct,
        MonsterModCatalog.MapHiddenLifeStat,
        MonsterModCatalog.MapHiddenDamageStat,
    ];

    internal static int CountActiveMapExplicitMods(Player player, MapMods mapMods)
    {
        int count = mapMods.Get(Stat.MapNumberOfExplicitMods);
        if (count <= 0 && Game.MapRunOf(player) is { } run)
            count = run.Mods.ExplicitMods.Count;
        if (count > 0) return count;

        int gameplayCount = 0;
        foreach (var (statId, value) in mapMods.Stats)
        {
            if (value == 0 || NonExplicitMapMetadataStats.Contains(statId)) continue;
            gameplayCount++;
        }
        return gameplayCount > 0 ? Math.Clamp(gameplayCount, 1, 12) : 0;
    }

    internal static IEnumerable<(byte Row, InventoryItem Entry)> ActiveEquipment(Player player)
    {
        var inv = Game.ItemsOf(player);
        foreach (byte row in EquipmentRows)
        {
            foreach (var entry in inv.Items(row))
                yield return (row, entry);
        }
    }

    internal static IEnumerable<(byte Row, InventoryItem Entry)> ActiveJewels(Player player)
    {
        var inv = Game.ItemsOf(player);
        var allocated = new HashSet<ushort>(player.Character.Passives);
        var tree = Program.Passives;
        foreach (var entry in inv.Items(PlayerInventories.PassiveJewels))
        {
            int cell = entry.X;
            if (tree.JewelNodeForSlot(cell) is { } normalNode && !allocated.Contains(normalNode))
                continue;
            if (tree.ClusterNodeForSlot(cell) is { } clusterNode && !player.Character.ClusterPassives.Contains(clusterNode))
                continue;
            yield return (PlayerInventories.PassiveJewels, entry);
        }
    }

    internal static IEnumerable<Item> ActiveAbyssJewels(Player player)
    {
        foreach (var (_, entry) in ActiveEquipment(player))
        {
            foreach (var socket in entry.Item.Sockets)
            {
                if (socket.Gem is { } jewel && Game.ItemsFor(player).ByHash(jewel.TypeHash)?.Class == "AbyssJewel")
                    yield return jewel;
            }
        }
    }

    internal static async Task GiveItemAsync(Player player, Item item, string label)
    {
        try
        {
            var inventory = Game.ItemsOf(player);
            byte row = PlayerInventories.MainInventory;
            if (Game.ShapeOf(item) is { } shape && inventory.FreeCell(row, shape.Width, shape.Height, Game.ShapeOf) is { } cell)
            {
                var placed = inventory.Add(row, cell.X, cell.Y, item);
                await Program.Send(
                    player,
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inventory.NextRevision(row), [], [placed]),
                    $"uniqueemporium: {label} into inventory");
                return;
            }

            SkipAnyUniqueMarker.AddOrUpdate(item, new object());
            var (x, y) = Program.PlayerOf(player).Position;
            var lying = new WorldItemObject(x, y, item);
            uint id = player.Instance.Ground.Add(lying, player);
            await Game.SendGroundItem(player, id, lying, $"uniqueemporium: drop {label} (0x{id:x})", justDropped: true);
        }
        catch (Exception ex)
        {
            Log($"GiveItemAsync({label}) failed: {ex.Message}");
        }
    }

    static readonly byte[] EquipmentRows =
    [
        PlayerInventories.BodyArmour,
        PlayerInventories.Weapon1,
        PlayerInventories.Offhand1,
        PlayerInventories.Helmet,
        PlayerInventories.Gloves,
        PlayerInventories.Boots,
        PlayerInventories.Amulet,
        PlayerInventories.Ring1,
        PlayerInventories.Ring2,
        PlayerInventories.Belt,
    ];

    static readonly byte[] ActiveEquipmentAndJewelRows =
    [
        PlayerInventories.BodyArmour,
        PlayerInventories.Weapon1,
        PlayerInventories.Offhand1,
        PlayerInventories.Helmet,
        PlayerInventories.Gloves,
        PlayerInventories.Boots,
        PlayerInventories.Amulet,
        PlayerInventories.Ring1,
        PlayerInventories.Ring2,
        PlayerInventories.Belt,
        PlayerInventories.Flask,
        PlayerInventories.PassiveJewels,
        54, // Heist Trinket
        62, // Atlas Idol vanilla panel
        89, // Atlas Idol board
        78, // Sanctum Special Relic
    ];

    static readonly byte[] AllOwnedRows =
    [
        PlayerInventories.MainInventory,
        PlayerInventories.BodyArmour,
        PlayerInventories.Weapon1,
        PlayerInventories.Offhand1,
        PlayerInventories.Helmet,
        PlayerInventories.Gloves,
        PlayerInventories.Boots,
        PlayerInventories.Amulet,
        PlayerInventories.Ring1,
        PlayerInventories.Ring2,
        PlayerInventories.Belt,
        PlayerInventories.Flask,
        PlayerInventories.PassiveJewels,
        54,
        62,
        89,
        78,
    ];
}
