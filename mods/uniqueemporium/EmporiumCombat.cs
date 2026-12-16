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

    // Sunderer of the Atlas: short-lived visual Void Rift trail entities
    static readonly ConcurrentDictionary<string, SundererState> SundererStates = new(StringComparer.OrdinalIgnoreCase);
    static ushort? _sundererVoidBeamRow;

    sealed class SundererRift(
        double until,
        uint portal1Id,
        uint portal2Id,
        uint beamId)
    {
        public double Until { get; } = until;
        public uint Portal1Id { get; set; } = portal1Id;
        public uint Portal2Id { get; set; } = portal2Id;
        public uint BeamId { get; set; } = beamId;
    }

    sealed class SundererState
    {
        public ulong InstanceNumber;
        public bool Busy;
        public bool Replaying;
        public readonly List<SundererRift> Rifts = [];
        public readonly List<(uint Id, double Until)> Echoes = [];
        public DateTime LastWarpUtc;
    }

    static bool IsSundererMeleeSkill(SkillCatalog skills, int sRow, string? effectId) =>
        sRow >= 0
        && !string.IsNullOrEmpty(effectId)
        && skills.IsAttack(sRow)
        && skills.IsMelee(sRow)
        && !skills.IsChannelled(sRow)
        && !skills.IsMovement(sRow)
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

            // Sunderer of the Atlas: non-channelling melee attack opens a Void Rift and warps forward (0.3s cooldown)
            if (HasEquippedEmporium(player, Uniques.SundererAtlas) && !string.IsNullOrEmpty(effectId) && !_reentryGuard && !Game.InTown(player))
            {
                var sState = SundererStates.GetOrAdd(charName, _ => new SundererState());
                if (!sState.Replaying && !sState.Busy && (DateTime.UtcNow - sState.LastWarpUtc).TotalSeconds >= 0.30)
                {
                    var skills = Game.SkillsFor(player);
                    int sRow = skills.EffectRow(effectId);
                    if (IsSundererMeleeSkill(skills, sRow, effectId) && !IsMovementSkill(player, effectId))
                    {
                        _ = ExecuteSundererRiftWarpAsync(player, charName, aim, Game.AreaTime(player), skillId, effectId);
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

            // Sunderer of the Atlas: clean up expired visual Void Rift trails
            if (HasEquippedEmporium(player, Uniques.SundererAtlas))
            {
                await TickSundererAsync(player, charName, now);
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
                if (SundererStates.TryRemove(charName, out var leavingSunderer))
                {
                    lock (leavingSunderer.Echoes)
                    {
                        foreach (var (echoId, _) in leavingSunderer.Echoes)
                        {
                            player.Area.Monsters.Remove(echoId);
                            player.RetiredCombatObjects.Add(echoId);
                        }
                        leavingSunderer.Echoes.Clear();
                    }
                }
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
        uint beamId, p1, p2;
        lock (rift)
        {
            beamId = rift.BeamId;
            p1 = rift.Portal1Id;
            p2 = rift.Portal2Id;
            rift.BeamId = 0;
            rift.Portal1Id = 0;
            rift.Portal2Id = 0;
        }
        if (!sendRemovals) return;
        await RemoveSundererEntityAsync(player, beamId);
        await RemoveSundererEntityAsync(player, p1);
        await RemoveSundererEntityAsync(player, p2);
    }

    static async Task ExpireSundererRiftSoonAsync(
        Player player,
        SundererState st,
        SundererRift rift,
        ulong startInstance,
        int delayMs)
    {
        try
        {
            await Task.Delay(delayMs);
            bool removed;
            lock (st.Rifts)
                removed = st.Rifts.Remove(rift);
            if (removed)
            {
                bool send = !player.Closed && !player.LeavingArea && player.InstanceNumber == startInstance;
                await RemoveSundererRiftAsync(player, rift, sendRemovals: send);
            }
        }
        catch (Exception)
        {
        }
    }

    static async Task RemoveSundererEchoAsync(Player player, uint echoId, bool sendRemoval)
    {
        if (echoId == 0) return;
        player.Area.Monsters.Remove(echoId);
        player.RetiredCombatObjects.Add(echoId);
        if (!sendRemoval || player.Closed) return;
        try
        {
            await Game.SendWorldRemoval(player, echoId, $"Sunderer echo 0x{echoId:x} vanishes");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    static async Task ClearSundererRiftsAsync(Player player, SundererState st, bool sendRemovals)
    {
        SundererRift[] riftSnapshot;
        lock (st.Rifts)
        {
            riftSnapshot = st.Rifts.Count > 0 ? st.Rifts.ToArray() : [];
            st.Rifts.Clear();
        }
        (uint Id, double Until)[] echoSnapshot;
        lock (st.Echoes)
        {
            echoSnapshot = st.Echoes.Count > 0 ? st.Echoes.ToArray() : [];
            st.Echoes.Clear();
        }
        if (sendRemovals)
        {
            foreach (var r in riftSnapshot)
                await RemoveSundererRiftAsync(player, r, sendRemovals: true);
        }
        foreach (var (echoId, _) in echoSnapshot)
            await RemoveSundererEchoAsync(player, echoId, sendRemoval: sendRemovals);
    }

    static async Task SpawnSundererEchoAttackAsync(
        Player player,
        SundererState st,
        (int X, int Y) pos,
        (int X, int Y) aim,
        ushort skillId,
        uint targetId,
        double now)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        string cls = player.Character.ClassRow switch
        {
            0 => "Marauder",
            1 => "Witch",
            2 => "Scion",
            3 => "Ranger",
            4 => "Duelist",
            5 => "Shadow",
            _ => "Templar",
        };
        var variety = Game.Monsters.Find($"Metadata/Monsters/MirageWarrior/MirageWarrior{cls}")
            ?? Game.Monsters.Find("Metadata/Monsters/MirageWarrior/MirageWarriorDuelist");
        if (variety is not { Supported: true }) return;

        var supported = Game.SupportedSkill(player, skillId);
        var mergedStats = new Dictionary<uint, int>(Game.SupportedStats(player, skillId));
        mergedStats[Stat.IgnoreSkillWeaponRestrictions] = 1;
        var actorSkill = Game.SkillsFor(player).FindByRow(skillId, supported.Effect, supported.Level,
            [.. mergedStats.Select(kv => (kv.Key, kv.Value))]);

        uint echoId = await Game.SpawnMonster(
            player,
            variety,
            (byte)Math.Clamp(player.Pools.Level, 1, 100),
            MonsterRarity.Normal,
            pos.X,
            pos.Y,
            friendly: true,
            log: false,
            scripted: true,
            nonBlocking: true,
            placement: Game.MonsterPlacement.Established,
            extraStats:
            [
                (Stat.HideMiniLifeBar, 1),
                (Stat.IsHiddenMonster, 1),
                (Stat.VirtualIsHiddenMonster, 1),
                (Stat.BaseCannotBeDamaged, 1),
                (Stat.IgnoreSkillWeaponRestrictions, 1),
                (Stat.MainHandVarunastraWeaponCountsAsAll1hMeleeWeaponTypes, 1),
                (Stat.OffHandVarunastraWeaponCountsAsAll1hMeleeWeaponTypes, 1),
                (Stat.AttackSpeedPlusPct, 150),
            ],
            ownedLooks: [],
            ownedSkills: actorSkill is null ? [] : [actorSkill],
            shape: m => m with { HideMinimapIcon = true },
            owned: (_, actor) =>
            {
                actor.NoRewards = true;
                actor.EntranceGrace = true;
                actor.Attack = null;
            });

        if (echoId == 0) return;
        if (player.Closed || player.LeavingArea)
        {
            await RemoveSundererEchoAsync(player, echoId, sendRemoval: !player.Closed);
            return;
        }

        uint? removeOldestId = null;
        lock (st.Echoes)
        {
            st.Echoes.Add((echoId, now + 1.35));
            if (st.Echoes.Count > 8)
            {
                removeOldestId = st.Echoes[0].Id;
                st.Echoes.RemoveAt(0);
            }
        }
        if (removeOldestId is { } oldId)
            _ = RemoveSundererEchoAsync(player, oldId, sendRemoval: true);

        try
        {
            ushort echoFlags = (ushort)(player.MonsterOrderFlags | 0x0002);
            await Game.SendWorldRecords(
                player,
                echoId,
                () =>
                [
                    InstanceProtocol.ActionStarted(echoId, pos.X, pos.Y, aim.X, aim.Y, skillId, 0xffff, echoFlags, targetObjectId: targetId == 0 ? null : targetId),
                    InstanceProtocol.ActionEnded(echoId),
                ],
                $"Sunderer echo 0x{echoId:x} attack");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    static async Task PlaySundererIceCrashVisualAsync(Player player, (int X, int Y) pos, ulong startInstance)
    {
        try
        {
            if (player.Closed || player.LeavingArea || player.InstanceNumber != startInstance) return;
            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/ice_crash_02/icecrash_first.ao", pos, 0.9, 1.0f);
            await Task.Delay(350);
            if (player.Closed || player.LeavingArea || player.InstanceNumber != startInstance) return;
            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/ice_crash_02/icecrash_inside.ao", pos, 0.9, 1.0f);
            await Task.Delay(350);
            if (player.Closed || player.LeavingArea || player.InstanceNumber != startInstance) return;
            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/ice_crash_02/icecrash_outside.ao", pos, 0.9, 1.0f);
        }
        catch (Exception)
        {
        }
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

    static bool IsSafeSundererCell(Player player, int x, int y, int extraMargin)
    {
        if (player.Layout is not { GridW: > 0, GridH: > 0 } layout)
            return false;
        if (x < 0 || y < 0 || x >= layout.GridW || y >= layout.GridH)
            return false;
        if (layout.Walkable?.Invoke(x, y) == false || !layout.WalkableFor(x, y, 1 + extraMargin))
            return false;
        if (player.Barrier.Contains((x, y)))
            return false;
        return !ClientPathfinder.ObjectBlocks(player.PlayerStationaryBlockers, x, y, 2 + extraMargin, 5 + extraMargin);
    }

    static bool TryComputeSundererPath(
        Player player,
        (int X, int Y) origin,
        double ux,
        double uy,
        double desiredDist,
        out (int X, int Y) mid,
        out (int X, int Y) dest)
    {
        mid = origin;
        dest = origin;

        if (player.Layout is not { GridW: > 0, GridH: > 0 } layout)
            return false;

        int maxSteps = Math.Clamp((int)Math.Round(desiredDist), 12, 80);
        var rayCells = new List<(int X, int Y)>(maxSteps);
        var prev = origin;
        bool hitObstacle = false;

        for (int step = 1; step <= maxSteps; step++)
        {
            int cx = (int)Math.Round(origin.X + ux * step);
            int cy = (int)Math.Round(origin.Y + uy * step);
            if (cx == prev.X && cy == prev.Y)
                continue;

            if (!IsSafeSundererCell(player, cx, cy, extraMargin: 0))
            {
                hitObstacle = true;
                break;
            }
            if (cx != prev.X && cy != prev.Y
                && !IsSafeSundererCell(player, prev.X, cy, extraMargin: 0)
                && !IsSafeSundererCell(player, cx, prev.Y, extraMargin: 0))
            {
                hitObstacle = true;
                break;
            }

            var cell = (X: cx, Y: cy);
            rayCells.Add(cell);
            prev = cell;
        }

        if (rayCells.Count < 10)
            return false;

        int startScan = hitObstacle ? Math.Max(0, rayCells.Count - 3) : rayCells.Count - 1;
        int destIndex = -1;
        for (int idx = startScan; idx >= 0; idx--)
        {
            if (IsSafeSundererCell(player, rayCells[idx].X, rayCells[idx].Y, extraMargin: 1))
            {
                destIndex = idx;
                break;
            }
        }
        if (destIndex < 0)
            destIndex = startScan;

        bool Walkable(int x, int y) => IsSafeSundererCell(player, x, y, extraMargin: 0);
        bool reached = false;
        for (int attempt = 0; attempt < 5 && destIndex >= 0; attempt++)
        {
            var candidate = rayCells[destIndex];
            ClientPathfinder.FindPath(
                origin,
                candidate,
                Walkable,
                layout.GridW,
                layout.GridH,
                blockers: player.PlayerStationaryBlockers,
                moverSize: 1,
                minRange: 0,
                maxRange: 0,
                tolerance: -1,
                limit: ClientPathfinder.SearchLimit.Expansions1000,
                out reached);
            if (reached && DistSq(origin.X, origin.Y, candidate.X, candidate.Y) >= 10 * 10)
                break;
            destIndex -= 2;
            reached = false;
        }

        if (!reached || destIndex < 0)
            return false;

        dest = rayCells[destIndex];

        int midTarget = destIndex / 2;
        int bestMidIdx = midTarget;
        int bestMidOffset = int.MaxValue;
        for (int idx = 0; idx <= destIndex; idx++)
        {
            var cell = rayCells[idx];
            if (!IsSafeSundererCell(player, cell.X, cell.Y, extraMargin: 1)) continue;
            if (DistSq(origin.X, origin.Y, cell.X, cell.Y) < 4 * 4) continue;
            if (DistSq(cell.X, cell.Y, dest.X, dest.Y) < 4 * 4) continue;
            int off = Math.Abs(idx - midTarget);
            if (off < bestMidOffset)
            {
                bestMidOffset = off;
                bestMidIdx = idx;
            }
        }
        mid = rayCells[bestMidIdx];
        return IsSafeSundererCell(player, mid.X, mid.Y, extraMargin: 0);
    }

    static ((int X, int Y) Aim, uint TargetId) PickSundererReplayAim(
        Player player,
        (int X, int Y) stand,
        double ux,
        double uy,
        double maxMonsterRange,
        double now)
    {
        uint bestId = 0;
        (int X, int Y) bestPos = stand;
        double bestDistSq = maxMonsterRange * maxMonsterRange + 1.0;

        foreach (var (mId, m) in player.Area.Monsters.ToArray())
        {
            if (!m.Hostile || m.Dead || m.Life == 0) continue;
            var mp = m.Walk.Position(now);
            int dSq = DistSq(stand.X, stand.Y, mp.X, mp.Y);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestId = mId;
                bestPos = mp;
            }
        }

        if (bestId != 0)
            return (bestPos, bestId);

        var forward = ((int)Math.Round(stand.X + ux * 14.0), (int)Math.Round(stand.Y + uy * 14.0));
        return (forward, 0);
    }

    static async Task ExecuteSundererRiftWarpAsync(
        Player player,
        string charName,
        (int X, int Y) aim,
        double now,
        ushort skillId,
        string effectId)
    {
        if (Game.InTown(player) || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var st = SundererStates.GetOrAdd(charName, _ => new SundererState());
        if (st.Busy || st.Replaying) return;
        if ((DateTime.UtcNow - st.LastWarpUtc).TotalSeconds < 0.30) return;

        // Capture cursor direction & distance at cast start before attack-move walks closer
        var castOrigin = player.Walk.Position(now);
        double dx0 = aim.X - castOrigin.X;
        double dy0 = aim.Y - castOrigin.Y;
        double cursorDist = Math.Sqrt(dx0 * dx0 + dy0 * dy0);
        double ux, uy;
        if (cursorDist > 0.5)
        {
            ux = dx0 / cursorDist;
            uy = dy0 / cursorDist;
        }
        else
        {
            var (fx, fy) = player.Walk.Facing(now);
            double fLen = Math.Sqrt(fx * fx + fy * fy);
            ux = fLen > 0.1 ? fx / fLen : 1.0;
            uy = fLen > 0.1 ? fy / fLen : 0.0;
        }
        double desiredDist = cursorDist >= 16.0 ? Math.Min(cursorDist, 80.0) : 60.0;
        bool isIceCrash = effectId.StartsWith("IceCrash", StringComparison.Ordinal);

        var skills = Game.SkillsFor(player);
        int effectRow = skills.EffectRow(effectId);
        double attackSeconds = 0.55;
        if (effectRow >= 0)
        {
            _ = Game.AttackReady(player, skillId, effectRow, 1, out attackSeconds);
            if (attackSeconds <= 0.05 || double.IsNaN(attackSeconds) || double.IsInfinity(attackSeconds))
                attackSeconds = 0.55;
        }
        double contactDelay = effectRow >= 0
            ? Game.GemAttackContactDelay(player, effectRow, attackSeconds, out _, out _)
            : attackSeconds * 0.5;
        int firstHitWaitMs = Math.Clamp((int)Math.Ceiling(contactDelay * 1000.0) + 45, 75, 550);
        int startInterruptGen = player.ActionInterruptionGeneration;

        st.Busy = true;
        st.Replaying = true;
        st.LastWarpUtc = DateTime.UtcNow;
        ulong startInstance = player.InstanceNumber;

        try
        {
            // Step A: Wait for Beat 1's actual attack animation contact to fire before warping
            await Task.Delay(firstHitWaitMs);
            if (player.Closed || player.LeavingArea || player.InstanceNumber != startInstance || player.PlayerLife == 0 || player.ActionInterruptionGeneration != startInterruptGen)
                return;

            // Step B: Compute geometry-safe path from post-Beat-1 position & open Void Rift
            double warpNow = Game.AreaTime(player);
            var origin = player.Walk.Position(warpNow);
            if (!TryComputeSundererPath(player, origin, ux, uy, desiredDist, out var mid, out var dest))
                return;

            if (st.InstanceNumber != startInstance)
            {
                await ClearSundererRiftsAsync(player, st, sendRemovals: false);
                st.InstanceNumber = startInstance;
            }

            while (true)
            {
                SundererRift? oldest = null;
                lock (st.Rifts)
                {
                    if (st.Rifts.Count < 2) break;
                    oldest = st.Rifts[0];
                    st.Rifts.RemoveAt(0);
                }
                if (oldest is not null)
                    await RemoveSundererRiftAsync(player, oldest, sendRemovals: true);
            }

            uint p1 = await SpawnSundererPortalAsync(player, origin);
            uint p2 = await SpawnSundererPortalAsync(player, dest);
            uint beamId = 0;
            if (p1 != 0 && p2 != 0)
            {
                beamId = player.TakeObjectId();
                var beam = new BeamEffectObject(
                    origin.X,
                    origin.Y,
                    p1,
                    dest.X * BeamEffectObject.WorldPerCell,
                    dest.Y * BeamEffectObject.WorldPerCell,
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
            }
            else
            {
                await RemoveSundererEntityAsync(player, p1);
                await RemoveSundererEntityAsync(player, p2);
                p1 = 0;
                p2 = 0;
            }

            if (p1 != 0 || p2 != 0 || beamId != 0)
            {
                var rift = new SundererRift(warpNow + 0.25, p1, p2, beamId);
                lock (st.Rifts)
                    st.Rifts.Add(rift);
                _ = ExpireSundererRiftSoonAsync(player, st, rift, startInstance, delayMs: 220);
            }

            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_cast.ao", origin, 0.7, 0.85f);

            // Step C: Beat 2 (Midpoint, server-side position + ghostly echo attack; no client midpoint stop)
            if (!IsSafeSundererCell(player, mid.X, mid.Y, extraMargin: 0))
                return;

            double nowMid = Game.AreaTime(player);
            var (midAim, midTargetId) = PickSundererReplayAim(player, mid, ux, uy, 36.0, nowMid);

            player.Walk.Teleport(mid.X, mid.Y, nowMid);
            if (mid != midAim)
                player.Walk.Face(mid, midAim);

            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_shockwave.ao", origin, 0.7, 0.85f);
            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/flicker_strike_new/Flicker_In.ao", mid, 0.55, 0.9f);
            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_cast.ao", mid, 0.65, 0.85f);

            _ = SpawnSundererEchoAttackAsync(player, st, mid, midAim, skillId, midTargetId, nowMid);
            if (isIceCrash)
                _ = PlaySundererIceCrashVisualAsync(player, mid, startInstance);

            ushort seqMid = player.NextActionSequence();
            _ = Game.LaunchProjectile(
                player,
                skillId,
                mid,
                midAim,
                player.ActionInterruptionGeneration,
                targetId: midTargetId,
                sequence: seqMid,
                actionToken: null,
                cooldownUse: null,
                swingAt: nowMid - 5.0);

            await Task.Delay(55);
            if (player.Closed || player.LeavingArea || player.InstanceNumber != startInstance || player.PlayerLife == 0)
                return;

            // Step D: Beat 3 (Endpoint, single swift blink straight from origin to dest + void-echo attack)
            if (!IsSafeSundererCell(player, dest.X, dest.Y, extraMargin: 0))
                return;

            double nowDest = Game.AreaTime(player);
            var (destAim, destTargetId) = PickSundererReplayAim(player, dest, ux, uy, 42.0, nowDest);

            player.Walk.Teleport(dest.X, dest.Y, nowDest);
            if (dest != destAim)
                player.Walk.Face(dest, destAim);

            await Game.SendWorldRecord(
                player,
                player.Id,
                InstanceProtocol.Teleport(player.Id, dest.X, dest.Y, 0x7fffffff, InstanceProtocol.FollowTerrainZ),
                "Sunderer of the Atlas endpoint teleport");

            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/black_hole/void_shockwave.ao", dest, 0.8, 1.0f);
            _ = Game.PlayEffect(player, "Metadata/Effects/Spells/flicker_strike_new/Flicker_In.ao", dest, 0.6, 0.95f);

            _ = SpawnSundererEchoAttackAsync(player, st, dest, destAim, skillId, destTargetId, nowDest);
            if (isIceCrash)
                _ = PlaySundererIceCrashVisualAsync(player, dest, startInstance);

            ushort seqDest = player.NextActionSequence();
            _ = Game.LaunchProjectile(
                player,
                skillId,
                dest,
                destAim,
                player.ActionInterruptionGeneration,
                targetId: destTargetId,
                sequence: seqDest,
                actionToken: null,
                cooldownUse: null,
                swingAt: nowDest - 5.0);
        }
        catch (Exception)
        {
        }
        finally
        {
            st.Replaying = false;
            st.Busy = false;
        }
    }

    static async Task TickSundererAsync(Player player, string charName, double now)
    {
        if (!SundererStates.TryGetValue(charName, out var st) || st.Busy) return;
        st.Busy = true;
        try
        {
            if (st.InstanceNumber != player.InstanceNumber)
            {
                await ClearSundererRiftsAsync(player, st, sendRemovals: false);
                st.InstanceNumber = player.InstanceNumber;
                return;
            }

            if (Game.InTown(player))
            {
                bool any;
                lock (st.Rifts)
                    any = st.Rifts.Count > 0;
                if (!any)
                {
                    lock (st.Echoes)
                        any = st.Echoes.Count > 0;
                }
                if (any)
                    await ClearSundererRiftsAsync(player, st, sendRemovals: true);
                return;
            }

            List<SundererRift>? expiredRifts = null;
            lock (st.Rifts)
            {
                for (int i = st.Rifts.Count - 1; i >= 0; i--)
                {
                    var r = st.Rifts[i];
                    if (r.Until <= now || now < r.Until - 5.0)
                    {
                        st.Rifts.RemoveAt(i);
                        expiredRifts ??= [];
                        expiredRifts.Add(r);
                    }
                }
            }
            if (expiredRifts is not null)
            {
                foreach (var r in expiredRifts)
                    await RemoveSundererRiftAsync(player, r, sendRemovals: true);
            }

            List<uint>? expiredEchoes = null;
            lock (st.Echoes)
            {
                for (int i = st.Echoes.Count - 1; i >= 0; i--)
                {
                    var (eId, eUntil) = st.Echoes[i];
                    if (eUntil <= now || now < eUntil - 5.0)
                    {
                        st.Echoes.RemoveAt(i);
                        expiredEchoes ??= [];
                        expiredEchoes.Add(eId);
                    }
                }
            }
            if (expiredEchoes is not null)
            {
                foreach (uint eId in expiredEchoes)
                    await RemoveSundererEchoAsync(player, eId, sendRemoval: true);
            }
        }
        finally
        {
            st.Busy = false;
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
