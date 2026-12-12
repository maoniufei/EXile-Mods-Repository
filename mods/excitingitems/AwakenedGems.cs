using GameServer.Core.Protocol.Instance;

/// <summary>Map bosses have a very rare chance (default 1 in 150) to drop a random Awakened Support Gem.</summary>
sealed record AwakenedGemChoices(
    bool Enabled = true,
    int Chance = 150,
    int MinTier = 0,
    bool PinnaclesToo = true,
    bool IncludeExceptional = true,
    int ExceptionalWeight = 10,
    bool Quantity = false,
    bool Announce = true);

public sealed partial class ExcitingItemsMod
{
    static bool IsAwakenedGemBoss(DropRoll d, AwakenedGemChoices c, out string label)
    {
        label = "";
        var m = d.Monster;
        bool strandBoss = IsEndlessStrandBoss(d.Player, m);
        if (m.Rarity != MonsterRarity.Unique && !strandBoss) return false;
        if (Game.MapRunOf(d.Player) is not { } run) return false;
        if (!strandBoss && (m.VarietyId.Contains("Monsters/Labyrinth/LabyrinthBoss", StringComparison.Ordinal) || IsRogueExile(m)))
            return false;
        if (c.MinTier > 0 && run.Area.Tier < c.MinTier) return false;

        if (strandBoss)
        {
            label = "a map boss";
            return true;
        }

        bool uber = m.VarietyId.Contains("Uber", StringComparison.OrdinalIgnoreCase);
        bool pinnacle = uber || IsPinnacle(m);
        if (pinnacle)
        {
            if (!c.PinnaclesToo) return false;
            label = uber ? "an uber boss" : "a pinnacle boss";
            return true;
        }

        var bossRows = Game.Packs?.For(d.Player.Layout.Id)?.Bosses;
        if (bossRows is { Count: > 0 })
        {
            var bosses = bossRows.Select(row => Game.Monsters?.Find(row)).OfType<MonsterCatalog.Variety>().ToArray();
            bool isBoss = bosses.Any(b => b.Id == m.VarietyId
                && !bosses.Any(last => last.Id == b.Id + "2" && last.Name == b.Name));
            if (!isBoss && !m.VarietyId.Contains("Gauntlet", StringComparison.OrdinalIgnoreCase))
                return false;
            label = "a map boss";
            return true;
        }

        if (run.Area.IsMapArea)
        {
            label = "a map boss";
            return true;
        }

        return false;
    }

    static (Item Item, string Name)? MakeAwakenedGem(Player player, AwakenedGemChoices c, Random rng, string? want = null)
    {
        var catalog = Game.ItemsFor(player);
        var all = catalog.AwakenedShopGems();
        if (all.Count == 0) return null;

        if (want is { Length: > 0 })
        {
            var matches = all.Where(g => g.Variant.Name.Contains(want, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0) return null;
            var pick = matches[rng.Next(matches.Count)];
            return (ItemCatalog.Create(pick.Type) with { GemVariant = pick.Variant.Index }, pick.Variant.Name);
        }

        var pool = new List<(ItemCatalog.BaseType Type, ItemCatalog.GemVariant Variant, int Weight)>(all.Count);
        int total = 0;
        foreach (var entry in all)
        {
            bool exceptional = catalog.Gem(entry.Type) is { IsExceptional: true };
            int weight = exceptional ? (c.IncludeExceptional ? Math.Clamp(c.ExceptionalWeight, 0, 100) : 0) : 100;
            if (weight <= 0) continue;
            pool.Add((entry.Type, entry.Variant, weight));
            total += weight;
        }
        if (total <= 0) return null;

        int roll = rng.Next(total);
        foreach (var (type, variant, weight) in pool)
        {
            if ((roll -= weight) < 0)
                return (ItemCatalog.Create(type) with { GemVariant = variant.Index }, variant.Name);
        }
        return null;
    }

    void AwakenedGemDrops(DropRoll d)
    {
        var c = _choices.AwakenedGems ?? new();
        if (!c.Enabled || c.Chance <= 0) return;
        if (!IsAwakenedGemBoss(d, c, out string label)) return;
        double scale = c.Quantity ? Math.Max(0, d.Quantity) : 1.0;
        if (Random.Shared.NextDouble() * c.Chance >= scale) return;
        if (MakeAwakenedGem(d.Player, c, Random.Shared) is not { } made) return;
        d.Made.Add(made.Item);
        if (c.Announce) Tell(d.Player, $"* An Awakened gem dropped from {label}: {made.Name}.");
    }
}
