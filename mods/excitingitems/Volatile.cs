using System.Reflection;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

// Two things kept on the item itself, in its note:
//   the Scribe's Chisel's tag lock ("Scribe's lock: fire"): the next currency must touch a modifier with that tag;
//   Volatile items ("Volatile until <time> UTC"): rares with 7 or 8 modifiers from corrupted maps that vanish unless a
//   Divine Orb stabilises them in time ("Stabilised": nothing changes them again).
public sealed partial class ExcitingItemsMod
{
    const string ChiselId = "Metadata/Items/Currency/LocalExileScribesChisel";
    const string ChiselDefaultNote = "Choose tag: /exciting chisel <tag> (e.g. fire, life, cold, attack, caster, speed), then right-click this chisel and left-click a normal, magic or rare item.";
    const string DivineId = "Metadata/Items/Currency/CurrencyModValues";

    static Item MakeOrbItem(ItemCatalog.BaseType type, ushort stack = 1)
    {
        var item = ItemCatalog.Create(type) with { StackSize = stack };
        return type.Id == ChiselId
            ? ItemNotes.With(item, ChiselDefaultNote,
                "请选择标签：/exciting chisel <标签>（例如 fire、life、cold、attack、caster、speed），然后右键点击此物品，再左键点击一件普通、魔法或稀有物品。")
            : item;
    }

    sealed record VolatileChoices(bool Enabled = true, int Chance = 3000, int Seconds = 360, int MinModifiers = 7, int MaxModifiers = 8,
        int BestTiersAtLevel = 83, int WorstTier = 4, bool StabilisedIsCorrupted = true, bool Warnings = true);

    static readonly System.Text.RegularExpressions.Regex LockNote = new(@"Scribe's lock: ([A-Za-z_]+)[^\n]*");
    static readonly System.Text.RegularExpressions.Regex VolatileNote = new(@"Volatile until (\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) UTC[^\n]*");
    static readonly System.Text.RegularExpressions.Regex ZhLockNote = new(@"^抄写员锁定：[^\n]*$", System.Text.RegularExpressions.RegexOptions.Multiline);
    static readonly System.Text.RegularExpressions.Regex ZhVolatileNote = new(@"^易逝期限至 [^\n]*$", System.Text.RegularExpressions.RegexOptions.Multiline);
    const string StabilisedNote = "Stabilised: nothing can modify this item";

    static string? LockOf(Item item) => ItemNotes.State(item) is { Length: > 0 } n && LockNote.Match(n) is { Success: true } m ? m.Groups[1].Value : null;
    static DateTime? VolatileUntil(Item item) => ItemNotes.State(item) is { Length: > 0 } n && VolatileNote.Match(n) is { Success: true } m
        && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var until) ? until : null;
    static bool Stabilised(Item item) => ItemNotes.State(item)?.Contains(StabilisedNote, StringComparison.Ordinal) == true;
    static string WithLine(string? note, string line) => string.IsNullOrEmpty(note) ? line : note + "\n" + line;
    static string? WithoutLine(string? note, System.Text.RegularExpressions.Regex line) =>
        note is null ? null : line.Replace(note, "").Replace("\n\n", "\n").Trim('\n') is { Length: > 0 } left ? left : null;

    // ---- Scribe's Chisel ----

    readonly ConditionalWeakTable<Player, StrongBox<string>> _chiselTag = new();

    static IEnumerable<string> TagsOf(ModCatalog.Mod m) => m.Tags.Where(t => t.Length > 0 && !t.Contains("default", StringComparison.Ordinal));

    /// <summary>"/exciting chisel [tag]": the tag the next Scribe's Chisel locks (none: a random one of the item's).</summary>
    void ChiselTag(Player player, string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) { _chiselTag.Remove(player); Tell(player, "书记员磨刀石：下一颗会锁定物品词缀的一个随机标签。输入 /exciting chisel fire（或 life、cold、attack、caster、speed、defences、resistance 等）选择标签。"); return; }
        _chiselTag.AddOrUpdate(player, new StrongBox<string>(tag.Trim().ToLowerInvariant()));
        Tell(player, $"书记员磨刀石：下一颗会锁定标签“{tag.Trim().ToLowerInvariant()}”。");
    }

    Item ChiselUse(Player player, Item target, Random random)
    {
        const string name = "抄写员的制图钉";
        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(target.TypeHash) is not { } type || target.Rarity is not (ItemRarity.Normal or ItemRarity.Magic or ItemRarity.Rare)) { Tell(player, $"{name}：请对普通、魔法或稀有物品使用。"); return target; }
        if (LockOf(target) is { } had) { Tell(player, $"{name}：该物品已锁定为“{had}”。"); return target; }
        var mods = catalog.Mods;
        var pool = Game.RollsFor(player).Pool(type, target).Select(p => p.Mod).SelectMany(TagsOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var own = target.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => mods.ByHash(m.Hash)).Where(m => m is not null).SelectMany(m => TagsOf(m!)).Distinct().ToList();
        if (pool.Count == 0 && own.Count == 0) { Tell(player, $"{name}：该物品没有带标签的词缀。"); return target; }
        string tag;
        if (_chiselTag.TryGetValue(player, out var wanted))
        {
            if (!pool.Contains(wanted.Value!) && !own.Contains(wanted.Value!, StringComparer.OrdinalIgnoreCase))
            { Tell(player, $"{name}：该物品没有带有标签“{wanted.Value}”的词缀。可用标签：{string.Join(", ", pool.Concat(own).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t))}。"); return target; }
            tag = wanted.Value!;
        }
        else tag = own.Count > 0 ? own[random.Next(own.Count)] : pool.ElementAt(random.Next(pool.Count));
        Tell(player, $"{name}：已锁定为“{tag}”。下次对该物品使用通货时，会添加、移除或重掷一条 {tag} 词缀。");
        string canonical = WithLine(ItemNotes.State(target), $"Scribe's lock: {tag} (the next currency must touch a {tag} modifier)");
        string display = WithLine(target.Note, $"抄写员锁定：{tag}（下次使用通货必须影响带 {tag} 标签的词缀）");
        return ItemNotes.With(target, canonical, display);
    }

    /// <summary>GameEvents.CurrencyCrafting: a Divine Orb on a Volatile item stabilises it; a currency on a locked item
    /// is rolled again and again (the server's own result, other seeds) until it touches a modifier with the tag.</summary>
    Task<Item?> LockedCrafting(Player player, Item target, uint currency, Random random)
    {
        var catalog = Game.ItemsFor(player);
        if (VolatileUntil(target) is { } until && catalog.ByHash(currency)?.Id == DivineId)
        {
            if (DateTime.UtcNow >= until) return Task.FromResult<Item?>(null);
            var c = _choices.VolatileItems ?? new();
            Tell(player, "该易逝物品已稳定：物品会保留，且无法再被修改。");
            string? canonical = WithLine(WithoutLine(ItemNotes.State(target), VolatileNote), StabilisedNote);
            string? display = WithLine(WithoutLine(target.Note, ZhVolatileNote), "已稳定：该物品无法再被修改");
            return Task.FromResult<Item?>(ItemNotes.With(target, canonical, display) with { Corrupted = target.Corrupted || c.StabilisedIsCorrupted });
        }
        if (LockOf(target) is not { } tag) return Task.FromResult<Item?>(null);
        var mods = catalog.Mods;
        bool Has(ItemMod m) => mods.ByHash(m.Hash) is { } d && d.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);
        static string Key(ItemMod m) => $"{(int)m.Section}:{m.Hash}:{string.Join(",", m.Values)}";
        var before = target.Mods.Select(Key).ToList();
        Item? last = null;
        for (int attempt = 0; attempt < 300; attempt++)
        {
            if (Game.CurrencyResult(player, target, currency, new Random(random.Next())) is not Item made) break;
            last = made;
            var after = made.Mods.Select(Key).ToList();
            bool touched = made.Mods.Any(m => Has(m) && !before.Contains(Key(m))) || target.Mods.Any(m => Has(m) && !after.Contains(Key(m)));
            if (!touched) continue;
            Tell(player, $"书记员锁定：该通货影响了 {tag} 词缀（第 {attempt + 1} 次尝试）；锁定已消耗。");
            string? canonical = WithoutLine(ItemNotes.State(made), LockNote);
            string? display = WithoutLine(made.Note, ZhLockNote);
            return Task.FromResult<Item?>(ItemNotes.With(made, canonical, display));
        }
        if (last is not null) Tell(player, $"书记员锁定：该通货无法影响此物品上的 {tag} 词缀；通货照常生效，锁定仍保留。");
        return Task.FromResult<Item?>(last);
    }

    /// <summary>GameEvents.CurrencyRefusal: nothing changes a stabilised item, and a Volatile one past its time is gone.</summary>
    string? VolatileRefusal(Player player, Item target, uint currency)
    {
        if (Stabilised(target)) { Tell(player, "该物品已稳定：无法再修改。"); return "a stabilised Volatile item"; }
        if (VolatileUntil(target) is { } until && DateTime.UtcNow >= until) { Tell(player, "该易逝物品已超时。"); return "an expired Volatile item"; }
        return null;
    }

    // ---- Volatile items ----

    /// <summary>A rare weapon, armour piece or jewellery that just dropped in a corrupted map, as a Volatile item: 7 or 8
    /// modifiers (all of a good tier at a high item level), identified, with its time written in its note. Null: not one.</summary>
    Item? MakeVolatile(Player player, Item item, Random random, out string effects)
    {
        effects = "";
        var c = _choices.VolatileItems ?? new();
        bool forced = Interlocked.Exchange(ref _nextVolatile, 0) == 1;
        if (!c.Enabled || item.Rarity != ItemRarity.Rare || item.Corrupted || item.Mirrored || VolatileUntil(item) is not null) { if (forced) _nextVolatile = 1; return null; }
        if (!forced && (c.Chance <= 0 || Game.MapModsOf(player) is not { Corrupted: true } || random.Next(c.Chance) != 0)) return null;
        var catalog = Game.ItemsFor(player);
        var rolls = Game.RollsFor(player);
        if (catalog.ByHash(item.TypeHash) is not { } type || type.Cluster is not null
            || !(type.Components.Contains("Weapon") || type.Components.Contains("Armour") || type.Class is "Ring" or "Amulet" or "Belt" or "Quiver"))
        { if (forced) _nextVolatile = 1; return null; }
        var mods = catalog.Mods;
        bool best = item.ItemLevel >= c.BestTiersAtLevel;
        var pool = rolls.Pool(type, item).Where(p => p.Weight > 0 && p.Mod.GenerationType is ItemRolls.Prefix or ItemRolls.Suffix)
            .Where(p => !best || TiersOf(mods, p.Mod).Count(t => t.Level > p.Mod.Level && t.Level <= item.ItemLevel) < Math.Max(1, c.WorstTier)).ToList();
        int want = random.Next(Math.Min(c.MinModifiers, c.MaxModifiers), Math.Max(c.MinModifiers, c.MaxModifiers) + 1);
        int mostEach = (want + 1) / 2, prefixes = 0, suffixes = 0;
        var families = new HashSet<int>();
        var fresh = new List<ItemMod>();
        while (fresh.Count < want)
        {
            var open = pool.Where(p => !p.Mod.Families.Any(families.Contains) && (p.Mod.GenerationType == ItemRolls.Prefix ? prefixes < mostEach : suffixes < mostEach)).ToList();
            if (open.Count == 0) break;
            long at = random.NextInt64(open.Sum(p => (long)p.Weight));
            var picked = open[^1].Mod;
            foreach (var p in open) { at -= p.Weight; if (at < 0) { picked = p.Mod; break; } }
            fresh.Add(picked.Roll(ModSection.Explicit, random));
            foreach (int f in picked.Families) families.Add(f);
            if (picked.GenerationType == ItemRolls.Prefix) prefixes++; else suffixes++;
        }
        if (fresh.Count < Math.Min(c.MinModifiers, c.MaxModifiers)) return null;
        var until = DateTime.UtcNow.AddSeconds(Math.Max(10, c.Seconds));
        effects = $"{fresh.Count} 条词缀，易逝：在 {Math.Max(10, c.Seconds) / 60} 分 {Math.Max(10, c.Seconds) % 60} 秒内使用神圣石使其稳定";
        string canonicalNote = WithLine(ItemNotes.State(item), $"Volatile until {until:yyyy-MM-dd HH:mm:ss} UTC: stabilise it with a Divine Orb or it vanishes");
        string displayNote = WithLine(item.Note, $"易逝期限至 {until:yyyy-MM-dd HH:mm:ss} UTC：使用神圣石使其稳定，否则物品会消失");
        var made = item with
        {
            Identified = true, FracturedCount = 0, RequiredLevel = null,
            Mods = [.. item.Mods.Where(m => m.Section != ModSection.Explicit), .. fresh],
        };
        return Marked(catalog, ItemNotes.With(made, canonicalNote, displayNote));
    }

    int _nextVolatile;
    readonly ConditionalWeakTable<Player, VolatileWatch> _volatileWatch = new();
    readonly ConditionalWeakTable<InstanceGround, StrongBox<int>> _volatileGround = new();
    sealed class VolatileWatch { public long Next; public bool HeldChecked; public bool HasHeld; public readonly HashSet<(long, int)> Warned = []; }

    void MarkVolatileHeldDirty(Player player)
    {
        if (_volatileWatch.TryGetValue(player, out var watch))
            watch.HeldChecked = false;
    }

    /// <summary>Once a second: Volatile items past their time vanish, from the ground and from what the player holds
    /// or wears; one in the stash is gone the moment it comes out. Warnings at a minute and at fifteen seconds.</summary>
    async Task VolatileTick(Player player)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;
        var watch = _volatileWatch.GetValue(player, _ => new VolatileWatch());
        long now = Environment.TickCount64;
        if (now < watch.Next) return;
        watch.Next = now + 1000;
        var ground = player.Instance.Ground;
        bool checkGround = _volatileGround.TryGetValue(ground, out var gflag) && Volatile.Read(ref gflag.Value) != 0;
        bool checkHeld = !watch.HeldChecked || watch.HasHeld;
        if (!checkGround && !checkHeld) return;
        var c = _choices.VolatileItems ?? new();
        var time = DateTime.UtcNow;
        if (checkGround)
        {
            bool anyGroundVolatile = false;
            foreach (var (id, lying) in ground.All())
            {
                if (VolatileUntil(lying.Item) is not { } until) continue;
                if (time < until) { anyGroundVolatile = true; continue; }
                if (ground.Take(id, lying) is null) continue;
                await Game.SendWorldRemoval(player, id, $"excitingitems: a Volatile item vanished (0x{id:x})");
                Tell(player, "地上的一个易变物品化为齑粉。");
            }
            if (!anyGroundVolatile) Volatile.Write(ref gflag!.Value, 0);
        }
        if (checkHeld)
        {
            var inventory = Game.ItemsOf(player);
            var held = inventory.Items(PlayerInventories.MainInventory).Select(i => (Row: PlayerInventories.MainInventory, Item: i))
                .Concat(inventory.EquipmentSnapshot().Select(e => (e.Row, e.Item))).ToList();
            bool anyHeldVolatile = false;
            foreach (var (row, item) in held)
            {
                if (VolatileUntil(item.Item) is not { } until) continue;
                double left = (until - time).TotalSeconds;
                if (left <= 0)
                {
                    if (Destroy(player, row, item.Id, "volatile")) Tell(player, "你的易逝物品超时并化为尘土。");
                    continue;
                }
                anyHeldVolatile = true;
                if (!c.Warnings) continue;
                foreach (int mark in new[] { 60, 15 })
                    if (left <= mark && watch.Warned.Add((until.Ticks, mark)))
                    { Tell(player, $"* 不稳定物品：还剩{(int)left}秒。对它使用神圣宝珠即可保留。"); break; }
            }
            watch.HeldChecked = true;
            watch.HasHeld = anyHeldVolatile;
        }
    }
}
