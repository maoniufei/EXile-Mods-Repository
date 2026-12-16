using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Cosmetic Drops: with it on, an account owns no cosmetics (microtransactions) or bought hideouts it has not unlocked.
/// They drop. Target farming: each cosmetic has a source that fits it (cosmetics.json: a boss, league content, a map
/// tileset, strongboxes) and drops there as a Sealed Cosmetic; a right click unlocks it. The box: a Cosmetic Cache drops
/// from monsters, bosses and strongboxes and unlocks a random one. Hybrid (the default) does both.
/// Free things stay owned (the masters' decorations, dances, the default and campaign hideouts); stackable hideout
/// decorations and invisible effects come with 100 copies by default, and all other cosmetics default to 2 copies
/// (configurable in settings). Worn cosmetics the account does not own are only hidden: the saves keep them, so
/// turning the mod off brings them back. Needs the modding API's GameEvents.OwnedCosmetics and OwnedHideouts.
/// </summary>
public sealed class CosmeticDropsMod : IMod
{
    sealed record Choices(bool Enabled = true, string Mode = "hybrid", TargetChoices? Target = null, BoxChoices? Box = null,
        OwnershipChoices? Ownership = null, NoticeChoices? Notices = null, bool TestCommands = true);
    sealed record TargetChoices(int Pinnacle = 4, int MapBoss = 50, int Rare = 1500, int Magic = 8000, int Normal = 30000,
        int Strongbox = 25, double LeagueMonsters = 3.0, int LeagueBoss = 8, int HeistCurio = 5, int RitualWindow = 4,
        int UltimatumReward = 4, int Beastcraft = 3, int MavenCrucible = 2, int DelveNode = 5, int GrandmastersChest = 3,
        int BlightChest = 12, int MercenaryDuel = 5, int SanctumMerchant = 2, int SanctumAureusCost = 250,
        bool OnlyNew = true, bool FallbackUnbuilt = true, bool TilesetForOtherMaps = true,
        bool SealedItem = true, bool SealedNote = true, Dictionary<string, double>? Sources = null, Dictionary<string, string>? Moves = null);
    sealed record BoxChoices(int Bosses = 20, int Rare = 800, int Magic = 5000, int Normal = 20000, int Strongbox = 10, bool OnlyNew = true,
        bool Hideouts = true, bool PriceWeights = true, double PriceStrength = 1.0);
    sealed record OwnershipChoices(bool BoughtHideouts = true, bool FoundHideouts = true, bool Decorations = true, bool MysteryBoxes = false,
        bool UpgradeScrolls = false, bool ShopConsumables = false, bool Fireworks = true, double ConsumableWeight = 0.10, double PortraitWeight = 0.15,
        bool ExpiredPets = false, bool KeepShopGrants = false, int Copies = 2, int PetCopies = 2, int WeaponEffectCopies = 2, int InvisibleCopies = 100, int NonStackableCopies = 1, string[]? AlwaysOwned = null,
        string[]? AlwaysOwnedKinds = null, int DecorationsMin = 100, int DecorationsMax = 100);
    sealed record NoticeChoices(bool Chat = true, bool Overlay = true, bool Sound = true, bool InGame = true, bool AnnounceDrops = true,
        bool Banner = true, bool RewardToast = true);

    sealed record Source(string Id, string Label, string Kind, string[] Match, string[] BossMatch, string? Fallback);
    sealed class SanctumOfferState
    {
        public static readonly SanctumOfferState None = new(0, "", "", false, 0) { Purchased = true };
        public int Code { get; }
        public string Name { get; }
        public string Icon { get; }
        public bool IsUiImage { get; }
        public int Price { get; }
        public bool Purchasing { get; set; }
        public bool Purchased { get; set; }
        public SanctumOfferState(int code, string name, string icon, bool isUiImage, int price)
        {
            Code = code; Name = name; Icon = icon; IsUiImage = isUiImage; Price = price;
        }
    }
    sealed record RitualDeferredEntry(Guid Key, CharacterSaves.SavedItem Item, int BuyCost, int OriginalCost, int CooldownMaps, int MissedCount);
    sealed class Cosmetic
    {
        public int Index; public uint Hash; public string Name = ""; public string Kind = ""; public string Set = "";
        public string? Source; public int Weight = 8; public int Copies = 1; public bool Always; public int Value;
    }
    sealed record Hideout(int Row, string Name, string Kind, string Source, int Weight, int Value);
    sealed class Save
    {
        public HashSet<uint> Cosmetics { get; set; } = [];
        public HashSet<int> Hideouts { get; set; } = [];
        /// <summary>How many of each stackable cosmetic (hideout decorations) the account has.</summary>
        public Dictionary<uint, int> Counts { get; set; } = [];
    }

    const string SealedId = "Metadata/Items/Currency/LocalExileSealedCosmetic";
    const string CacheId = "Metadata/Items/Currency/LocalExileCosmeticCache";
    const string DefaultSealedIcon = "Art/2DItems/Currency/Mods/cosmeticdrops/SealedCosmetic.dds";
    const string UnlockSoundPath = "Audio/Sound Effects/UI/Challenge/ChallengeComplete.ogg";
    const string OpenMysteryBoxHookKey = "localexile.cosmeticdrops.openMysteryBox";
    const string NativeChannel = "cosmeticdrops";
    const int HideoutCode = 1_000_000;
    const uint LocalShopIds = 0x100000;

    sealed class DelegateRegistration(string key, object value) : IDisposable
    {
        public void Dispose()
        {
            if (ReferenceEquals(AppDomain.CurrentDomain.GetData(key), value))
                AppDomain.CurrentDomain.SetData(key, null);
        }
    }

    Choices _c = new();
    TargetChoices T => _c.Target ?? new();
    BoxChoices B => _c.Box ?? new();
    OwnershipChoices O => _c.Ownership ?? new();
    NoticeChoices N => _c.Notices ?? new();
    bool Targeting => _c.Mode is "hybrid" or "target";
    bool Boxes => _c.Mode is "hybrid" or "box";

    readonly List<Source> _sources = [];
    readonly List<Cosmetic> _cosmetics = [];
    readonly Dictionary<uint, Cosmetic> _byHash = [];
    // Non-DNT, non-wearable MtxTypes not in cosmetics.json (vanilla free hideout props, NPCs, benches, stash tabs)
    // that should stay owned by default; all other uncatalogued / [DNT] / [UNUSED] MTX stay locked.
    readonly HashSet<uint> _freeUncatalogued = [];
    // Per-instance / stat-tracking MTX (MtxTypes.__col17 == true or listed in StatisticTrackingMicrotransactions),
    // such as Toad Idols, Heart of the Grove, Tracking Scrolls, Mannequins, and stat-tracking Map Devices/Rings.
    // The client displays each copy of these as a separate unstacked tile, so cap them at NonStackableCopies (default 1).
    readonly HashSet<uint> _nonStackable = [];
    // Openable Mystery Boxes present in client.db's MysteryBoxes table (MtxTypesKey -> MtxTypes.HASH32).
    // Legacy/placeholder "Mystery Box" rows absent from MysteryBoxes cannot be opened by the client/server.
    readonly HashSet<uint> _openableMysteryBoxes = [];
    readonly List<Hideout> _hideouts = [];
    readonly Dictionary<int, Hideout> _hideoutByRow = [];
    readonly Dictionary<string, string> _areaNames = new(StringComparer.Ordinal);
    // The "Challenge Complete!" banner rows (content/cosmeticnotices.json): Achievements row by its Id.
    readonly Dictionary<string, ushort> _banners = new(StringComparer.Ordinal);
    // The cosmetics' challenge steps, whose completion (S->C 0x125) brings the game's reward toast with the cosmetic's icon.
    readonly Dictionary<string, ushort> _steps = new(StringComparer.Ordinal);
    readonly Dictionary<uint, string> _iconByHash = [];
    readonly Dictionary<int, string> _hideoutImageByRow = [];
    readonly ConcurrentDictionary<string, Save> _saves = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, bool> _toastPlugins = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<ulong, byte> _ritualRolled = new();
    readonly ConcurrentDictionary<ulong, byte> _mavenRolled = new();
    readonly ConcurrentDictionary<ulong, byte> _delveRolled = new();
    readonly ConcurrentDictionary<ulong, bool> _delveWasInProgress = new();
    readonly ConcurrentDictionary<ulong, int> _ultimatumKills = new();
    readonly ConcurrentDictionary<ulong, byte> _blightInstances = new();
    readonly ConcurrentDictionary<ulong, DateTime> _blightCooldown = new();
    readonly ConcurrentDictionary<ulong, SanctumOfferState> _sanctumRoomOffers = new();
    readonly ConcurrentDictionary<ulong, (bool Available, int Aureus)> _sanctumLastSent = new();
    readonly ConcurrentDictionary<string, DateTime> _beastcraftCooldown = new(StringComparer.OrdinalIgnoreCase);
    readonly object _sanctumBuyLock = new();
    bool _sanctumRefResolved;
    object? _sanctumEncounter;
    MethodInfo? _sanctumSessionOf;
    MethodInfo? _sanctumLoadRun;
    MethodInfo? _sanctumSaveRun;
    MethodInfo? _sanctumFlushRun;
    MethodInfo? _sanctumSyncCombatHud;
    PropertyInfo? _sanctumRunAureusProp;
    PropertyInfo? _sanctumSessionRewardTypeProp;
    PropertyInfo? _sanctumSessionClearedProp;
    long _nmodSeq;
    string _folder = "";
    string _savesFolder = "";
    Action<string> _log = _ => { };

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _c = mod.Settings<Choices>();
        _log = mod.Log;
        RegisterLeceOverlays(id, mod.Log);
        // What the mod writes lives outside its own folder: the server reloads a mod whenever a file in its folder
        // changes, so saving an unlock there reloaded the mod (three times on one Cosmetic Cache).
        _folder = Path.GetFullPath(Path.Combine("data", "moddata", id));
        _savesFolder = Path.Combine(_folder, "saves");
        Directory.CreateDirectory(_savesFolder);
        MoveOldSaves(Path.Combine(mod.Folder, "saves"));
        LoadCatalog(Path.Combine(mod.Folder, "cosmetics.json"));
        LoadFreeUncatalogued();
        LoadOtherMods(mod.Folder);
        WriteChime(Path.Combine(_folder, "unlock.wav"));
        if (ClientTables.TableOrNull("WorldAreas") is { } areas)
            foreach (var a in areas)
                if (a.TextOrNull("Id") is { } aid && a.TextOrNull("Name") is { } aname) _areaNames.TryAdd(aid, aname);
        if (ClientTables.TableOrNull("Achievements") is { } achievements)
        {
            int row = 0;
            foreach (var a in achievements)
            {
                if (a.TextOrNull("Id") is { } aid && aid.StartsWith("LocalExile", StringComparison.Ordinal) && row <= ushort.MaxValue) _banners[aid] = (ushort)row;
                row++;
            }
        }
        // The cosmetics' hidden challenge steps (content/cosmeticnotices.json): AchievementItems row by Id, for the reward toast.
        if (ClientTables.TableOrNull("AchievementItems") is { } steps)
        {
            int row = 0;
            foreach (var a in steps)
            {
                if (a.TextOrNull("Id") is { } sid && sid.StartsWith("LocalExileCosmeticItem", StringComparison.Ordinal) && row <= ushort.MaxValue) _steps[sid] = (ushort)row;
                row++;
            }
        }
        if (ClientTables.TableOrNull("MtxTypeGameSpecific") is { } mtxSpecific)
        {
            foreach (var m in mtxSpecific)
            {
                uint h = m.UInt("HASH32");
                string? dds = m.TextOrNull("DDSFile");
                if (h != 0 && !string.IsNullOrWhiteSpace(dds))
                    _iconByHash[h] = dds.Replace('\\', '/');
            }
        }
        if (ClientTables.TableOrNull("Hideouts") is { } hoTable)
        {
            int hRow = 0;
            foreach (var hr in hoTable)
            {
                string? img = hr.TextOrNull("HideoutImage");
                if (!string.IsNullOrWhiteSpace(img))
                    _hideoutImageByRow[hRow] = img.Replace('\\', '/');
                hRow++;
            }
        }
        if (_banners.Count == 0 && File.Exists(Path.Combine(mod.Folder, "content", "cosmeticnotices.json")))
            mod.Log("cosmeticdrops: using native LECE NMOD reward toasts (and no legacy challenge banners in base client.db)");
        mod.Log($"{_cosmetics.Count} cosmetics and {_hideouts.Count} hideouts from {_sources.Count} sources; mode {_c.Mode}{(_c.Enabled ? "" : " (off: everything owned)")}");

        RegisterToastHandshake(id);
        if (typeof(GameEvents).GetField("OwnedCosmetics")?.GetValue(null) is GameEvent<Func<Player, IReadOnlyList<InstanceMicrotransactions.Record>, IReadOnlyList<InstanceMicrotransactions.Record>>> owned)
            owned.Add(id, OwnedCosmetics);
        else mod.Log("this server has no GameEvents.OwnedCosmetics (the modding API's): every cosmetic stays owned");
        if (typeof(GameEvents).GetField("OwnedHideouts")?.GetValue(null) is GameEvent<Func<Player, IReadOnlyList<byte>, IReadOnlyList<byte>>> hideouts)
            hideouts.Add(id, OwnedHideouts);
        GameEvents.Drops.Add(id, Drops);
        GameEvents.ItemUse.Add(id, Use);
        if (typeof(GameEvents).GetField("ChestDrops")?.GetValue(null) is GameEvent<Action<Player, string, string, List<ItemDrops.Drop>>> chests)
            chests.Add(id, Chests);
        GameEvents.HeistCurioRoll.Add(id, OnHeistCurioRoll);
        GameEvents.MonsterKilled.Add(id, OnMonsterKilled);
        GameEvents.AreaTick.Add(id, GameEvents.Always(OnAreaTick));
        GameEvents.GroundItemPreparing.Add(id, OnGroundItemPreparing);
        GameEvents.MercenaryDuelResolved.Add(id, OnMercenaryDuelResolved);
        GameEvents.PlayerLeaving.Add(id, async (player, _) =>
        {
            ulong inst = player.InstanceNumber;
            _ritualRolled.TryRemove(inst, out var _);
            _mavenRolled.TryRemove(inst, out var _);
            _delveRolled.TryRemove(inst, out var _);
            _delveWasInProgress.TryRemove(inst, out var _);
            _ultimatumKills.TryRemove(inst, out var _);
            _blightInstances.TryRemove(inst, out var _);
            _blightCooldown.TryRemove(inst, out var _);
            _sanctumRoomOffers.TryRemove(inst, out var _);
            if (_sanctumLastSent.TryRemove(inst, out var prev) && prev.Available && player.HasClient && !player.Closed)
            {
                try { await PushSanctumOfferAsync(player, null, 0); } catch { }
            }
        });
        Func<Player, uint, Task<bool>> openBox = OpenMysteryBox;
        if (typeof(GameEvents).GetField("OpenMysteryBox")?.GetValue(null) is GameEvent<Func<Player, uint, Task<bool>>> openBoxEvent)
            openBoxEvent.Add(id, openBox);
        AppDomain.CurrentDomain.SetData(OpenMysteryBoxHookKey, openBox);
        GameEventOwners.Own(id, new DelegateRegistration(OpenMysteryBoxHookKey, openBox));
        GameEvents.Command(id, "cosmetics",
            "/cosmetics (what you own) | where <name> | sources | source <id> | owned [words] | missing [source] | sanctum | toast [name] | give <name> | sealed <name> | cache [n] | unlock <name>|all | lock <name>|all",
            Command);
    }

    static void RegisterLeceOverlays(string owner, Action<string> log)
    {
        if (Program.Items is not { } items) return;
        if (items.ById(SealedId) is not null && items.ById(CacheId) is not null) return;

        ContentRowMap? rowMap = null;
        try { rowMap = ContentRowMap.Load(); }
        catch (Exception e) { log($"cosmeticdrops: could not read content-row-map.json ({e.Message}); using fallback hashes"); }

        var template = items.ById("Metadata/Items/DivinationCards/DivinationCardDeck");
        IReadOnlyList<string> components = template?.Components is { Count: > 0 } tc ? tc : ["Base", "Usable", "Stack"];
        string cls = string.IsNullOrEmpty(template?.Class) ? "StackableCurrency" : template.Class;
        int classRow = template?.ClassRow >= 0 ? template.ClassRow : 30;
        int modDomain = template?.ModDomain ?? 43;
        ushort fallbackVisual = template?.VisualIdentity ?? 0;

        void RegisterOne(string itemId, string name, string patchKey, string visualId, string visualKey, ushort maxStack)
        {
            if (items.ById(itemId) is not null) return;
            var baseEntry = rowMap?.Find("BaseItemTypes", patchKey);
            var visEntry = rowMap?.Find("ItemVisualIdentity", visualKey);
            int row = baseEntry?.RowIndex ?? -1;
            uint hash = baseEntry?.Hash32 ?? ItemCatalog.ComputeHash32(itemId);
            ushort visualHash = visEntry?.Hash16 is { } vh && vh != 0
                ? vh
                : fallbackVisual != 0 ? fallbackVisual : (ushort)((hash ^ (hash >> 16)) & 0xFFFF | 1);

            ItemCatalog.RegisterVisualOverlay(owner, visualId, visualHash);
            ItemCatalog.RegisterOverlay(
                owner,
                new ItemCatalog.BaseType(
                    Row: row,
                    Id: itemId,
                    Name: name,
                    Hash: hash,
                    Width: 1,
                    Height: 1,
                    VisualIdentity: visualHash,
                    Components: components,
                    MaxCharges: 0,
                    Class: cls,
                    Stance: 0xFF,
                    DropLevel: 1,
                    MaxStack: maxStack,
                    FullStackRow: -1)
                {
                    GroundSize = 1,
                    ModDomain = modDomain,
                    ClassRow = classRow,
                },
                new ItemCatalog.BaseTypeOverlayOptions(
                    VisualIdentityId: visualId,
                    CurrencyAction: "create_random_divination_card"));
            if (ObjectTypes.FindOverlay(itemId) is null)
                ObjectTypes.RegisterOverlay(owner, new ObjectTypes.TypeOverlay(itemId, components));
        }

        RegisterOne(SealedId, "Sealed Cosmetic", "localexile_sealed_cosmetic",
            "LocalExileSealedCosmetic", "localexile_sealed_cosmetic_visual", 1);
        RegisterOne(CacheId, "Cosmetic Cache", "localexile_cosmetic_cache",
            "LocalExileCosmeticCache", "localexile_cosmetic_cache_visual", 20);
        log("cosmeticdrops: registered LECE runtime ItemCatalog/ObjectTypes overlays for Sealed Cosmetic and Cosmetic Cache");
    }

    /// <summary>The unlock chime (four rising bell notes, 1.6 s) the overlay plays, written by the mod itself: a copied .wav can
    /// arrive damaged, and this needs no file shipped. Rewritten when it is not the right size.</summary>
    // Saves made by 1.0.0 (in the mod's own folder): copied once to the new place; the old files stay as they were.
    void MoveOldSaves(string old)
    {
        try
        {
            if (!Directory.Exists(old)) return;
            foreach (string file in Directory.GetFiles(old, "*.json"))
            {
                string to = Path.Combine(_savesFolder, Path.GetFileName(file));
                if (!File.Exists(to)) { File.Copy(file, to); _log($"carried over the saved unlocks in {Path.GetFileName(file)}"); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log($"old saves not carried over: {e.Message}"); }
    }

    void WriteChime(string file)
    {
        const int rate = 44100, frames = 70560;
        try
        {
            if (File.Exists(file) && new FileInfo(file).Length == 44 + frames * 2) return;
            (double Start, double Hz)[] notes = [(0.0, 1318.5), (0.12, 1760.0), (0.24, 2093.0), (0.36, 2637.0)];
            using var w = new BinaryWriter(File.Create(file));
            w.Write("RIFF"u8); w.Write(36 + frames * 2); w.Write("WAVE"u8); w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(frames * 2);
            for (int i = 0; i < frames; i++)
            {
                double t = (double)i / rate, v = 0;
                foreach (var (start, hz) in notes)
                    if (t >= start)
                    {
                        double u = t - start, env = Math.Exp(-u * 3.2) * Math.Min(1, u * 80);
                        v += env * (Math.Sin(2 * Math.PI * hz * u) + 0.35 * Math.Sin(2 * Math.PI * hz * 2.01 * u) + 0.15 * Math.Sin(2 * Math.PI * hz * 3.02 * u));
                    }
                w.Write((short)(Math.Clamp(v * 0.22, -1, 1) * 32000));
            }
        }
        catch (Exception e) { _log($"the chime was not written: {e.Message}"); }
    }

    // ---- The catalogue (tools/make_cosmetics.py) ----

    /// <summary>Cosmetics other mods add to the game (Body Aura's body auras): each mod folder beside this one may have a
    /// cosmeticdrops.json with a "cosmetics" list in cosmetics.json's form. Only the ones the game data has (that mod's
    /// content applied) and this catalog does not are added; they drop like the rest.</summary>
    void LoadOtherMods(string ownFolder)
    {
        string? parent = Path.GetDirectoryName(Path.GetFullPath(ownFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (parent is null || !Directory.Exists(parent)) return;
        var known = new HashSet<uint>();
        try { foreach (var r in Game.Mtx.Owned) known.Add(r.MtxTypeHash); } catch (Exception) { }
        foreach (string dir in Directory.GetDirectories(parent).Order(StringComparer.OrdinalIgnoreCase))
        {
            string file = Path.Combine(dir, "cosmeticdrops.json");
            if (Path.GetFullPath(dir).Equals(Path.GetFullPath(ownFolder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) continue;
            int added = 0, absent = 0;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var e in doc.RootElement.GetProperty("cosmetics").EnumerateArray())
                {
                    uint hash = e.GetProperty("hash").GetUInt32();
                    if (_byHash.ContainsKey(hash)) continue;
                    if (known.Count > 0 && !known.Contains(hash)) { absent++; continue; }
                    var c = new Cosmetic
                    {
                        Index = _cosmetics.Count, Hash = hash, Name = e.GetProperty("name").GetString() ?? "",
                        Kind = e.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "",
                        Set = e.TryGetProperty("set", out var st) ? st.GetString() ?? "" : "",
                        Source = e.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.String ? src.GetString() : null,
                        Weight = e.TryGetProperty("weight", out var w) ? w.GetInt32() : 8,
                        Copies = e.TryGetProperty("copies", out var cp) ? cp.GetInt32() : 1,
                        Always = e.TryGetProperty("always", out var al) && al.GetBoolean(),
                        Value = e.TryGetProperty("value", out var v) ? v.GetInt32() : 0,
                    };
                    _cosmetics.Add(c);
                    _byHash.TryAdd(c.Hash, c);
                    added++;
                }
            }
            catch (Exception ex) { _log($"{file}: not read: {ex.Message}"); continue; }
            _log($"{Path.GetFileName(dir)}: {added} more cosmetic(s) drop" + (absent > 0 ? $" ({absent} not in the game data: start the game with the play button first)" : ""));
        }
    }

    void LoadCatalog(string file)
    {
        if (!File.Exists(file)) { _log("cosmetics.json is missing: nothing is locked"); return; }
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var root = doc.RootElement;
        foreach (var s in root.GetProperty("sources").EnumerateArray())
            _sources.Add(new(
                s.GetProperty("id").GetString()!,
                s.GetProperty("label").GetString()!,
                s.GetProperty("kind").GetString()!,
                [.. s.GetProperty("match").EnumerateArray().Select(m => m.GetString()!)],
                s.TryGetProperty("bossMatch", out var bm) && bm.ValueKind == JsonValueKind.Array
                    ? [.. bm.EnumerateArray().Select(m => m.GetString()!)]
                    : [],
                s.TryGetProperty("fallback", out var f) ? f.GetString() : null));
        foreach (var e in root.GetProperty("cosmetics").EnumerateArray())
        {
            var c = new Cosmetic
            {
                Index = _cosmetics.Count, Hash = e.GetProperty("hash").GetUInt32(), Name = e.GetProperty("name").GetString() ?? "",
                Kind = e.GetProperty("kind").GetString() ?? "", Set = e.TryGetProperty("set", out var st) ? st.GetString() ?? "" : "",
                Source = e.TryGetProperty("source", out var src) ? src.GetString() : null,
                Weight = e.TryGetProperty("weight", out var w) ? w.GetInt32() : 8,
                Copies = e.TryGetProperty("copies", out var cp) ? cp.GetInt32() : 1,
                Always = e.TryGetProperty("always", out var al) && al.GetBoolean(),
                Value = e.TryGetProperty("value", out var v) ? v.GetInt32() : 0,
            };
            _cosmetics.Add(c);
            _byHash.TryAdd(c.Hash, c);
        }
        foreach (var h in root.GetProperty("hideouts").EnumerateArray())
        {
            var hideout = new Hideout(h.GetProperty("row").GetInt32(), h.GetProperty("name").GetString() ?? "", h.GetProperty("kind").GetString() ?? "",
                h.GetProperty("source").GetString() ?? "", h.GetProperty("weight").GetInt32(),
                h.TryGetProperty("value", out var hv) ? hv.GetInt32() : 0);
            _hideouts.Add(hideout);
            _hideoutByRow[hideout.Row] = hideout;
        }
    }

    void LoadFreeUncatalogued()
    {
        _freeUncatalogued.Clear();
        _nonStackable.Clear();
        _openableMysteryBoxes.Clear();
        if (ClientTables.TableOrNull("MtxTypes") is { } table)
        {
            bool hasPerInstance = table.HasColumn("__col17");
            foreach (var row in table)
            {
                uint hash = row.UInt("HASH32");
                if (hash == 0) continue;
                if (hasPerInstance && row.BoolOrNull("__col17") == true)
                    _nonStackable.Add(hash);
                if (_byHash.ContainsKey(hash)) continue;
                string name = row.TextOrNull("Name") ?? "";
                if (name.StartsWith("[DNT", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("[UNUSED", StringComparison.OrdinalIgnoreCase)) continue;
                string mid = row.TextOrNull("Id") ?? "";
                if (mid.StartsWith("Metadata/Items/Hideout/", StringComparison.OrdinalIgnoreCase)
                    || mid.StartsWith("Metadata/Items/HideoutNPCs/", StringComparison.OrdinalIgnoreCase)
                    || mid.StartsWith("Metadata/Items/HideoutInteractables/", StringComparison.OrdinalIgnoreCase)
                    || mid.StartsWith("Metadata/Items/MicrotransactionCurrency/", StringComparison.OrdinalIgnoreCase)
                    || mid.Equals("Metadata/Items/Account/HideoutMusicPlayer", StringComparison.OrdinalIgnoreCase))
                    _freeUncatalogued.Add(hash);
            }
            if (ClientTables.TableOrNull("MysteryBoxes") is { } mysteryBoxes && mysteryBoxes.HasColumn("MtxTypesKey"))
            {
                foreach (var row in mysteryBoxes)
                    if (row.LongOrNull("MtxTypesKey") is long key && key is >= 0 and <= int.MaxValue && table.Row((int)key) is { } mtxRow)
                    {
                        uint hash = mtxRow.UInt("HASH32");
                        if (hash != 0) _openableMysteryBoxes.Add(hash);
                    }
            }
        }
        if (ClientTables.TableOrNull("StatisticTrackingMicrotransactions") is { } trackers
            && ClientTables.TableOrNull("MtxTypeGameSpecific") is { } specific
            && trackers.HasColumn("MtxTypeGameSpecific"))
        {
            foreach (var row in trackers)
                if (row.IntOrNull("MtxTypeGameSpecific") is { } idx && specific.Row(idx) is { } gs)
                {
                    uint hash = gs.UInt("HASH32");
                    if (hash != 0) _nonStackable.Add(hash);
                }
        }
    }

    Source? SourceById(string id) => _sources.FirstOrDefault(s => s.Id == id);

    /// <summary>Where a cosmetic drops now: a move from the settings, else its own source, else (content the server does not
    /// run) its fallback.</summary>
    string? SourceOf(Cosmetic c)
    {
        if (T.Moves is { Count: > 0 } moves && (moves.TryGetValue(c.Name, out var to) || moves.TryGetValue(c.Set, out to))) return to;
        return Resolve(c.Source);
    }

    string? Resolve(string? source) =>
        source is not null && T.FallbackUnbuilt && SourceById(source) is { Fallback: { } fb } ? fb : source;

    bool IsMysteryBox(Cosmetic c) => _openableMysteryBoxes.Contains(c.Hash)
        || c.Name.Contains("Mystery Box", StringComparison.OrdinalIgnoreCase);

    int CopiesOf(Cosmetic c, Save? save = null) => c.Kind == "Account" ? 1
        : IsMysteryBox(c)
            ? (save is not null && save.Cosmetics.Contains(c.Hash)
                ? Math.Clamp(Math.Max(save.Counts.GetValueOrDefault(c.Hash), 1), 1, 127)
                : 1)
        : _nonStackable.Contains(c.Hash) ? Math.Clamp(O.NonStackableCopies, 1, 127)
        : c.Kind == "Hideout Item"
            ? (save is not null && save.Cosmetics.Contains(c.Hash)
                ? Math.Clamp(Math.Max(save.Counts.GetValueOrDefault(c.Hash), O.DecorationsMin), 1, 127)
                : 1)
        : c.Always ? Math.Clamp(O.InvisibleCopies, 1, 127)
        : c.Kind == "Pet" ? Math.Clamp(O.PetCopies, 1, 127)
        : c.Kind is "Weapon Effect" or "Weapon Added Effect" ? Math.Clamp(O.WeaponEffectCopies, 1, 127)
        : Math.Clamp(Math.Max(O.Copies, c.Copies), 1, 127);

    /// <summary>Whether the account owns this cosmetic whatever it unlocked: the invisible ones, the always-owned names and kinds,
    /// decorations when they are not locked, mystery boxes when they do not drop.</summary>
    bool Free(Cosmetic c) => c.Always
        || O.AlwaysOwned?.Contains(c.Name, StringComparer.OrdinalIgnoreCase) == true
        || (O.AlwaysOwnedKinds ?? ["Account"]).Contains(c.Kind, StringComparer.OrdinalIgnoreCase)
        || (!O.Decorations && c.Kind == "Hideout Item");

    bool Droppable(Cosmetic c) => !Free(c)
        && (!IsMysteryBox(c) || (O.MysteryBoxes && (_openableMysteryBoxes.Count == 0 || _openableMysteryBoxes.Contains(c.Hash))))
        && (O.UpgradeScrolls || !IsUpgradeScroll(c))
        && (O.ShopConsumables || !IsShopConsumable(c))
        && (O.Fireworks || !IsFirework(c))
        && (c.Kind != "Consumable" || O.ConsumableWeight > 0)
        && (c.Kind is not ("Social Frame" or "Portrait") || O.PortraitWeight > 0)
        && (O.ExpiredPets || !IsExpiredPet(c));

    /// <summary>The shop's upgrade and convert scrolls (consumables that change another cosmetic: "Pet Upgrade Scroll",
    /// "Goddess Set Upgrade Scroll" ...): nothing to use them on here, so by default they don't drop.</summary>
    static bool IsUpgradeScroll(Cosmetic c) => c.Kind == "Consumable" && c.Name.Contains("Scroll", StringComparison.OrdinalIgnoreCase);

    /// <summary>Store-only / non-cosmetic service consumables (Stash Tabs, Tencent inventory expansions, Revive Coins,
    /// Salvage Fragments, Premium Messages, Passive Skill Refunds, etc.) that do nothing in LocalExile.</summary>
    static bool IsShopConsumable(Cosmetic c)
    {
        if (c.Kind != "Consumable") return false;
        string n = c.Name;
        return n.Contains("Tencent", StringComparison.OrdinalIgnoreCase)
            || n.EndsWith(" Tab", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Tab Temporary", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Salvage", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Revive Coin", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Premium Message", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Passive Skill Refund", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Gift Wrapping", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Grandmaster Export", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Recover Cosmetic", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Bowl Box", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Soul Box", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Firework consumables ("Classic Fireworks", "Gore Fireworks", "Win Fireworks", etc.).</summary>
    static bool IsFirework(Cosmetic c) => c.Kind == "Consumable" && c.Name.Contains("Fireworks", StringComparison.OrdinalIgnoreCase);

    /// <summary>"... Premium Expired Pet": a premium pet's lapsed copy; by default it doesn't drop.</summary>
    static bool IsExpiredPet(Cosmetic c) => c.Kind == "Pet" && c.Name.Contains("Expired", StringComparison.OrdinalIgnoreCase);

    bool Locked(Hideout h) => h.Kind == "bought" ? O.BoughtHideouts : O.FoundHideouts;

    // ---- Saves: per account, in the mod's saves folder ----

    static string AccountOf(Player player) => player.Character.Account ?? Program.PlayerOf(player).Character;

    Save SaveOf(Player player) => _saves.GetOrAdd(AccountOf(player), account =>
    {
        try
        {
            string file = SaveFile(account);
            if (File.Exists(file) && JsonSerializer.Deserialize<Save>(File.ReadAllText(file)) is { } s) return s;
        }
        catch (Exception e) { _log($"the save of {account} is not readable ({e.Message}): starting empty"); }
        return new Save();
    });

    string SaveFile(string account) => Path.Combine(_savesFolder, string.Concat(account.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_')) + ".json");

    void Write(Player player)
    {
        var save = SaveOf(player);
        try
        {
            Directory.CreateDirectory(_savesFolder);
            string file = SaveFile(AccountOf(player));
            string tmp = file + ".tmp";
            lock (save)
            {
                string json = JsonSerializer.Serialize(save);
                File.WriteAllText(tmp, json);
                File.Move(tmp, file, overwrite: true);
            }
        }
        catch (Exception e) { _log($"save not written: {e.Message}"); }
    }

    // ---- The hooks: what the account owns ----

    IReadOnlyList<InstanceMicrotransactions.Record> OwnedCosmetics(Player player, IReadOnlyList<InstanceMicrotransactions.Record> all)
    {
        if (!_c.Enabled || _cosmetics.Count == 0) return all;
        // A player the server drives (a bot, or a Player bots copy of one of your characters) owns what it wears: only
        // the copy's worn picks reach it, and those are the original's.
        if (!player.HasClient) return all;
        var save = SaveOf(player);
        var owned = new List<InstanceMicrotransactions.Record>(all.Count);
        lock (save)
            foreach (var r in all)
            {
                // The offline shop's grants (and what its mystery boxes gave).
                if (r.Id >= LocalShopIds && r.Id < GameEvents.ModCosmeticIds) { if (O.KeepShopGrants) owned.Add(r); continue; }
                if (!_byHash.TryGetValue(r.MtxTypeHash, out var c))
                {
                    if (_freeUncatalogued.Contains(r.MtxTypeHash)) owned.Add(r);
                    continue;
                }
                if (!Free(c) && !save.Cosmetics.Contains(c.Hash)) continue;
                owned.Add(r);
                int copies = CopiesOf(c, save);
                for (int k = 1; k < copies; k++) owned.Add(r with { Id = CopyId(c, k) });
            }
        return owned;
    }

    static uint CopyId(Cosmetic c, int k) => GameEvents.ModCosmeticIds + (uint)c.Index * 128 + (uint)k;

    IReadOnlyList<byte> OwnedHideouts(Player player, IReadOnlyList<byte> rows)
    {
        if (!_c.Enabled) return rows;
        var save = SaveOf(player);
        lock (save) return [.. rows.Where(r => !_hideoutByRow.TryGetValue(r, out var h) || !Locked(h) || save.Hideouts.Contains(r))];
    }

    // ---- Unlocking ----

    async Task Unlock(Player player, Cosmetic c, string how, bool forceReveal = false)
    {
        var save = SaveOf(player);
        bool fresh, mysteryBox = IsMysteryBox(c), decoration = c.Kind == "Hideout Item", stackableDecoration = decoration && !_nonStackable.Contains(c.Hash);
        int had, now, gained = 0;
        lock (save)
        {
            fresh = save.Cosmetics.Add(c.Hash);
            had = fresh ? 0 : CopiesOf(c, save);
            // Mystery boxes drop one at a time (never O.Copies) and stack up to 127 until opened.
            if (mysteryBox)
            {
                gained = 1;
                save.Counts[c.Hash] = Math.Min(127, had + 1);
            }
            // Stackable hideout decorations come several at a time, and more of one you have add up (127 at most).
            // Non-stackable / stat-tracking decorations render one tile per copy in the client, so keep them at NonStackableCopies.
            else if (stackableDecoration)
            {
                int lo = Math.Clamp(O.DecorationsMin, 1, 127), hi = Math.Clamp(Math.Max(O.DecorationsMax, O.DecorationsMin), 1, 127);
                gained = Random.Shared.Next(lo, hi + 1);
                save.Counts[c.Hash] = Math.Min(127, save.Counts.GetValueOrDefault(c.Hash) + gained);
            }
            now = CopiesOf(c, save);
        }
        if (fresh || mysteryBox || stackableDecoration) Write(player);
        if (Game.Mtx.ByHash(c.Hash) is { } record)
        {
            if (fresh || forceReveal)
                await Program.Send(player, InstanceMicrotransactions.RecordUpsert(record, false, false, forceReveal || N.InGame), $"cosmeticdrops: unlocked {c.Name}");
            else if (mysteryBox && now > 1)
                await Program.Send(player, InstanceMicrotransactions.RecordUpsert(record, false, false, false), $"cosmeticdrops: synced base {c.Name}");
            int startCopy = mysteryBox && !fresh ? 1 : Math.Max(1, had);
            for (int k = startCopy; k < now; k++)
            {
                bool revealCopy = mysteryBox && k == now - 1 && (forceReveal || N.InGame);
                await Program.Send(player, InstanceMicrotransactions.RecordUpsert(record with { Id = CopyId(c, k) }, false, false, revealCopy), $"cosmeticdrops: copy {k} of {c.Name}");
            }
        }
        string heading = mysteryBox ? "MYSTERY BOX"
            : stackableDecoration ? $"DECORATION{(gained == 1 ? "" : "S")} x{gained}"
            : fresh ? "COSMETIC UNLOCKED" : "ALREADY OWNED";
        string title = mysteryBox ? $"Mystery Box: {c.Name}{(now > 1 ? $" ({now} owned)" : "")}"
            : stackableDecoration ? $"Decoration{(gained == 1 ? "" : "s")}: {c.Name} x{gained}{(now > gained ? $" ({now} in all)" : "")}"
            : fresh ? $"Cosmetic unlocked: {c.Name}{(now > 1 ? $" (x{now})" : "")}" : $"Already owned: {c.Name}";
        string icon = _iconByHash.TryGetValue(c.Hash, out var dds) ? dds : DefaultSealedIcon;
        await Notice(player, heading, c.Name, title, $"{c.Kind} - {how}", icon, isUiImage: false, $"LocalExileCosmetic{c.Index}");
    }

    /// <summary>Opens a Mystery Box owned through Cosmetic Drops: consumes one copy from this account's save,
    /// removes the clicked MTX record from the client, and unlocks a non-box cosmetic reward with the reveal animation.</summary>
    async Task<bool> OpenMysteryBox(Player player, uint recordId)
    {
        if (!_c.Enabled || _cosmetics.Count == 0 || !player.HasClient) return false;
        // Real offline-shop grants belong to LocalShopFeature, not Cosmetic Drops.
        if (recordId >= LocalShopIds && recordId < GameEvents.ModCosmeticIds) return false;

        var save = SaveOf(player);
        Cosmetic? box = null;
        lock (save)
        {
            if (recordId >= GameEvents.ModCosmeticIds)
            {
                uint offset = recordId - GameEvents.ModCosmeticIds;
                int index = (int)(offset / 128), slot = (int)(offset % 128);
                if (slot > 0 && index >= 0 && index < _cosmetics.Count)
                {
                    var candidate = _cosmetics[index];
                    if (IsMysteryBox(candidate) && save.Cosmetics.Contains(candidate.Hash))
                        box = candidate;
                }
            }
            else if (Game.Mtx.Find(recordId) is { } baseRec && _byHash.TryGetValue(baseRec.MtxTypeHash, out var candidate)
                && IsMysteryBox(candidate) && save.Cosmetics.Contains(candidate.Hash))
            {
                box = candidate;
            }
            if (box is null) return false;

            int remaining = Math.Max(save.Counts.GetValueOrDefault(box.Hash), 1) - 1;
            if (remaining <= 0)
            {
                save.Counts.Remove(box.Hash);
                save.Cosmetics.Remove(box.Hash);
            }
            else
            {
                save.Counts[box.Hash] = remaining;
            }
        }

        Write(player);
        await Program.Send(player, InstanceMicrotransactions.RecordRemove(recordId), $"cosmeticdrops: consumed {box.Name} ({recordId})");

        int code = PickFrom(player, null, B.OnlyNew, Random.Shared, hideouts: false, priced: true, allowMysteryBoxes: false);
        if (code == 0) code = PickFrom(player, null, false, Random.Shared, hideouts: false, priced: true, allowMysteryBoxes: false);
        if (code > 0 && code <= _cosmetics.Count)
            await Unlock(player, _cosmetics[code - 1], $"from {box.Name}", forceReveal: true);
        return true;
    }

    async Task Unlock(Player player, Hideout h, string how)
    {
        var save = SaveOf(player);
        bool fresh;
        lock (save) fresh = save.Hideouts.Add(h.Row);
        if (fresh) Write(player);
        if (HideoutCatalog.Hideouts.FirstOrDefault(x => x.Row == h.Row) is { } ch && !HideoutCatalog.IsMtx(h.Row))
            await Game.UnlockHideoutForPlayer(player, ch.AreaId, $"cosmeticdrops: {how}");
        await Program.Send(player, InstanceMicrotransactions.Hideouts(GameEvents.HideoutsOwnedBy(player, Game.AccountSelectableHideoutRows(player))), $"cosmeticdrops: unlocked {h.Name}");
        string heading = fresh ? "HIDEOUT UNLOCKED" : "HIDEOUT ALREADY OWNED";
        string img = _hideoutImageByRow.TryGetValue(h.Row, out var hoImg) ? hoImg : DefaultSealedIcon;
        await Notice(player, heading, h.Name, fresh ? $"Hideout unlocked: {h.Name}" : $"Already owned: {h.Name}", $"Hideout - {how}", img, _hideoutImageByRow.ContainsKey(h.Row), $"LocalExileHideout{h.Row}");
    }

    async Task Notice(Player player, string heading, string itemName, string title, string detail, string icon, bool isUiImage, string? banner = null)
    {
        bool pluginToasted = false;
        var ch = Client.For(player);
        if (N.RewardToast && ch.Connected)
        {
            try
            {
                string payload = JsonSerializer.Serialize(new
                {
                    heading,
                    name = itemName,
                    detail,
                    icon,
                    isUiImage,
                    sound = N.Sound ? UnlockSoundPath : "",
                    durationSec = 6.0,
                });
                await SendNmodAsync(ch, NativeChannel, "UnlockToast", payload);
                pluginToasted = _toastPlugins.ContainsKey(ch.ConnectionId);
            }
            catch (Exception e) { _log($"toast send failed: {e.Message}"); }
        }

        // Legacy ContentPatch reward toast / banner fallback (if client data has LocalExileCosmetic* rows).
        bool legacyToasted = false;
        if (N.RewardToast && !pluginToasted && banner is not null && _steps.TryGetValue(banner.Replace("LocalExileCosmetic", "LocalExileCosmeticItem"), out ushort step))
        {
            await Program.Send(player, InstanceAchievements.AchievementItemComplete(step), $"cosmeticdrops: reward toast {banner}");
            legacyToasted = true;
        }
        if (N.Banner && !pluginToasted && !legacyToasted && banner is not null && _banners.TryGetValue(banner, out ushort row))
            await Program.Send(player, InstanceAchievements.AchievementComplete(row), $"cosmeticdrops: banner {banner}");
        if (N.Chat) await Program.PlayerOf(player).Tell($"* {title} ({detail})");
        if (N.Overlay && !pluginToasted && AppDomain.CurrentDomain.GetData("localexile.qol.toast") is Action<Player, string, string?> toast)
            toast(player, $"{title}\n{detail}", N.Sound ? UnlockSoundPath : null);
    }

    void RegisterToastHandshake(string owner)
    {
        Client.OnRuleset(owner, Client.DefaultRulesetId, async (channel, payload) =>
        {
            if (!TryDecodeNmod(payload.Span, out string envChannel, out string messageType, out string json))
                return false;
            if (envChannel == "__host" && messageType == "ClientHandshake")
            {
                if (HasToastPluginInHandshake(json))
                    _toastPlugins[channel.ConnectionId] = true;

                if (!HasExternalGatewayBus())
                {
                    string ack = JsonSerializer.Serialize(new
                    {
                        bridgeVersion = "1.3.0",
                        protocolVersion = 1,
                        hostRulesetId = Client.DefaultRulesetId,
                        preferredTransport = 1,
                        requiredMods = Array.Empty<string>(),
                        serverCapabilities = new[] { NativeChannel },
                        expectedContentRowMapDigest = (string?)null,
                    });
                    await SendNmodAsync(channel, "__host", "ServerHandshake", ack);
                }

                // If reconnecting / handshake finishes inside an active Divinia Merchant room, sync offer right away.
                var p = channel.Player;
                if (_sanctumRoomOffers.TryGetValue(p.InstanceNumber, out var pendingOffer)
                    && pendingOffer.Code != 0 && !pendingOffer.Purchased && IsDiviniaMerchantPresent(p))
                {
                    int aureus = ReadLiveSanctumAureus(p);
                    _sanctumLastSent[p.InstanceNumber] = (true, aureus);
                    await PushSanctumOfferAsync(p, pendingOffer, aureus);
                }
                return false;
            }

            if (envChannel == NativeChannel && messageType == "SanctumBuy")
            {
                await HandleSanctumButtonBuyAsync(channel.Player);
                return true;
            }
            return false;
        });
    }

    static bool HasExternalGatewayBus()
    {
        try
        {
            if (AppDomain.CurrentDomain.GetData("LocalExile.NativeMods.GatewayBus.v1") is not { } bus)
                return false;
            var prop = bus.GetType().GetProperty("Participants") ?? bus.GetType().GetProperty("Count");
            if (prop?.GetValue(bus) is int count) return count > 0;
            if (prop?.GetValue(bus) is System.Collections.ICollection col) return col.Count > 0;
            return true;
        }
        catch { return false; }
    }

    static bool HasToastPluginInHandshake(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!TryGetPropertyIgnoreCase(doc.RootElement, "installedMods", out var mods) || mods.ValueKind != JsonValueKind.Array)
                return false;
            foreach (var entry in mods.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object
                    && TryGetPropertyIgnoreCase(entry, "id", out var idProp)
                    && idProp.ValueKind == JsonValueKind.String
                    && string.Equals(idProp.GetString(), NativeChannel, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        catch { return false; }
    }

    static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    static bool TryDecodeNmod(ReadOnlySpan<byte> payload, out string envChannel, out string messageType, out string json)
    {
        envChannel = "";
        messageType = "";
        json = "";
        if (payload.Length < 22) return false;
        if (BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(0, 4)) != 0x4E4D4F44u) return false;
        int offset = 6; // skip magic(4) + version(2)

        int chanLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset, 2)); offset += 2;
        if (offset + chanLen + 2 > payload.Length) return false;
        envChannel = Encoding.UTF8.GetString(payload.Slice(offset, chanLen)); offset += chanLen;

        int typeLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset, 2)); offset += 2;
        if (offset + typeLen + 4 > payload.Length) return false;
        messageType = Encoding.UTF8.GetString(payload.Slice(offset, typeLen)); offset += typeLen;

        uint jsonLen = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(offset, 4)); offset += 4;
        if (jsonLen > int.MaxValue || offset + (int)jsonLen + 8 > payload.Length) return false;
        json = Encoding.UTF8.GetString(payload.Slice(offset, (int)jsonLen));
        return true;
    }

    Task SendNmodAsync(IClientChannel channel, string envChannel, string messageType, string json)
    {
        if (!channel.Connected || channel.Player.Closed || channel.Player.LeavingArea)
            return Task.CompletedTask;
        long seq = Interlocked.Increment(ref _nmodSeq);
        byte[] chanBytes = Encoding.UTF8.GetBytes(envChannel);
        byte[] typeBytes = Encoding.UTF8.GetBytes(messageType);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
        int total = 4 + 2 + 2 + chanBytes.Length + 2 + typeBytes.Length + 4 + jsonBytes.Length + 8;
        byte[] packet = new byte[total];
        Span<byte> span = packet.AsSpan();
        int offset = 0;
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), 0x4E4D4F44u); offset += 4;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), 1); offset += 2;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)chanBytes.Length); offset += 2;
        chanBytes.CopyTo(span.Slice(offset, chanBytes.Length)); offset += chanBytes.Length;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)typeBytes.Length); offset += 2;
        typeBytes.CopyTo(span.Slice(offset, typeBytes.Length)); offset += typeBytes.Length;
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), (uint)jsonBytes.Length); offset += 4;
        jsonBytes.CopyTo(span.Slice(offset, jsonBytes.Length)); offset += jsonBytes.Length;
        BinaryPrimitives.WriteInt64BigEndian(span.Slice(offset, 8), seq);
        return channel.SendRuleset(Client.DefaultRulesetId, packet, $"cosmeticdrops: {messageType}");
    }

    void Say(Player player, string text) => _ = Task.Run(async () =>
    {
        try { await Program.PlayerOf(player).Tell(text); } catch (Exception e) { _log($"not told: {e.Message}"); }
    });

    // ---- Drops ----

    string AreaId(Player player) => Game.MapRunOf(player)?.Area.Id ?? player.Layout.Id;
    string AreaName(Player player) => Game.MapRunOf(player)?.Area.Name ?? _areaNames.GetValueOrDefault(player.Layout.Id, player.Layout.Id);

    /// <summary>The sources this kill can drop from, each with its chance (1 in X, after the source's multiplier).</summary>
    List<(Source Source, double OneIn)> SourcesFor(Player player, MonsterInfo monster)
    {
        var found = new List<(Source, double)>();
        string variety = monster.VarietyId, areaId = AreaId(player), areaName = AreaName(player);
        bool inMap = Game.MapRunOf(player) is { Atlas: true };
        bool boss = monster.Rarity == MonsterRarity.Unique;
        double ByRarity() => monster.Rarity switch
        {
            MonsterRarity.Unique => T.MapBoss, MonsterRarity.Rare => T.Rare, MonsterRarity.Magic => T.Magic, _ => T.Normal,
        };
        bool tileset = false;
        foreach (var s in _sources)
        {
            double oneIn = s.Kind switch
            {
                "boss" when boss && s.Match.Any(m => variety.Contains(m, StringComparison.OrdinalIgnoreCase)) => T.Pinnacle,
                "special" when boss && s.Id == "maven_crucible" && areaId.Equals("MavenHub", StringComparison.OrdinalIgnoreCase) => Math.Max(1, T.LeagueBoss * 2.0),
                "monster" when boss && MatchesBoss(variety, s.BossMatch) => T.LeagueBoss > 0 ? T.LeagueBoss : ByRarity(),
                "area" when boss && MatchesBoss(variety, s.BossMatch) => T.LeagueBoss > 0 ? T.LeagueBoss : ByRarity(),
                "monster" when s.Match.Any(m => variety.Contains(m, StringComparison.OrdinalIgnoreCase)) => ByRarity() / Math.Max(0.01, T.LeagueMonsters),
                "area" when s.Match.Any(m => areaId.Contains(m, StringComparison.OrdinalIgnoreCase) || areaName.Contains(m, StringComparison.OrdinalIgnoreCase)) => ByRarity(),
                "mapboss" when boss && inMap => T.MapBoss,
                _ => 0,
            };
            if (oneIn <= 0) continue;
            if (s.Kind == "area" && s.Id != "delve") tileset = true;
            found.Add((s, oneIn / Multiplier(s.Id)));
        }
        // A map no tileset's words name still has one, chosen by its name.
        if (!tileset && inMap && T.TilesetForOtherMaps)
        {
            var tilesets = _sources.Where(s => s.Kind == "area" && s.Id != "delve").ToList();
            if (tilesets.Count > 0)
            {
                var s = tilesets[(int)(StableHash(areaId) % (uint)tilesets.Count)];
                found.Add((s, ByRarity() / Multiplier(s.Id)));
            }
        }
        return [.. found.Where(f => !double.IsInfinity(f.Item2) && f.Item2 > 0)];
    }

    double Multiplier(string source) => T.Sources is { } m && m.TryGetValue(source, out double x) ? Math.Max(0, x) : 1.0;

    static bool MatchesBoss(string variety, string[] patterns)
    {
        if (patterns.Length == 0 || string.IsNullOrEmpty(variety)) return false;
        if (variety.Contains("Daemon", StringComparison.OrdinalIgnoreCase)
            || variety.Contains("Totem", StringComparison.OrdinalIgnoreCase)
            || variety.Contains("Minion", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (string pat in patterns)
        {
            if (pat.Contains(".*"))
            {
                if (Regex.IsMatch(variety, pat, RegexOptions.IgnoreCase)) return true;
            }
            else if (variety.Contains(pat, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    static uint StableHash(string s)
    {
        uint h = 2166136261;
        foreach (char ch in s) h = (h ^ ch) * 16777619;
        return h;
    }

    /// <summary>One cosmetic or hideout of this source, by weight (only ones not owned, when the setting says): the Charges code
    /// a Sealed Cosmetic carries, or 0 for none.</summary>
    int PickFrom(Player player, string? source, bool onlyNew, Random rng, bool hideouts = true, bool priced = false, bool allowMysteryBoxes = true)
    {
        var save = SaveOf(player);
        var pool = new List<(int Code, int Weight)>();
        lock (save)
        {
            int decorationCap = Math.Min(127, O.DecorationsMin >= 100 ? O.DecorationsMin : 127);
            foreach (var c in _cosmetics)
                if (Droppable(c) && (allowMysteryBoxes || !IsMysteryBox(c)) && (source is null || SourceOf(c) == source) && !(onlyNew && save.Cosmetics.Contains(c.Hash)
                    && (c.Kind != "Hideout Item" || Math.Max(save.Counts.GetValueOrDefault(c.Hash), O.DecorationsMin) >= decorationCap)
                    && (!IsMysteryBox(c) || Math.Max(save.Counts.GetValueOrDefault(c.Hash), 1) >= 127)))
                    pool.Add((c.Index + 1, Weigh(c.Weight, c.Value, priced, c.Kind)));
            if (hideouts)
                foreach (var h in _hideouts)
                    if (Locked(h) && (source is null || Resolve(h.Source) == source) && !(onlyNew && save.Hideouts.Contains(h.Row)))
                        pool.Add((HideoutCode + h.Row, Weigh(h.Weight, h.Value, priced)));
        }
        if (pool.Count == 0) return 0;
        int at = rng.Next(pool.Sum(p => p.Weight));
        foreach (var (code, weight) in pool) { if (at < weight) return code; at -= weight; }
        return pool[^1].Code;
    }

    /// <summary>A pick's weight: its kind's (scaled down for consumables and portrait frames), and from a Cosmetic Cache
    /// also its price (shop points; unpriced supporter/challenge items use a neutral 150-point baseline so they do not
    /// overwhelm shop armour/weapon/portal/pet skins).</summary>
    int Weigh(int weight, int value, bool priced, string? kind = null)
    {
        double kindMult = kind switch
        {
            "Consumable" => Math.Max(0, O.ConsumableWeight),
            "Social Frame" or "Portrait" => Math.Max(0, O.PortraitWeight),
            _ => 1.0,
        };
        if (kindMult <= 0) return 0;
        double w = Math.Max(1, weight) * 100 * kindMult;
        if (priced && B.PriceWeights)
        {
            int effectiveValue = value > 0 ? value : 150;
            w *= Math.Pow(100.0 / (100 + effectiveValue), Math.Max(0, B.PriceStrength));
        }
        return Math.Max(1, (int)Math.Round(w));
    }

    string NameOf(int code) => code >= HideoutCode
        ? _hideoutByRow.TryGetValue(code - HideoutCode, out var h) ? h.Name + " (hideout)" : "a hideout"
        : code > 0 && code <= _cosmetics.Count ? _cosmetics[code - 1].Name : "a cosmetic";

    Item? Sealed(Player player, int code) =>
        Game.ItemsFor(player).Find(SealedId) is { Supported: true } type ? ItemCatalog.Create(type) with { Charges = code } : null;

    Item? Cache(Player player, int count = 1) =>
        Game.ItemsFor(player).Find(CacheId) is { Supported: true } type ? ItemCatalog.Create(type) with { StackSize = (ushort)Math.Clamp(count, 1, type.MaxStack) } : null;

    void Drops(DropRoll d)
    {
        if (!_c.Enabled || _cosmetics.Count == 0) return;
        var player = d.Player;
        var rng = Random.Shared;
        double quantity = Math.Max(0, d.Quantity);
        if (Targeting)
            foreach (var (source, oneIn) in SourcesFor(player, d.Monster))
            {
                if (rng.NextDouble() * oneIn >= quantity) continue;
                int code = PickFrom(player, source.Id, T.OnlyNew, rng);
                if (code == 0) continue;
                Deliver(player, code, d.Made, $"from {source.Label}", SealedNote(player, source, d.Monster));
            }
        if (Boxes)
        {
            int oneIn = d.Monster.Rarity switch { MonsterRarity.Unique => B.Bosses, MonsterRarity.Rare => B.Rare, MonsterRarity.Magic => B.Magic, _ => B.Normal };
            if (oneIn > 0 && rng.NextDouble() * oneIn < quantity && Cache(player) is { } cache)
            {
                d.Made.Add(cache);
                if (N.AnnounceDrops) Say(player, "* A Cosmetic Cache dropped.");
            }
        }
    }

    /// <summary>A target-farmed find: a Sealed Cosmetic among the drops, or (with SealedItem off) unlocked at once.</summary>
    void Deliver(Player player, int code, List<Item> into, string how, string? note = null)
    {
        if (T.SealedItem && Sealed(player, code) is { } item)
        {
            if (note is not null) item = item with { Note = note };
            into.Add(item);
            if (N.AnnounceDrops) Say(player, $"* A Sealed Cosmetic dropped {how}.");
            return;
        }
        _ = Task.Run(() => UnlockCode(player, code, how));
    }

    /// <summary>The note a Sealed Cosmetic carries (shown on the item): what dropped it, and how much of that source's
    /// collection this account has unlocked, so it can be finished there. Null with the setting off.</summary>
    string? SealedNote(Player player, Source source, MonsterInfo monster)
    {
        if (!T.SealedNote) return null;
        var (owned, total) = Collection(player, source.Id);
        string who = string.IsNullOrWhiteSpace(monster.Name) || string.Equals(monster.Name, source.Label, StringComparison.OrdinalIgnoreCase)
            ? source.Label : $"{monster.Name} ({source.Label})";
        return $"Dropped by {who}. Its collection: {total} cosmetics, {owned} unlocked before this one";
    }

    /// <summary>How many of a source's cosmetics and hideouts the account has unlocked, and how many drop there.</summary>
    (int Owned, int Total) Collection(Player player, string source)
    {
        var save = SaveOf(player);
        int owned = 0, total = 0;
        lock (save)
        {
            foreach (var c in _cosmetics)
                if (Droppable(c) && SourceOf(c) == source) { total++; if (save.Cosmetics.Contains(c.Hash)) owned++; }
            foreach (var h in _hideouts)
                if (Locked(h) && Resolve(h.Source) == source) { total++; if (save.Hideouts.Contains(h.Row)) owned++; }
        }
        return (owned, total);
    }

    async Task UnlockCode(Player player, int code, string how)
    {
        try
        {
            if (code >= HideoutCode && _hideoutByRow.TryGetValue(code - HideoutCode, out var h)) await Unlock(player, h, how);
            else if (code > 0 && code <= _cosmetics.Count) await Unlock(player, _cosmetics[code - 1], how);
        }
        catch (Exception e) { _log($"unlock failed: {e.Message}"); }
    }

    void Chests(Player player, string kind, string id, List<ItemDrops.Drop> drops)
    {
        if (!_c.Enabled) return;
        var rng = Random.Shared;

        if (kind.EndsWith("strongbox", StringComparison.Ordinal))
        {
            string areaId = AreaId(player), areaName = AreaName(player);
            bool inHogm = areaId.Contains("PromenadeUnique", StringComparison.OrdinalIgnoreCase)
                || areaId.Contains("Tier4_6Unique", StringComparison.OrdinalIgnoreCase)
                || areaName.Contains("Hall of Grandmasters", StringComparison.OrdinalIgnoreCase);

            if (inHogm && Targeting && T.GrandmastersChest > 0)
            {
                double hogmMult = Multiplier("hall_of_grandmasters");
                if (hogmMult > 0 && rng.NextDouble() * (T.GrandmastersChest / hogmMult) < 1.0)
                {
                    int code = PickFrom(player, "hall_of_grandmasters", T.OnlyNew, rng);
                    if (code == 0) code = PickFrom(player, "strongboxes", T.OnlyNew, rng);
                    var made = new List<Item>();
                    if (code != 0) Deliver(player, code, made, "from the Hall of Grandmasters vault", "Reward Chest in The Hall of Grandmasters.");
                    foreach (var item in made)
                        if (Game.ItemsFor(player).ByHash(item.TypeHash) is { } type) drops.Add(new ItemDrops.Drop(item, type));
                }
            }
            else
            {
                double sbMult = Multiplier("strongboxes");
                if (Targeting && T.Strongbox > 0 && sbMult > 0 && rng.NextDouble() * (T.Strongbox / sbMult) < 1.0)
                {
                    int code = PickFrom(player, "strongboxes", T.OnlyNew, rng);
                    if (code == 0) code = PickFrom(player, TilesetHere(player), T.OnlyNew, rng);
                    var made = new List<Item>();
                    if (code != 0) Deliver(player, code, made, "from the strongbox", "Found inside a Strongbox.");
                    foreach (var item in made)
                        if (Game.ItemsFor(player).ByHash(item.TypeHash) is { } type) drops.Add(new ItemDrops.Drop(item, type));
                }
            }

            if (Boxes && B.Strongbox > 0 && rng.Next(B.Strongbox) == 0 && Cache(player) is { } cache && Game.ItemsFor(player).ByHash(cache.TypeHash) is { } ct)
            {
                drops.Add(new ItemDrops.Drop(cache, ct));
                if (N.AnnounceDrops) Say(player, "* A Cosmetic Cache was in the strongbox.");
            }
            return;
        }

        if (!Targeting || T.Strongbox <= 0) return;
        string? chestSource = kind switch
        {
            "heist_cache" => "heist",
            "vaal_vessel" => "atziri",
            "chest" when AreaId(player).Contains("Deepwater", StringComparison.OrdinalIgnoreCase) => "deepwater",
            "chest" when AreaId(player).Contains("Labyrinth", StringComparison.OrdinalIgnoreCase) => "labyrinth",
            _ => null,
        };
        if (chestSource is null) return;
        double mult = Multiplier(chestSource);
        if (mult > 0 && rng.NextDouble() * (T.Strongbox / mult) < 1.0)
        {
            int code = PickFrom(player, chestSource, T.OnlyNew, rng);
            if (code != 0)
            {
                var made = new List<Item>();
                Deliver(player, code, made, $"from {SourceById(chestSource)?.Label ?? chestSource}");
                foreach (var item in made)
                    if (Game.ItemsFor(player).ByHash(item.TypeHash) is { } type) drops.Add(new ItemDrops.Drop(item, type));
            }
        }
    }

    // ---- Additional League & Boss Mechanic Hooks ----

    void OnHeistCurioRoll(HeistCurioRollContext ctx)
    {
        if (!_c.Enabled || !Targeting || T.HeistCurio <= 0 || ctx.Offers.Count == 0) return;
        double mult = Multiplier("heist");
        if (mult <= 0 || ctx.Random.NextDouble() * (T.HeistCurio / mult) >= 1.0) return;

        int code = PickFrom(ctx.Player, "heist", T.OnlyNew, ctx.Random);
        if (code == 0) return;
        if (Sealed(ctx.Player, code) is not { } item) return;
        var sealedType = Game.ItemsFor(ctx.Player).ByHash(item.TypeHash);
        if (sealedType is null) return;

        if (T.SealedNote)
            item = item with { Note = $"Grand Heist Curio Display: {NameOf(code)}" };

        var offer = ctx.Offers[0];
        offer.Item = item;
        offer.Type = sealedType;
        offer.Category = "Cosmetic";
        offer.Label = $"Sealed Cosmetic ({NameOf(code)})";
    }

    async Task OnMonsterKilled(MonsterKill kill)
    {
        if (!_c.Enabled || !Targeting || _cosmetics.Count == 0) return;
        var player = kill.Player;
        if (!player.HasClient) return;
        var m = kill.Monster;
        string variety = m.VarietyId ?? "";
        string areaId = AreaId(player);
        ulong inst = player.InstanceNumber;

        // Track Blight encounters for Blight chest ground drops
        if (variety.Contains("LeagueBlight", StringComparison.OrdinalIgnoreCase))
            _blightInstances[inst] = 1;

        // 1. Ritual Tribute window injection (once per Ritual map/instance)
        if (T.RitualWindow > 0 && (variety.Contains("LeagueRitual", StringComparison.OrdinalIgnoreCase) || variety.Contains("VoodooKingBoss", StringComparison.OrdinalIgnoreCase)))
        {
            if (_ritualRolled.TryAdd(inst, 1))
            {
                double rMult = Multiplier("ritual");
                if (rMult > 0 && Random.Shared.NextDouble() * (T.RitualWindow / rMult) < 1.0)
                    TryInjectRitualCosmetic(player);
            }
        }

        // 2. Ultimatum wave batch rewards (regular Ultimatum waves cancel Drops)
        if (T.UltimatumReward > 0 && variety.Contains("LeagueUltimatum", StringComparison.OrdinalIgnoreCase) && !variety.Contains("TrialMasterBoss", StringComparison.OrdinalIgnoreCase))
        {
            int count = _ultimatumKills.AddOrUpdate(inst, 1, (_, prev) => prev + 1);
            if (count % 15 == 0)
            {
                double uMult = Multiplier("ultimatum");
                if (uMult > 0 && Random.Shared.NextDouble() * (T.UltimatumReward / uMult) < 1.0)
                    await DropSpecialAtPlayerAsync(player, "ultimatum", "from the Ultimatum Trial", "Claimed during an Ultimatum Trial.");
            }
        }

        // 3. Einhar Blood Altar Beastcraft completion (Menagerie_Hub arena cleared)
        if (T.Beastcraft > 0 && areaId.Equals("Menagerie_Hub", StringComparison.OrdinalIgnoreCase))
        {
            bool anyLivingHostile = player.Area.Monsters.Values.Any(mon => mon.Hostile && !mon.Dead);
            if (!anyLivingHostile)
            {
                string charKey = Program.CharacterName(player);
                var now = DateTime.UtcNow;
                bool cooledDown = !_beastcraftCooldown.TryGetValue(charKey, out var last) || (now - last).TotalSeconds >= 3.0;
                if (cooledDown)
                {
                    _beastcraftCooldown[charKey] = now;
                    double bMult = Multiplier("bestiary");
                    if (bMult > 0 && Random.Shared.NextDouble() * (T.Beastcraft / bMult) < 1.0)
                        await DropSpecialAtPlayerAsync(player, "bestiary", "from Einhar's Blood Altar", "Rewarded by Einhar for a Blood Altar Beastcraft.");
                }
            }
        }

        // 4. Maven's Crucible completion (last Unique boss in MavenHub defeated)
        if (T.MavenCrucible > 0 && areaId.Equals("MavenHub", StringComparison.OrdinalIgnoreCase) && m.Rarity == MonsterRarity.Unique)
        {
            bool anyLivingBoss = player.Area.Monsters.Values.Any(mon => mon.Rarity == MonsterRarity.Unique && !mon.Dead);
            if (!anyLivingBoss && _mavenRolled.TryAdd(inst, 1))
            {
                double mMult = Multiplier("maven_crucible");
                if (mMult > 0 && Random.Shared.NextDouble() * (T.MavenCrucible / mMult) < 1.0)
                {
                    string? invId = MapBossFights.Current.InvitationOf(Game.MapRunOf(player)?.ItemRow ?? -1)?.Id;
                    string invLabel = invId switch
                    {
                        "Atlas5" => "10-Way Crucible",
                        "Void1" => "The Formed",
                        "Void2" => "The Twisted",
                        "Void3" => "The Forgotten",
                        "Void4" => "The Remembered",
                        "Void5" => "The Feared",
                        "Void6" => "The Elderslayers",
                        _ => "Maven's Crucible",
                    };
                    await DropSpecialAtPlayerAsync(player, "maven_crucible", $"from {invLabel}", $"Awarded upon completing {invLabel}.");
                }
            }
        }
    }

    async Task OnAreaTick(Player player, double dt)
    {
        if (!_c.Enabled || !Targeting || !player.HasClient) return;
        string areaId = AreaId(player);
        ulong inst = player.InstanceNumber;

        // Delve node completion detection in Delve_Main
        if (T.DelveNode > 0 && areaId.Equals("Delve_Main", StringComparison.OrdinalIgnoreCase))
        {
            bool inProgress = Game.ClientHasQuestFlag(player, "DelveInProgress");
            bool pathComplete = Game.ClientHasQuestFlag(player, "DelvePathComplete");
            bool wasInProgress = _delveWasInProgress.GetValueOrDefault(inst);
            if (inProgress) _delveWasInProgress[inst] = true;

            if ((pathComplete || (wasInProgress && !inProgress)) && _delveRolled.TryAdd(inst, 1))
            {
                double dMult = Multiplier("delve");
                if (dMult > 0 && Random.Shared.NextDouble() * (T.DelveNode / dMult) < 1.0)
                    await DropSpecialAtPlayerAsync(player, "delve", "from the Azurite Mine", "Uncovered upon completing a Delve node.");
            }
        }

        // Sanctum Divinia Merchant room offer: roll once per merchant room and sync native LECE button under her trades
        if (T.SanctumAureusCost > 0 && T.SanctumMerchant > 0
            && areaId.Contains("Sanctum", StringComparison.OrdinalIgnoreCase)
            && !areaId.Contains("SanctumFoyer", StringComparison.OrdinalIgnoreCase)
            && !areaId.Equals("SanctumLycia2", StringComparison.OrdinalIgnoreCase)
            && IsDiviniaMerchantPresent(player))
        {
            var offer = _sanctumRoomOffers.GetOrAdd(inst, _ => RollSanctumMerchantOffer(player));
            if (offer.Code != 0 && !offer.Purchased)
            {
                int aureus = ReadLiveSanctumAureus(player);
                if (!_sanctumLastSent.TryGetValue(inst, out var prev) || !prev.Available || prev.Aureus != aureus)
                {
                    _sanctumLastSent[inst] = (true, aureus);
                    await PushSanctumOfferAsync(player, offer, aureus);
                }
            }
            else if (_sanctumLastSent.TryGetValue(inst, out var prev) && prev.Available)
            {
                _sanctumLastSent[inst] = (false, 0);
                await PushSanctumOfferAsync(player, null, 0);
            }
        }
    }

    Item OnGroundItemPreparing(Player player, Item item)
    {
        if (!_c.Enabled || !Targeting || T.BlightChest <= 0 || !player.HasClient) return item;
        ulong inst = player.InstanceNumber;
        if (!_blightInstances.ContainsKey(inst) && !AreaId(player).Contains("Blight", StringComparison.OrdinalIgnoreCase))
            return item;
        if (Game.ItemsFor(player).ByHash(item.TypeHash)?.Id is SealedId or CacheId)
            return item;

        var now = DateTime.UtcNow;
        if (_blightCooldown.TryGetValue(inst, out var last) && (now - last).TotalSeconds < 4.0)
            return item;
        _blightCooldown[inst] = now;

        double blMult = Multiplier("blight");
        if (blMult > 0 && Random.Shared.NextDouble() * (T.BlightChest / blMult) < 1.0)
            _ = Task.Run(() => DropSpecialAtPlayerAsync(player, "blight", "from a Blight chest", "Recovered from a Blight reward cyst."));
        return item;
    }

    async Task OnMercenaryDuelResolved(MercenaryDuelOutcome outcome)
    {
        if (!_c.Enabled || !Targeting || T.MercenaryDuel <= 0 || !outcome.Won) return;
        double mmMult = Multiplier("mercenaries");
        if (mmMult > 0 && Random.Shared.NextDouble() * (T.MercenaryDuel / mmMult) < 1.0)
            await DropSpecialAtPlayerAsync(outcome.Player, "mercenaries", $"from Mercenary {outcome.DisplayName}", $"Claimed after defeating {outcome.DisplayName}.");
    }

    async Task DropSpecialAtPlayerAsync(Player player, string sourceId, string how, string? note)
    {
        try
        {
            int code = PickFrom(player, sourceId, T.OnlyNew, Random.Shared);
            if (code == 0) return;
            if (T.SealedItem && Sealed(player, code) is { } item)
            {
                if (T.SealedNote && !string.IsNullOrEmpty(note))
                {
                    var (owned, total) = Collection(player, sourceId);
                    item = item with { Note = $"{note} Its collection: {total} cosmetics, {owned} unlocked before this one" };
                }
                var (x, y) = Program.PlayerOf(player).Position;
                var lying = new WorldItemObject(x, y, item);
                uint groundId = player.Instance.Ground.Add(lying, player);
                await Game.SendGroundItem(player, groundId, lying, $"cosmeticdrops: 0x02bb {sourceId} drop 0x{groundId:x}", justDropped: true);
                if (N.AnnounceDrops) Say(player, $"* A Sealed Cosmetic dropped {how}.");
            }
            else
            {
                await UnlockCode(player, code, how);
            }
        }
        catch (Exception ex) { _log($"special drop failed ({sourceId}): {ex.Message}"); }
    }

    void TryInjectRitualCosmetic(Player player)
    {
        try
        {
            int code = PickFrom(player, "ritual", T.OnlyNew, Random.Shared);
            if (code == 0) return;
            if (Sealed(player, code) is not { } sealedItem) return;
            if (T.SealedNote)
            {
                var (owned, total) = Collection(player, "ritual");
                sealedItem = sealedItem with { Note = $"Ritual Altar Tribute Offering ({NameOf(code)}). Collection: {owned}/{total} owned." };
            }

            var stash = Game.PersonalStashOf(player);
            string? raw = stash.ModuleData("ritual.deferred");
            var list = string.IsNullOrWhiteSpace(raw)
                ? new List<RitualDeferredEntry>()
                : (JsonSerializer.Deserialize<List<RitualDeferredEntry>>(raw, CharacterSaves.Opts) ?? []);

            uint sealedHash = Game.ItemsFor(player).ByHash(sealedItem.TypeHash)?.Hash ?? sealedItem.TypeHash;
            if (list.Any(e => e.Item.Type == sealedHash)) return; // Already one waiting in Ritual window

            var savedItem = CharacterSaves.ToSaved(sealedItem, Game.ItemsFor(player).Mods);
            list.Add(new RitualDeferredEntry(Guid.NewGuid(), savedItem, 2200, 2200, CooldownMaps: 0, MissedCount: 0));
            string encoded = JsonSerializer.Serialize(list, CharacterSaves.Opts);
            stash.ChangeModuleData("ritual.deferred", _ => encoded);
            if (N.AnnounceDrops) Say(player, "* A Sealed Cosmetic has been offered in your Ritual Tribute window (2,200 Tribute)!");
        }
        catch (Exception ex) { _log($"ritual offer inject failed: {ex.Message}"); }
    }

    (string Icon, bool IsUiImage) ResolveCosmeticVisual(int code)
    {
        if (code >= HideoutCode && _hideoutByRow.TryGetValue(code - HideoutCode, out var h))
            return _hideoutImageByRow.TryGetValue(h.Row, out var hoImg) ? (hoImg, true) : (DefaultSealedIcon, false);
        if (code > 0 && code <= _cosmetics.Count)
        {
            var c = _cosmetics[code - 1];
            return (_iconByHash.TryGetValue(c.Hash, out var dds) ? dds : DefaultSealedIcon, false);
        }
        return (DefaultSealedIcon, false);
    }

    SanctumOfferState RollSanctumMerchantOffer(Player player)
    {
        if (T.SanctumAureusCost <= 0 || T.SanctumMerchant <= 0) return SanctumOfferState.None;
        double sMult = Multiplier("sanctum");
        if (sMult <= 0 || Random.Shared.NextDouble() * (T.SanctumMerchant / sMult) >= 1.0)
            return SanctumOfferState.None;
        int code = PickFrom(player, "sanctum", T.OnlyNew, Random.Shared);
        if (code == 0) return SanctumOfferState.None;
        var (icon, isUiImage) = ResolveCosmeticVisual(code);
        return new SanctumOfferState(code, NameOf(code), icon, isUiImage, T.SanctumAureusCost);
    }

    void EnsureSanctumReflection()
    {
        if (_sanctumRefResolved) return;
        foreach (var d in GameEvents.NpcTalk.All)
        {
            var target = d.Target;
            if (target is null) continue;
            var t = target.GetType();
            if (t.FullName != "GameServer.Modules.Sanctum.SanctumEncounter") continue;
            _sanctumEncounter = target;
            _sanctumSessionOf = t.GetMethod("SessionOf", BindingFlags.Instance | BindingFlags.Public);
            _sanctumLoadRun = t.GetMethod("LoadRun", BindingFlags.Instance | BindingFlags.Public);
            _sanctumSaveRun = t.GetMethod("SaveRun", BindingFlags.Instance | BindingFlags.Public);
            _sanctumFlushRun = t.GetMethod("FlushRun", BindingFlags.Instance | BindingFlags.Public);
            var wireType = t.Assembly.GetType("GameServer.Modules.Sanctum.SanctumWire");
            _sanctumSyncCombatHud = wireType?.GetMethod("SyncCombatHud", BindingFlags.Static | BindingFlags.Public);
            var runType = t.Assembly.GetType("GameServer.Modules.Sanctum.SanctumRun");
            _sanctumRunAureusProp = runType?.GetProperty("Aureus", BindingFlags.Instance | BindingFlags.Public);
            var sessionType = t.Assembly.GetType("GameServer.Modules.Sanctum.SanctumEncounter+RoomSession");
            _sanctumSessionRewardTypeProp = sessionType?.GetProperty("RewardType", BindingFlags.Instance | BindingFlags.Public);
            _sanctumSessionClearedProp = sessionType?.GetProperty("Cleared", BindingFlags.Instance | BindingFlags.Public);
            _sanctumRefResolved = true;
            return;
        }
    }

    bool IsDiviniaMerchantPresent(Player player)
    {
        try
        {
            lock (player.Npcs)
            {
                foreach (var npc in player.Npcs.Values)
                {
                    if (npc.Npc.Id.Equals("Metadata/NPC/League/Sanctum/SanctumNPCMerchant", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch { }

        EnsureSanctumReflection();
        if (_sanctumEncounter is not null && _sanctumSessionOf is not null
            && _sanctumSessionRewardTypeProp is not null && _sanctumSessionClearedProp is not null)
        {
            try
            {
                var session = _sanctumSessionOf.Invoke(_sanctumEncounter, [player]);
                if (session is not null
                    && _sanctumSessionRewardTypeProp.GetValue(session) is int rewardType && rewardType == 9
                    && _sanctumSessionClearedProp.GetValue(session) is bool cleared && cleared)
                    return true;
            }
            catch { }
        }
        return false;
    }

    int ReadLiveSanctumAureus(Player player)
    {
        EnsureSanctumReflection();
        if (_sanctumEncounter is not null && _sanctumLoadRun is not null && _sanctumRunAureusProp is not null)
        {
            try
            {
                var run = _sanctumLoadRun.Invoke(_sanctumEncounter, [player]);
                if (run is not null && _sanctumRunAureusProp.GetValue(run) is int aureus)
                    return aureus;
            }
            catch { }
        }
        return ReadSanctumAureus(player);
    }

    static int ReadSanctumAureus(Player player)
    {
        try
        {
            var entry = Game.ItemsOf(player).Items(82).FirstOrDefault();
            if (entry?.Item.ContentData is null || !entry.Item.ContentData.TryGetValue("SanctumRun", out string? json))
                return 0;
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("Aureus", out var a) ? a.GetInt32() : 0;
        }
        catch { return 0; }
    }

    async Task<int?> TrySpendSanctumAureusAsync(Player player, int cost)
    {
        EnsureSanctumReflection();
        if (_sanctumEncounter is not null && _sanctumLoadRun is not null && _sanctumRunAureusProp is not null)
        {
            try
            {
                var run = _sanctumLoadRun.Invoke(_sanctumEncounter, [player]);
                if (run is not null && _sanctumRunAureusProp.GetValue(run) is int cur)
                {
                    if (cur < cost) return -1;
                    int next = cur - cost;
                    _sanctumRunAureusProp.SetValue(run, next);
                    _sanctumSaveRun?.Invoke(_sanctumEncounter, [player, run]);
                    _sanctumFlushRun?.Invoke(_sanctumEncounter, [player, true]);
                    if (_sanctumSyncCombatHud?.Invoke(null, [player, run, false, false]) is Task t)
                        await t;
                    return next;
                }
            }
            catch (Exception ex) { _log($"sanctum live aureus spend failed: {ex.Message}"); }
        }

        var inv = Game.ItemsOf(player);
        var tome = inv.Items(82).FirstOrDefault();
        if (tome is null || tome.Item.ContentData is null || !tome.Item.ContentData.TryGetValue("SanctumRun", out string? runJson))
            return null;

        var rootNode = JsonNode.Parse(runJson) as JsonObject;
        int aureus = rootNode?["Aureus"]?.GetValue<int>() ?? 0;
        if (aureus < cost) return -1;

        int remaining = aureus - cost;
        rootNode!["Aureus"] = remaining;
        var nextData = new Dictionary<string, string>(tome.Item.ContentData, StringComparer.Ordinal)
        {
            ["SanctumRun"] = rootNode.ToJsonString(),
        };
        var updatedTome = tome.Item with { ContentData = nextData };
        inv.Remove(82, tome.Id);
        var placedTome = inv.Add(82, tome.X, tome.Y, updatedTome);
        await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(82), inv.NextRevision(82), [tome.Id], [placedTome]),
            $"cosmeticdrops: sanctum spend {cost} Aureus");
        return remaining;
    }

    async Task PushSanctumOfferAsync(Player player, SanctumOfferState? offer, int aureus)
    {
        if (!player.HasClient || player.Closed) return;
        var ch = Client.For(player);
        if (!ch.Connected) return;
        bool avail = offer is not null && offer.Code != 0 && !offer.Purchased;
        string payload = avail
            ? JsonSerializer.Serialize(new
            {
                available = true,
                heading = "DIVINIA'S SEALED COSMETIC",
                name = offer!.Name,
                icon = offer.Icon,
                isUiImage = offer.IsUiImage,
                price = offer.Price,
                aureus,
            })
            : JsonSerializer.Serialize(new
            {
                available = false,
                heading = "",
                name = "",
                icon = "",
                isUiImage = false,
                price = 0,
                aureus,
            });
        await SendNmodAsync(ch, NativeChannel, "SanctumOffer", payload);
    }

    async Task HandleSanctumButtonBuyAsync(Player player)
    {
        ulong inst = player.InstanceNumber;
        if (!_sanctumRoomOffers.TryGetValue(inst, out var offer) || !IsDiviniaMerchantPresent(player))
        {
            await PushSanctumOfferAsync(player, null, 0);
            return;
        }
        lock (_sanctumBuyLock)
        {
            if (offer.Code == 0 || offer.Purchased || offer.Purchasing)
                return;
            offer.Purchasing = true;
        }

        int? spent = await TrySpendSanctumAureusAsync(player, offer.Price);
        if (spent is null)
        {
            lock (_sanctumBuyLock) offer.Purchasing = false;
            _sanctumLastSent[inst] = (false, 0);
            await PushSanctumOfferAsync(player, null, 0);
            return;
        }
        if (spent.Value < 0)
        {
            lock (_sanctumBuyLock) offer.Purchasing = false;
            int cur = ReadLiveSanctumAureus(player);
            _sanctumLastSent[inst] = (true, cur);
            await PushSanctumOfferAsync(player, offer, cur);
            await Program.PlayerOf(player).Tell($"Not enough Aureus ({cur} / {offer.Price} needed) to buy Divinia's Sealed Cosmetic.");
            return;
        }

        int remaining = spent.Value;
        lock (_sanctumBuyLock)
        {
            offer.Purchased = true;
            offer.Purchasing = false;
        }
        _sanctumLastSent[inst] = (false, remaining);
        await PushSanctumOfferAsync(player, null, remaining);

        if (T.SealedItem && Sealed(player, offer.Code) is { } sealedItem)
        {
            if (T.SealedNote)
            {
                var (owned, total) = Collection(player, "sanctum");
                sealedItem = sealedItem with { Note = $"Purchased from Divinia for {offer.Price} Aureus. Collection: {owned}/{total} owned." };
            }
            await Give(player, sealedItem, "a Sanctum Sealed Cosmetic");
        }
        else
        {
            await UnlockCode(player, offer.Code, "from Divinia in the Sanctum");
        }
        await Program.PlayerOf(player).Tell($"Purchased {offer.Name} from Divinia for {offer.Price} Aureus ({remaining} remaining)!");
    }

    async Task BuySanctumCosmeticAsync(Player player)
    {
        if (_sanctumRoomOffers.TryGetValue(player.InstanceNumber, out var offer)
            && offer.Code != 0 && !offer.Purchased && IsDiviniaMerchantPresent(player))
        {
            await HandleSanctumButtonBuyAsync(player);
            return;
        }

        var who = Program.PlayerOf(player);
        int cost = T.SanctumAureusCost;
        if (cost <= 0) { await who.Tell("Sanctum Divinia cosmetic purchases are disabled in settings."); return; }

        int code = PickFrom(player, "sanctum", T.OnlyNew, Random.Shared);
        if (code == 0) { await who.Tell("You already own every Sanctum cosmetic!"); return; }
        if (Sealed(player, code) is not { } sealedItem) { await who.Tell("Could not create Sealed Cosmetic item."); return; }

        int? spent = await TrySpendSanctumAureusAsync(player, cost);
        if (spent is null)
        {
            await who.Tell("No active Sanctum Tome in the Relic Altar. Start a Forbidden Sanctum run first.");
            return;
        }
        if (spent.Value < 0)
        {
            int cur = ReadLiveSanctumAureus(player);
            await who.Tell($"Not enough Aureus ({cur} / {cost} needed) to buy a Sanctum Sealed Cosmetic from Divinia.");
            return;
        }

        int remaining = spent.Value;
        if (T.SealedNote)
        {
            var (owned, total) = Collection(player, "sanctum");
            sealedItem = sealedItem with { Note = $"Purchased from Divinia for {cost} Aureus. Collection: {owned}/{total} owned." };
        }
        await Give(player, sealedItem, "a Sanctum Sealed Cosmetic");
        await who.Tell($"Purchased a Sanctum Sealed Cosmetic from Divinia for {cost} Aureus ({remaining} remaining)!");
    }

    /// <summary>The tileset of the area the player is in (a strongbox there falls back to it).</summary>
    string? TilesetHere(Player player)
    {
        string areaId = AreaId(player), areaName = AreaName(player);
        return _sources.FirstOrDefault(s => s.Kind == "area" && s.Id != "delve"
            && s.Match.Any(m => areaId.Contains(m, StringComparison.OrdinalIgnoreCase) || areaName.Contains(m, StringComparison.OrdinalIgnoreCase)))?.Id;
    }

    // ---- Right click: a Sealed Cosmetic or a Cosmetic Cache ----

    async Task<bool> Use(Player player, byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        if (type.Id != SealedId && type.Id != CacheId) return false;
        if (!_c.Enabled) { await Program.PlayerOf(player).Tell("Cosmetic Drops is off: you own every cosmetic already."); return true; }
        bool sealedOne = type.Id == SealedId;
        int code = sealedOne ? item.Item.Charges : 0;
        if (code == 0) code = PickFrom(player, null, sealedOne ? T.OnlyNew : B.OnlyNew, Random.Shared, hideouts: !sealedOne ? B.Hideouts : true, priced: !sealedOne);
        if (code == 0) { await Program.PlayerOf(player).Tell("You own every cosmetic this could give."); return true; }
        var items = Game.ItemsOf(player);
        var taken = Saves.Atomically(() => items.ConsumeOne(row, item.Id));
        if (taken is null) return true;
        await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [item.Id],
            taken.Left is { } left ? [left] : []), $"cosmeticdrops: {type.Name} used");
        await UnlockCode(player, code, sealedOne ? "from a Sealed Cosmetic" : "from a Cosmetic Cache");
        return true;
    }

    // ---- /cosmetics ----

    async Task Command(Player player, string[] args)
    {
        var who = Program.PlayerOf(player);
        string what = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        string rest = string.Join(' ', args.Skip(1));
        var save = SaveOf(player);
        switch (what)
        {
            case "":
            {
                int lockable, owned, hl, ho;
                lock (save)
                {
                    lockable = _cosmetics.Count(c => !Free(c));
                    owned = _cosmetics.Count(c => !Free(c) && save.Cosmetics.Contains(c.Hash));
                    hl = _hideouts.Count(Locked);
                    ho = _hideouts.Count(h => Locked(h) && save.Hideouts.Contains(h.Row));
                }
                await who.Tell($"Cosmetic Drops ({(_c.Enabled ? _c.Mode : "off")}): {owned} of {lockable} cosmetics, {ho} of {hl} hideouts. /cosmetics where <name> tells where one drops.");
                return;
            }
            case "where":
            {
                var hits = _cosmetics.Where(c => c.Name.Contains(rest, StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
                var hh = _hideouts.Where(h => h.Name.Contains(rest, StringComparison.OrdinalIgnoreCase)).Take(4).ToList();
                if (rest.Length == 0 || hits.Count + hh.Count == 0) { await who.Tell("No cosmetic or hideout by that name."); return; }
                foreach (var c in hits)
                    await who.Tell($"{c.Name} ({c.Kind}): {(Free(c) ? "always owned" : SourceById(SourceOf(c) ?? "")?.Label ?? "nowhere")}{(save.Cosmetics.Contains(c.Hash) ? ", owned" : "")}");
                foreach (var h in hh)
                    await who.Tell($"{h.Name} (hideout): {(Locked(h) ? SourceById(Resolve(h.Source) ?? "")?.Label ?? "nowhere" : "always owned")}{(save.Hideouts.Contains(h.Row) ? ", owned" : "")}");
                return;
            }
            case "sources":
            {
                var counts = _cosmetics.Where(Droppable).GroupBy(c => SourceOf(c) ?? "").ToDictionary(g => g.Key, g => g.Count());
                await who.Tell("Cosmetic Drops sources (id: cosmetics): " + string.Join(", ", _sources.Where(s => counts.ContainsKey(s.Id))
                    .Select(s => $"{s.Id} {counts[s.Id]}")));
                return;
            }
            case "source" or "missing":
            {
                string id = rest.Length > 0 ? rest.ToLowerInvariant() : what == "missing" ? TilesetHere(player) ?? "" : "";
                var list = _cosmetics.Where(c => Droppable(c) && (id.Length == 0 || SourceOf(c) == id)).ToList();
                List<Cosmetic> missing;
                lock (save) missing = [.. list.Where(c => !save.Cosmetics.Contains(c.Hash))];
                await who.Tell($"{(id.Length > 0 ? SourceById(id)?.Label ?? id : "Everywhere")}: {list.Count - missing.Count} of {list.Count} owned. Missing: " +
                    string.Join(", ", missing.Take(15).Select(c => c.Name)) + (missing.Count > 15 ? $" and {missing.Count - 15} more" : ""));
                return;
            }
            case "owned":
            {
                List<string> names;
                lock (save) names = [.. _cosmetics.Where(c => save.Cosmetics.Contains(c.Hash) && c.Name.Contains(rest, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name)];
                await who.Tell($"{names.Count} owned{(rest.Length > 0 ? $" like \"{rest}\"" : "")}: " + string.Join(", ", names.Take(25)) + (names.Count > 25 ? " ..." : ""));
                return;
            }
            case "sanctum":
            {
                await BuySanctumCosmeticAsync(player);
                return;
            }
            case "toast":
            {
                int code = rest.Length > 0 ? Find(rest) : 1;
                if (code == 0 && _cosmetics.Count > 0) code = 1;
                if (code >= HideoutCode && _hideoutByRow.TryGetValue(code - HideoutCode, out var th))
                {
                    string img = _hideoutImageByRow.TryGetValue(th.Row, out var hoImg) ? hoImg : DefaultSealedIcon;
                    await Notice(player, "HIDEOUT UNLOCKED", th.Name, $"Test Toast: {th.Name}", $"Hideout - {SourceById(th.Source)?.Label ?? th.Source}", img, _hideoutImageByRow.ContainsKey(th.Row), null);
                }
                else if (code > 0 && code <= _cosmetics.Count)
                {
                    var tc = _cosmetics[code - 1];
                    string icon = _iconByHash.TryGetValue(tc.Hash, out var dds) ? dds : DefaultSealedIcon;
                    await Notice(player, "COSMETIC UNLOCKED", tc.Name, $"Test Toast: {tc.Name}", $"{tc.Kind} - {SourceById(tc.Source ?? "")?.Label ?? "Test Command"}", icon, isUiImage: false, null);
                }
                else
                {
                    await who.Tell("No matching cosmetic or hideout for toast test.");
                }
                return;
            }
        }
        if (!_c.TestCommands) { await who.Tell("Test commands are off in Cosmetic Drops' settings."); return; }
        switch (what)
        {
            case "give" or "unlock" when rest.Equals("all", StringComparison.OrdinalIgnoreCase):
                lock (save) { foreach (var c in _cosmetics) save.Cosmetics.Add(c.Hash); foreach (var h in _hideouts) save.Hideouts.Add(h.Row); }
                foreach (var h in _hideouts)
                    if (HideoutCatalog.Hideouts.FirstOrDefault(x => x.Row == h.Row) is { } ch && !HideoutCatalog.IsMtx(h.Row))
                        Game.UnlockAccountHideout(player, ch.AreaId);
                Write(player);
                await who.Tell("Every cosmetic and hideout unlocked. Change area (or log in again) to see all of them.");
                return;
            case "lock" when rest.Equals("all", StringComparison.OrdinalIgnoreCase):
                lock (save) { save.Cosmetics.Clear(); save.Hideouts.Clear(); save.Counts.Clear(); }
                Write(player);
                player.Character.WornCosmetics = null;
                await Game.SendWornCosmetics(player, "cosmetics locked");
                await who.Tell("Every cosmetic and hideout locked again. Log in again to clear the panels.");
                return;
            case "give" or "unlock" or "sealed" or "lock":
            {
                int code = Find(rest);
                if (code == 0) { await who.Tell("No cosmetic or hideout by that name (/cosmetics where <name>)."); return; }
                if (what == "lock")
                {
                    lock (save)
                    {
                        if (code >= HideoutCode) save.Hideouts.Remove(code - HideoutCode);
                        else { uint h = _cosmetics[code - 1].Hash; save.Cosmetics.Remove(h); save.Counts.Remove(h); }
                    }
                    Write(player);
                    player.Character.WornCosmetics = null;
                    await Game.SendWornCosmetics(player, "cosmetic locked");
                    await who.Tell($"Locked again: {NameOf(code)}.");
                    return;
                }
                if (what == "sealed")
                {
                    if (Sealed(player, code) is not { } item) { await who.Tell("No Sealed Cosmetic in the game data (apply the content pack, then start again)."); return; }
                    await Give(player, item, "a Sealed Cosmetic");
                    await who.Tell($"A Sealed Cosmetic ({NameOf(code)} inside). Right click it.");
                    return;
                }
                await UnlockCode(player, code, "a test command");
                return;
            }
            case "cache":
            {
                int n = int.TryParse(rest, out int k) ? k : 1;
                if (Cache(player, n) is not { } cache) { await who.Tell("No Cosmetic Cache in the game data (apply the content pack, then start again)."); return; }
                await Give(player, cache, "Cosmetic Caches");
                await who.Tell($"{cache.StackSize} Cosmetic Cache{(cache.StackSize == 1 ? "" : "s")}. Right click to open.");
                return;
            }
        }
        await who.Tell("/cosmetics | where <name> | sources | source <id> | missing [source] | owned [words] | give <name>|all | sealed <name> | cache [n] | lock <name>|all");
    }

    int Find(string name)
    {
        if (name.Length == 0) return 0;
        bool ValidBox(Cosmetic x) => !IsMysteryBox(x) || _openableMysteryBoxes.Count == 0 || _openableMysteryBoxes.Contains(x.Hash);
        var c = _cosmetics.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && ValidBox(x))
            ?? _cosmetics.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? _cosmetics.FirstOrDefault(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase) && ValidBox(x))
            ?? _cosmetics.FirstOrDefault(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (c is not null) return c.Index + 1;
        var h = _hideouts.FirstOrDefault(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        return h is null ? 0 : HideoutCode + h.Row;
    }

    async Task Give(Player player, Item item, string what)
    {
        var inventory = Game.ItemsOf(player);
        byte row = PlayerInventories.MainInventory;
        if (Game.ShapeOf(item) is { } shape && inventory.FreeCell(row, shape.Width, shape.Height, Game.ShapeOf) is { } cell)
        {
            var placed = inventory.Add(row, cell.X, cell.Y, item);
            await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inventory.NextRevision(row), [], [placed]),
                $"cosmeticdrops: {what} into the inventory");
            return;
        }
        var (x, y) = Program.PlayerOf(player).Position;
        var lying = new WorldItemObject(x, y, item);
        uint id = player.Instance.Ground.Add(lying, player);
        await Game.SendGroundItem(player, id, lying, $"cosmeticdrops: 0x02bb create world item 0x{id:x} ({what})", justDropped: true);
    }
}
