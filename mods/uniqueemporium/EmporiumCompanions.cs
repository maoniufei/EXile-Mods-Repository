using System.Collections.Concurrent;
using System.Globalization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public sealed partial class UniqueEmporiumMod
{
    sealed class RuckusWeapon(
        uint actorId,
        string weaponClass,
        bool isRanged,
        int baseDamage,
        double attackInterval,
        string elementTag,
        bool hasMultiTargetMod)
    {
        public uint ActorId { get; } = actorId;
        public string WeaponClass { get; } = weaponClass;
        public bool IsRanged { get; } = isRanged;
        public int BaseDamage { get; } = baseDamage;
        public double AttackInterval { get; } = attackInterval;
        public string ElementTag { get; } = elementTag;
        public bool HasMultiTargetMod { get; } = hasMultiTargetMod;
        public double NextAttackAt { get; set; }
    }

    sealed class RuckusState
    {
        public GameArea? Area;
        public ulong InstanceNumber;
        public string WeaponSignature = "";
        public bool Busy;
        public double NextTickAt;
        public readonly List<RuckusWeapon> Weapons = [];
    }

    static readonly ConcurrentDictionary<string, RuckusState> RuckusCompanions = new(StringComparer.OrdinalIgnoreCase);

    const string RuckusFallbackBaseId = "Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSword15";
    const string RuckusFallbackVisualId = "UniqueTwoHandSword9";

    static void RegisterCompanionHooks(string owner)
    {
        // The Ruckus Sack: disable direct player weapon/offhand attacks while animated weapons fight for you.
        GameEvents.FinalStatsBuilding.Add(owner, (player, stats) =>
        {
            if (HasEquippedRuckusWeapons(player) && !Game.InTown(player))
                stats[Stat.DisableWeapons] = 1;
        });

        GameEvents.SkillCastAt.Add(owner, (player, effectId, skillId, at, commit) =>
        {
            if (!HasEquippedRuckusWeapons(player) || Game.InTown(player) || string.IsNullOrEmpty(effectId))
                return null;

            if (IsMovementSkill(player, effectId))
                return null;

            var skills = Game.SkillsFor(player);
            int row = skills.EffectRow(effectId);
            if (row >= 0 && skills.IsAttack(row))
                return false;

            return null;
        });

        GameEvents.AreaTick.Add(owner, GameEvents.Always(async (player, dt) =>
        {
            string charName = Program.CharacterName(player);
            if (string.IsNullOrEmpty(charName)) return;

            var st = RuckusCompanions.GetOrAdd(charName, _ => new RuckusState());
            if (st.Busy) return;

            bool active = HasEquippedRuckusWeapons(player) && player.PlayerLife > 0 && !Game.InTown(player);
            if (!active)
            {
                if (st.Weapons.Count > 0)
                    await DespawnRuckusWeaponsAsync(player, st, sendRemovals: true);
                return;
            }

            double now = Game.AreaTime(player);
            string sig = ComputeWeaponSignature(player);

            if (!ReferenceEquals(st.Area, player.Area) || st.InstanceNumber != player.InstanceNumber)
            {
                await DespawnRuckusWeaponsAsync(player, st, sendRemovals: false);
                st.Area = player.Area;
                st.InstanceNumber = player.InstanceNumber;
            }
            else if (!string.Equals(st.WeaponSignature, sig, StringComparison.Ordinal))
            {
                await DespawnRuckusWeaponsAsync(player, st, sendRemovals: true);
                st.Area = player.Area;
                st.InstanceNumber = player.InstanceNumber;
            }

            st.Weapons.RemoveAll(w =>
            {
                if (player.Area.Monsters.TryGetValue(w.ActorId, out var m) && !m.Dead) return false;
                player.MinionOrigins.TryRemove(w.ActorId, out _);
                return true;
            });

            if (st.Weapons.Count == 0)
            {
                await SpawnRuckusWeaponsAsync(player, st, sig, now);
                return;
            }

            if (now >= st.NextTickAt)
            {
                st.NextTickAt = now + 0.22;
                await TickRuckusAttacksAsync(player, st, now);
            }
        }));

        GameEvents.PlayerLeaving.Add(owner, (player, ev) =>
        {
            string charName = Program.CharacterName(player);
            if (!string.IsNullOrEmpty(charName) && RuckusCompanions.TryRemove(charName, out var st))
            {
                foreach (var w in st.Weapons)
                {
                    if (st.Area is not null && st.Area.Monsters.Remove(w.ActorId, out var actor))
                        actor.Dead = true;
                    player.MinionOrigins.TryRemove(w.ActorId, out _);
                }
                st.Weapons.Clear();
                st.WeaponSignature = "";
            }
            return Task.CompletedTask;
        });
    }

    static bool HasEquippedRuckusWeapons(Player player)
    {
        if (!HasEquippedEmporium(player, Uniques.RuckusSack)) return false;
        var inv = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        var mh = inv.Items(PlayerInventories.Weapon1).FirstOrDefault()?.Item;
        var oh = inv.Items(PlayerInventories.Offhand1).FirstOrDefault()?.Item;
        if (mh is not null && catalog.ByHash(mh.TypeHash) is { } mhType && IsWeaponClass(mhType.Class))
            return true;
        if (oh is not null && catalog.ByHash(oh.TypeHash) is { } ohType && IsWeaponClass(ohType.Class))
            return true;
        return false;
    }

    static string ComputeWeaponSignature(Player player)
    {
        var inv = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        var mh = inv.Items(PlayerInventories.Weapon1).FirstOrDefault();
        var oh = inv.Items(PlayerInventories.Offhand1).FirstOrDefault();
        string mhSig = mh is not null && catalog.ByHash(mh.Item.TypeHash) is { } mt && IsWeaponClass(mt.Class)
            ? $"{mh.Id}:{mh.Item.TypeHash}:{mh.Item.Quality}:{mh.Item.Mods.Count}"
            : "-";
        string ohSig = oh is not null && catalog.ByHash(oh.Item.TypeHash) is { } ot && IsWeaponClass(ot.Class)
            ? $"{oh.Id}:{oh.Item.TypeHash}:{oh.Item.Quality}:{oh.Item.Mods.Count}"
            : "-";
        return string.Create(CultureInfo.InvariantCulture, $"{inv.WeaponSet}|{mhSig}|{ohSig}");
    }

    static async Task DespawnRuckusWeaponsAsync(Player player, RuckusState st, bool sendRemovals)
    {
        if (st.Weapons.Count == 0 && string.IsNullOrEmpty(st.WeaponSignature))
            return;

        var snapshot = st.Weapons.ToArray();
        var oldArea = st.Area;
        st.Weapons.Clear();
        st.WeaponSignature = "";

        bool canSend = sendRemovals
            && oldArea is not null
            && ReferenceEquals(player.Area, oldArea)
            && !player.Closed
            && !player.LeavingArea;

        foreach (var w in snapshot)
        {
            if (oldArea is not null && oldArea.Monsters.Remove(w.ActorId, out var actor))
                actor.Dead = true;
            player.MinionOrigins.TryRemove(w.ActorId, out _);
            if (canSend)
            {
                try
                {
                    await Game.SendWorldRemoval(player, w.ActorId, $"0x02bd ruckus weapon 0x{w.ActorId:x} despawned");
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                }
            }
        }
    }

    static VisibleItem? BuildRuckusWeaponLook(Item wep, ItemCatalog catalog, ItemCatalog.BaseType wepType)
    {
        var type = wepType;
        ushort visual = catalog.IsVisual(wep.VisualIdentity) ? wep.VisualIdentity : type.VisualIdentity;
        if (type.Stance == 0xff || visual == 0)
        {
            var fallback = catalog.Find(RuckusFallbackBaseId);
            if (type.Stance == 0xff && fallback is not null)
                type = fallback;
            if (visual == 0)
                visual = catalog.Visual(RuckusFallbackVisualId) ?? fallback?.VisualIdentity ?? 0;
        }
        if (visual == 0) return null;

        byte stance = type.Stance == 0xff ? (byte)1 : type.Stance;
        byte itemType = type.ClassRow is >= 0 and < 255 ? (byte)(type.ClassRow + 1) : (byte)1;
        var look = new VisibleItem(0, visual, stance, itemType);
        if (wep.SkinTransferSource is { } skin && catalog.ByHash(skin.TypeHash) is { } skinType)
        {
            ushort skinVisual = catalog.IsVisual(skin.VisualIdentity) ? skin.VisualIdentity : skinType.VisualIdentity;
            if (skinVisual != 0) look = look with { SkinVisual = skinVisual };
        }
        return look;
    }

    static async Task SpawnRuckusWeaponsAsync(Player player, RuckusState st, string weaponSignature, double now)
    {
        if (st.Busy) return;
        st.Busy = true;
        try
        {
            if (Game.Monsters.Find(Game.DancingDervishVarietyId) is not { Supported: true } variety) return;
            var inv = Game.ItemsOf(player);
            var catalog = Game.ItemsFor(player);
            var mh = inv.Items(PlayerInventories.Weapon1).FirstOrDefault()?.Item;
            var oh = inv.Items(PlayerInventories.Offhand1).FirstOrDefault()?.Item;
            var mhType = mh is not null ? catalog.ByHash(mh.TypeHash) : null;
            var ohType = oh is not null ? catalog.ByHash(oh.TypeHash) : null;
            bool mhIsWeapon = mh is not null && mhType is not null && IsWeaponClass(mhType.Class);
            bool ohIsWeapon = oh is not null && ohType is not null && IsWeaponClass(ohType.Class);
            bool dualWielding = mhIsWeapon && ohIsWeapon;

            var templates = new List<(Item Weapon, ItemCatalog.BaseType Type)>(4);
            if (dualWielding)
            {
                // 2 copies of Main Hand + 2 copies of Off-Hand
                templates.Add((mh!, mhType!));
                templates.Add((mh!, mhType!));
                templates.Add((oh!, ohType!));
                templates.Add((oh!, ohType!));
            }
            else if (mhIsWeapon || ohIsWeapon)
            {
                // 4 copies of the equipped weapon
                var single = mhIsWeapon ? (mh!, mhType!) : (oh!, ohType!);
                templates.Add(single);
                templates.Add(single);
                templates.Add(single);
                templates.Add(single);
            }
            else
            {
                return;
            }

            var origin = player.Walk.Position(now);
            byte level = (byte)Math.Clamp(player.Pools.Level, 1, 100);
            uint life = (uint)Math.Max(100, Game.Monsters.BaseLife(variety, level) ?? 200);
            var offsets = new (int X, int Y)[] { (-7, -5), (7, -5), (-7, 5), (7, 5) };
            var skills = Game.SkillsFor(player);
            var created = new List<RuckusWeapon>(4);

            for (int i = 0; i < templates.Count; i++)
            {
                var (wep, wepType) = templates[i];
                var look = BuildRuckusWeaponLook(wep, catalog, wepType);
                if (look is null) continue;

                int ox = origin.X + offsets[i % 4].X;
                int oy = origin.Y + offsets[i % 4].Y;
                if (!player.Layout.WalkableFor(ox, oy, 0)) (ox, oy) = origin;

                var (baseDmg, interval, elemTag, multiMod) = ProfileRuckusWeapon(player, wep, wepType, catalog, skills, level);

                uint id = await Game.SpawnMonster(
                    player,
                    variety,
                    level,
                    MonsterRarity.Normal,
                    ox,
                    oy,
                    friendly: true,
                    log: false,
                    scripted: true,
                    nonBlocking: true,
                    placement: Game.MonsterPlacement.Established,
                    movement: new MonsterMovement { SpeedFactor = 1.45, ThroughBodies = true },
                    ownedLooks: [look],
                    shape: m => m with { IsMinion = true },
                    ownedCurrent: () => HasEquippedRuckusWeapons(player)
                        && !Game.InTown(player)
                        && !player.Closed
                        && !player.LeavingArea
                        && player.PlayerLife > 0,
                    owned: (_, actor) =>
                    {
                        actor.NoRewards = true;
                        actor.EntranceGrace = true;
                        actor.Life = life;
                        actor.MaxLife = life;
                    });

                if (id != 0)
                {
                    bool isRanged = wepType.Class is "Bow" or "Wand";
                    created.Add(new RuckusWeapon(id, wepType.Class, isRanged, baseDmg, interval, elemTag, multiMod)
                    {
                        NextAttackAt = now + (i * 0.08),
                    });
                }
            }

            if (created.Count > 0)
            {
                st.Weapons.AddRange(created);
                st.WeaponSignature = weaponSignature;
                st.Area = player.Area;
                st.InstanceNumber = player.InstanceNumber;
                st.NextTickAt = now;
            }
        }
        finally
        {
            st.Busy = false;
        }
    }

    static async Task TickRuckusAttacksAsync(Player player, RuckusState st, double now)
    {
        if (st.Busy || st.Weapons.Count == 0) return;
        st.Busy = true;
        try
        {
            var pPos = player.Walk.Position(now);
            var targets = player.Area.Monsters
                .Where(kv => kv.Value.Hostile && !kv.Value.Dead && kv.Value.Life > 0 && !kv.Value.Invulnerable && kv.Value.OwnerId is null)
                .Select(kv => (Id: kv.Key, Mon: kv.Value, Pos: kv.Value.Walk.Position(now)))
                .Where(x => DistSq(x.Pos.X, x.Pos.Y, pPos.X, pPos.Y) <= 75 * 75)
                .OrderBy(x => DistSq(x.Pos.X, x.Pos.Y, pPos.X, pPos.Y))
                .ToList();

            var playerStats = Game.CharacterPlayerStats(player);
            double minionScale = ComputeRuckusPlayerScale(playerStats);
            var packets = new List<(uint ActorId, byte[] Packet)>();
            var pendingHits = new List<(uint Id, SpawnedMonster Mon, (int X, int Y) Pos, int Damage, string Fx)>();
            var formationOffsets = new (int X, int Y)[] { (-8, -5), (8, -5), (-8, 5), (8, 5) };

            for (int i = 0; i < st.Weapons.Count; i++)
            {
                var w = st.Weapons[i];
                if (!player.Area.Monsters.TryGetValue(w.ActorId, out var anim) || anim.Dead) continue;

                var from = anim.Walk.Position(now);
                if (targets.Count == 0)
                {
                    var off = formationOffsets[i % formationOffsets.Length];
                    int formX = pPos.X + off.X;
                    int formY = pPos.Y + off.Y;
                    if (!player.Layout.WalkableFor(formX, formY, 0)) (formX, formY) = pPos;

                    int distFromPlayerSq = DistSq(from.X, from.Y, pPos.X, pPos.Y);
                    if (distFromPlayerSq > 110 * 110)
                    {
                        anim.Walk.Teleport(formX, formY, now);
                        packets.Add((w.ActorId, InstanceProtocol.Teleport(w.ActorId, formX, formY, 0x7fffffff, InstanceProtocol.FollowTerrainZ)));
                    }
                    else if (DistSq(from.X, from.Y, formX, formY) > 10 * 10)
                    {
                        anim.Walk.Order(formX, formY, now);
                        packets.Add((w.ActorId, InstanceProtocol.ActionStarted(w.ActorId, from.X, from.Y,
                            formX, formY, 0x2909, 0xffff, player.MonsterOrderFlags)));
                    }
                    continue;
                }

                // Prefer distributing across nearby targets while picking the closest of the spread
                var target = targets[i % Math.Min(targets.Count, 4)];
                int range = w.IsRanged ? 44 : 20;
                if (DistSq(from.X, from.Y, target.Pos.X, target.Pos.Y) > range * range)
                {
                    anim.Walk.Order(target.Pos.X, target.Pos.Y, now);
                    packets.Add((w.ActorId, InstanceProtocol.ActionStarted(w.ActorId, from.X, from.Y,
                        target.Pos.X, target.Pos.Y, 0x2909, 0xffff, player.MonsterOrderFlags)));
                    continue;
                }

                if (now < w.NextAttackAt) continue;
                w.NextAttackAt = now + w.AttackInterval;

                anim.Walk.Order(from.X, from.Y, now);
                packets.Add((w.ActorId, InstanceProtocol.ActionStartedNow(w.ActorId, from.X, from.Y,
                    target.Pos.X, target.Pos.Y, anim.Attack?.SkillId ?? SkillCatalog.FirstSkillId,
                    0xffff, player.MonsterOrderFlags, target.Id)));

                int dmg = Math.Max(1, (int)Math.Round(w.BaseDamage * minionScale));
                string fx = SelectRuckusFx(w.WeaponClass, w.ElementTag);
                pendingHits.Add((target.Id, target.Mon, target.Pos, dmg, fx));

                // Curated multi-target strike/projectile cleave based on weapon class & multi-target weapon mods
                bool doesSplash = w.HasMultiTargetMod
                    || w.WeaponClass is "Two Hand Sword" or "Two Hand Axe" or "Two Hand Mace" or "Staff" or "Warstaff" or "Bow";
                if (doesSplash && targets.Count > 1)
                {
                    int splashDmg = Math.Max(1, (int)Math.Round(dmg * 0.65));
                    int extraHits = 0;
                    foreach (var extra in targets)
                    {
                        if (extra.Id == target.Id || extra.Mon.Dead) continue;
                        int splashRangeSq = w.IsRanged ? 34 * 34 : 22 * 22;
                        if (DistSq(target.Pos.X, target.Pos.Y, extra.Pos.X, extra.Pos.Y) > splashRangeSq) continue;
                        pendingHits.Add((extra.Id, extra.Mon, extra.Pos, splashDmg, fx));
                        if (++extraHits >= (w.HasMultiTargetMod ? 2 : 1)) break;
                    }
                }
            }

            foreach (var (actorId, packet) in packets)
            {
                if (player.Closed || player.LeavingArea) break;
                try
                {
                    await Game.SendWorldRecord(player, actorId, packet, null);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                }
            }

            if (pendingHits.Count > 0)
            {
                try
                {
                    _reentryGuard = true;
                    foreach (var hit in pendingHits)
                    {
                        if (hit.Mon.Dead || hit.Mon.Life == 0 || player.Closed || player.LeavingArea) continue;
                        await Game.PlayEffect(player, hit.Fx, hit.Pos, 0.45, 0.72f);
                        await Game.HitMonster(player, hit.Id, hit.Mon, hit.Damage, by: "The Ruckus Sack", log: false);
                    }
                }
                finally
                {
                    _reentryGuard = false;
                }
            }
        }
        finally
        {
            st.Busy = false;
        }
    }

    static (int BaseDamage, double AttackInterval, string ElementTag, bool MultiTargetMod) ProfileRuckusWeapon(
        Player player, Item weapon, ItemCatalog.BaseType wepType, ItemCatalog catalog, SkillCatalog skills, byte level)
    {
        var computed = Game.WeaponIn(skills, catalog, player.Character.ClassRow, (weapon, wepType), mainHand: true, offHand: false, level: level);
        double totalMin = 0;
        double totalMax = 0;
        string dominantElem = "Physical";
        double bestElemAvg = 0;

        if (computed?.LocalDamage is { } localDamage)
        {
            foreach (DamageType dt in new[] { DamageType.Physical, DamageType.Fire, DamageType.Cold, DamageType.Lightning, DamageType.Chaos })
            {
                var range = localDamage[dt];
                totalMin += range.Min;
                totalMax += range.Max;
                double dtAvg = (range.Min + range.Max) * 0.5;
                if (dt != DamageType.Physical && dtAvg > bestElemAvg && dtAvg > 8)
                {
                    bestElemAvg = dtAvg;
                    dominantElem = dt.ToString();
                }
            }
        }

        double rawAvg = (totalMin + totalMax) * 0.5;
        if (rawAvg < 12) rawAvg = 18 + level * 2.5;

        double attackSeconds = computed is { AttackMs: > 0 } ? computed.AttackMs / 1000.0 : 0.70;
        double interval = Math.Clamp(attackSeconds * 0.78, 0.34, 0.72);

        bool multiMod = false;
        foreach (var im in weapon.Mods)
        {
            if (catalog.Mods.ByHash(im.Hash) is not { } mod) continue;
            string mid = mod.Id;
            if (mid.Contains("AdditionalProjectiles", StringComparison.OrdinalIgnoreCase)
                || mid.Contains("Arrow", StringComparison.OrdinalIgnoreCase)
                || mid.Contains("AreaOfEffect", StringComparison.OrdinalIgnoreCase)
                || mid.Contains("Splash", StringComparison.OrdinalIgnoreCase)
                || mid.Contains("Chain", StringComparison.OrdinalIgnoreCase)
                || mid.Contains("Fork", StringComparison.OrdinalIgnoreCase))
            {
                multiMod = true;
            }
            if (dominantElem == "Physical")
            {
                if (mid.Contains("FireDamage", StringComparison.OrdinalIgnoreCase)) dominantElem = "Fire";
                else if (mid.Contains("ColdDamage", StringComparison.OrdinalIgnoreCase)) dominantElem = "Cold";
                else if (mid.Contains("LightningDamage", StringComparison.OrdinalIgnoreCase)) dominantElem = "Lightning";
                else if (mid.Contains("ChaosDamage", StringComparison.OrdinalIgnoreCase)) dominantElem = "Chaos";
            }
        }

        int finalBase = (int)Math.Round(rawAvg * 3.8 + level * 16 + weapon.Mods.Count * 85 + weapon.Quality * 14);
        return (Math.Max(120, finalBase), interval, dominantElem, multiMod);
    }

    static double ComputeRuckusPlayerScale(IReadOnlyDictionary<uint, int> playerStats)
    {
        int incDmg = playerStats.GetValueOrDefault(Stat.DamagePlusPct)
            + playerStats.GetValueOrDefault(Stat.PhysicalDamagePlusPct)
            + playerStats.GetValueOrDefault(Stat.AttackDamagePlusPct)
            + playerStats.GetValueOrDefault(Stat.MinionDamagePlusPct);
        int moreFinal = playerStats.GetValueOrDefault(Stat.ActiveSkillDamagePlusPctFinal)
            + playerStats.GetValueOrDefault(Stat.DamagePlusPctFinalForMinion);
        double scale = Math.Max(0.5, 1.0 + incDmg / 100.0) * Math.Max(0.5, 1.0 + moreFinal / 100.0);
        return Math.Clamp(scale, 0.75, 25.0);
    }

    static string SelectRuckusFx(string wClass, string elemTag)
    {
        if (elemTag == "Fire") return "Metadata/Effects/Spells/fireball/explode_new2.ao";
        if (elemTag == "Cold") return "Metadata/Effects/Spells/icenova_02/ice_nova.ao";
        if (elemTag == "Lightning") return "Metadata/Effects/Spells/conduit_sigil/lightning/impact.ao";
        if (elemTag == "Chaos") return "Metadata/Effects/Spells/chaos_explode/chaos_explode.ao";

        return wClass switch
        {
            "Bow" or "Wand" or "Sceptre" => "Metadata/Effects/Spells/conduit_sigil/lightning/impact.ao",
            "Claw" or "Dagger" or "Rune Dagger" or "One Hand Sword" or "Thrusting One Hand Sword"
                => "Metadata/Effects/Spells/flicker_strike_new/Flicker_In.ao",
            _ => "Metadata/Effects/Spells/black_hole/void_shockwave.ao",
        };
    }

    static bool IsWeaponClass(string cls) => cls is
        "One Hand Sword" or "Thrusting One Hand Sword" or "Two Hand Sword" or
        "One Hand Axe" or "Two Hand Axe" or
        "One Hand Mace" or "Two Hand Mace" or "Sceptre" or
        "Dagger" or "Rune Dagger" or "Claw" or "Bow" or "Wand" or "Staff" or "Warstaff";
}
