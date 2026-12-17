using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Registers runtime LECE / upstream-<c>main</c> content overlays (<see cref="ItemCatalog"/>, <see cref="ModCatalog"/>,
/// <see cref="BuffRows"/>, <see cref="ObjectTypes"/>) for Exciting Items' custom orbs, currency action overrides,
/// custom buff definitions, and 3,222 custom modifiers from <c>data/lece-server-overlays.json</c> and
/// <c>Client/Mods/.merged-cache/content-row-map.json</c> when running on unpatched stock <c>client.db</c>.
/// Entries already present in <c>client.db</c> (e.g. via <c>ContentPatch</c>) are left untouched.
/// </summary>
public sealed partial class ExcitingItemsMod
{
    readonly object _leceOverlayLock = new();
    readonly List<IDisposable> _leceOverlayHandles = [];
    string _leceOwner = "";
    string _leceModFolder = "";
    (bool Exists, long TicksUtc, long Length) _leceRowMapStamp;
    long _leceLastPollTick;

    static (bool Exists, long TicksUtc, long Length) ReadRowMapStamp()
    {
        try
        {
            string path = ContentRowMap.DefaultPath;
            if (!File.Exists(path)) return (false, 0, 0);
            var info = new FileInfo(path);
            return (true, info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return (false, 0, 0);
        }
    }

    void DisposeLeceOverlays()
    {
        lock (_leceOverlayLock)
        {
            foreach (var handle in _leceOverlayHandles)
            {
                try { handle.Dispose(); }
                catch { }
            }
            _leceOverlayHandles.Clear();
        }
    }

    void RefreshLeceOverlaysIfStale(bool force = false)
    {
        if (_leceOwner.Length == 0 || _leceModFolder.Length == 0) return;

        long nowTick = Environment.TickCount64;
        if (!force)
        {
            long prevTick = Volatile.Read(ref _leceLastPollTick);
            if (nowTick - prevTick < 5000) return;
            if (Interlocked.CompareExchange(ref _leceLastPollTick, nowTick, prevTick) != prevTick) return;
        }
        else
        {
            Volatile.Write(ref _leceLastPollTick, nowTick);
        }

        var stamp = ReadRowMapStamp();
        lock (_leceOverlayLock)
        {
            if (stamp == _leceRowMapStamp) return;
            RegisterLeceOverlays(_leceOwner, _leceModFolder, _log);
        }
    }

    void RegisterLeceOverlays(string owner, string modFolder, Action<string> log)
    {
        if (Program.Items is not { } items) return;
        string path = Path.Combine(modFolder, "data", "lece-server-overlays.json");
        if (!File.Exists(path)) return;

        lock (_leceOverlayLock)
        {
            _leceOwner = owner;
            _leceModFolder = modFolder;
            _leceRowMapStamp = ReadRowMapStamp();
            Volatile.Write(ref _leceLastPollTick, Environment.TickCount64);
            DisposeLeceOverlays();

            ContentRowMap? rowMap = null;
            try { rowMap = ContentRowMap.Load(); }
            catch (Exception e) { log($"excitingitems: could not read content-row-map.json ({e.Message}); skipping LECE overlays"); }

            if (rowMap is null)
            {
                log($"excitingitems: content-row-map.json unavailable at '{ContentRowMap.DefaultPath}'; skipping LECE custom orb/buff/mod overlays (graceful fallback active — enable LECE in Waypoint and restart if you expect custom orbs/markers).");
                return;
            }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = doc.RootElement;

            // Read stock Stats metadata (row -> (StatId, IsLocal, IsScalable)) & Tags once for fast lookup.
            var statsTable = ClientTables.TableOrEmpty("Stats");
            var statMeta = new (uint StatId, bool Local, bool Scalable)[statsTable.Count];
            for (int i = 0; i < statsTable.Count; i++)
            {
                var r = statsTable[i];
                statMeta[i] = ((uint)i + 1, r.Bool("IsLocal"), r.BoolOrNull("IsScalable") ?? true);
            }

            var tagsTable = ClientTables.TableOrEmpty("Tags");
            var tagNames = new string[tagsTable.Count];
            for (int i = 0; i < tagsTable.Count; i++)
                tagNames[i] = tagsTable[i].Text("Id") ?? "";

            int orbsAdded = 0, orbsSkipped = 0, actionsUpdated = 0, buffsAdded = 0, buffsSkipped = 0, modsAdded = 0, modsSkipped = 0;

            // 1. Custom orbs (BaseItemTypes + ItemVisualIdentity + CurrencyItems.Action + ObjectTypes)
            if (root.TryGetProperty("orbs", out var orbsEl) && orbsEl.ValueKind == JsonValueKind.Array)
            {
                var fallbackTemplate = items.ById("Metadata/Items/Currency/CurrencyModValues");
                foreach (var orb in orbsEl.EnumerateArray())
                {
                    string id = orb.GetProperty("id").GetString() ?? "";
                    if (id.Length == 0 || items.ById(id) is not null) continue;

                    string baseKey = orb.GetProperty("baseKey").GetString() ?? "";
                    string visualKey = orb.GetProperty("visualKey").GetString() ?? "";
                    var baseEntry = rowMap.Find("BaseItemTypes", baseKey);
                    var visEntry = rowMap.Find("ItemVisualIdentity", visualKey);
                    if (baseEntry is not { RowIndex: >= 0, Hash32: > 0 }
                        || visEntry is not { Hash16: > 0 })
                    {
                        orbsSkipped++;
                        continue;
                    }

                    string name = orb.GetProperty("name").GetString() ?? id;
                    string visualId = orb.GetProperty("visualId").GetString() ?? "";
                    string templateId = orb.GetProperty("templateId").GetString() ?? "";
                    int dropLevel = orb.TryGetProperty("dropLevel", out var dl) ? dl.GetInt32() : 1;
                    ushort maxStack = (ushort)(orb.TryGetProperty("maxStack", out var ms) ? ms.GetInt32() : 20);
                    string action = orb.TryGetProperty("currencyAction", out var ca) ? ca.GetString() ?? "" : "";

                    var template = (!string.IsNullOrEmpty(templateId) ? items.ById(templateId) : null) ?? fallbackTemplate;
                    IReadOnlyList<string> components = template?.Components is { Count: > 0 } tc ? tc : ["Base", "Usable", "Stack"];
                    string cls = string.IsNullOrEmpty(template?.Class) ? "StackableCurrency" : template.Class;
                    int classRow = template?.ClassRow >= 0 ? template.ClassRow : 30;
                    int modDomain = template?.ModDomain ?? 43;

                    _leceOverlayHandles.Add(ItemCatalog.RegisterVisualOverlay(owner, visualId, visEntry.Hash16!.Value));
                    _leceOverlayHandles.Add(ItemCatalog.RegisterOverlay(
                        owner,
                        new ItemCatalog.BaseType(
                            Row: baseEntry.RowIndex,
                            Id: id,
                            Name: name,
                            Hash: baseEntry.Hash32!.Value,
                            Width: 1,
                            Height: 1,
                            VisualIdentity: visEntry.Hash16.Value,
                            Components: components,
                            MaxCharges: 0,
                            Class: cls,
                            Stance: 0xFF,
                            DropLevel: dropLevel,
                            MaxStack: maxStack,
                            FullStackRow: -1)
                        {
                            Tags = template?.Tags ?? new HashSet<string>(),
                            GroundSize = 1,
                            ModDomain = modDomain,
                            ClassRow = classRow,
                        },
                        new ItemCatalog.BaseTypeOverlayOptions(
                            VisualIdentityId: visualId,
                            CurrencyAction: action.Length > 0 ? action : null)));
                    if (ObjectTypes.FindOverlay(id) is null)
                        _leceOverlayHandles.Add(ObjectTypes.RegisterOverlay(owner, new ObjectTypes.TypeOverlay(id, components)));
                    orbsAdded++;
                }
            }

            // 2. Stock currency action overrides (Recombinators, Reflecting Mist, Orb of Horizons, Harbinger's Orb)
            if (root.TryGetProperty("currencyActions", out var actionsEl) && actionsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var ca in actionsEl.EnumerateArray())
                {
                    string id = ca.GetProperty("id").GetString() ?? "";
                    string action = ca.GetProperty("action").GetString() ?? "";
                    if (id.Length == 0 || action.Length == 0) continue;
                    if (items.ById(id) is { } bt && !string.Equals(items.CurrencyAction(bt), action, StringComparison.Ordinal))
                    {
                        _leceOverlayHandles.Add(ItemCatalog.RegisterOverlay(owner, bt, new ItemCatalog.BaseTypeOverlayOptions(CurrencyAction: action)));
                        actionsUpdated++;
                    }
                }
            }

            // 3. BuffDefinitions overlays (33 custom implicit buffs)
            if (root.TryGetProperty("buffs", out var buffsEl) && buffsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in buffsEl.EnumerateArray())
                {
                    string id = b.GetProperty("id").GetString() ?? "";
                    if (id.Length == 0 || BuffRows.Find(id) != 0) continue;
                    string key = b.GetProperty("key").GetString() ?? "";
                    var buffEntry = rowMap.Find("BuffDefinitions", key);
                    if (buffEntry is not { RowIndex: >= 0 })
                    {
                        buffsSkipped++;
                        continue;
                    }

                    var granted = new List<uint>();
                    if (b.TryGetProperty("statRows", out var srEl) && srEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var s in srEl.EnumerateArray())
                        {
                            int srow = s.GetInt32();
                            if (srow >= 0 && srow < statMeta.Length)
                                granted.Add(statMeta[srow].StatId);
                        }
                    }

                    int assignedIdx = buffEntry.RowIndex;
                    if (BuffRows.Of((ushort)assignedIdx) is not null)
                    {
                        buffsSkipped++;
                        continue;
                    }

                    _leceOverlayHandles.Add(BuffRows.RegisterOverlay(
                        owner,
                        new BuffRows.Row(
                            Index: (ushort)assignedIdx,
                            Id: id,
                            IsRecovery: false,
                            HasU82: false,
                            GrantedStats: granted,
                            MergeMode: 3,
                            Limit: 0,
                            Invisible: false)
                        {
                            CancelOnDeath = true,
                        }));
                    buffsAdded++;
                }
            }

            // 4. Custom Mods overlays (custom implicits, twisted mods, Exciting/Legacy markers, Pendulum)
            if (root.TryGetProperty("mods", out var modsEl) && modsEl.ValueKind == JsonValueKind.Array)
            {
                var modCatalog = items.Mods;
                foreach (var m in modsEl.EnumerateArray())
                {
                    string id = m.GetProperty("id").GetString() ?? "";
                    if (id.Length == 0 || modCatalog.ById(id) is not null) continue;

                    string key = m.GetProperty("key").GetString() ?? "";
                    var modEntry = rowMap.Find("Mods", key);
                    if (modEntry is not { RowIndex: >= 0, Hash16: > 0 })
                    {
                        modsSkipped++;
                        continue;
                    }

                    string name = m.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    int domain = m.GetProperty("domain").GetInt32();
                    int genType = m.GetProperty("generationType").GetInt32();
                    int level = m.GetProperty("level").GetInt32();
                    string modType = m.TryGetProperty("modType", out var mtEl) ? mtEl.GetString() ?? "" : "";

                    var modStats = new List<ModCatalog.ModStat>();
                    if (m.TryGetProperty("stats", out var statsEl) && statsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var st in statsEl.EnumerateArray())
                        {
                            int srow = st[0].GetInt32();
                            int smin = st[1].GetInt32();
                            int smax = st[2].GetInt32();
                            if (srow >= 0 && srow < statMeta.Length)
                            {
                                var meta = statMeta[srow];
                                modStats.Add(new ModCatalog.ModStat(meta.StatId, smin, smax, meta.Local)
                                {
                                    Scalable = meta.Scalable,
                                });
                            }
                        }
                    }

                    var tags = new HashSet<string>(StringComparer.Ordinal);
                    var addedTags = new HashSet<string>(StringComparer.Ordinal);
                    if (m.TryGetProperty("tagsKeys", out var tkEl) && tkEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tk in tkEl.EnumerateArray())
                        {
                            int ti = tk.GetInt32();
                            if (ti >= 0 && ti < tagNames.Length && tagNames[ti].Length > 0)
                            {
                                tags.Add(tagNames[ti]);
                                addedTags.Add(tagNames[ti]);
                            }
                        }
                    }
                    if (m.TryGetProperty("implicitTagsKeys", out var itkEl) && itkEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tk in itkEl.EnumerateArray())
                        {
                            int ti = tk.GetInt32();
                            if (ti >= 0 && ti < tagNames.Length && tagNames[ti].Length > 0)
                                tags.Add(tagNames[ti]);
                        }
                    }

                    var grantedLevels = ReadIntArray(m, "grantedEffectsPerLevelKeys");
                    var ruthlessLevels = ReadIntArray(m, "ruthlessGrantedEffectLevels");

                    _leceOverlayHandles.Add(ModCatalog.RegisterOverlay(
                        owner,
                        new ModCatalog.Mod(modEntry.RowIndex, id, modEntry.Hash16!.Value, name, domain, genType, level, modStats)
                        {
                            Ranges = modCatalog.Ranges,
                            ModType = modType,
                            Tags = tags,
                            AddedTags = addedTags,
                            GrantedEffects = grantedLevels.Length,
                            GrantedEffectLevels = grantedLevels,
                            RuthlessGrantedEffectLevels = ruthlessLevels,
                        }));
                    modsAdded++;
                }
            }

            if (orbsAdded + actionsUpdated + buffsAdded + modsAdded + orbsSkipped + buffsSkipped + modsSkipped > 0)
            {
                string skipped = (orbsSkipped + buffsSkipped + modsSkipped) > 0
                    ? $"; skipped unmapped orbs={orbsSkipped}, buffs={buffsSkipped}, mods={modsSkipped}"
                    : "";
                log($"excitingitems: registered LECE runtime overlays ({orbsAdded} orbs, {actionsUpdated} currency actions, {buffsAdded} buffs, {modsAdded} mods; rowMap=content-row-map.json{skipped})");
            }
        }
    }

    static int[] ReadIntArray(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Array || el.GetArrayLength() == 0)
            return [];
        var arr = new int[el.GetArrayLength()];
        int idx = 0;
        foreach (var v in el.EnumerateArray()) arr[idx++] = v.GetInt32();
        return arr;
    }
}
