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
    void RegisterLeceOverlays(string owner, string modFolder, Action<string> log)
    {
        if (Program.Items is not { } items) return;
        string path = Path.Combine(modFolder, "data", "lece-server-overlays.json");
        if (!File.Exists(path)) return;

        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;

        ContentRowMap? rowMap = null;
        try { rowMap = ContentRowMap.Load(); }
        catch (Exception e) { log($"excitingitems: could not read content-row-map.json ({e.Message}); using fallback rows/hashes"); }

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

        int orbsAdded = 0, actionsUpdated = 0, buffsAdded = 0, modsAdded = 0;

        // 1. Custom orbs (BaseItemTypes + ItemVisualIdentity + CurrencyItems.Action + ObjectTypes)
        if (root.TryGetProperty("orbs", out var orbsEl) && orbsEl.ValueKind == JsonValueKind.Array)
        {
            var fallbackTemplate = items.ById("Metadata/Items/Currency/CurrencyModValues");
            foreach (var orb in orbsEl.EnumerateArray())
            {
                string id = orb.GetProperty("id").GetString() ?? "";
                if (id.Length == 0 || items.ById(id) is not null) continue;

                string name = orb.GetProperty("name").GetString() ?? id;
                string baseKey = orb.GetProperty("baseKey").GetString() ?? "";
                string visualId = orb.GetProperty("visualId").GetString() ?? "";
                string visualKey = orb.GetProperty("visualKey").GetString() ?? "";
                string templateId = orb.GetProperty("templateId").GetString() ?? "";
                int dropLevel = orb.TryGetProperty("dropLevel", out var dl) ? dl.GetInt32() : 1;
                ushort maxStack = (ushort)(orb.TryGetProperty("maxStack", out var ms) ? ms.GetInt32() : 20);
                string action = orb.TryGetProperty("currencyAction", out var ca) ? ca.GetString() ?? "" : "";

                var template = (!string.IsNullOrEmpty(templateId) ? items.ById(templateId) : null) ?? fallbackTemplate;
                IReadOnlyList<string> components = template?.Components is { Count: > 0 } tc ? tc : ["Base", "Usable", "Stack"];
                string cls = string.IsNullOrEmpty(template?.Class) ? "StackableCurrency" : template.Class;
                int classRow = template?.ClassRow >= 0 ? template.ClassRow : 30;
                int modDomain = template?.ModDomain ?? 43;

                var baseEntry = rowMap?.Find("BaseItemTypes", baseKey);
                var visEntry = rowMap?.Find("ItemVisualIdentity", visualKey);
                int row = baseEntry?.RowIndex ?? -1;
                uint hash = baseEntry?.Hash32 ?? ItemCatalog.ComputeHash32(id);
                ushort visualHash = visEntry?.Hash16 is { } vh && vh != 0
                    ? vh
                    : template?.VisualIdentity is > 0
                        ? template.VisualIdentity
                        : FallbackHash16(hash);

                ItemCatalog.RegisterVisualOverlay(owner, visualId, visualHash);
                ItemCatalog.RegisterOverlay(
                    owner,
                    new ItemCatalog.BaseType(
                        Row: row,
                        Id: id,
                        Name: name,
                        Hash: hash,
                        Width: 1,
                        Height: 1,
                        VisualIdentity: visualHash,
                        Components: components,
                        MaxCharges: 0,
                        Class: cls,
                        Stance: 0xFF,
                        DropLevel: dropLevel,
                        MaxStack: maxStack,
                        FullStackRow: -1)
                    {
                        GroundSize = 1,
                        ModDomain = modDomain,
                        ClassRow = classRow,
                    },
                    new ItemCatalog.BaseTypeOverlayOptions(
                        VisualIdentityId: visualId,
                        CurrencyAction: action.Length > 0 ? action : null));
                if (ObjectTypes.FindOverlay(id) is null)
                    ObjectTypes.RegisterOverlay(owner, new ObjectTypes.TypeOverlay(id, components));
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
                    ItemCatalog.RegisterOverlay(owner, bt, new ItemCatalog.BaseTypeOverlayOptions(CurrencyAction: action));
                    actionsUpdated++;
                }
            }
        }

        // 3. BuffDefinitions overlays (33 custom implicit buffs)
        if (root.TryGetProperty("buffs", out var buffsEl) && buffsEl.ValueKind == JsonValueKind.Array)
        {
            int nextBuffRow = ClientTables.TableOrEmpty("BuffDefinitions").Count;
            foreach (var b in buffsEl.EnumerateArray())
            {
                string id = b.GetProperty("id").GetString() ?? "";
                if (id.Length == 0 || BuffRows.Find(id) != 0) continue;
                string key = b.GetProperty("key").GetString() ?? "";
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
                var buffEntry = rowMap?.Find("BuffDefinitions", key);
                int assignedIdx = buffEntry?.RowIndex ?? nextBuffRow++;
                while (BuffRows.Of((ushort)assignedIdx) is not null) assignedIdx++;
                BuffRows.RegisterOverlay(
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
                    });
                buffsAdded++;
            }
        }

        // 4. Custom Mods overlays (custom implicits, twisted mods, Exciting/Legacy markers, Pendulum)
        if (root.TryGetProperty("mods", out var modsEl) && modsEl.ValueKind == JsonValueKind.Array)
        {
            var modCatalog = items.Mods;
            int nextModRow = modCatalog.All.Count > 0 ? modCatalog.All.Max(m => m.Row) + 1 : 0;
            var usedHashes = new HashSet<ushort>();
            foreach (var existing in modCatalog.All)
                usedHashes.Add(existing.Hash);

            foreach (var m in modsEl.EnumerateArray())
            {
                string id = m.GetProperty("id").GetString() ?? "";
                if (id.Length == 0 || modCatalog.ById(id) is not null) continue;

                string key = m.GetProperty("key").GetString() ?? "";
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

                var modEntry = rowMap?.Find("Mods", key);
                int row = modEntry?.RowIndex ?? nextModRow++;
                ushort hash;
                if (modEntry?.Hash16 is { } mh && mh != 0)
                {
                    hash = mh;
                    usedHashes.Add(hash);
                }
                else
                {
                    hash = FallbackHash16(ItemCatalog.ComputeHash32(id));
                    while (hash == 0 || !usedHashes.Add(hash))
                        hash++;
                }

                ModCatalog.RegisterOverlay(
                    owner,
                    new ModCatalog.Mod(row, id, hash, name, domain, genType, level, modStats)
                    {
                        Ranges = modCatalog.Ranges,
                        ModType = modType,
                        Tags = tags,
                        AddedTags = addedTags,
                        GrantedEffects = grantedLevels.Length,
                        GrantedEffectLevels = grantedLevels,
                        RuthlessGrantedEffectLevels = ruthlessLevels,
                    });
                modsAdded++;
            }
        }

        if (orbsAdded + actionsUpdated + buffsAdded + modsAdded > 0)
        {
            log($"excitingitems: registered LECE runtime overlays ({orbsAdded} orbs, {actionsUpdated} currency actions, {buffsAdded} buffs, {modsAdded} mods; rowMap={(rowMap is not null ? "content-row-map.json" : "fallback")})");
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

    static ushort FallbackHash16(uint h32)
    {
        ushort h = (ushort)((h32 ^ (h32 >> 16)) & 0xFFFF);
        return h == 0 ? (ushort)1 : h;
    }
}
