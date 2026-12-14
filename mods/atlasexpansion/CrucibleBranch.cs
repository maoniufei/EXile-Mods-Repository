using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.AtlasExpansion;

/// <summary>
/// The Crucible radial branch of the Atlas Tree Expansion:
/// <list type="bullet">
///   <item><b>Awakened Crucible</b> (1 pt): Enables Crucible Forges in Maps in ANY league (20% base chance).</item>
///   <item><b>Molten Veins I/II/III + Eternal Forge</b> (4 pts): Scales Map Crucible Forge spawn chance from 20% → 100%.</item>
///   <item><b>Tempered Channeling I/II + Titanic Furnace</b> (3 pts): Grants up to +100% (2×) Crucible Weapon Tree XP.</item>
///   <item><b>Deep Smithing I/II + Masterwork Forging</b> (3 pts): Upgrades newly revealed node tiers, guarantees depth 4 (50% depth 5), and grants up to +110% Geode drop chance.</item>
///   <item><b>Crucible of Excitement</b> (10 pts, requires <c>excitingitems</c>): Forges tiered unique Exciting Crucible Modifiers into newly revealed &amp; combined trees (including Unique weapons &amp; shields) while keeping vanilla Crucible mods as the primary pool.</item>
/// </list>
/// </summary>
internal sealed class CrucibleBranch(AtlasExpansionMod.Choices choices, Action<string> log)
{
    public const string BranchId = "crucible";
    public const string EnableNodeId = "crucible_enable";
    public const string ExcitingKeystoneId = "crucible_exciting_keystone";

    const string CrucibleTreeKey = "crucible.tree";
    const string TreeSigKey = "atlasexp.crucible.sig";
    const string LastXpKey = "atlasexp.crucible.xp";

    const string StatSpawnPct = "crucible.spawn_chance_pct";
    const string StatXpPct = "crucible.xp_bonus_pct";
    const string StatTierUpPct = "crucible.tier_upgrade_pct";
    const string StatGeodePct = "crucible.geode_bonus_pct";
    const string StatMinDepth = "crucible.min_depth";
    const string StatExcitingKeystone = "crucible.exciting_keystone";

    // Track per-instance bonus geode drop so each map's Forge awards at most one extra Geode check.
    static readonly ConditionalWeakTable<GameArea, StrongBox<bool>> BonusGeodeRolled = new();
    static readonly ConditionalWeakTable<Player, StrongBox<double>> ScanClock = new();

    // Cached reflection handles into crucible.dll (resolved lazily so atlasexpansion never hard-fails if crucible isn't loaded).
    static bool _crucibleReflected;
    static MethodInfo? _awardExperienceMethod;
    static MethodInfo? _rollGeodeDropMethod;
    static HashSet<ushort>? _forgeAreaHashes;

    static HashSet<ushort> ForgeAreaHashes()
    {
        if (_forgeAreaHashes is not null) return _forgeAreaHashes;
        var set = new HashSet<ushort>();
        if (GameServer.Core.ClientTables.Has("WorldAreas"))
        {
            foreach (var r in GameServer.Core.ClientTables.Table("WorldAreas"))
            {
                string? id = r.TextOrNull("Id");
                if (IsCrucibleForgeAreaId(id) && r.IntOrNull("HASH16") is int h)
                    set.Add((ushort)h);
            }
        }
        return _forgeAreaHashes = set;
    }

    public IDisposable Register(string ownerId)
    {
        int baseSpawn = Math.Clamp(choices.CrucibleBaseSpawnChance, 1, 100);
        int keystoneCost = Math.Clamp(choices.ExcitingKeystoneCost, 1, 30);

        // Radial coordinates in the East / North-East sector radiating outward from (0, 0) hub.
        // Plenty of room in all other 7 directions (W, NW, N, S, SW, SE, etc.) for future mod branches!
        var nodes = new List<ExpansionNode>
        {
            // Gateway node right off the center hub (0, 0) -> (140, 0)
            new(EnableNodeId, BranchId, "Awakened Crucible", ExpansionNodeKind.Notable, 1, 145f, 0f,
                [AtlasExpansionApi.HubNodeId],
                [
                    "Enables Crucible Forges to appear in your Maps in any League",
                    $"+{baseSpawn}% base chance for your Maps to contain a Crucible Forge",
                    "Crucible Weapon & Shield Passive Trees remain active even if unallocated later"
                ],
                new Dictionary<string, int> { [StatSpawnPct] = baseSpawn },
                AccentHex: "FF7A28"),

            // --- Upper-Right Sub-Branch: Forge Spawn Chance (20% -> 35% -> 50% -> 70% -> 100%) ---
            new("crucible_spawn_1", BranchId, "Molten Veins I", ExpansionNodeKind.Small, 1, 250f, -125f,
                [EnableNodeId],
                ["+15% chance for your Maps to contain a Crucible Forge"],
                new Dictionary<string, int> { [StatSpawnPct] = 15 }),
            new("crucible_spawn_2", BranchId, "Molten Veins II", ExpansionNodeKind.Small, 1, 355f, -185f,
                ["crucible_spawn_1"],
                ["+15% chance for your Maps to contain a Crucible Forge"],
                new Dictionary<string, int> { [StatSpawnPct] = 15 }),
            new("crucible_spawn_3", BranchId, "Molten Veins III", ExpansionNodeKind.Small, 1, 470f, -205f,
                ["crucible_spawn_2"],
                ["+20% chance for your Maps to contain a Crucible Forge"],
                new Dictionary<string, int> { [StatSpawnPct] = 20 }),
            new("crucible_spawn_mastery", BranchId, "Eternal Forge", ExpansionNodeKind.Notable, 1, 585f, -165f,
                ["crucible_spawn_3"],
                [
                    "+30% chance for your Maps to contain a Crucible Forge",
                    "With all Molten Veins allocated, every Map is guaranteed a Crucible Forge (100%)"
                ],
                new Dictionary<string, int> { [StatSpawnPct] = 30 },
                AccentHex: "FF943D"),

            // --- Center-Right Sub-Branch: Crucible XP Gain (+25% -> +50% -> +100%) ---
            new("crucible_xp_1", BranchId, "Tempered Channeling I", ExpansionNodeKind.Small, 1, 275f, -30f,
                [EnableNodeId],
                ["+25% increased Crucible Weapon Tree Experience gained"],
                new Dictionary<string, int> { [StatXpPct] = 25 }),
            new("crucible_xp_2", BranchId, "Tempered Channeling II", ExpansionNodeKind.Small, 1, 400f, -50f,
                ["crucible_xp_1"],
                ["+25% increased Crucible Weapon Tree Experience gained"],
                new Dictionary<string, int> { [StatXpPct] = 25 }),
            new("crucible_xp_mastery", BranchId, "Titanic Furnace", ExpansionNodeKind.Notable, 1, 530f, -45f,
                ["crucible_xp_2"],
                [
                    "+50% increased Crucible Weapon Tree Experience gained",
                    "Reaches 2x total Crucible Experience with Tempered Channeling"
                ],
                new Dictionary<string, int> { [StatXpPct] = 50 },
                AccentHex: "FFAA44"),

            // --- Lower-Right Sub-Branch: Tree Tier Quality, Depth & Geodes ---
            new("crucible_quality_1", BranchId, "Deep Smithing I", ExpansionNodeKind.Small, 1, 265f, 105f,
                [EnableNodeId],
                [
                    "+25% chance for newly revealed Crucible nodes to upgrade by 1 Tier",
                    "+30% increased chance for Crucible Forges to drop Igneous & Crystalline Geodes"
                ],
                new Dictionary<string, int> { [StatTierUpPct] = 25, [StatGeodePct] = 30 }),
            new("crucible_quality_2", BranchId, "Deep Smithing II", ExpansionNodeKind.Small, 1, 390f, 145f,
                ["crucible_quality_1"],
                [
                    "+25% chance for newly revealed Crucible nodes to upgrade by 1 Tier",
                    "+30% increased chance for Crucible Forges to drop Igneous & Crystalline Geodes"
                ],
                new Dictionary<string, int> { [StatTierUpPct] = 25, [StatGeodePct] = 30 }),
            new("crucible_quality_mastery", BranchId, "Masterwork Forging", ExpansionNodeKind.Notable, 1, 525f, 120f,
                ["crucible_quality_2"],
                [
                    "Newly revealed Crucible Trees have a minimum depth of 4 (50% chance for depth 5)",
                    "+50% increased chance for Crucible Forges to drop Igneous & Crystalline Geodes"
                ],
                new Dictionary<string, int> { [StatMinDepth] = 4, [StatGeodePct] = 50 },
                AccentHex: "FF6B2B"),

            // --- Capstone 10-Point Keystone (ONLY visible/allocatable when Exciting Items is installed!) ---
            new(ExcitingKeystoneId, BranchId, "Crucible of Excitement", ExpansionNodeKind.Keystone, keystoneCost, 665f, 35f,
                ["crucible_xp_mastery", "crucible_quality_mastery"],
                [
                    $"Costs {keystoneCost} Atlas Passive Points (requires Exciting Items mod)",
                    "Newly revealed and combined Crucible Trees (including Unique Weapons & Shields) can forge unique Exciting Crucible Modifiers",
                    "Vanilla Crucible modifiers remain the primary pool; Exciting modifiers scale by tree depth:",
                    "  • Columns 1–2: Potent generic upgrades",
                    "  • Columns 3–4: Unique build-defining mechanics",
                    "  • Column 5: Extraordinary Keystone-level powers with real downsides"
                ],
                new Dictionary<string, int> { [StatExcitingKeystone] = 1 },
                RequiresMod: "excitingitems",
                AccentHex: "FF4569"),
        };

        var branch = new ExpansionBranch(
            BranchId,
            "Crucible",
            "Unlock Crucible Forges in Maps in any league, boost Forge spawn rate, XP, tree depth/tiers, Geodes, and Exciting Crucible outcomes.",
            "FF7A28",
            nodes);

        var disposables = new List<IDisposable>
        {
            AtlasExpansionApi.RegisterBranch(branch),
        };
        // Allow crucible.dll (which is a listed league mod) to run in ANY league for players with Awakened Crucible,
        // while always keeping Crucible tree rendering/stats/Forge of the Titans active on Crucible items!
        Func<LeagueRuntime, Player?, AreaStatsRequest?, bool> allowCrucible = AllowCrucibleInAnyLeague;
        if (typeof(GameEventOwners).GetMethod(
                "RegisterLeagueModOverride",
                BindingFlags.Public | BindingFlags.Static,
                null,
                [typeof(string), typeof(string), typeof(Func<LeagueRuntime, Player?, AreaStatsRequest?, bool>)],
                null) is { } ownedOverride
            && ownedOverride.Invoke(null, [ownerId, "crucible", allowCrucible]) is IDisposable ownedSub)
        {
            disposables.Add(ownedSub);
        }
        else if (typeof(GameEventOwners).GetMethod(
                "RegisterLeagueModOverride",
                BindingFlags.Public | BindingFlags.Static,
                null,
                [typeof(string), typeof(Func<LeagueRuntime, Player?, AreaStatsRequest?, bool>)],
                null) is { } regOverride
            && regOverride.Invoke(null, ["crucible", allowCrucible]) is IDisposable overrideSub)
        {
            disposables.Add(overrideSub);
        }

        // Enhance newly revealed / combined Crucible trees, award bonus XP, and roll bonus Geodes!
        disposables.Add(GameEvents.InventoryChanged.Add(ownerId, (player, _) => ProcessPlayerCrucibleItemsAsync(player)));
        disposables.Add(GameEvents.AreaTick.Add(ownerId, player =>
        {
            // Only poll when in a Map or Crucible Forge area and the player has Crucible expansion bonuses.
            if (!Game.MapDevices.IsMapArea(player.Layout.Hash) && !IsCrucibleForgeAreaId(player.Layout.Id))
                return null;
            return async (p, dt) =>
            {
                var box = ScanClock.GetOrCreateValue(p);
                box.Value += dt;
                if (box.Value < 0.6) return;
                box.Value = 0;
                await ProcessPlayerCrucibleItemsAsync(p);
            };
        }));

        log("Atlas Expansion: registered Crucible branch (12 nodes including Crucible of Excitement)");
        return new CompositeDisposable(disposables);
    }

    // ---- Cross-League Crucible Gating ----

    bool AllowCrucibleInAnyLeague(LeagueRuntime league, Player? player, AreaStatsRequest? request)
    {
        // When generating an area (InstanceEvents.AreaStats / TerrainPluginStates / LeagueCategory):
        // ONLY allow crucible to inject Stat 17912 (MapCrucibleLeague) in non-Crucible leagues when:
        //   1. It is a Crucible Forge area (Forge of the Titans always works!), OR
        //   2. It is a Map, the character has Awakened Crucible allocated, AND the map passes their spawn chance roll!
        if (request is not null)
        {
            if (ForgeAreaHashes().Contains(request.Area)) return true;
            if (!Game.MapDevices.IsMapArea(request.Area)) return false;

            string owner = request.Map?.Owner is { Length: > 0 } mo ? mo : request.Character;
            bool hasNode;
            int spawnPct;
            if (FindPlayerForRequest(request, owner) is { } reqPlayer)
            {
                hasNode = AtlasExpansionApi.HasNode(reqPlayer, EnableNodeId);
                spawnPct = Math.Clamp(AtlasExpansionApi.StatTotal(reqPlayer, StatSpawnPct), 0, 100);
            }
            else
            {
                hasNode = AtlasExpansionApi.HasNodeForCharacter(owner, request.League, EnableNodeId);
                spawnPct = Math.Clamp(AtlasExpansionApi.StatTotalForCharacter(owner, request.League, StatSpawnPct), 0, 100);
            }

            if (!hasNode || spawnPct <= 0) return false;
            if (spawnPct >= 100) return true;

            // Deterministic per-(area, seed) roll so client & server agree on whether this map has a Forge.
            uint h = unchecked(request.Seed * 2654435761u ^ ((uint)request.Area * 40503u) ^ 0x43525543u);
            h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15;
            int roll = (int)(h % 100u);
            return roll < spawnPct;
        }

        // For live player / item / packet / tooltip hooks:
        // Allow crucible.dll so Forges work when present AND Crucible items always render trees, grant stats,
        // accept Orb of Scouring unallocation, Magmatic Ore, Geodes, and Forge of the Titans in every league!
        return true;
    }

    static bool IsCrucibleForgeAreaId(string? areaId) =>
        areaId is "CrucibleLeagueArea" or "CrucibleLeagueAreaUber";

    static Player? FindPlayerForRequest(AreaStatsRequest request, string owner)
    {
        if (Program.ActingPlayer.Value is { } acting
            && (string.Equals(acting.Character.Name, owner, StringComparison.OrdinalIgnoreCase)
                || string.Equals(acting.Character.Name, request.Character, StringComparison.OrdinalIgnoreCase)))
            return acting;
        return Program.InGame.Keys.FirstOrDefault(p =>
            !p.Closed && (string.Equals(Program.CharacterName(p), owner, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Program.CharacterName(p), request.Character, StringComparison.OrdinalIgnoreCase)));
    }

    // ---- Crucible Tree Enhancer, Bonus XP, and Bonus Geode Drops ----

    async Task ProcessPlayerCrucibleItemsAsync(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        int xpBonusPct = AtlasExpansionApi.StatTotal(player, StatXpPct);
        int tierUpPct = AtlasExpansionApi.StatTotal(player, StatTierUpPct);
        int minDepth = AtlasExpansionApi.StatTotal(player, StatMinDepth);
        int geodeBonusPct = AtlasExpansionApi.StatTotal(player, StatGeodePct);
        bool excitingKeystone = AtlasExpansionApi.StatTotal(player, StatExcitingKeystone) > 0
            && AtlasExpansionApi.IsModLoaded("excitingitems");

        if (xpBonusPct <= 0 && tierUpPct <= 0 && minDepth <= 0 && geodeBonusPct <= 0 && !excitingKeystone)
            return;

        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        byte[] scanRows = Game.ExpandedInventoryGranted(player)
            ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory, PlayerInventories.Weapon1, PlayerInventories.Offhand1, PlayerInventories.Weapon2, PlayerInventories.Offhand2]
            : [PlayerInventories.MainInventory, PlayerInventories.Weapon1, PlayerInventories.Offhand1, PlayerInventories.Weapon2, PlayerInventories.Offhand2];

        foreach (byte row in scanRows)
        {
            var list = items.Items(row);
            for (int i = 0; i < list.Count; i++)
            {
                var invItem = list[i];
                var item = invItem.Item;
                if (item.ContentData is null || !item.ContentData.TryGetValue(CrucibleTreeKey, out string? treeJson) || string.IsNullOrWhiteSpace(treeJson))
                    continue;

                JsonObject? treeObj;
                try { treeObj = JsonNode.Parse(treeJson) as JsonObject; }
                catch { continue; }
                if (treeObj is null) continue;

                bool hasTree = treeObj["HasTree"]?.GetValue<bool>() ?? treeObj["hasTree"]?.GetValue<bool>() ?? false;
                uint curXp = ReadUInt(treeObj, "Experience", "experience");
                uint prevXp = item.ContentData.TryGetValue(LastXpKey, out string? prevXpRaw) && uint.TryParse(prevXpRaw, out uint px) ? px : curXp;
                string? savedSig = item.ContentData.TryGetValue(TreeSigKey, out string? s) ? s : null;
                string currentSig = ComputeTreeSignature(treeObj);

                bool isNewTree = hasTree && !string.Equals(savedSig, currentSig, StringComparison.Ordinal);
                uint xpDelta = curXp > prevXp ? curXp - prevXp : 0;

                if (!isNewTree && xpDelta == 0 && item.ContentData.ContainsKey(LastXpKey))
                    continue;

                Item updated = item;
                var announcements = new List<string>();
                var rng = Random.Shared;

                // 1. Newly revealed or newly combined Crucible Tree -> apply depth/tier upgrades & Exciting Crucible Keystone!
                if (isNewTree && catalog.ByHash(updated.TypeHash) is { } baseType)
                {
                    var modNode = treeObj;
                    bool treeChanged = false;

                    // (a) Masterwork Forging: guarantee minimum depth 4 (50% chance for depth 5) on newly revealed trees
                    if (minDepth >= 4)
                    {
                        int targetDepth = rng.Next(100) < 50 ? 5 : 4;
                        if (EnsureMinimumTreeDepth(modNode, targetDepth, updated, baseType, catalog, rng))
                            treeChanged = true;
                    }

                    // (b) Deep Smithing: chance for newly revealed vanilla nodes to step up 1 tier
                    if (tierUpPct > 0 && UpgradeVanillaNodeTiers(modNode, tierUpPct, updated.ItemLevel, catalog, rng) > 0)
                        treeChanged = true;

                    // (c) Crucible of Excitement (10-pt Exciting Items Keystone):
                    //     Keep vanilla Crucible mods as the primary pool (~80-85%), injecting 1..maxExciting tiered
                    //     unique Exciting Crucible modifiers scaled strictly by column (Col 1-2 generic, Col 3-4 unique
                    //     build-defining, Col 5 keystone/capstone powers with real downsides). Works on Magic, Rare, AND Unique!
                    if (excitingKeystone)
                    {
                        var forged = ExcitingCruciblePool.ApplyToTree(
                            modNode, updated, baseType, catalog, rng,
                            Math.Clamp(choices.ExcitingModChancePerNode, 1, 50),
                            Math.Clamp(choices.ExcitingMaxNodesPerTree, 1, 4));
                        if (forged.Count > 0)
                        {
                            treeChanged = true;
                            announcements.Add($"Crucible of Excitement forged: {string.Join(", ", forged)}");
                        }
                    }

                    if (treeChanged)
                    {
                        string newJson = modNode.ToJsonString();
                        updated = WithContentData(updated, CrucibleTreeKey, newJson);
                        currentSig = ComputeTreeSignature(modNode);
                    }
                    updated = WithContentData(updated, TreeSigKey, currentSig);
                }

                // 2. Bonus Crucible XP (Tempered Channeling / Titanic Furnace) when Crucible XP increased!
                if (xpDelta > 0 && xpBonusPct > 0 && catalog.ByHash(updated.TypeHash) is { } xpType)
                {
                    uint bonusXp = (uint)Math.Max(1, Math.Round(xpDelta * (xpBonusPct / 100.0)));
                    if (TryAwardBonusCrucibleXp(updated, xpType, catalog.Mods, bonusXp, Program.LeagueFor(player).HardMode, out Item? withBonusXp)
                        && withBonusXp is not null)
                    {
                        updated = withBonusXp;
                        if (updated.ContentData is not null && updated.ContentData.TryGetValue(CrucibleTreeKey, out string? afterJson))
                        {
                            try
                            {
                                if (JsonNode.Parse(afterJson) is JsonObject afterObj)
                                {
                                    curXp = ReadUInt(afterObj, "Experience", "experience");
                                    if (afterObj["HasTree"]?.GetValue<bool>() == true)
                                        updated = WithContentData(updated, TreeSigKey, ComputeTreeSignature(afterObj));
                                }
                            }
                            catch { }
                        }
                        announcements.Add($"+{bonusXp} bonus Crucible XP (+{xpBonusPct}% Atlas Expansion)");
                    }
                }

                updated = WithContentData(updated, LastXpKey, curXp.ToString());

                if (!ReferenceEquals(updated, item))
                {
                    InventoryItem? replaced = null;
                    Saves.Atomically(() =>
                    {
                        var live = items.Items(row).FirstOrDefault(x => x.Id == invItem.Id);
                        if (live is null) return;
                        items.Remove(row, live.Id);
                        replaced = items.Put(row, live with { Item = updated });
                    });
                    if (replaced is not null)
                    {
                        await Program.Send(player,
                            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [invItem.Id], [replaced]),
                            $"0x00bf Atlas Expansion Crucible update item {replaced.Id}");
                    }
                    foreach (string msg in announcements)
                        await Program.Send(player, InstanceChat.ChatLine(msg), "0x0017 Atlas Expansion Crucible notice");
                }

                // 3. Bonus Geode Drop roll on Map Forge completion (once per map area instance)
                if (xpDelta > 0 && geodeBonusPct > 0 && Game.MapDevices.IsMapArea(player.Layout.Hash))
                {
                    var rolledBox = BonusGeodeRolled.GetOrCreateValue(player.Area);
                    if (!rolledBox.Value)
                    {
                        rolledBox.Value = true;
                        await TryDropBonusGeodeAsync(player, geodeBonusPct, rng);
                    }
                }
            }
        }
    }

    // ---- Reflection bridge into crucible.dll (safe, cached, zero hard compile dependency) ----

    static void EnsureCrucibleReflection()
    {
        if (_crucibleReflected) return;
        _crucibleReflected = true;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.GetType("GameServer.Modules.Crucible.CrucibleTreeEngine") is { } engine)
                _awardExperienceMethod = engine.GetMethod("AwardExperience", BindingFlags.Public | BindingFlags.Static);
            if (asm.GetType("GameServer.Modules.Crucible.CrucibleRemnants") is { } remnants)
                _rollGeodeDropMethod = remnants.GetMethod("RollGeodeDrop", BindingFlags.Public | BindingFlags.Static);
        }
    }

    static bool TryAwardBonusCrucibleXp(Item item, ItemCatalog.BaseType type, ModCatalog mods, uint bonusXp, bool hardMode, out Item? result)
    {
        result = null;
        EnsureCrucibleReflection();
        if (_awardExperienceMethod is null) return false;
        try
        {
            object?[] args = [item, type, mods, bonusXp, Random.Shared, false, 0, hardMode];
            result = _awardExperienceMethod.Invoke(null, args) as Item;
            return result is not null;
        }
        catch { return false; }
    }

    async Task TryDropBonusGeodeAsync(Player player, int geodeBonusPct, Random rng)
    {
        EnsureCrucibleReflection();
        var catalog = Game.ItemsFor(player);
        // Roll bonus geode chance: base 15% * (geodeBonusPct / 100) — e.g. +110% gives ~16.5% extra geode drop per Forge!
        double bonusRate = geodeBonusPct / 100.0;
        Item? geode = null;
        byte areaLevel = (byte)Math.Clamp(Game.MapRunOf(player) is { Area.Level: > 0 } map
            ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        if (_rollGeodeDropMethod is not null)
        {
            try
            {
                geode = _rollGeodeDropMethod.Invoke(null, [catalog, (int)areaLevel, true, bonusRate, rng]) as Item;
            }
            catch { }
        }
        else if (rng.NextDouble() < 0.15 * bonusRate)
        {
            string geodeId = areaLevel >= 81 && rng.Next(4) == 0
                ? "Metadata/Items/Currency/CrucibleGeodeUber"
                : "Metadata/Items/Currency/CrucibleGeode";
            if (catalog.Find(geodeId) is { Supported: true } gType)
                geode = ItemCatalog.Create(gType) with { ItemLevel = areaLevel };
        }
        if (geode is null) return;
        var (px, py) = Program.PlayerOf(player).Position;
        var lying = new WorldItemObject(px, py, geode);
        uint dropId = player.Instance.Ground.Add(lying, player);
        string name = catalog.ByHash(geode.TypeHash)?.Name ?? "Crucible Geode";
        await Game.SendGroundItem(player, dropId, lying, $"atlasexpansion: bonus {name}", justDropped: true);
        await Program.Send(player, InstanceChat.ChatLine($"Atlas Expansion: Bonus {name} dropped!"), "0x0017 bonus crucible geode");
    }

    // ---- Crucible StoredTree JSON helpers ----

    static uint ReadUInt(JsonObject obj, string k1, string k2)
    {
        var n = obj[k1] ?? obj[k2];
        if (n is null) return 0;
        try { return n.GetValue<uint>(); } catch { return 0; }
    }

    static ushort ReadUShort(JsonObject obj, string k1, string k2)
    {
        var n = obj[k1] ?? obj[k2];
        if (n is null) return 0;
        try { return n.GetValue<ushort>(); } catch { return 0; }
    }

    static string ComputeTreeSignature(JsonObject treeObj)
    {
        ushort layout = ReadUShort(treeObj, "Layout", "layout");
        var nodes = (treeObj["Nodes"] ?? treeObj["nodes"]) as JsonArray;
        int count = nodes?.Count ?? 0;
        string first = count > 0 ? (nodes![0]?["Mod"]?.GetValue<string>() ?? nodes[0]?["mod"]?.GetValue<string>() ?? "") : "";
        string last = count > 0 ? (nodes![count - 1]?["Mod"]?.GetValue<string>() ?? nodes[count - 1]?["mod"]?.GetValue<string>() ?? "") : "";
        return $"{layout:x4}:{count}:{first}:{last}";
    }

    static Item WithContentData(Item item, string key, string value)
    {
        var dict = item.ContentData is not null
            ? new Dictionary<string, string>(item.ContentData, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        dict[key] = value;
        return item with { ContentData = dict };
    }

    // Crucible topology bit layout: col 0 has 1 slot (bit 0), col 1 has 2 (bits 1..2), col 2 has 3 (bits 3..5),
    // col 3 has 4 (bits 6..9), col 4 has 5 (bits 10..14).
    internal static int ColumnOfBit(int bit) => bit switch
    {
        0 => 0,
        <= 2 => 1,
        <= 5 => 2,
        <= 9 => 3,
        _ => 4,
    };

    internal static List<(int Bit, int Col)> BitsInOrder(ushort layout)
    {
        var list = new List<(int, int)>();
        for (int b = 0; b < 15; b++)
            if ((layout & (1 << b)) != 0)
                list.Add((b, ColumnOfBit(b)));
        return list;
    }

    /// <summary>Steps up vanilla WeaponPassiveSkills node tiers when Deep Smithing triggers.</summary>
    static int UpgradeVanillaNodeTiers(JsonObject treeObj, int chancePct, byte itemLevel, ItemCatalog catalog, Random rng)
    {
        if (!GameServer.Core.ClientTables.Has("WeaponPassiveSkills")) return 0;
        var nodes = (treeObj["Nodes"] ?? treeObj["nodes"]) as JsonArray;
        if (nodes is null || nodes.Count == 0) return 0;

        // Index WeaponPassiveSkills by Mod Id -> (FamilyId, Tier) and FamilyId -> sorted list of (Tier, Mod)
        var byModId = new Dictionary<string, (string Family, int Tier)>(StringComparer.OrdinalIgnoreCase);
        var byFamily = new Dictionary<string, List<(int Tier, ModCatalog.Mod Mod)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in GameServer.Core.ClientTables.Table("WeaponPassiveSkills"))
        {
            if (r.IntOrNull("Mod") is not int modRow || catalog.Mods.Row(modRow) is not { } mod) continue;
            string fam = r.Text("Id") ?? "";
            int tier = r.IntOrNull("Tier") ?? 1;
            byModId[mod.Id] = (fam, tier);
            if (!byFamily.TryGetValue(fam, out var flist)) byFamily[fam] = flist = [];
            flist.Add((tier, mod));
        }

        int upgraded = 0;
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] is not JsonObject nodeObj) continue;
            if (rng.Next(100) >= chancePct) continue;
            string? modId = nodeObj["Mod"]?.GetValue<string>() ?? nodeObj["mod"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(modId) || !byModId.TryGetValue(modId, out var info)) continue;
            if (!byFamily.TryGetValue(info.Family, out var family)) continue;
            var next = family.Where(f => f.Tier > info.Tier && f.Mod.Level <= Math.Max(1, (int)itemLevel))
                .OrderBy(f => f.Tier).FirstOrDefault();
            if (next.Mod is null) continue;
            var rolled = next.Mod.Roll(ModSection.Explicit, rng);
            WriteStoredNode(nodeObj, next.Mod.Id, rolled.Values);
            upgraded++;
        }
        return upgraded;
    }

    /// <summary>Ensures newly revealed trees reach at least <paramref name="targetDepth"/> columns (4 or 5) by adding a
    /// connected node in the missing deeper column(s) when Masterwork Forging is allocated.</summary>
    static bool EnsureMinimumTreeDepth(JsonObject treeObj, int targetDepth, Item item, ItemCatalog.BaseType baseType, ItemCatalog catalog, Random rng)
    {
        ushort layout = ReadUShort(treeObj, "Layout", "layout");
        ushort left = ReadUShort(treeObj, "LeftParents", "leftParents");
        ushort right = ReadUShort(treeObj, "RightParents", "rightParents");
        var nodes = (treeObj["Nodes"] ?? treeObj["nodes"]) as JsonArray;
        if (nodes is null || layout == 0) return false;

        var bits = BitsInOrder(layout);
        if (bits.Count != nodes.Count) return false;
        int currentDepth = bits.Max(b => b.Col) + 1;
        if (currentDepth >= targetDepth) return false;

        // Collect vanilla WeaponPassiveSkills eligible for the item to populate added deeper column(s).
        var vanillaByCol = new Dictionary<int, List<ModCatalog.Mod>>();
        if (GameServer.Core.ClientTables.Has("WeaponPassiveSkills"))
        {
            foreach (var r in GameServer.Core.ClientTables.Table("WeaponPassiveSkills"))
            {
                if (r.IntOrNull("Mod") is not int modRow || catalog.Mods.Row(modRow) is not { } mod) continue;
                if (mod.Level > Math.Max(1, (int)item.ItemLevel)) continue;
                foreach (int col in r.Ints("NodeSpawnLocation"))
                {
                    if (!vanillaByCol.TryGetValue(col, out var list)) vanillaByCol[col] = list = [];
                    list.Add(mod);
                }
            }
        }

        // Map bit -> JsonObject so we can rebuild Nodes in strict bit order!
        var nodeByBit = new Dictionary<int, JsonObject>();
        for (int i = 0; i < bits.Count; i++)
            if (nodes[i] is JsonObject jo) nodeByBit[bits[i].Bit] = jo;

        bool added = false;
        int[] colStart = [0, 1, 3, 6, 10];
        for (int col = currentDepth; col < Math.Min(5, targetDepth); col++)
        {
            // Find an existing node in (col - 1) to connect from
            int parentBit = -1;
            int parentRow = 0;
            for (int r = 0; r < col; r++)
            {
                int pb = colStart[col - 1] + r;
                if ((layout & (1 << pb)) != 0) { parentBit = pb; parentRow = r; break; }
            }
            if (parentBit < 0) break;

            int newRow = Math.Clamp(parentRow, 0, col);
            int newBit = colStart[col] + newRow;
            layout |= (ushort)(1 << newBit);
            // Connect to left parent (same row in previous column)
            left |= (ushort)(1 << newBit);

            ModCatalog.Mod? picked = null;
            if (vanillaByCol.TryGetValue(col + 1, out var pool) && pool.Count > 0)
                picked = pool[rng.Next(pool.Count)];
            if (picked is null) continue;

            var rolled = picked.Roll(ModSection.Explicit, rng);
            var created = new JsonObject();
            WriteStoredNode(created, picked.Id, rolled.Values);
            nodeByBit[newBit] = created;
            added = true;
        }

        if (!added) return false;

        string layoutKey = treeObj.ContainsKey("Layout") ? "Layout" : "layout";
        string leftKey = treeObj.ContainsKey("LeftParents") ? "LeftParents" : "leftParents";
        string nodesKey = treeObj.ContainsKey("Nodes") ? "Nodes" : "nodes";
        treeObj[layoutKey] = layout;
        treeObj[leftKey] = left;
        var rebuilt = new JsonArray();
        foreach (var (bit, _) in BitsInOrder(layout))
            if (nodeByBit.TryGetValue(bit, out var jo))
                rebuilt.Add(jo.DeepClone());
        treeObj[nodesKey] = rebuilt;
        return true;
    }

    internal static void WriteStoredNode(JsonObject nodeObj, string modId, IReadOnlyList<int> values)
    {
        string modKey = nodeObj.ContainsKey("mod") ? "mod" : "Mod";
        string valKey = nodeObj.ContainsKey("values") ? "values" : "Values";
        nodeObj[modKey] = modId;
        var arr = new JsonArray();
        foreach (int v in values) arr.Add(v);
        nodeObj[valKey] = arr;
    }

    sealed class CompositeDisposable(List<IDisposable> items) : IDisposable
    {
        public void Dispose() { foreach (var d in items) try { d.Dispose(); } catch { } }
    }
}
