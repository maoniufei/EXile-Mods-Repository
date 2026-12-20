using GameServer.Core.Protocol.Instance;

public sealed partial class QolMod
{
    const string CopiesTab = "传奇副本";
    const string LegacyCopiesTab = "Unique Copies";

    /// <summary>The "Unique Copies" quad tab, made the first time a copy needs it.</summary>
    static int CopiesTabOf(AccountStash stash, bool make)
    {
        var tab = stash.Records(null).FirstOrDefault(t => !t.Hidden && t.HiddenKey == 0
            && (t.Name.Equals(CopiesTab, StringComparison.OrdinalIgnoreCase) || t.Name.Equals(LegacyCopiesTab, StringComparison.OrdinalIgnoreCase)));
        if (tab is not null) return tab.Index;
        if (!make) return -1;
        int index = stash.AddTabs(7, 1, CopiesTab, 0xaf, 0x60, 0x25)[0];
        stash.Rename(index, CopiesTab);
        return index;
    }

    DateTime _nextRefill;

    /// <summary>A unique tab cell left empty by taking its unique out gets the next copy from the copies tab.</summary>
    async Task RefillUniques(Player player)
    {
        if (!_choices.UniqueCopies || !player.StashOpen || DateTime.UtcNow < _nextRefill) return;
        _nextRefill = DateTime.UtcNow.AddSeconds(1);
        var stash = Game.StashOf(player);
        int copies = CopiesTabOf(stash, make: false);
        var uniqueTab = stash.Records(null).FirstOrDefault(t => t.Type == 4 && !t.Hidden && t.HiddenKey == 0);
        if (copies < 0 || uniqueTab is null) return;
        foreach (var copy in stash.Inventory(copies).Items.ToList())
        {
            if (copy.Item.Rarity != ItemRarity.Unique) continue;
            int page = stash.UniqueDestination(uniqueTab.Index, copy.Item);
            if (page < 0 || stash.Inventory(page).Items.Any(i => stash.Holds(page, i.Item) && SameUnique(i.Item, copy.Item))) continue;
            (InventoryItem Placed, InventoryItem? Displaced)? placed = null;
            Saves.Atomically(() =>
            {
                if (stash.Take(copies, copy.Id) is not { } taken) return;
                placed = stash.Place(page, 0, 0, taken, Game.ShapeOf, out _);
                if (placed is null || placed.Value.Displaced is not null) stash.AddStacked(copies, taken.Item, Game.ShapeOf, out _);
            });
            if (placed is not { Displaced: null } done) continue;
            await Game.SendTabChange(player, stash, copies, [copy.Id], [], "qol: a unique copy leaves the copies tab");
            await Game.SendTabChange(player, stash, page, [], [done.Placed], "qol: a unique copy fills its unique tab cell");
        }
    }

    static bool SameUnique(Item a, Item b) => a.TypeHash == b.TypeHash && a.NameWords.SequenceEqual(b.NameWords);

    /// <summary>Unlocks every Crafting Bench recipe in the player's current league and syncs the flags live to the client.</summary>
    async Task UnlockAllCraftingRecipes(Player player)
    {
        var all = new HashSet<int>();
        foreach (int id in Program.Bench.UnlockFlags)
            if (id > 0) all.Add(id);
        if (GameServer.Core.ClientTables.Has("RecipeUnlockDisplay"))
        {
            foreach (var r in GameServer.Core.ClientTables.Table("RecipeUnlockDisplay"))
            {
                int id = r.Int("RecipeId");
                if (id > 0) all.Add(id);
            }
        }
        if (all.Count == 0)
        {
            Tell(player, "客户端数据中没有找到工艺台配方。");
            return;
        }
        var stashFlags = Game.StashOf(player).LeagueQuestFlags;
        var playerFlags = player.Character.LeagueQuestFlags;
        var missing = all.Where(id => !stashFlags.Contains(id) || !playerFlags.Contains(id)).OrderBy(id => id).ToList();
        if (missing.Count == 0)
        {
            Tell(player, $"当前赛季的 {all.Count} 个工艺台配方均已解锁。");
            return;
        }
        await Game.SetLeagueQuestFlags(player, missing, on: true);
        Tell(player, $"已解锁 {missing.Count} 个工艺台配方（本赛季共解锁 {all.Count} 个）。");
    }
}

public sealed partial class QolMod
{
    /// <summary>content/stacks.json: every stackable item to <see cref="Choices.StackSize"/> (65,535 at most: the client
    /// reads a stack as 16 bits), in the client and in the server's copy of its data, applied by the content patcher on
    /// the next start. Divination cards (a set is a full stack) and items that become another item at a full stack
    /// (shards, splinters) keep their own size; so do gold and microtransactions.</summary>
    void WriteStackPack(string owner, string folder)
    {
        int size = Math.Clamp(_choices.StackSize, 1, 65535);
        string file = Path.Combine(folder, "content", "stacks.json");
        string leceFile = Path.Combine(folder, "client-assets", "patches", "qol.datpatch.json");
        if (size <= 1)
        {
            if (File.Exists(file)) File.Delete(file);
            if (File.Exists(leceFile)) File.Delete(leceFile);
            return;
        }
        var tables = new[] { "CurrencyItems", "BaseItemTypes", "ItemClasses", "item_types" };
        if (!tables.All(GameServer.Core.ClientTables.Has)) return;
        var bases = GameServer.Core.ClientTables.Table("BaseItemTypes");
        var classes = GameServer.Core.ClientTables.Table("ItemClasses");
        var stockTypes = GameServer.Core.ClientTables.Table("item_types");
        var edits = new System.Text.Json.Nodes.JsonArray();
        var leceModify = new System.Text.Json.Nodes.JsonArray();
        int overlayCount = 0;
        var items = Program.Items;
        foreach (var r in GameServer.Core.ClientTables.Table("CurrencyItems"))
        {
            if (r.LongOrNull("BaseItemTypesKey") is not long b || b < 0 || b >= bases.Count) continue;
            var baseRow = bases[(int)b];
            string? id = baseRow.Text("Id");
            string cls = baseRow.LongOrNull("ItemClassesKey") is long k && k >= 0 && k < classes.Count ? classes[(int)k].Text("Id") ?? "" : "";
            // Already raised (a patched client.db) or never more than one: judged by the class and the full stack only.
            if (id is null || cls is "DivinationCard" or "Gold" or "Microtransaction" or "InstanceLocalItem" || r.LongOrNull("FullStack_BaseItemTypesKey") is not null) continue;
            // Only stock currency types keep their stack limit. A mod's appended currency (not listed in the stock
            // item_types table) owns its MaxStack: raising Forbidden Crafting's 20 to 65000 makes its loaded-row
            // check reject the catalog as a conflicting currency after a reload. Never emit edits for them either:
            // if the owning mod is later disabled in Waypoint, ContentPatch would fail to find that BaseItemTypes row.
            if (stockTypes.First("type", id) is null) continue;
            if (r.Int("StackSize") <= 1) continue;
            var set = new System.Text.Json.Nodes.JsonObject { ["StackSize"] = size };
            var leceFields = new System.Text.Json.Nodes.JsonObject { ["StackSize"] = size };
            if (r.Has("CurrencyTab_StackSize") && r.Int("CurrencyTab_StackSize") > 0)
            {
                set["CurrencyTab_StackSize"] = size;
                leceFields["CurrencyTab_StackSize"] = size;
            }
            edits.Add(new System.Text.Json.Nodes.JsonObject
            {
                ["table"] = "CurrencyItems",
                ["where"] = new System.Text.Json.Nodes.JsonObject { ["BaseItemTypesKey"] = new System.Text.Json.Nodes.JsonObject
                    { ["row"] = new System.Text.Json.Nodes.JsonObject { ["table"] = "BaseItemTypes", ["Id"] = id } } },
                ["set"] = set,
            });
            leceModify.Add(new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = id,
                ["fields"] = leceFields,
            });
            if (items?.ById(id) is { MaxStack: > 1 } bt && bt.MaxStack != size)
            {
                ItemCatalog.RegisterOverlay(owner, bt with { MaxStack = (ushort)size });
                overlayCount++;
            }
        }
        if (overlayCount > 0)
            _log($"qol: registered ItemCatalog MaxStack={size} runtime overlays on {overlayCount} stock currency type(s)");
        var pack = new System.Text.Json.Nodes.JsonObject { ["edits"] = edits };
        string text = "// Written by the qol mod from its settings (stackSize); edit the setting, not this file.\n"
            + pack.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = false }) + "\n";
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (!File.Exists(file) || File.ReadAllText(file) != text)
        {
            File.WriteAllText(file, text);
            _log($"content/stacks.json: {edits.Count} stackable item(s) to {size}; applied by the content patcher on the next start");
        }
        var leceDoc = new System.Text.Json.Nodes.JsonObject
        {
            ["schemaVersion"] = 1,
            ["modId"] = "qol",
            ["tables"] = new System.Text.Json.Nodes.JsonObject
            {
                ["CurrencyItems"] = new System.Text.Json.Nodes.JsonObject { ["modify"] = leceModify }
            }
        };
        string leceText = (leceDoc.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n")
            .Replace("\r\n", "\n");
        Directory.CreateDirectory(Path.GetDirectoryName(leceFile)!);
        if (!File.Exists(leceFile) || File.ReadAllText(leceFile).Replace("\r\n", "\n") != leceText)
            File.WriteAllText(leceFile, leceText);
    }
}
