using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueEmporiumMod
{
    static readonly (string Id, string Label)[] T0CurrenciesForTesting =
    [
        ("Metadata/Items/Currency/LocalExileUnwrittenOrb", "Orb of the Unwritten"),
        ("Metadata/Items/Currency/LocalExileKalandraTears", "Tears of Kalandra"),
        ("Metadata/Items/Scarabs/LocalExileScarabApocrypha", "Horned Scarab of the Apocrypha"),
        ("Metadata/Items/Scarabs/LocalExileScarabKaleidoscope", "Horned Scarab of the Kaleidoscope"),
    ];

    static void RegisterCommands(string owner)
    {
        GameEvents.Command(
            owner,
            "emporium",
            "/emporium all | give <name> | list | rates | reloadsettings | vs [form] | mirror | monolith | wheel [open | add <name> | remove <name> | clear | list] | abacus [gold|slot] | chief <notable>",
            HandleCommandAsync);

        GameEvents.Command(
            owner,
            "vs",
            "/vs [blade|bow|wand|staff|2hsword|2haxe|2hmace] - Shift Void Sunder into any weapon form (no args cycles)",
            HandleVoidSunderCommandAsync);
    }

    static async Task HandleCommandAsync(Player player, string[] args)
    {
        if (args.Length == 0 || args[0].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            Tell(player, "LootSloots Unique Emporium: /emporium all | /emporium give <name> | /emporium list | /emporium rates | /emporium reloadsettings | /vs [blade|bow|wand|staff|2hsword|2haxe|2hmace] | /emporium mirror | /emporium monolith | /emporium wheel [open|add|remove|clear|list] | /emporium abacus [gold|slot] | /emporium chief <notable>");
            return;
        }

        string sub = args[0].ToLowerInvariant();
        if (sub == "rates")
        {
            var ds = Settings.Drops;
            var lf = Settings.LootFilter;
            double mult = ds.Enabled ? ds.DropRateMultiplier : 0.0;
            Tell(player, $"Emporium Drops: enabled={ds.Enabled}, multiplier={ds.DropRateMultiplier:F2}x (effective weight {0.0014 * mult:F5}; HH/MB parity ~0.00112), directChaseChance={ds.DirectChaseChance:P3} on Unique/Boss, minAreaLevel={ds.MinAreaLevel}, unidentifiedOnDrop={ds.UnidentifiedOnDrop}, bypassLootFilter={lf.BypassLootFilter}, showGroundSymbol={lf.ShowGroundSymbol}.");
            return;
        }
        if (sub == "reloadsettings")
        {
            ReloadSettings();
            var ds = Settings.Drops;
            var lf = Settings.LootFilter;
            await PushGroundSymbolsIfChangedAsync(player, force: true);
            Tell(player, $"Reloaded Unique Emporium settings: enabled={ds.Enabled}, multiplier={ds.DropRateMultiplier:F2}x, directChaseChance={ds.DirectChaseChance:P3}, minAreaLevel={ds.MinAreaLevel}, unidentifiedOnDrop={ds.UnidentifiedOnDrop}, bypassLootFilter={lf.BypassLootFilter}, showGroundSymbol={lf.ShowGroundSymbol}.");
            return;
        }
        if (sub is "vs" or "voidsunder")
        {
            await HandleVoidSunderCommandAsync(player, args.Skip(1).ToArray());
            return;
        }
        if (sub == "list")
        {
            Tell(player, $"Unique Emporium ({AllEntries.Count} uniques):");
            foreach (var chunk in AllEntries.Select((e, i) => $"{i + 1}. {e.Name}").Chunk(6))
                Tell(player, "  " + string.Join(" | ", chunk));
            return;
        }

        if (sub == "all")
        {
            int count = 0;
            foreach (var entry in AllEntries)
            {
                if (CreateEmporiumItem(player, entry, Random.Shared) is { } item)
                {
                    await GiveItemAsync(player, item, entry.Name);
                    count++;
                }
            }

            // Also drop the 4 new Exciting Items T0 Currencies & Scarabs if registered!
            var catalog = Game.ItemsFor(player);
            int orbsCount = 0;
            foreach (var (id, label) in T0CurrenciesForTesting)
            {
                if (catalog.Find(id) is { Supported: true } bt)
                {
                    var stack = ItemCatalog.Create(bt) with { StackSize = Math.Min((ushort)5, Math.Max((ushort)1, bt.MaxStack)) };
                    await GiveItemAsync(player, stack, label);
                    orbsCount++;
                }
            }

            if (orbsCount > 0) Tell(player, $"Spawned all {count} Emporium Uniques + {orbsCount} T0 Currencies/Scarabs (in inventory or at your feet).");
            else Tell(player, $"Spawned all {count} Emporium Uniques (in inventory or at your feet).");
            await PushMegalomaniaMirrorStateAsync(player);
            await PushMonolithStateAsync(player);
            return;
        }

        if (sub == "give")
        {
            if (args.Length < 2) { Tell(player, "Usage: /emporium give <name>"); return; }
            string query = string.Join(' ', args.Skip(1));

            // Check Emporium uniques first
            var match = AllEntries.FirstOrDefault(e => e.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                ?? AllEntries.FirstOrDefault(e => e.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
            if (match is not null && CreateEmporiumItem(player, match, Random.Shared) is { } created)
            {
                await GiveItemAsync(player, created, match.Name);
                Tell(player, $"Spawned unique: {match.Name}.");
                if (match.Name == Uniques.MegalomaniasMirror)
                    await PushMegalomaniaMirrorStateAsync(player);
                else if (match.Name == Uniques.ShardFracturedMonolith || match.Name == Uniques.ShardShatteredMonolith)
                    await PushMonolithStateAsync(player);
                return;
            }

            // Check T0 Currencies & Scarabs
            var catalog = Game.ItemsFor(player);
            foreach (var (id, label) in T0CurrenciesForTesting)
            {
                if (label.Contains(query, StringComparison.OrdinalIgnoreCase) && catalog.Find(id) is { Supported: true } bt)
                {
                    var stack = ItemCatalog.Create(bt) with { StackSize = Math.Min((ushort)5, Math.Max((ushort)1, bt.MaxStack)) };
                    await GiveItemAsync(player, stack, label);
                    Tell(player, $"Spawned {label}.");
                    return;
                }
            }

            Tell(player, $"No Unique Emporium item matched '{query}'. Try '/emporium list'.");
            return;
        }

        if (sub == "mirror")
        {
            await PushMegalomaniaMirrorStateAsync(player);
            var dtos = BuildMegalomaniaMirrorDtos(player);
            if (dtos.Count == 0)
            {
                Tell(player, "No Megalomania's Mirror found in your Passive Tree jewel sockets or main inventory.");
                return;
            }
            Tell(player, $"Megalomania's Mirror ({dtos.Count} found):");
            for (int i = 0; i < dtos.Count; i++)
            {
                var d = dtos[i];
                Tell(player, $"  #{i + 1} (ItemId={d.ItemId}, Active 50% Echoes: {d.ActiveEchoes}/{d.MaxEchoes}):");
                foreach (string line in d.Lines)
                    Tell(player, $"    - {line}");
            }
            return;
        }

        if (sub == "monolith")
        {
            await PushMonolithStateAsync(player);
            var dtos = BuildMonolithDtos(player);
            if (dtos.Count == 0)
            {
                Tell(player, "No Shard of the Fractured/Shattered Monolith found in your Passive Tree jewel sockets or main inventory.");
                return;
            }
            Tell(player, $"Monolith Jewels ({dtos.Count} found):");
            for (int i = 0; i < dtos.Count; i++)
            {
                var d = dtos[i];
                Tell(player, $"  #{i + 1} {d.Title} ({d.ScalePct}%, ItemId={d.ItemId}, Transformed Minor Passives: {d.TransformedCount}):");
                foreach (string line in d.Lines)
                    Tell(player, $"    - {line}");
            }
            return;
        }

        if (sub == "abacus")
        {
            string mode = args.Length > 1 ? args[1].ToLowerInvariant() : "";
            if (mode == "gold")
            {
                SetAbacusMode(player, true);
                Tell(player, "The Undertaker's Abacus: Life Pool switched to Account Gold.");
            }
            else if (mode == "slot")
            {
                SetAbacusMode(player, false);
                Tell(player, "The Undertaker's Abacus: Life Pool switched to Top-Left Inventory Slot (0,0) currency stack.");
            }
            else
            {
                Tell(player, "Usage: /emporium abacus gold | /emporium abacus slot");
            }
            return;
        }

        if (sub == "chief")
        {
            if (args.Length < 2) { Tell(player, "Usage: /emporium chief <allocated +30 attribute notable>"); return; }
            string q = string.Join(' ', args.Skip(1));
            var tree = Program.Passives;
            var alloc = player.Character.Passives;
            var hit = alloc.Select(id => tree.Find(id))
                .FirstOrDefault(n => n is { IsNotable: true } && n.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (hit is null)
            {
                Tell(player, $"Could not find allocated Notable matching '{q}'. Allocate a +30 Attribute Notable first.");
                return;
            }
            ApplyAncestralChief(player, hit.GraphId);
            Tell(player, $"Applied Tattoo of the Ancestral Chief onto '{hit.Name}' (all other Tattoos +100% effect, adjacent Tattoos retain original node stats).");
            return;
        }

        if (sub == "wheel")
        {
            string wSub = args.Length > 1 ? args[1].ToLowerInvariant() : "open";
            if (wSub == "open")
            {
                await OpenOuroborosUiAsync(player);
                return;
            }
            if (wSub == "clear")
            {
                ClearOuroborosNodes(player);
                await RefreshOuroborosEffectsAsync(player);
                if (Client.For(player) is { Connected: true } wch)
                    await PushOuroborosStateAsync(player, wch);
                Tell(player, "Cleared The Ouroboros Wheel passives.");
                return;
            }
            if (wSub == "list")
            {
                var cur = GetOuroborosSelectedNodes(player);
                var names = cur.Select(id => Program.Passives.Find(id)?.Name ?? id.ToString()).ToList();
                string status = IsOuroborosWheelActive(player) ? "ACTIVE" : "inactive — allocate end jewel socket";
                Tell(player, names.Count == 0
                    ? $"The Ouroboros Wheel: 0/3 passives linked ({status})."
                    : $"The Ouroboros Wheel ({names.Count}/3, {status}): {string.Join(", ", names)}");
                return;
            }
            if (wSub is "add" or "remove" && args.Length >= 3)
            {
                string q = string.Join(' ', args.Skip(2));
                var candidates = BuildEligibleOuroborosNodes();
                var hit = candidates.FirstOrDefault(n => n.Name.Equals(q, StringComparison.OrdinalIgnoreCase))
                    ?? candidates.FirstOrDefault(n => n.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
                if (hit is null)
                {
                    Tell(player, $"No eligible Small or Notable passive matched '{q}'.");
                    return;
                }
                if (ToggleOuroborosNode(player, hit.GraphId, out string msg))
                {
                    await RefreshOuroborosEffectsAsync(player);
                    if (Client.For(player) is { Connected: true } wch)
                        await PushOuroborosStateAsync(player, wch);
                }
                Tell(player, msg);
                return;
            }
            Tell(player, "Usage: /emporium wheel [open | add <name> | remove <name> | list | clear]");
            return;
        }

        Tell(player, "Unknown /emporium subcommand. Try '/emporium list' or '/emporium all'.");
    }

    sealed record VoidSunderForm(string Key, string Label, string BaseId, bool IsTwoHanded);

    static readonly VoidSunderForm[] VoidSunderForms =
    [
        new("blade", "Corsair Sword (All 1H Melee)", "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword17", false),
        new("bow", "Harbinger Bow (Bow)", "Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow22", true),
        new("wand", "Prophecy Wand (Wand)", "Metadata/Items/Weapons/OneHandWeapons/Wands/Wand16", false),
        new("staff", "Maelstrom Staff (Warstaff / Staff)", "Metadata/Items/Weapons/TwoHandWeapons/Staves/Staff17", true),
        new("2haxe", "Void Axe (Two Hand Axe)", "Metadata/Items/Weapons/TwoHandWeapons/TwoHandAxes/TwoHandAxe19", true),
        new("2hsword", "Infernal Sword (Two Hand Sword)", "Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSword19", true),
        new("2hmace", "Terror Maul (Two Hand Mace)", "Metadata/Items/Weapons/TwoHandWeapons/TwoHandMaces/TwoHandMace19", true),
    ];

    static VoidSunderForm? ResolveVoidSunderForm(string input) => input.ToLowerInvariant() switch
    {
        "blade" or "1h" or "melee" or "sword" or "1hsword" or "claw" or "dagger" or "axe" or "mace" or "sceptre" => VoidSunderForms[0],
        "bow" => VoidSunderForms[1],
        "wand" => VoidSunderForms[2],
        "staff" or "warstaff" or "stave" => VoidSunderForms[3],
        "2haxe" or "greataxe" or "twohandaxe" => VoidSunderForms[4],
        "2hsword" or "greatsword" or "twohandsword" => VoidSunderForms[5],
        "2hmace" or "maul" or "twohandmace" => VoidSunderForms[6],
        _ => null,
    };

    static async Task HandleVoidSunderCommandAsync(Player player, string[] args)
    {
        var inv = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);

        // Locate Void Sunder: prefer equipped Weapon1, then Offhand1, then MainInventory
        byte row = PlayerInventories.Weapon1;
        InventoryItem? found = inv.Items(PlayerInventories.Weapon1).FirstOrDefault(e => EmporiumNameOf(e.Item) == Uniques.VoidSunder);
        if (found is null)
        {
            row = PlayerInventories.Offhand1;
            found = inv.Items(PlayerInventories.Offhand1).FirstOrDefault(e => EmporiumNameOf(e.Item) == Uniques.VoidSunder);
        }
        if (found is null)
        {
            row = PlayerInventories.MainInventory;
            found = inv.Items(PlayerInventories.MainInventory).FirstOrDefault(e => EmporiumNameOf(e.Item) == Uniques.VoidSunder);
        }
        if (found is null)
        {
            Tell(player, "No Void Sunder found in your equipped weapon slots or main inventory. Spawn one with '/emporium give Void Sunder'.");
            return;
        }

        VoidSunderForm targetForm;
        if (args.Length == 0)
        {
            string? curBaseId = catalog.ByHash(found.Item.TypeHash)?.Id;
            int idx = Array.FindIndex(VoidSunderForms, f => string.Equals(f.BaseId, curBaseId, StringComparison.OrdinalIgnoreCase));
            targetForm = VoidSunderForms[(idx + 1) % VoidSunderForms.Length];
        }
        else if (args[0].Equals("help", StringComparison.OrdinalIgnoreCase) || args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            Tell(player, "Void Sunder forms: /vs blade (all 1H melee) | /vs bow | /vs wand | /vs staff | /vs 2hsword | /vs 2haxe | /vs 2hmace (bare '/vs' cycles)");
            return;
        }
        else if (ResolveVoidSunderForm(string.Join("", args)) is { } parsed)
        {
            targetForm = parsed;
        }
        else
        {
            Tell(player, $"Unknown Void Sunder form '{string.Join(' ', args)}'. Try: blade, bow, wand, staff, 2hsword, 2haxe, 2hmace.");
            return;
        }

        if (catalog.Find(targetForm.BaseId) is not { Supported: true } targetBase)
        {
            Tell(player, $"Void Sunder target form '{targetForm.Label}' is unavailable in this world catalog.");
            return;
        }

        if (row == PlayerInventories.Offhand1 && targetForm.IsTwoHanded)
        {
            Tell(player, $"Void Sunder must be in Main Hand (not Off-Hand) to shift into {targetForm.Label}.");
            return;
        }

        if (!targetForm.IsTwoHanded && found.Item.Sockets.Count > 3)
        {
            Tell(player, $"Void Sunder currently has {found.Item.Sockets.Count} sockets; reduce to 3 or fewer before shifting into 1H form '{targetForm.Label}'.");
            return;
        }

        // If equipped in Main Hand and shifting to a 2H form, move any incompatible off-hand item cleanly to inventory
        if (row == PlayerInventories.Weapon1 && targetForm.IsTwoHanded)
        {
            var offEntry = inv.Items(PlayerInventories.Offhand1).FirstOrDefault();
            if (offEntry is not null)
            {
                var offType = catalog.ByHash(offEntry.Item.TypeHash);
                bool keepQuiver = targetForm.Key == "bow" && offType?.Class == "Quiver";
                if (!keepQuiver)
                {
                    if (Game.ShapeOf(offEntry.Item) is not { } offShape
                        || inv.FreeCell(PlayerInventories.MainInventory, offShape.Width, offShape.Height, Game.ShapeOf) is not { } cell)
                    {
                        Tell(player, $"Cannot shift Void Sunder to {targetForm.Label}: your inventory has no space for your off-hand item.");
                        return;
                    }
                    inv.Remove(PlayerInventories.Offhand1, offEntry.Id);
                    var movedOff = inv.Add(PlayerInventories.MainInventory, cell.X, cell.Y, offEntry.Item);
                    await Program.Send(
                        player,
                        InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Offhand1), inv.NextRevision(PlayerInventories.Offhand1), [offEntry.Id], []),
                        "voidsunder: unequip offhand for 2h shift");
                    await Program.Send(
                        player,
                        InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory), inv.NextRevision(PlayerInventories.MainInventory), [], [movedOff]),
                        "voidsunder: place offhand in inventory");
                }
            }
        }

        // Ensure Varunastra 1H-all-melee mod is present even on legacy spawned Void Sunders
        var mods = new List<ItemMod>(found.Item.Mods);
        if (catalog.Mods.ById("WeaponCountsAsAllOneHandedWeapons__1") is { } vMod
            && !mods.Any(m => m.Hash == vMod.Hash))
        {
            mods.Insert(0, new ItemMod(ModSection.Explicit, vMod.Hash, [.. vMod.MaxValues()]));
        }

        var shifted = found.Item with
        {
            TypeHash = targetBase.Hash,
            Mods = mods,
        };

        byte placeX = found.X;
        byte placeY = found.Y;
        if (row == PlayerInventories.MainInventory && targetForm.IsTwoHanded)
        {
            // Check 2x4 space in main inventory after temporarily removing old item
            inv.Remove(row, found.Id);
            if (Game.ShapeOf(shifted) is { } newShape
                && inv.FreeCell(row, newShape.Width, newShape.Height, Game.ShapeOf) is { } invCell)
            {
                placeX = invCell.X;
                placeY = invCell.Y;
            }
            else
            {
                inv.Add(row, found.X, found.Y, found.Item);
                Tell(player, $"Cannot shift Void Sunder in inventory to {targetForm.Label}: not enough space (needs 2x4). Equip it first or clear space.");
                return;
            }
        }
        else
        {
            inv.Remove(row, found.Id);
        }

        var placed = inv.Add(row, placeX, placeY, shifted);
        await Program.Send(
            player,
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), [found.Id], [placed]),
            $"voidsunder: shift form to {targetForm.Key}");

        if (row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1)
            await Game.SendEquipment(player, inv);

        Tell(player, $"Void Sunder shifted to: {targetForm.Label}.");
    }
}
