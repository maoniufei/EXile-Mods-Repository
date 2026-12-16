using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public sealed partial class UniqueEmporiumMod
{
    // Abacus mode: true = Account Gold, false = Inventory Slot (0,0) currency stack
    static readonly ConcurrentDictionary<string, bool> AbacusUseGoldMode = new(StringComparer.OrdinalIgnoreCase);

    // Kaleidoscope of the First Light: element index 0..4 (Phys -> Light -> Cold -> Fire -> Chaos) + previous hit avg
    static readonly ConcurrentDictionary<string, (int ElemIndex, double PrevAvgDamage)> KaleidoscopeState = new(StringComparer.OrdinalIgnoreCase);

    // Chronophage's Maw: per-character skillbar slot locks
    static readonly ConcurrentDictionary<string, (int LockedRightOfSlot, DateTime UntilUtc)> ChronophageLocks = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, int> ChronophageNextSlotBonusPct = new(StringComparer.OrdinalIgnoreCase);

    // Bell of the Hollow: per-monster Resonant Frequencies & 4s damage history
    static readonly ConcurrentDictionary<(ulong Inst, uint MonsterId), BellTargetState> BellTargets = new();
    sealed class BellTargetState
    {
        public int Frequencies;
        public readonly Queue<(double At, int Damage)> RecentDamage = new();
        public void AddDamage(double now, int dmg)
        {
            if (dmg > 0) RecentDamage.Enqueue((now, dmg));
            while (RecentDamage.Count > 0 && now - RecentDamage.Peek().At > 4.0)
                RecentDamage.Dequeue();
        }
        public int SumLast4s(double now)
        {
            while (RecentDamage.Count > 0 && now - RecentDamage.Peek().At > 4.0)
                RecentDamage.Dequeue();
            int s = 0;
            foreach (var x in RecentDamage) s += x.Damage;
            return s;
        }
    }

    // Spindle of Fate: per-player trail nodes, continuous glowing red beam thread, & loop detonation
    static readonly ConcurrentDictionary<string, SpindleState> SpindleTrails = new(StringComparer.OrdinalIgnoreCase);
    static ushort? _spindleRedBeamRow;

    sealed class SpindleNode(double at, int x, int y, uint anchorId, uint beamId)
    {
        public double At { get; } = at;
        public int X { get; } = x;
        public int Y { get; } = y;
        public uint AnchorId { get; set; } = anchorId;
        public uint BeamId { get; set; } = beamId;
    }

    sealed class SpindleState
    {
        public readonly List<SpindleNode> Nodes = [];
        public (int X, int Y) LastPos;
        public bool HasLastPos;
        public ulong InstanceNumber;
        public bool Busy;
        public DateTime LastDetonateUtc;
    }

    static ushort ResolveSpindleRedBeamRow()
    {
        if (_spindleRedBeamRow is ushort cached) return cached;
        foreach (var r in ClientTables.TableOrEmpty("MiscBeams"))
        {
            if (string.Equals(r.TextOrNull("Id"), "HeistTripwireLaser", StringComparison.Ordinal)
                && r.Index is >= 0 and <= ushort.MaxValue)
            {
                _spindleRedBeamRow = (ushort)r.Index;
                return (ushort)r.Index;
            }
        }
        _spindleRedBeamRow = 361;
        return 361;
    }

    // Treads of the Horizon: spatial rift freeze & delayed detonation ledger + live cursor-distance speed bonus
    static readonly ConcurrentDictionary<string, HorizonState> HorizonStates = new(StringComparer.OrdinalIgnoreCase);
    internal static readonly ConcurrentDictionary<string, int> HorizonCursorSpeedBonusPct = new(StringComparer.OrdinalIgnoreCase);
    sealed class HorizonState
    {
        public (int X, int Y) LastPos;
        public double LastAt;
        public bool WasMovingFast;
        public double NextRiftFxAt;
        public int LastSpeedBucket;
        public DateTime LastSpeedPushUtc;
        public readonly List<(double Until, int X, int Y)> Rifts = [];
        public readonly ConcurrentDictionary<uint, int> FrozenDamage = new();
    }

    // Sunderer of the Atlas: persistent void strike rifts, bidirectional teleport, & segment strike replay
    static readonly ConcurrentDictionary<string, SundererState> SundererStates = new(StringComparer.OrdinalIgnoreCase);
    static ushort? _sundererVoidBeamRow;

    sealed class SundererRift(
        double until,
        double armedAt,
        int x1,
        int y1,
        int x2,
        int y2,
        uint portal1Id,
        uint portal2Id,
        uint beamId,
        ushort skillId,
        string effectId)
    {
        public double Until { get; } = until;
        public double ArmedAt { get; } = armedAt;
        public int X1 { get; } = x1;
        public int Y1 { get; } = y1;
        public int X2 { get; } = x2;
        public int Y2 { get; } = y2;
        public uint Portal1Id { get; set; } = portal1Id;
        public uint Portal2Id { get; set; } = portal2Id;
        public uint BeamId { get; set; } = beamId;
        public ushort SkillId { get; } = skillId;
        public string EffectId { get; } = effectId;
        public int UsesRemaining { get; set; } = 2;
    }

    sealed class SundererState
    {
        public ulong InstanceNumber;
        public bool Busy;
        public bool Replaying;
        public readonly List<SundererRift> Rifts = [];
        public int StoredStrikeDamage;
        public ushort LastSkillId;
        public string? LastEffectId;
        public DateTime LastCarveUtc;
        public DateTime LastTeleportUtc;
    }

    static bool IsSundererMeleeSkill(SkillCatalog skills, int sRow, string? effectId) =>
        sRow >= 0
        && !string.IsNullOrEmpty(effectId)
        && skills.IsAttack(sRow)
        && skills.IsMelee(sRow)
        && !skills.IsChannelled(sRow)
        && !skills.HasType(sRow, "Totem")
        && !skills.HasType(sRow, "Vaal");

    static ushort ResolveSundererVoidBeamRow()
    {
        if (_sundererVoidBeamRow is ushort cached) return cached;
        var table = ClientTables.TableOrEmpty("MiscBeams");
        foreach (string preferred in new[] { "FireBeamShaper", "SoulLinkBeam" })
        {
            foreach (var r in table)
            {
                if (string.Equals(r.TextOrNull("Id"), preferred, StringComparison.Ordinal)
                    && r.Index is >= 0 and <= ushort.MaxValue)
                {
                    _sundererVoidBeamRow = (ushort)r.Index;
                    return (ushort)r.Index;
                }
            }
        }
        _sundererVoidBeamRow = 100;
        return 100;
    }

    // The Weaver's Loom: tethered enemies & Link-skill SoulLinkBeam VFX
    static readonly ConcurrentDictionary<string, LoomState> LoomStates = new(StringComparer.OrdinalIgnoreCase);
    static ushort? _soulLinkBeamRow;

    sealed class LoomTether
    {
        public double Until;
        public uint BeamId;
    }

    sealed class LoomState
    {
        public ulong InstanceNumber;
        public readonly ConcurrentDictionary<uint, LoomTether> Tethers = new();
    }

    static ushort ResolveSoulLinkBeamRow()
    {
        if (_soulLinkBeamRow is ushort cached) return cached;
        foreach (var r in ClientTables.TableOrEmpty("MiscBeams"))
        {
            if (string.Equals(r.TextOrNull("Id"), "SoulLinkBeam", StringComparison.Ordinal)
                && r.Index is >= 0 and <= ushort.MaxValue)
            {
                _soulLinkBeamRow = (ushort)r.Index;
                return (ushort)r.Index;
            }
        }
        _soulLinkBeamRow = 484;
        return 484;
    }

    // The Vessel of Woe: DoT Torment accumulator per monster
    static readonly ConcurrentDictionary<(ulong Inst, uint MonsterId), int> TormentStore = new();

    // Vessel of the Nameless: captured monster mods & archetype signature ability per item ID (or char)
    sealed record CapturedMonsterSoul(
        string Name,
        string Archetype,
        List<(uint StatId, int Val)> Mods,
        string? BuffSummary);
    static readonly ConcurrentDictionary<string, CapturedMonsterSoul> CapturedSouls = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, DateTime> VesselNamelessActiveUntil = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, DateTime> VesselTriggerCd = new(StringComparer.OrdinalIgnoreCase);

    // Censer of the Apostate: persistent Divine Ward shield in maps/pinnacles
    static readonly ConcurrentDictionary<string, (double Ward, double MaxWard, double LastHitAt, List<int> BoonRows)> ApostateWards = new(StringComparer.OrdinalIgnoreCase);

    static bool _reentryGuard;

    static void RegisterCombatHooks(string owner)
    {
        // 1. Kaleidoscope of the First Light + Chronophage's Maw + Weaver's Loom (AttackHit & SpellHit damage modifiers)
        GameEvents.AttackHit.Add(owner, (packet, statGetter) => ModifyPacketByEmporium(packet, statGetter, isSpell: false));
        GameEvents.SpellHit.Add(owner, (packet, statGetter, _) => ModifyPacketByEmporium(packet, statGetter, isSpell: true));

        // 2. MonsterHitDealt: Kaleidoscope progression, Bell of the Hollow frequencies, Treads of Horizon freeze accumulation, Vessel of the Nameless trigger
        GameEvents.MonsterHitDealt.Add(owner, hit =>
        {
            if (_reentryGuard) return;
            var player = hit.Player;
            string charName = Program.CharacterName(player);
            if (string.IsNullOrEmpty(charName)) return;

            if (HasEquippedEmporium(player, Uniques.KaleidoscopeFirstLight) && hit.DirectPlayerHit)
            {
                int kPct = Math.Max(1, GetEquippedEmporiumModValue(player, Uniques.KaleidoscopeFirstLight, "LocalExileEmporium_KaleidoscopeRotate", 40));
                var cur = KaleidoscopeState.GetOrAdd(charName, _ => (0, 0));
                int nextIdx = (cur.ElemIndex + 1) % 5;
                int bonusDmg = (int)Math.Round(cur.PrevAvgDamage * (kPct / 100.0));
                KaleidoscopeState[charName] = (nextIdx, hit.Damage);
                if (bonusDmg > 0 && hit.TargetId != 0 && !hit.Target.Dead)
                {
                    string ao = cur.ElemIndex switch
                    {
                        1 => "Metadata/Effects/Spells/conduit_sigil/lightning/impact.ao",
                        2 => "Metadata/Effects/Spells/icenova_02/ice_nova.ao",
                        3 => "Metadata/Effects/Spells/fireball/explode_new2.ao",
                        4 => "Metadata/Effects/Spells/contagion/contagion_main.ao",
                        _ => "Metadata/Effects/Spells/black_hole/void_shockwave.ao",
                    };
                    _ = FireDirectBonusHitAsync(player, hit.TargetId, hit.Target, bonusDmg, "Kaleidoscope of the First Light", ao, hit.Now);
                }
            }

            if (HasEquippedEmporium(player, Uniques.ChronophagesMaw) && hit.DirectPlayerHit && hit.TargetId != 0 && !hit.Target.Dead)
            {
                int bonusPct = ChronophageNextSlotBonusPct.GetValueOrDefault(charName, 0);
                if (bonusPct > 0 && hit.Damage > 0)
                {
                    int extra = (int)Math.Round(hit.Damage * (bonusPct / 100.0));
                    if (extra > 0)
                        _ = FireDirectBonusHitAsync(player, hit.TargetId, hit.Target, extra, "The Chronophage's Maw", "Metadata/Effects/Spells/circle_of_power/circle_of_power.ao", hit.Now);
                }
            }

            if (HasEquippedEmporium(player, Uniques.BellHollow) && hit.TargetId != 0)
            {
                var st = BellTargets.GetOrAdd((player.InstanceNumber, hit.TargetId), _ => new BellTargetState());
                st.Frequencies++;
                st.AddDamage(hit.Now, hit.Damage);
            }

            if (HasEquippedEmporium(player, Uniques.TreadsHorizon) && hit.TargetId != 0 && hit.Damage > 0)
            {
                if (HorizonStates.TryGetValue(charName, out var hs) && hs.FrozenDamage.ContainsKey(hit.TargetId))
                {
                    hs.FrozenDamage.AddOrUpdate(hit.TargetId, hit.Damage, (_, prev) => Math.Min(int.MaxValue / 2, prev + hit.Damage));
                }
            }

            if (HasEquippedEmporium(player, Uniques.SundererAtlas) && hit.DirectPlayerHit && hit.Damage > 0)
            {
                var sState = SundererStates.GetOrAdd(charName, _ => new SundererState());
                sState.StoredStrikeDamage = Math.Max(sState.StoredStrikeDamage, hit.Damage);
                if (!sState.Replaying && sState.Rifts.Count == 0 && sState.LastSkillId != 0 && !string.IsNullOrEmpty(sState.LastEffectId))
                {
                    var mPos = hit.Target.Walk.Position(hit.Now);
                    _ = CarveSundererRiftAsync(player, charName, mPos, hit.Now, sState.LastSkillId, sState.LastEffectId);
                }
            }

            if (HasEquippedEmporium(player, Uniques.WeaversLoom) && hit.DirectPlayerHit && hit.TargetId != 0
                && !hit.Target.Dead && hit.Target.Hostile)
            {
                _ = TetherWeaversLoomTargetAsync(player, charName, hit.TargetId, hit.Target, hit.Now);
            }
        });

        // 3. The Vessel of Woe: DoT Torment accumulation & 4m chain-reacting implosion
        GameEvents.MonsterDamageOverTime.Add(owner, tick =>
        {
            if (_reentryGuard) return;
            var player = tick.Player;
            if (!HasEquippedEmporium(player, Uniques.VesselWoe)) return;
            if (tick.Target.Dead || tick.TargetId == 0 || tick.Damage <= 0) return;

            var key = (player.InstanceNumber, tick.TargetId);
            int totalTorment = TormentStore.AddOrUpdate(key, tick.Damage, (_, prev) => Math.Min(int.MaxValue / 2, prev + tick.Damage));

            // Keep target at 1 life while building torment unless torment exceeds remaining life!
            if (totalTorment >= tick.Target.Life && tick.Target.Life > 0)
            {
                int woePct = Math.Max(1, GetEquippedEmporiumModValue(player, Uniques.VesselWoe, "LocalExileEmporium_VesselWoeTorment", 100));
                int excess = (int)Math.Round((totalTorment - (int)tick.Target.Life) * (woePct / 100.0));
                TormentStore.TryRemove(key, out _);
                _ = TriggerVesselOfWoeImplosionAsync(player, tick.TargetId, tick.Target, excess, tick.Now);
            }
        });

        // 4. Mirror of the Unmade (Block reflect 1+rolled% damage) & Censer of the Apostate hit tracking
        GameEvents.MonsterHitTaken.Add(owner, hit =>
        {
            var player = hit.Player;
            string charName = Program.CharacterName(player);
            if (!string.IsNullOrEmpty(charName) && ApostateWards.TryGetValue(charName, out var w))
                ApostateWards[charName] = (w.Ward, w.MaxWard, hit.Now, w.BoonRows);

            if (hit.Blocked && HasEquippedEmporium(player, Uniques.MirrorUnmade) && hit.Attacker is { Dead: false } atk && hit.AttackerId != 0)
            {
                int reflectPct = Math.Max(10, GetEquippedEmporiumModValue(player, Uniques.MirrorUnmade, "LocalExileEmporium_MirrorUnmadeReflect", 300));
                double reflectMult = 1.0 + reflectPct / 100.0;
                int rawIncoming = (int)Math.Max(100, Math.Round(hit.Incoming.AverageTotal));
                int counterDamage = (int)Math.Min(int.MaxValue / 2, Math.Round(rawIncoming * reflectMult));
                _ = FireMirrorCounterAsync(player, hit.AttackerId, atk, counterDamage, hit.Now);
            }
        });

        // 5. The Undertaker's Abacus + Censer of the Apostate Divine Ward: Intercept incoming player damage!
        GameEvents.IncomingDamage.Add(owner, (player, dmg) =>
        {
            if (dmg <= 0) return dmg;
            string charName = Program.CharacterName(player);

            // Censer of the Apostate Divine Ward in Maps / Pinnacles
            if (!string.IsNullOrEmpty(charName) && IsMapOrStrandArea(player) && HasEmporiumItem(player, Uniques.CenserApostate, out _))
            {
                if (ApostateWards.TryGetValue(charName, out var wardState) && wardState.Ward > 0)
                {
                    double absorbed = Math.Min(dmg, wardState.Ward);
                    ApostateWards[charName] = (wardState.Ward - absorbed, wardState.MaxWard, Game.AreaTime(player), wardState.BoonRows);
                    dmg -= (int)Math.Floor(absorbed);
                    if (dmg <= 0) return 0;
                }
            }

            // Undertaker's Abacus: spend Gold OR inventory (0,0) currency stack as ablative life pool
            if (HasEquippedEmporium(player, Uniques.UndertakersAbacus) && !string.IsNullOrEmpty(charName))
            {
                bool useGold = AbacusUseGoldMode.GetValueOrDefault(charName, true);
                if (useGold)
                {
                    var stash = Game.StashOf(player);
                    long cost = Math.Max(1, dmg);
                    if (stash.Gold >= cost && stash.TrySpendGold(cost) is not null)
                        return 0;
                    if (stash.Gold > 0)
                    {
                        uint partial = stash.Gold;
                        stash.TrySpendGold(partial);
                        return Math.Max(0, dmg - (int)partial);
                    }
                }
                else
                {
                    var inv = Game.ItemsOf(player);
                    var topLeft = inv.Items(PlayerInventories.MainInventory).FirstOrDefault(i => i.X == 0 && i.Y == 0);
                    if (topLeft is not null)
                    {
                        long stacksBurned = Math.Max(1, dmg / 500);
                        if (topLeft.Item.StackSize > stacksBurned)
                        {
                            var updated = topLeft.Item with { StackSize = (ushort)(topLeft.Item.StackSize - stacksBurned) };
                            inv.Remove(PlayerInventories.MainInventory, topLeft.Id);
                            var placed = inv.Add(PlayerInventories.MainInventory, topLeft.X, topLeft.Y, updated);
                            _ = Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory), inv.NextRevision(PlayerInventories.MainInventory), [topLeft.Id], [placed]), "abacus: spend currency stack");
                            return 0;
                        }
                        else
                        {
                            inv.Remove(PlayerInventories.MainInventory, topLeft.Id);
                            _ = Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory), inv.NextRevision(PlayerInventories.MainInventory), [topLeft.Id], []), "abacus: exhaust currency stack");
                            return Math.Max(0, dmg / 2);
                        }
                    }
                }
            }

            return dmg;
        });

        // 6. Chronophage's Maw (slot lock + damage prep), Bell of the Hollow (Warcry shatter), Weaver's Loom (Movement Skill snap), Vessel of the Nameless trigger
        GameEvents.SkillCastAt.Add(owner, (player, effectId, skillId, aim, commit) =>
        {
            string charName = Program.CharacterName(player);
            if (string.IsNullOrEmpty(charName)) return null;

            // Chronophage's Maw: skillbar slots 1-5 gain +25% More per left slot, lock slots to right for 3s
            if (HasEquippedEmporium(player, Uniques.ChronophagesMaw))
            {
                int slotIdx = FindSkillBarSlotIndex(player, effectId, skillId);
                if (slotIdx >= 0 && slotIdx < 5)
                {
                    if (ChronophageLocks.TryGetValue(charName, out var lck) && DateTime.UtcNow < lck.UntilUtc && slotIdx > lck.LockedRightOfSlot)
                    {
                        Tell(player, $"The Chronophage's Maw: Slot {slotIdx + 1} is locked for {(lck.UntilUtc - DateTime.UtcNow).TotalSeconds:0.1}s!");
                        return false;
                    }
                    ChronophageLocks[charName] = (slotIdx, DateTime.UtcNow.AddSeconds(3.0));
                    int perSlotPct = Math.Max(1, GetEquippedEmporiumModValue(player, Uniques.ChronophagesMaw, "LocalExileEmporium_ChronophageMaw", 25));
                    ChronophageNextSlotBonusPct[charName] = slotIdx * perSlotPct;
                }
            }

            // Bell of the Hollow: Warcry shatters all Resonant Frequencies (>=10 stacks)
            if (HasEquippedEmporium(player, Uniques.BellHollow) && effectId is not null && effectId.Contains("Warcry", StringComparison.OrdinalIgnoreCase))
            {
                _ = TriggerBellWarcryShatterAsync(player, Game.AreaTime(player));
            }

            // Sunderer of the Atlas: any non-channelling melee skill carves a persistent visible Void Rift
            if (HasEquippedEmporium(player, Uniques.SundererAtlas) && !string.IsNullOrEmpty(effectId) && !_reentryGuard)
            {
                var sState = SundererStates.GetOrAdd(charName, _ => new SundererState());
                if (!sState.Replaying)
                {
                    var skills = Game.SkillsFor(player);
                    int sRow = skills.EffectRow(effectId);
                    if (IsSundererMeleeSkill(skills, sRow, effectId))
                    {
                        sState.LastSkillId = skillId;
                        sState.LastEffectId = effectId;
                        _ = CarveSundererRiftAsync(player, charName, aim, Game.AreaTime(player), skillId, effectId);
                    }
                }
            }

            // The Weaver's Loom: Movement skill snaps all Aether Threads
            if (HasEquippedEmporium(player, Uniques.WeaversLoom) && IsMovementSkill(player, effectId))
            {
                _ = TriggerWeaversLoomSnapAsync(player, aim, Game.AreaTime(player));
            }

            // Vessel of the Nameless: while flask buff is active, trigger captured archetype ability on attack/cast
            if (VesselNamelessActiveUntil.TryGetValue(charName, out var activeUntil) && DateTime.UtcNow < activeUntil
                && CapturedSouls.TryGetValue(charName, out var soul))
            {
                var nowUtc = DateTime.UtcNow;
                if (!VesselTriggerCd.TryGetValue(charName, out var cd) || nowUtc >= cd)
                {
                    VesselTriggerCd[charName] = nowUtc.AddMilliseconds(450);
                    _ = TriggerNamelessSoulAbilityAsync(player, soul, aim);
                }
            }

            return null;
        });

        // 7. Vessel of the Nameless flask use: capture & cull nearest Rare/Unique < 10% Life near cursor
        GameEvents.ItemUse.Add(owner, async (player, row, entry, baseType) =>
        {
            if (EmporiumNameOf(entry.Item) != Uniques.VesselNameless) return false;
            string charName = Program.CharacterName(player);
            if (string.IsNullOrEmpty(charName)) return false;

            VesselNamelessActiveUntil[charName] = DateTime.UtcNow.AddSeconds(6.0);
            double now = Game.AreaTime(player);
            var pPos = player.Walk.Position(now);

            double captureFrac = Math.Clamp(GetEquippedEmporiumModValue(player, Uniques.VesselNameless, "LocalExileEmporium_VesselNamelessCapture", 10) / 100.0, 0.01, 0.50);
            var target = player.Area.Monsters
                .Where(kv => kv.Value.Hostile && !kv.Value.Dead && kv.Value.Rarity is MonsterRarity.Rare or MonsterRarity.Unique)
                .Select(kv => (Id: kv.Key, Mon: kv.Value, Pos: kv.Value.Walk.Position(now)))
                .Where(x => x.Mon.MaxLife > 0 && x.Mon.Life <= Math.Max(1, x.Mon.MaxLife * captureFrac))
                .OrderBy(x => (x.Pos.X - pPos.X) * (x.Pos.X - pPos.X) + (x.Pos.Y - pPos.Y) * (x.Pos.Y - pPos.Y))
                .FirstOrDefault();

            if (target.Mon is not null)
            {
                string arch = DetectMonsterArchetype(target.Mon);
                string monName = target.Mon.Variety?.Name ?? "Unknown";
                var captured = new CapturedMonsterSoul(
                    monName,
                    arch,
                    [(Stat.AttackSpeedPlusPct, 30), (Stat.CastSpeedPlusPct, 30), (Stat.MovementVelocityPlusPct, 25), (Stat.DamagePlusPctFinalForMinion, 20)],
                    $"Captured {monName} [{arch}]");
                CapturedSouls[charName] = captured;
                await Game.HitMonster(player, target.Id, target.Mon, (int)target.Mon.Life + 1000, by: "Vessel of the Nameless", log: false);
                Tell(player, $"Vessel of the Nameless captured '{monName}' ({arch} Signature Ability)!");
            }
            return false; // Let normal flask charge consumption proceed
        });

        // 8. Treads of the Horizon movement speed scaling + Spatial Rifts / Spindle of Fate / Sunderer of the Atlas / Apostate Ward ticks
        // Note: Lockstep client speed comes from 0x01b3 MovementVelocityPlusPct (pushed via EmporiumStats + MarkPlayerStats + ApplyMovementSpeed).
        GameEvents.MovementSpeed.Add(owner, (player, entity, baseSpeed) => baseSpeed);

        GameEvents.AreaTick.Add(owner, GameEvents.Always(async (player, dt) =>
        {
            string charName = Program.CharacterName(player);
            if (string.IsNullOrEmpty(charName) || player.PlayerLife == 0) return;
            double now = Game.AreaTime(player);
            var pos = player.Walk.Position(now);

            // Spindle of Fate: draw glowing red thread & close loop detonation
            if (HasEquippedEmporium(player, Uniques.SpindleFate))
            {
                await TickSpindleAsync(player, charName, pos, now);
            }
            else if (SpindleTrails.TryRemove(charName, out var oldSpindle))
            {
                await ClearSpindleTrailAsync(player, oldSpindle, sendRemovals: oldSpindle.InstanceNumber == player.InstanceNumber);
            }

            // Treads of the Horizon: cursor-distance MS scaling + Spatial Rift freeze above >300% speed & simultaneous detonation on stop
            if (HasEquippedEmporium(player, Uniques.TreadsHorizon))
            {
                await TickHorizonAsync(player, charName, pos, now);
            }
            else if (HorizonCursorSpeedBonusPct.TryRemove(charName, out int prevMs) && prevMs != 0)
            {
                if (HorizonStates.TryGetValue(charName, out var hs)) hs.LastSpeedBucket = 0;
                player.Pools = Game.PoolsFor(player, player.Pools.Level);
                player.ApplyMovementSpeed();
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            }

            // Sunderer of the Atlas: stepping through a rift teleports across it & replays stored strikes across touching monsters
            if (HasEquippedEmporium(player, Uniques.SundererAtlas))
            {
                await TickSundererAsync(player, charName, pos, now);
            }
            else if (SundererStates.TryRemove(charName, out var oldSunderer))
            {
                await ClearSundererRiftsAsync(player, oldSunderer, sendRemovals: oldSunderer.InstanceNumber == player.InstanceNumber);
            }

            // The Weaver's Loom: expire or unequip cleanup for active SoulLinkBeam tethers
            await TickWeaversLoomAsync(player, charName, now);

            // Censer of the Apostate: recharge Divine Ward in maps/pinnacles (20%/s if not hit for 4s)
            if (IsMapOrStrandArea(player) && HasEmporiumItem(player, Uniques.CenserApostate, out _))
            {
                TickApostateWard(player, charName, dt, now);
            }
        }));

        GameEvents.PlayerLeaving.Add(owner, (player, _) =>
        {
            string charName = Program.CharacterName(player);
            if (!string.IsNullOrEmpty(charName))
            {
                LoomStates.TryRemove(charName, out LoomState? _);
                SpindleTrails.TryRemove(charName, out SpindleState? _);
                SundererStates.TryRemove(charName, out SundererState? _);
            }
            return Task.CompletedTask;
        });
    }

    static DamagePacket ModifyPacketByEmporium(DamagePacket packet, Func<uint, int> statGetter, bool isSpell)
    {
        // Note: Kaleidoscope, Chronophage, Pariah, Leviathan can also inject via Stat.ActiveSkillDamagePlusPctFinal or direct scaling here if Player context available
        return packet;
    }

    static async Task FireDirectBonusHitAsync(Player player, uint targetId, SpawnedMonster target, int damage, string by, string ao, double now)
    {
        try
        {
            _reentryGuard = true;
            await Game.PlayEffect(player, ao, target.Walk.Position(now), 0.45, 0.7f);
            await Game.HitMonster(player, targetId, target, damage, by: by, log: false);
        }
        finally { _reentryGuard = false; }
    }

    static async Task FireMirrorCounterAsync(Player player, uint attackerId, SpawnedMonster attacker, int damage, double now)
    {
        try
        {
            _reentryGuard = true;
            var pos = attacker.Walk.Position(now);
            await Game.PlayEffect(player, "Metadata/Effects/Spells/lightning_explode_02/lightning_explode.ao", pos, 0.8);
            await Game.HitMonster(player, attackerId, attacker, damage, by: "Mirror of the Unmade", log: false);
        }
        finally { _reentryGuard = false; }
    }

    static async Task TriggerVesselOfWoeImplosionAsync(Player player, uint deadId, SpawnedMonster source, int excessTorment, double now)
    {
        try
        {
            _reentryGuard = true;
            var origin = source.Walk.Position(now);
            await Game.PlayEffect(player, "Metadata/Effects/Spells/chaos_explode/chaos_explode.ao", origin, 0.9);
            await Game.HitMonster(player, deadId, source, (int)source.Life + 5000, by: "Vessel of Woe", log: false);

            if (excessTorment > 0)
            {
                foreach (var (mid, m) in player.Area.Monsters.ToArray())
                {
                    if (mid == deadId || m.Dead || !m.Hostile) continue;
                    var mp = m.Walk.Position(now);
                    int dx = mp.X - origin.X, dy = mp.Y - origin.Y;
                    if (dx * dx + dy * dy <= 40 * 40) // 4 meters = 40 PoE cells
                    {
                        TormentStore.AddOrUpdate((player.InstanceNumber, mid), excessTorment, (_, prev) => Math.Min(int.MaxValue / 2, prev + excessTorment));
                    }
                }
            }
        }
        finally { _reentryGuard = false; }
    }

    static async Task TriggerBellWarcryShatterAsync(Player player, double now)
    {
        try
        {
            _reentryGuard = true;
            var pPos = player.Walk.Position(now);
            int shattered = 0;
            foreach (var (mid, m) in player.Area.Monsters.ToArray())
            {
                if (!m.Hostile || m.Dead) continue;
                var mp = m.Walk.Position(now);
                if ((mp.X - pPos.X) * (mp.X - pPos.X) + (mp.Y - pPos.Y) * (mp.Y - pPos.Y) > 65 * 65) continue;

                var key = (player.InstanceNumber, mid);
                if (BellTargets.TryGetValue(key, out var st) && st.Frequencies >= 10)
                {
                    int shatterPct = Math.Max(10, GetEquippedEmporiumModValue(player, Uniques.BellHollow, "LocalExileEmporium_BellHollowShatter", 100));
                    int burst = (int)Math.Round(st.SumLast4s(now) * (shatterPct / 100.0));
                    st.Frequencies = 0;
                    if (burst > 0)
                    {
                        shattered++;
                        await Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_shockwave.ao", mp, 0.9);
                        await Game.HitMonster(player, mid, m, burst, by: "Bell of the Hollow", log: false);
                    }
                }
            }
            if (shattered > 0)
                Tell(player, $"Bell of the Hollow shattered Resonant Frequencies on {shattered} enemy(ies)!");
        }
        finally { _reentryGuard = false; }
    }

    static async Task TetherWeaversLoomTargetAsync(Player player, string charName, uint targetId, SpawnedMonster target, double now)
    {
        if (player.Closed || player.LeavingArea || target.Dead || Game.InTown(player)) return;
        var loom = LoomStates.GetOrAdd(charName, _ => new LoomState());
        if (loom.InstanceNumber != player.InstanceNumber)
        {
            loom.Tethers.Clear();
            loom.InstanceNumber = player.InstanceNumber;
        }

        if (loom.Tethers.TryGetValue(targetId, out var existing))
        {
            existing.Until = now + 4.0;
            return;
        }

        var entry = new LoomTether { Until = now + 4.0, BeamId = 0 };
        if (!loom.Tethers.TryAdd(targetId, entry))
        {
            if (loom.Tethers.TryGetValue(targetId, out var raced))
                raced.Until = now + 4.0;
            return;
        }

        if (loom.Tethers.Values.Count(t => t.BeamId != 0) >= 24) return;
        if (player.Closed || player.LeavingArea || target.Dead) return;

        uint beamId = player.TakeObjectId();
        entry.BeamId = beamId;
        var pPos = player.Walk.Position(now);
        var mPos = target.Walk.Position(now);
        var beam = new BeamEffectObject(
            pPos.X,
            pPos.Y,
            player.Id,
            mPos.X * BeamEffectObject.WorldPerCell,
            mPos.Y * BeamEffectObject.WorldPerCell,
            targetId,
            ResolveSoulLinkBeamRow(),
            StartBone: "<root>");
        byte[] create = InstanceEntities.CreateObject(
            beamId,
            InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
            beam.Blob());

        try
        {
            bool created = await Game.SendWorldCreate(
                player,
                beamId,
                () => create,
                "Weaver's Loom link tether",
                wake: true,
                awaitBirth: false);
            if (!created) entry.BeamId = 0;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            entry.BeamId = 0;
        }
    }

    static async Task TickWeaversLoomAsync(Player player, string charName, double now)
    {
        if (!LoomStates.TryGetValue(charName, out var loom) || loom.Tethers.IsEmpty) return;
        if (loom.InstanceNumber != player.InstanceNumber || Game.InTown(player))
        {
            loom.Tethers.Clear();
            return;
        }

        if (!HasEquippedEmporium(player, Uniques.WeaversLoom))
        {
            foreach (var (mid, _) in loom.Tethers.ToArray())
            {
                if (loom.Tethers.TryRemove(mid, out var removed) && removed.BeamId != 0)
                    await RemoveLoomBeamAsync(player, removed.BeamId);
            }
            return;
        }

        foreach (var (mid, entry) in loom.Tethers.ToArray())
        {
            if (now < entry.Until && player.Area.Monsters.TryGetValue(mid, out var m) && !m.Dead && m.Life > 0)
                continue;
            if (loom.Tethers.TryRemove(mid, out var removed) && removed.BeamId != 0)
                await RemoveLoomBeamAsync(player, removed.BeamId);
        }
    }

    static async Task RemoveLoomBeamAsync(Player player, uint beamId)
    {
        if (beamId == 0 || player.Closed || player.LeavingArea) return;
        try
        {
            await Game.SendWorldRemoval(player, beamId, "Weaver's Loom tether removed");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    static (int X, int Y)? FindWalkableCellNear(Player player, (int X, int Y) center, int size, int maxRadius)
    {
        if (player.Layout.WalkableFor(center.X, center.Y, size) && !player.Barrier.Contains(center))
            return center;

        for (int r = 1; r <= maxRadius; r++)
        {
            int steps = Math.Max(8, r * 6);
            for (int k = 0; k < steps; k++)
            {
                double ang = (Math.PI * 2.0 * k) / steps;
                var cell = (X: center.X + (int)Math.Round(Math.Cos(ang) * r), Y: center.Y + (int)Math.Round(Math.Sin(ang) * r));
                if (player.Layout.WalkableFor(cell.X, cell.Y, size) && !player.Barrier.Contains(cell))
                    return cell;
            }
        }
        return null;
    }

    static (int X, int Y) PickClusterCell(Player player, (int X, int Y) anchor, int index, int count, int size)
    {
        if (index == 0 && player.Layout.WalkableFor(anchor.X, anchor.Y, size) && !player.Barrier.Contains(anchor))
            return anchor;

        int ringSlots = Math.Max(4, count);
        int[] radii = [2, 4, 6];
        foreach (int rad in radii)
        {
            for (int attempt = 0; attempt < ringSlots; attempt++)
            {
                double ang = (Math.PI * 2.0 * ((index + attempt) % ringSlots)) / ringSlots;
                var cell = (X: anchor.X + (int)Math.Round(Math.Cos(ang) * rad), Y: anchor.Y + (int)Math.Round(Math.Sin(ang) * rad));
                if (player.Layout.WalkableFor(cell.X, cell.Y, size) && !player.Barrier.Contains(cell))
                    return cell;
            }
        }

        return FindWalkableCellNear(player, anchor, size, maxRadius: 8) ?? anchor;
    }

    static async Task TriggerWeaversLoomSnapAsync(Player player, (int X, int Y) aim, double now)
    {
        string charName = Program.CharacterName(player);
        if (!LoomStates.TryGetValue(charName, out var loom)) return;

        var drained = loom.Tethers.ToArray();
        loom.Tethers.Clear();
        if (drained.Length == 0) return;

        foreach (var (_, tether) in drained)
        {
            if (tether.BeamId != 0)
                await RemoveLoomBeamAsync(player, tether.BeamId);
        }

        var targets = new List<(uint Id, SpawnedMonster Monster, (int X, int Y) Pos)>();
        foreach (var (mid, tether) in drained)
        {
            if (tether.Until <= now) continue;
            if (player.Area.Monsters.TryGetValue(mid, out var m) && m.Hostile && !m.Dead && m.Life > 0)
                targets.Add((mid, m, m.Walk.Position(now)));
        }
        if (targets.Count == 0) return;

        (int X, int Y) anchor;
        if (targets.Count >= 2)
        {
            long sumX = 0, sumY = 0;
            foreach (var t in targets)
            {
                sumX += t.Pos.X;
                sumY += t.Pos.Y;
            }
            var centroid = (X: (int)Math.Round((double)sumX / targets.Count), Y: (int)Math.Round((double)sumY / targets.Count));
            anchor = FindWalkableCellNear(player, centroid, size: 1, maxRadius: 24) ?? targets[0].Pos;
        }
        else
        {
            var pPos = player.Walk.Position(now);
            var mPos = targets[0].Pos;
            double dx = mPos.X - pPos.X;
            double dy = mPos.Y - pPos.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            (int X, int Y) pullPt;
            if (dist <= 6.0)
            {
                pullPt = mPos;
            }
            else
            {
                double pullDist = Math.Min(25.0, Math.Max(0.0, dist * 0.5));
                double targetDist = Math.Max(6.0, dist - pullDist);
                double scale = targetDist / dist;
                pullPt = (X: pPos.X + (int)Math.Round(dx * scale), Y: pPos.Y + (int)Math.Round(dy * scale));
            }
            anchor = FindWalkableCellNear(player, pullPt, size: 1, maxRadius: 16) ?? targets[0].Pos;
        }

        int loomPct = Math.Max(1, GetEquippedEmporiumModValue(player, Uniques.WeaversLoom, "LocalExileEmporium_WeaversLoom", 80));
        int dmg = (int)Math.Round(Math.Max(500, player.Pools.Level * 220) * (1.0 + targets.Count * (loomPct / 100.0)));
        try
        {
            _reentryGuard = true;
            for (int i = 0; i < targets.Count; i++)
            {
                var (mid, m, _) = targets[i];
                if (m.Dead || m.Life == 0) continue;

                bool movable = !(m.Variety is { MovementSpeed: 0 } or { Immobile: true } || m.StageRunning || m.Scripted);
                if (movable)
                {
                    int size = Math.Max(0, (m.Variety?.ObjectSize ?? 1) - 1);
                    var dest = PickClusterCell(player, anchor, i, targets.Count, size);
                    lock (player.Area.Monsters)
                    {
                        Game.KnockbackCommitLocked(m, dest, now);
                        m.KnockbackPending = null;
                        player.Area.Grid.Set(new(mid), dest, m.StopRange);
                    }
                    try
                    {
                        await Game.SendWorldRecord(
                            player,
                            mid,
                            InstanceProtocol.Teleport(mid, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                            "Weaver's Loom pull");
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                    {
                    }
                }
            }

            await Game.PlayEffect(player, "Metadata/Effects/Spells/conduit_sigil/lightning/impact.ao", anchor, 0.75, 1.35f);

            foreach (var (mid, m, _) in targets)
            {
                if (!m.Dead && m.Life > 0)
                    await Game.HitMonster(player, mid, m, dmg, by: "Weaver's Loom", log: false);
            }
        }
        finally { _reentryGuard = false; }
    }

    static async Task RemoveSpindleNodeEntityAsync(Player player, uint entityId)
    {
        if (entityId == 0 || player.Closed || player.LeavingArea) return;
        try
        {
            await Game.SendWorldRemoval(player, entityId, "Spindle of Fate thread cleared");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    static async Task ClearSpindleTrailAsync(Player player, SpindleState st, bool sendRemovals)
    {
        if (st.Nodes.Count == 0)
        {
            st.HasLastPos = false;
            return;
        }

        var snapshot = st.Nodes.ToArray();
        st.Nodes.Clear();
        st.HasLastPos = false;

        if (!sendRemovals || player.Closed || player.LeavingArea) return;

        foreach (var n in snapshot)
        {
            if (n.BeamId != 0)
                await RemoveSpindleNodeEntityAsync(player, n.BeamId);
        }
        foreach (var n in snapshot)
        {
            if (n.AnchorId != 0)
                await RemoveSpindleNodeEntityAsync(player, n.AnchorId);
        }
    }

    static async Task<SpindleNode> SpawnSpindleNodeAsync(Player player, int x, int y, SpindleNode? prev, double now)
    {
        if (player.Closed || player.LeavingArea)
            return new SpindleNode(now, x, y, 0, 0);

        uint anchorId = player.TakeObjectId();
        var anchorObj = new EffectObject(x, y, "Metadata/Effects/Spells/monsters_effects/League_Sanctum/hazards/firebeam_end.ao")
        {
            Awake = true,
            Scale = 0.14f,
        };
        byte[] anchorCreate = InstanceEntities.CreateObject(
            anchorId,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            anchorObj.Blob());

        bool anchorCreated = false;
        try
        {
            anchorCreated = await Game.SendWorldCreate(
                player,
                anchorId,
                () => anchorCreate,
                "Spindle of Fate anchor",
                wake: false,
                awaitBirth: false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }

        if (!anchorCreated)
            return new SpindleNode(now, x, y, 0, 0);

        uint beamId = 0;
        if (prev is { AnchorId: not 0 })
        {
            uint candidateBeamId = player.TakeObjectId();
            var beam = new BeamEffectObject(
                prev.X,
                prev.Y,
                prev.AnchorId,
                x * BeamEffectObject.WorldPerCell,
                y * BeamEffectObject.WorldPerCell,
                anchorId,
                ResolveSpindleRedBeamRow());
            byte[] beamCreate = InstanceEntities.CreateObject(
                candidateBeamId,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
                beam.Blob());

            try
            {
                if (await Game.SendWorldCreate(
                    player,
                    candidateBeamId,
                    () => beamCreate,
                    "Spindle of Fate red thread",
                    wake: true,
                    awaitBirth: false))
                {
                    beamId = candidateBeamId;
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }

        return new SpindleNode(now, x, y, anchorId, beamId);
    }

    static async Task TickSpindleAsync(Player player, string charName, (int X, int Y) pos, double now)
    {
        var st = SpindleTrails.GetOrAdd(charName, _ => new SpindleState());
        if (st.Busy) return;
        st.Busy = true;
        try
        {
            if (st.InstanceNumber != player.InstanceNumber)
            {
                st.Nodes.Clear();
                st.HasLastPos = false;
                st.InstanceNumber = player.InstanceNumber;
            }

            if (Game.InTown(player))
            {
                if (st.Nodes.Count > 0)
                    await ClearSpindleTrailAsync(player, st, sendRemovals: true);
                return;
            }

            // Expire thread segments older than rolled duration even while standing still
            double trailSec = Math.Clamp(GetEquippedEmporiumModValue(player, Uniques.SpindleFate, "LocalExileEmporium_SpindleFateTrail", 6), 1.0, 30.0);
            while (st.Nodes.Count > 0 && (now < st.Nodes[0].At || now - st.Nodes[0].At > trailSec))
            {
                var oldest = st.Nodes[0];
                st.Nodes.RemoveAt(0);
                if (oldest.BeamId != 0)
                    await RemoveSpindleNodeEntityAsync(player, oldest.BeamId);
                if (oldest.AnchorId != 0)
                    await RemoveSpindleNodeEntityAsync(player, oldest.AnchorId);
                if (st.Nodes.Count > 0 && st.Nodes[0].BeamId != 0)
                {
                    await RemoveSpindleNodeEntityAsync(player, st.Nodes[0].BeamId);
                    st.Nodes[0].BeamId = 0;
                }
            }

            if (!st.HasLastPos || DistSq(st.LastPos.X, st.LastPos.Y, pos.X, pos.Y) > 250 * 250)
            {
                if (st.Nodes.Count > 0)
                    await ClearSpindleTrailAsync(player, st, sendRemovals: true);
                st.LastPos = pos;
                st.HasLastPos = true;
                st.Nodes.Add(await SpawnSpindleNodeAsync(player, pos.X, pos.Y, null, now));
                return;
            }

            int moveSq = DistSq(st.LastPos.X, st.LastPos.Y, pos.X, pos.Y);
            if (moveSq < 10 * 10)
                return;

            if (st.Nodes.Count == 0)
                st.Nodes.Add(await SpawnSpindleNodeAsync(player, st.LastPos.X, st.LastPos.Y, null, now));

            var prevPos = (st.Nodes[^1].X, st.Nodes[^1].Y);

            // True closed-loop detection: require >= 6 waypoints (~60+ cells) and enclosed real area/perimeter
            if (st.Nodes.Count >= 6 && (DateTime.UtcNow - st.LastDetonateUtc).TotalMilliseconds > 600)
            {
                int limit = st.Nodes.Count - 5;
                for (int i = 0; i <= limit; i++)
                {
                    var p0 = (st.Nodes[i].X, st.Nodes[i].Y);
                    var p1 = (st.Nodes[i + 1].X, st.Nodes[i + 1].Y);
                    bool crosses = SegmentsIntersect(p0, p1, prevPos, pos);
                    bool nearStart = DistSq(pos.X, pos.Y, p0.X, p0.Y) <= 14 * 14;
                    if (!crosses && !nearStart) continue;

                    var poly = new List<(double At, int X, int Y)>(st.Nodes.Count - i + 1);
                    for (int k = i; k < st.Nodes.Count; k++)
                        poly.Add((st.Nodes[k].At, st.Nodes[k].X, st.Nodes[k].Y));
                    poly.Add((now, pos.X, pos.Y));

                    double perim = 0;
                    double signedArea2 = 0;
                    double sumX = 0, sumY = 0;
                    for (int k = 0; k < poly.Count; k++)
                    {
                        var a = poly[k];
                        var b = poly[(k + 1) % poly.Count];
                        perim += Math.Sqrt(DistSq(a.X, a.Y, b.X, b.Y));
                        signedArea2 += (double)a.X * b.Y - (double)b.X * a.Y;
                        sumX += a.X;
                        sumY += a.Y;
                    }
                    double area = Math.Abs(signedArea2) * 0.5;
                    if (perim < 80.0 || area < 450.0) continue;

                    double effectiveRadius = Math.Sqrt(area / Math.PI);
                    double mult = Math.Clamp(1.0 + perim / 35.0 + area / 900.0, 1.5, 25.0);
                    int dmg = Math.Max(1500, (int)Math.Round((player.Pools.Level * 90 + 400) * mult));
                    int cx = (int)Math.Round(sumX / poly.Count);
                    int cy = (int)Math.Round(sumY / poly.Count);

                    st.LastDetonateUtc = DateTime.UtcNow;
                    await ClearSpindleTrailAsync(player, st, sendRemovals: true);
                    st.LastPos = pos;
                    st.HasLastPos = true;
                    await DetonateSpindleLoopAsync(player, poly, (cx, cy), perim, effectiveRadius, dmg, now);
                    return;
                }
            }

            st.LastPos = pos;
            var node = await SpawnSpindleNodeAsync(player, pos.X, pos.Y, st.Nodes[^1], now);
            st.Nodes.Add(node);

            if (st.Nodes.Count > 48)
            {
                var oldest = st.Nodes[0];
                st.Nodes.RemoveAt(0);
                if (oldest.BeamId != 0)
                    await RemoveSpindleNodeEntityAsync(player, oldest.BeamId);
                if (oldest.AnchorId != 0)
                    await RemoveSpindleNodeEntityAsync(player, oldest.AnchorId);
                if (st.Nodes.Count > 0 && st.Nodes[0].BeamId != 0)
                {
                    await RemoveSpindleNodeEntityAsync(player, st.Nodes[0].BeamId);
                    st.Nodes[0].BeamId = 0;
                }
            }
        }
        finally
        {
            st.Busy = false;
        }
    }

    static async Task DetonateSpindleLoopAsync(
        Player player,
        List<(double At, int X, int Y)> poly,
        (int X, int Y) center,
        double perim,
        double effectiveRadius,
        int damage,
        double now)
    {
        try
        {
            _reentryGuard = true;
            float centerScale = Math.Clamp((float)(effectiveRadius / 18.0), 1.0f, 3.5f);
            float secondaryScale = Math.Clamp((float)(effectiveRadius / 20.0), 0.95f, 3.0f);
            _ = Game.PlayEffect(player, "Metadata/Effects/Microtransactions/Spells/FlameBlast_celestial/celestial_flameblast_explode_large.ao", center, 1.6, centerScale);
            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/Discus_Slam/Holy_Explode.ao", center, 1.5, secondaryScale);

            int ringCount = Math.Clamp((int)(perim / 28.0), 4, 12);
            if (poly.Count > 0)
            {
                for (int i = 0; i < ringCount; i++)
                {
                    int idx = i * poly.Count / ringCount;
                    _ = Game.PlayEffect(player, "Metadata/Effects/Spells/holy_explode/holy_explode.ao", (poly[idx].X, poly[idx].Y), 1.2, 0.9f);
                }
            }

            foreach (var (mid, m) in player.Area.Monsters.ToArray())
            {
                if (!m.Hostile || m.Dead) continue;
                var mp = m.Walk.Position(now);
                if (PointInPolygon(mp, poly) || PointNearPolygonEdge(mp, poly, 10))
                    await Game.HitMonster(player, mid, m, damage, by: "Spindle of Fate", log: false);
            }
        }
        finally { _reentryGuard = false; }
    }

    static bool PointNearPolygonEdge((int X, int Y) p, List<(double At, int X, int Y)> poly, int maxDist)
    {
        if (poly.Count < 2) return false;
        double maxDistSq = (double)maxDist * maxDist;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            if (DistSqToSegment(p.X, p.Y, a.X, a.Y, b.X, b.Y) <= maxDistSq)
                return true;
        }
        return false;
    }

    static double DistSqToSegment(int px, int py, int ax, int ay, int bx, int by)
    {
        double dx = bx - ax;
        double dy = by - ay;
        double lenSq = dx * dx + dy * dy;
        if (lenSq <= 0.0001) return DistSq(px, py, ax, ay);
        double t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0.0, 1.0);
        double cx = ax + t * dx;
        double cy = ay + t * dy;
        double rx = px - cx;
        double ry = py - cy;
        return rx * rx + ry * ry;
    }

    static bool SegmentsIntersect((int X, int Y) a1, (int X, int Y) a2, (int X, int Y) b1, (int X, int Y) b2)
    {
        long d1 = Cross(b1, b2, a1);
        long d2 = Cross(b1, b2, a2);
        long d3 = Cross(a1, a2, b1);
        long d4 = Cross(a1, a2, b2);

        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0)))
            return true;

        return (d1 == 0 && OnSegment(b1, b2, a1))
            || (d2 == 0 && OnSegment(b1, b2, a2))
            || (d3 == 0 && OnSegment(a1, a2, b1))
            || (d4 == 0 && OnSegment(a1, a2, b2));

        static long Cross((int X, int Y) p, (int X, int Y) q, (int X, int Y) r) =>
            (long)(q.X - p.X) * (r.Y - p.Y) - (long)(q.Y - p.Y) * (r.X - p.X);

        static bool OnSegment((int X, int Y) p, (int X, int Y) q, (int X, int Y) r) =>
            r.X >= Math.Min(p.X, q.X) && r.X <= Math.Max(p.X, q.X)
            && r.Y >= Math.Min(p.Y, q.Y) && r.Y <= Math.Max(p.Y, q.Y);
    }

    static bool PointInPolygon((int X, int Y) p, List<(double At, int X, int Y)> poly)
    {
        if (poly.Count < 3) return false;
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var vi = poly[i];
            var vj = poly[j];
            if ((vi.Y > p.Y) != (vj.Y > p.Y))
            {
                double xIntersect = vi.X + (double)(p.Y - vi.Y) * (vj.X - vi.X) / (vj.Y - vi.Y);
                if (p.X < xIntersect)
                    inside = !inside;
            }
        }
        return inside;
    }

    static async Task TickHorizonAsync(Player player, string charName, (int X, int Y) pos, double now)
    {
        var hs = HorizonStates.GetOrAdd(charName, _ => new HorizonState { LastPos = pos, LastAt = now });
        double dt = Math.Max(0.01, now - hs.LastAt);
        double stepDist = Math.Sqrt(DistSq(hs.LastPos.X, hs.LastPos.Y, pos.X, pos.Y));
        double speed = stepDist / dt;
        hs.LastPos = pos;
        hs.LastAt = now;
        hs.Rifts.RemoveAll(r => r.Until <= now);

        bool isMoving = player.Walk.Moving(now);
        var dest = player.Walk.Destination;
        double cursorDist = isMoving ? Math.Sqrt(DistSq(pos.X, pos.Y, dest.X, dest.Y)) : 0.0;
        int targetBonus = isMoving ? (int)Math.Clamp(Math.Round(cursorDist * 3.5), 15, 360) : 0;
        int bucket = targetBonus == 0 ? 0 : ((targetBonus + 7) / 15) * 15;
        if (bucket != hs.LastSpeedBucket && (bucket == 0 || (DateTime.UtcNow - hs.LastSpeedPushUtc).TotalMilliseconds >= 80))
        {
            hs.LastSpeedBucket = bucket;
            hs.LastSpeedPushUtc = DateTime.UtcNow;
            HorizonCursorSpeedBonusPct[charName] = bucket;
            player.Pools = Game.PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        }

        int speedThreshPct = Math.Clamp(GetEquippedEmporiumModValue(player, Uniques.TreadsHorizon, "LocalExileEmporium_TreadsHorizonSpeed", 300), 100, 600);
        int extraVelPct = speedThreshPct - 100;
        bool movingFast = isMoving && (player.Pools.MovementVelocityPct >= extraVelPct || speed >= 45.0);
        if (movingFast)
        {
            hs.WasMovingFast = true;
            if (now >= hs.NextRiftFxAt)
            {
                hs.NextRiftFxAt = now + 0.15;
                hs.Rifts.Add((now + 4.0, pos.X, pos.Y));
                _ = Game.PlayEffect(player, "Metadata/Effects/Spells/conduit_sigil/cold/recall_circle.ao", pos, 1.5, 0.8f);
            }
            // Freeze monsters inside Spatial Rifts
            foreach (var (mid, m) in player.Area.Monsters)
            {
                if (!m.Hostile || m.Dead) continue;
                var mp = m.Walk.Position(now);
                if (hs.Rifts.Any(r => DistSq(r.X, r.Y, mp.X, mp.Y) <= 28 * 28))
                {
                    m.ReceivedActionFactor = 0.05;
                    m.ReceivedActionUntil = now + 0.4;
                    hs.FrozenDamage.TryAdd(mid, 0);
                }
            }
        }
        else if (hs.WasMovingFast && (!isMoving || speed < 8.0))
        {
            hs.WasMovingFast = false;
            var toDetonate = hs.FrozenDamage.ToArray();
            hs.FrozenDamage.Clear();
            try
            {
                _reentryGuard = true;
                foreach (var (mid, storedDmg) in toDetonate)
                {
                    if (storedDmg > 0 && player.Area.Monsters.TryGetValue(mid, out var m) && m.Hostile && !m.Dead)
                    {
                        await Game.PlayEffect(player, "Metadata/Effects/Spells/icenova_02/ice_nova.ao", m.Walk.Position(now), 0.7);
                        await Game.HitMonster(player, mid, m, storedDmg, by: "Treads of the Horizon", log: false);
                    }
                }
            }
            finally { _reentryGuard = false; }
        }
    }

    static async Task RemoveSundererEntityAsync(Player player, uint entityId)
    {
        if (entityId == 0 || player.Closed || player.LeavingArea) return;
        try
        {
            try { player.Area.Objects.RecordDirect(entityId, InstanceProtocol.RemoveObject(entityId), AreaDelta.Kind.Remove, player); } catch { }
            await Game.SendWorldRemoval(player, entityId, $"Sunderer of the Atlas rift entity 0x{entityId:x} removed");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    static async Task RemoveSundererRiftAsync(Player player, SundererRift rift, bool sendRemovals)
    {
        uint beamId = rift.BeamId;
        uint p1 = rift.Portal1Id;
        uint p2 = rift.Portal2Id;
        rift.BeamId = 0;
        rift.Portal1Id = 0;
        rift.Portal2Id = 0;
        if (!sendRemovals) return;
        await RemoveSundererEntityAsync(player, beamId);
        await RemoveSundererEntityAsync(player, p1);
        await RemoveSundererEntityAsync(player, p2);
    }

    static async Task ClearSundererRiftsAsync(Player player, SundererState st, bool sendRemovals)
    {
        if (st.Rifts.Count == 0) return;
        var snapshot = st.Rifts.ToArray();
        st.Rifts.Clear();
        if (!sendRemovals) return;
        foreach (var r in snapshot)
            await RemoveSundererRiftAsync(player, r, sendRemovals: true);
    }

    static async Task<uint> SpawnSundererPortalAsync(Player player, (int X, int Y) pos)
    {
        if (player.Closed || player.LeavingArea) return 0;
        uint portalId = player.TakeObjectId();
        var portal = new EffectObject(pos.X, pos.Y, "Metadata/Effects/Microtransactions/Spells/blight/celestial/black_hole.ao")
        {
            Awake = true,
            Scale = 0.78f,
        };
        byte[] packet = InstanceEntities.CreateObject(
            portalId,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            portal.Blob());

        try
        {
            if (await Game.SendWorldCreate(
                player,
                portalId,
                () => packet,
                "Sunderer of the Atlas rift portal",
                awaitBirth: false,
                afterCreation: () => [InstanceProtocol.EnterWakeZone(portalId), InstanceProtocol.AnimationUpdate(portalId, 0, 0, 1)]))
            {
                return portalId;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        return 0;
    }

    static async Task CarveSundererRiftAsync(Player player, string charName, (int X, int Y) aim, double now, ushort skillId, string effectId)
    {
        if (Game.InTown(player) || player.Closed || player.LeavingArea) return;
        var st = SundererStates.GetOrAdd(charName, _ => new SundererState());
        if (st.Busy) return;
        if ((DateTime.UtcNow - st.LastCarveUtc).TotalSeconds < 0.70) return;

        st.Busy = true;
        try
        {
            st.LastCarveUtc = DateTime.UtcNow;
            if (st.InstanceNumber != player.InstanceNumber)
            {
                st.Rifts.Clear();
                st.InstanceNumber = player.InstanceNumber;
            }

            var pPos = player.Walk.Position(now);
            double dx = aim.X - pPos.X;
            double dy = aim.Y - pPos.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            double ux = len > 0.5 ? dx / len : 1.0;
            double uy = len > 0.5 ? dy / len : 0.0;

            var rawStart = (X: (int)Math.Round(pPos.X + ux * 14.0), Y: (int)Math.Round(pPos.Y + uy * 14.0));
            var r1 = FindWalkableCellNear(player, rawStart, size: 1, maxRadius: 8) ?? rawStart;

            var r2 = r1;
            for (int step = 28; step <= 68; step += 4)
            {
                int cx = (int)Math.Round(pPos.X + ux * step);
                int cy = (int)Math.Round(pPos.Y + uy * step);
                if (player.Layout is null || player.Layout.WalkableFor(cx, cy, 0))
                    r2 = (cx, cy);
                else
                    break;
            }
            if (DistSq(r1.X, r1.Y, r2.X, r2.Y) < 18 * 18)
            {
                var rawEnd = (X: (int)Math.Round(pPos.X + ux * 42.0), Y: (int)Math.Round(pPos.Y + uy * 42.0));
                if (FindWalkableCellNear(player, rawEnd, size: 1, maxRadius: 10) is { } altEnd)
                    r2 = altEnd;
            }
            if (DistSq(r1.X, r1.Y, r2.X, r2.Y) < 16 * 16)
                return;

            while (st.Rifts.Count >= 2)
            {
                var oldest = st.Rifts[0];
                st.Rifts.RemoveAt(0);
                await RemoveSundererRiftAsync(player, oldest, sendRemovals: true);
            }

            uint p1 = await SpawnSundererPortalAsync(player, r1);
            uint p2 = await SpawnSundererPortalAsync(player, r2);
            if (p1 == 0 || p2 == 0)
            {
                await RemoveSundererEntityAsync(player, p1);
                await RemoveSundererEntityAsync(player, p2);
                return;
            }

            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_cast.ao", r1, 0.7, 0.85f);
            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_cast.ao", r2, 0.7, 0.85f);

            uint beamId = player.TakeObjectId();
            var beam = new BeamEffectObject(
                r1.X,
                r1.Y,
                p1,
                r2.X * BeamEffectObject.WorldPerCell,
                r2.Y * BeamEffectObject.WorldPerCell,
                p2,
                ResolveSundererVoidBeamRow(),
                StartBone: "<root>");
            byte[] beamCreate = InstanceEntities.CreateObject(
                beamId,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
                beam.Blob());

            bool beamCreated = false;
            try
            {
                beamCreated = await Game.SendWorldCreate(
                    player,
                    beamId,
                    () => beamCreate,
                    "Sunderer of the Atlas void rift",
                    wake: true,
                    awaitBirth: false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }

            if (!beamCreated) beamId = 0;
            st.Rifts.Add(new SundererRift(now + 8.0, now + 0.35, r1.X, r1.Y, r2.X, r2.Y, p1, p2, beamId, skillId, effectId));
        }
        finally
        {
            st.Busy = false;
        }
    }

    static async Task TickSundererAsync(Player player, string charName, (int X, int Y) pos, double now)
    {
        if (!SundererStates.TryGetValue(charName, out var st) || st.Busy) return;
        st.Busy = true;
        try
        {
            if (st.InstanceNumber != player.InstanceNumber)
            {
                st.Rifts.Clear();
                st.InstanceNumber = player.InstanceNumber;
                return;
            }

            if (Game.InTown(player))
            {
                if (st.Rifts.Count > 0)
                    await ClearSundererRiftsAsync(player, st, sendRemovals: true);
                return;
            }

            for (int i = st.Rifts.Count - 1; i >= 0; i--)
            {
                var r = st.Rifts[i];
                if (r.Until <= now || now < r.ArmedAt - 1.0 || r.UsesRemaining <= 0)
                {
                    st.Rifts.RemoveAt(i);
                    await RemoveSundererRiftAsync(player, r, sendRemovals: true);
                }
            }

            if (st.Rifts.Count == 0 || (DateTime.UtcNow - st.LastTeleportUtc).TotalSeconds < 0.85)
                return;

            for (int i = 0; i < st.Rifts.Count; i++)
            {
                var r = st.Rifts[i];
                if (now < r.ArmedAt) continue;

                bool atStart = DistSq(pos.X, pos.Y, r.X1, r.Y1) <= 13 * 13;
                bool atEnd = !atStart && DistSq(pos.X, pos.Y, r.X2, r.Y2) <= 13 * 13;
                if (!atStart && !atEnd) continue;

                var origin = atStart ? (X: r.X1, Y: r.Y1) : (X: r.X2, Y: r.Y2);
                var dest = atStart ? (X: r.X2, Y: r.Y2) : (X: r.X1, Y: r.Y1);
                var mid = (X: (r.X1 + r.X2) / 2, Y: (r.Y1 + r.Y2) / 2);
                ushort replaySkillId = r.SkillId != 0 ? r.SkillId : st.LastSkillId;
                string replayEffectId = !string.IsNullOrEmpty(r.EffectId) ? r.EffectId : (st.LastEffectId ?? "");
                var skills = Game.SkillsFor(player);
                bool canReplay = replaySkillId != 0 && !string.IsNullOrEmpty(replayEffectId) && skills.EffectRow(replayEffectId) >= 0;
                ulong startInstance = player.InstanceNumber;
                int x1 = r.X1, y1 = r.Y1, x2 = r.X2, y2 = r.Y2;

                st.LastTeleportUtc = DateTime.UtcNow;

                r.UsesRemaining--;
                if (r.UsesRemaining <= 0)
                {
                    st.Rifts.RemoveAt(i);
                    await RemoveSundererRiftAsync(player, r, sendRemovals: true);
                }

                _ = ReplaySundererWarpAsync(player, st, startInstance, origin, mid, dest, replaySkillId, replayEffectId, canReplay, x1, y1, x2, y2);
                break;
            }
        }
        finally
        {
            st.Busy = false;
        }
    }

    static async Task ReplaySundererWarpAsync(
        Player player,
        SundererState st,
        ulong startInstance,
        (int X, int Y) origin,
        (int X, int Y) mid,
        (int X, int Y) dest,
        ushort replaySkillId,
        string replayEffectId,
        bool canReplay,
        int x1,
        int y1,
        int x2,
        int y2)
    {
        try
        {
            st.Replaying = true;
            _reentryGuard = true;

            if (player.Closed || player.LeavingArea || player.InstanceNumber != startInstance)
                return;

            double now = Game.AreaTime(player);
            var monsters = player.Area.Monsters.ToArray();
            ushort actionFlags = (ushort)(player.MonsterOrderFlags | 0x0009);

            uint bestMidId = 0;
            (int X, int Y) bestMidPos = mid;
            int bestMidDistSq = 38 * 38 + 1;
            foreach (var (midId, m) in monsters)
            {
                if (!m.Hostile || m.Dead || m.Life == 0) continue;
                var mp = m.Walk.Position(now);
                if (DistSqToSegment(mp.X, mp.Y, x1, y1, x2, y2) > 34 * 34) continue;
                int dMidSq = DistSq(mid.X, mid.Y, mp.X, mp.Y);
                if (dMidSq < bestMidDistSq)
                {
                    bestMidDistSq = dMidSq;
                    bestMidId = midId;
                    bestMidPos = mp;
                }
            }

            bool doMidStop = canReplay
                && bestMidId != 0
                && DistSq(dest.X, dest.Y, bestMidPos.X, bestMidPos.Y) > 18 * 18
                && !IsMovementSkill(player, replayEffectId);

            if (doMidStop)
            {
                if (player.Closed || player.LeavingArea || player.InstanceNumber != startInstance)
                    return;

                var midStand = FindWalkableCellNear(player, bestMidPos, size: 1, maxRadius: 6) ?? mid;
                player.Walk.Teleport(midStand.X, midStand.Y, now);
                if (midStand != bestMidPos)
                    player.Walk.Face(midStand, bestMidPos);

                ushort seqMid = player.NextActionSequence();
                uint midTarget = bestMidId;
                await Game.SendWorldRecords(
                    player,
                    player.Id,
                    () =>
                    [
                        InstanceProtocol.Teleport(player.Id, midStand.X, midStand.Y, 0x7fffffff, InstanceProtocol.FollowTerrainZ),
                        InstanceProtocol.ActionStarted(player.Id, midStand.X, midStand.Y, bestMidPos.X, bestMidPos.Y, replaySkillId, seqMid, flags: actionFlags, targetObjectId: midTarget),
                        InstanceProtocol.ActionEnded(player.Id),
                    ],
                    "Sunderer of the Atlas midpoint teleport + skill replay");

                _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_shockwave.ao", origin, 0.7, 0.85f);
                _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_cast.ao", midStand, 0.65, 0.85f);

                await Game.LaunchProjectile(
                    player,
                    replaySkillId,
                    midStand,
                    bestMidPos,
                    player.ActionInterruptionGeneration,
                    targetId: midTarget,
                    sequence: seqMid,
                    actionToken: null,
                    cooldownUse: null,
                    swingAt: now);

                await Task.Delay(95);
                if (player.Closed || player.LeavingArea || player.InstanceNumber != startInstance)
                    return;
            }

            double now2 = Game.AreaTime(player);
            var monsters2 = player.Area.Monsters.ToArray();

            uint bestDestId = 0;
            (int X, int Y) bestDestPos = dest;
            int bestDestDistSq = 52 * 52 + 1;

            uint bestSegId = 0;
            (int X, int Y) bestSegPos = mid;
            double bestSegDistSq = 38.0 * 38.0 + 1.0;

            foreach (var (midId, m) in monsters2)
            {
                if (!m.Hostile || m.Dead || m.Life == 0) continue;
                var mp = m.Walk.Position(now2);
                int dDestSq = DistSq(dest.X, dest.Y, mp.X, mp.Y);
                if (dDestSq < bestDestDistSq)
                {
                    bestDestDistSq = dDestSq;
                    bestDestId = midId;
                    bestDestPos = mp;
                }

                double dSegSq = DistSqToSegment(mp.X, mp.Y, x1, y1, x2, y2);
                if (dSegSq < bestSegDistSq)
                {
                    bestSegDistSq = dSegSq;
                    bestSegId = midId;
                    bestSegPos = mp;
                }
            }

            (int X, int Y) aimDest;
            uint targetDestId;
            if (bestDestId != 0)
            {
                aimDest = bestDestPos;
                targetDestId = bestDestId;
            }
            else if (bestSegId != 0)
            {
                aimDest = bestSegPos;
                targetDestId = DistSq(dest.X, dest.Y, bestSegPos.X, bestSegPos.Y) <= 42 * 42 ? bestSegId : 0;
            }
            else
            {
                double vx = dest.X - origin.X;
                double vy = dest.Y - origin.Y;
                double vLen = Math.Sqrt(vx * vx + vy * vy);
                double uvx = vLen > 0.5 ? vx / vLen : 1.0;
                double uvy = vLen > 0.5 ? vy / vLen : 0.0;
                aimDest = ((int)Math.Round(dest.X + uvx * 14.0), (int)Math.Round(dest.Y + uvy * 14.0));
                targetDestId = 0;
            }

            var destStand = dest;
            if (canReplay && bestDestId != 0)
            {
                int distToBestSq = DistSq(dest.X, dest.Y, bestDestPos.X, bestDestPos.Y);
                if (distToBestSq > 12 * 12 && distToBestSq <= 28 * 28)
                    destStand = FindWalkableCellNear(player, bestDestPos, size: 1, maxRadius: 6) ?? dest;
            }

            player.Walk.Teleport(destStand.X, destStand.Y, now2);
            if (destStand != aimDest)
                player.Walk.Face(destStand, aimDest);

            ushort seqDest = player.NextActionSequence();
            if (canReplay)
            {
                uint? packetTarget = targetDestId == 0 ? null : targetDestId;
                await Game.SendWorldRecords(
                    player,
                    player.Id,
                    () =>
                    [
                        InstanceProtocol.Teleport(player.Id, destStand.X, destStand.Y, 0x7fffffff, InstanceProtocol.FollowTerrainZ),
                        InstanceProtocol.ActionStarted(player.Id, destStand.X, destStand.Y, aimDest.X, aimDest.Y, replaySkillId, seqDest, flags: actionFlags, targetObjectId: packetTarget),
                        InstanceProtocol.ActionEnded(player.Id),
                    ],
                    "Sunderer of the Atlas rift teleport + skill replay");
            }
            else
            {
                await Game.SendWorldRecord(
                    player,
                    player.Id,
                    InstanceProtocol.Teleport(player.Id, destStand.X, destStand.Y, 0x7fffffff, InstanceProtocol.FollowTerrainZ),
                    "Sunderer of the Atlas rift teleport");
            }

            if (!doMidStop)
                _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_shockwave.ao", origin, 0.7, 0.85f);
            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_shockwave.ao", destStand, 0.8, 1.0f);

            if (canReplay)
            {
                await Game.LaunchProjectile(
                    player,
                    replaySkillId,
                    destStand,
                    aimDest,
                    player.ActionInterruptionGeneration,
                    targetId: targetDestId,
                    sequence: seqDest,
                    actionToken: null,
                    cooldownUse: null,
                    swingAt: now2);
            }
            else
            {
                int burst = Math.Max(st.StoredStrikeDamage, 250 + player.Pools.Level * 45);
                foreach (var (midId, m) in monsters2)
                {
                    if (!m.Hostile || m.Dead || m.Life == 0) continue;
                    var mp = m.Walk.Position(now2);
                    if (DistSqToSegment(mp.X, mp.Y, x1, y1, x2, y2) <= 28 * 28)
                    {
                        await Game.PlayEffect(player, "Metadata/Effects/Spells/flicker_strike_new/Flicker_In.ao", mp, 0.55, 0.85f);
                        await Game.HitMonster(player, midId, m, burst, by: "Sunderer of the Atlas", log: false);
                    }
                }
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            _reentryGuard = false;
            st.Replaying = false;
        }
    }

    static void TickApostateWard(Player player, string charName, double dt, double now)
    {
        var sanctum = LoadPlayerSanctumState(charName);
        double maxWard = sanctum.Resolve > 0 ? sanctum.Resolve * 3.5 : 800; // generous ward scaling from Resolve
        var cur = ApostateWards.GetOrAdd(charName, _ => (maxWard, maxWard, -100, sanctum.Boons));
        double ward = cur.Ward;
        double regenRate = Math.Clamp(GetEquippedEmporiumModValue(player, Uniques.CenserApostate, "LocalExileEmporium_CenserApostate", 20) / 100.0, 0.05, 1.0);
        if (now - cur.LastHitAt >= 4.0 && ward < maxWard)
        {
            ward = Math.Min(maxWard, ward + maxWard * regenRate * dt);
        }
        ApostateWards[charName] = (ward, maxWard, cur.LastHitAt, cur.BoonRows);
    }

    static async Task DetonateCircleAsync(Player player, (int X, int Y) center, int radius, int damage, string by, string ao, double now)
    {
        try
        {
            _reentryGuard = true;
            await Game.PlayEffect(player, ao, center, 0.9);
            int r2 = radius * radius;
            foreach (var (mid, m) in player.Area.Monsters.ToArray())
            {
                if (!m.Hostile || m.Dead) continue;
                var mp = m.Walk.Position(now);
                if (DistSq(center.X, center.Y, mp.X, mp.Y) <= r2)
                    await Game.HitMonster(player, mid, m, damage, by: by, log: false);
            }
        }
        finally { _reentryGuard = false; }
    }

    static async Task TriggerNamelessSoulAbilityAsync(Player player, CapturedMonsterSoul soul, (int X, int Y) aim)
    {
        double now = Game.AreaTime(player);
        string ao = soul.Archetype switch
        {
            "Fire" => "Metadata/Effects/Spells/fireball/explode_new2.ao",
            "Cold" => "Metadata/Effects/Spells/icenova_02/ice_nova.ao",
            "Lightning" => "Metadata/Effects/Spells/conduit_sigil/explosion/lightning_explosion.ao",
            "Chaos" => "Metadata/Effects/Spells/contagion/contagion_main.ao",
            _ => "Metadata/Effects/Spells/black_hole/void_shockwave.ao",
        };
        int dmg = Math.Max(600, player.Pools.Level * 110);
        await DetonateCircleAsync(player, aim, 32, dmg, "Vessel of the Nameless", ao, now);
    }

    static string DetectMonsterArchetype(SpawnedMonster m)
    {
        string id = m.Variety?.Id ?? "";
        if (id.Contains("Fire", StringComparison.OrdinalIgnoreCase) || id.Contains("Flame", StringComparison.OrdinalIgnoreCase)) return "Fire";
        if (id.Contains("Cold", StringComparison.OrdinalIgnoreCase) || id.Contains("Frost", StringComparison.OrdinalIgnoreCase) || id.Contains("Ice", StringComparison.OrdinalIgnoreCase)) return "Cold";
        if (id.Contains("Lightning", StringComparison.OrdinalIgnoreCase) || id.Contains("Shock", StringComparison.OrdinalIgnoreCase)) return "Lightning";
        if (id.Contains("Chaos", StringComparison.OrdinalIgnoreCase) || id.Contains("Venom", StringComparison.OrdinalIgnoreCase)) return "Chaos";
        return "Physical";
    }

    static (int Resolve, List<int> Boons) LoadPlayerSanctumState(string charName)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "data", "saves", $"{charName}.sanctum_run_v1.json");
            if (!File.Exists(path)) return (300, []);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            int resolve = doc.RootElement.TryGetProperty("Resolve", out var r) ? r.GetInt32() : 300;
            var boons = new List<int>();
            if (doc.RootElement.TryGetProperty("ActiveEffectRows", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray()) boons.Add(el.GetInt32());
            }
            return (Math.Max(100, resolve), boons);
        }
        catch { return (300, []); }
    }

    internal static long GetAbacusStackCount(Player player)
    {
        string charName = Program.CharacterName(player);
        bool useGold = AbacusUseGoldMode.GetValueOrDefault(charName, true);
        if (useGold) return Game.StashOf(player).Gold;
        var slotItem = Game.ItemsOf(player).Items(PlayerInventories.MainInventory).FirstOrDefault(i => i.X == 0 && i.Y == 0);
        return slotItem?.Item.StackSize ?? 0;
    }

    internal static void SetAbacusMode(Player player, bool goldMode)
    {
        string charName = Program.CharacterName(player);
        if (!string.IsNullOrEmpty(charName))
            AbacusUseGoldMode[charName] = goldMode;
        player.Character.StatsChanged?.Invoke(StatInput.Items);
    }

    static int FindSkillBarSlotIndex(Player player, string? effectId, ushort skillId)
    {
        var save = CharacterSaves.Load(Program.CharacterName(player));
        var bar = CharacterSaves.SkillBarForSet(save, Game.ItemsOf(player).WeaponSet);
        string? actionName = Game.SkillsFor(player).ActionName(skillId);
        foreach (var (slot, entry) in bar)
        {
            if (slot is < 0 or >= 5) continue;
            if (!string.IsNullOrEmpty(effectId) && entry.Contains(effectId, StringComparison.OrdinalIgnoreCase))
                return slot;
            if (!string.IsNullOrEmpty(actionName) && entry.Contains(actionName, StringComparison.OrdinalIgnoreCase))
                return slot;
        }
        return -1;
    }

    static bool IsMovementSkill(Player player, string? effectId)
    {
        if (string.IsNullOrEmpty(effectId)) return false;
        var skills = Game.SkillsFor(player);
        int row = skills.EffectRow(effectId);
        if (row >= 0 && skills.IsMovement(row)) return true;

        return effectId.Contains("Dash", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("Blink", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("Leap", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("Whirl", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("FlameDash", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("ShieldCharge", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("Frostblink", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("LightningWarp", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("SmokeMine", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("PhaseRun", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("WitheringStep", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("Bodyswap", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("Flicker", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("ConsecratedPath", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("Ambush", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("MirrorArrow", StringComparison.OrdinalIgnoreCase)
            || effectId.Contains("Quickstep", StringComparison.OrdinalIgnoreCase);
    }

    static int DistSq(int x1, int y1, int x2, int y2) => (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2);
}
