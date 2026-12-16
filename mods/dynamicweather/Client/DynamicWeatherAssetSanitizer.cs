using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.DynamicWeather.Client;

/// <summary>
/// Runtime client asset sanitizer for <c>dynamicweather</c>:
/// <list type="number">
/// <item>Patches PoE's <c>ScreenspaceFog*</c> shader graphs so <c>WindParams.opacity</c> and <c>WindParams.velocity</c> are disconnected and do not produce per-tile checkerboard or seam artifacts on maps.</item>
/// <item>Sanitizes Hideout/map <c>.env</c> files for partial-JSON blending (preserving each map's native water, far-plane clipping, shadow frustum, and music, and normalizing fog fields).</item>
/// <item>Generates clean particle-only <c>.ao</c> variants under <c>Metadata/Effects/Mods/DynamicWeather/ao/</c> without modifying stock <c>.env</c> attachments.</item>
/// </list>
/// </summary>
internal sealed class DynamicWeatherAssetSanitizer : IDisposable
{
    const int OverlayPriority = 60;
    const string CacheVersion = "v1";

    static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    static readonly string[] FxGraphPaths =
    [
        "Metadata/Materials/Environment/ScreenspaceFog_Cutout.fxgraph",
        "Metadata/Materials/Environment/ScreenspaceFog.fxgraph",
        "Metadata/Effects/weather_attachments/League_Lake/graphs/ScreenspaceFog.fxgraph",
    ];

    static readonly string[] HideoutAndEncounterEnvPaths =
    [
        "Metadata/EnvironmentSettings/HideoutLight.env",
        "Metadata/EnvironmentSettings/HideoutLight3.env",
        "Metadata/EnvironmentSettings/HideoutDark.env",
        "Metadata/EnvironmentSettings/HideoutDarkwood.env",
        "Metadata/EnvironmentSettings/HideoutBlankSnow.env",
        "Metadata/EnvironmentSettings/HideoutGlacier.env",
        "Metadata/EnvironmentSettings/HideoutMistWood.env",
        "Metadata/EnvironmentSettings/HideoutLake.env",
        "Metadata/EnvironmentSettings/HideoutLakeEvil.env",
        "Metadata/EnvironmentSettings/HideoutBlankClouds.env",
        "Metadata/EnvironmentSettings/HideoutSunspire.env",
        "Metadata/EnvironmentSettings/HideoutMoonTemple.env",
        "Metadata/EnvironmentSettings/HideoutTwilightTempleLunaris.env",
        "Metadata/EnvironmentSettings/HideoutTwilightTempleSolaris.env",
        "Metadata/EnvironmentSettings/HideoutLunarisCelestial.env",
        "Metadata/EnvironmentSettings/HideoutSolarisCelestial.env",
        "Metadata/EnvironmentSettings/HideoutCosmicAtlas.env",
        "Metadata/EnvironmentSettings/Hideouts/HideoutBlankFire.env",
        "Metadata/EnvironmentSettings/Hideouts/HideoutBlankIce.env",
        "Metadata/EnvironmentSettings/Expedition_UndergroundSand.env",
        "Metadata/EnvironmentSettings/EndGameEncounter_ReflectingMist.env",
        "Metadata/EnvironmentSettings/HellscapeHideout.env",
    ];

    static readonly string[] MapAndCampaignEnvPaths =
    [
        "Metadata/EnvironmentSettings/1_1_2_Night.env",
        "Metadata/EnvironmentSettings/1_1_3_Dawn.env",
        "Metadata/EnvironmentSettings/1_3_1.env",
        "Metadata/EnvironmentSettings/1_3_18_3_demon_rain.env",
        "Metadata/EnvironmentSettings/EndGameColdRiverDay.env",
        "Metadata/EnvironmentSettings/EndGameFields.env",
        "Metadata/EnvironmentSettings/EndGameTerraces.env",
        "Metadata/EnvironmentSettings/EndGameKaomVolcano.env",
        "Metadata/EnvironmentSettings/EndgameOasisNight.env",
        "Metadata/EnvironmentSettings/EndGameGraveyard.env",
        "Metadata/EnvironmentSettings/EndGameIndustrialDocks2.env",
    ];

    sealed record CleanAoSpec(string SourcePath, string TargetPath, bool StripAttached, bool StripRenderPasses, bool StripLights, bool ClearSkinMesh);

    static readonly CleanAoSpec[] CleanAoSpecs =
    [
        new(
            "Metadata/Effects/Microtransactions/Hideout/Weather_Control/snow/ao/weather_attachment.ao",
            "Metadata/Effects/Mods/DynamicWeather/ao/elemancer_snow.ao",
            StripAttached: true, StripRenderPasses: false, StripLights: true, ClearSkinMesh: false),
        new(
            "Metadata/Effects/Microtransactions/Hideout/Weather_Control/fire/ao/weather_attachment.ao",
            "Metadata/Effects/Mods/DynamicWeather/ao/elemancer_fire.ao",
            StripAttached: false, StripRenderPasses: true, StripLights: true, ClearSkinMesh: false),
        new(
            "Metadata/Effects/Microtransactions/Hideout/Weather_Control/lightning/ao/weather_attachment.ao",
            "Metadata/Effects/Mods/DynamicWeather/ao/elemancer_lightning.ao",
            StripAttached: false, StripRenderPasses: true, StripLights: true, ClearSkinMesh: false),
        new(
            "Metadata/Effects/weather_attachments/act1/Village/Village_Embers.ao",
            "Metadata/Effects/Mods/DynamicWeather/ao/village_embers.ao",
            StripAttached: true, StripRenderPasses: false, StripLights: false, ClearSkinMesh: false),
        new(
            "Metadata/Effects/Environment/hideout/angeldemon_demonic/demon_clouds.ao",
            "Metadata/Effects/Mods/DynamicWeather/ao/demon_clouds.ao",
            StripAttached: false, StripRenderPasses: true, StripLights: false, ClearSkinMesh: true),
    ];

    readonly List<IDisposable> _registrations = [];
    readonly HashSet<string> _registeredPaths = new(StringComparer.OrdinalIgnoreCase);

    public bool IsInstalled { get; private set; }

    public bool TryInstall(IClientContext context)
    {
        if (IsInstalled) return true;

        var sw = Stopwatch.StartNew();
        IFileOverlayService files = context.Game.Files;
        string stamp = ComputeCacheStamp(context.Manifest.Version);
        string cacheRoot = Path.Combine(context.ModDataDirectory, "sanitizer-cache");
        string stampFile = Path.Combine(cacheRoot, "stamp.txt");
        string filesDir = Path.Combine(cacheRoot, "files");
        string tempDir = Path.Combine(cacheRoot, "files.tmp");

        try
        {
            if (Directory.Exists(filesDir) && File.Exists(stampFile) && File.ReadAllText(stampFile).Trim() == stamp)
            {
                IDisposable reg = files.RegisterDirectory(filesDir, OverlayPriority);
                _registrations.Add(reg);
                context.TrackDisposable(reg);
                foreach (string path in FxGraphPaths)
                {
                    _registeredPaths.Add(path);
                    try { files.InvalidateCachedAsset(path); }
                    catch (Exception) { }
                }
                IsInstalled = true;
                context.Logger.Info($"dynamicweather: mounted cached runtime asset sanitizer via RegisterDirectory in {sw.ElapsedMilliseconds}ms.");
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Logger.Warn($"dynamicweather: sanitizer cache probe failed ({ex.Message}); rebuilding overlays.");
        }

        // Probe one stock asset first: during early Load() before bundles finish mounting, defer cleanly and retry in OnFrame/OnAreaEntered.
        if (ReadStockOrOverlay(files, FxGraphPaths[0]) is null && ReadStockOrOverlay(files, HideoutAndEncounterEnvPaths[0]) is null)
            return false;

        var generated = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var patchedFxPaths = new List<string>();

        int fxCount = 0;
        foreach (string path in FxGraphPaths)
        {
            if (_registeredPaths.Contains(path) || generated.ContainsKey(path)) continue;
            byte[]? raw = ReadStockOrOverlay(files, path);
            if (raw is null) continue;
            string text = ClientTextEncoding.DecodeText(raw);
            if (PatchScreenspaceFogFxGraph(text) is { } patched)
            {
                generated[path] = ClientTextEncoding.EncodeUtf16LeBomCrlf(patched);
                patchedFxPaths.Add(path);
                fxCount++;
            }
        }

        int envCount = 0;
        foreach (string path in HideoutAndEncounterEnvPaths)
        {
            if (_registeredPaths.Contains(path) || generated.ContainsKey(path)) continue;
            byte[]? raw = ReadStockOrOverlay(files, path);
            if (raw is null) continue;
            string text = ClientTextEncoding.DecodeText(raw);
            if (SanitizeEnv(text, hideoutMode: true) is { } patched)
            {
                generated[path] = ClientTextEncoding.EncodeUtf16LeBomCrlf(patched);
                envCount++;
            }
        }

        foreach (string path in MapAndCampaignEnvPaths)
        {
            if (_registeredPaths.Contains(path) || generated.ContainsKey(path)) continue;
            byte[]? raw = ReadStockOrOverlay(files, path);
            if (raw is null) continue;
            string text = ClientTextEncoding.DecodeText(raw);
            if (SanitizeEnv(text, hideoutMode: false) is { } patched)
            {
                generated[path] = ClientTextEncoding.EncodeUtf16LeBomCrlf(patched);
                envCount++;
            }
        }

        int aoCount = 0;
        foreach (CleanAoSpec spec in CleanAoSpecs)
        {
            if (_registeredPaths.Contains(spec.TargetPath) || generated.ContainsKey(spec.TargetPath)) continue;
            byte[]? raw = ReadStockOrOverlay(files, spec.SourcePath);
            if (raw is null) continue;
            string text = ClientTextEncoding.DecodeText(raw);
            string patched = TransformAo(text, spec);
            generated[spec.TargetPath] = ClientTextEncoding.EncodeUtf16LeBomCrlf(patched);
            aoCount++;
        }

        if (generated.Count > 0)
        {
            bool mountedFromDisk = false;
            try
            {
                Directory.CreateDirectory(cacheRoot);
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
                Directory.CreateDirectory(tempDir);

                foreach (var (virtualPath, bytes) in generated)
                {
                    string rel = virtualPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                    string dst = Path.Combine(tempDir, rel);
                    string? dir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllBytes(dst, bytes);
                }

                if (Directory.Exists(filesDir)) Directory.Delete(filesDir, recursive: true);
                Directory.Move(tempDir, filesDir);
                File.WriteAllText(stampFile, stamp, Encoding.UTF8);

                IDisposable reg = files.RegisterDirectory(filesDir, OverlayPriority);
                _registrations.Add(reg);
                context.TrackDisposable(reg);
                mountedFromDisk = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                context.Logger.Warn($"dynamicweather: sanitizer cache write failed ({ex.Message}); falling back to virtual registrations.");
            }

            if (mountedFromDisk)
            {
                foreach (string path in generated.Keys)
                    _registeredPaths.Add(path);
            }
            else
            {
                foreach (var (virtualPath, bytes) in generated)
                {
                    IDisposable reg = files.RegisterVirtualFile(virtualPath, bytes, OverlayPriority);
                    _registrations.Add(reg);
                    _registeredPaths.Add(virtualPath);
                    context.TrackDisposable(reg);
                }
            }

            foreach (string fxPath in patchedFxPaths)
            {
                try { files.InvalidateCachedAsset(fxPath); }
                catch (Exception) { }
            }
        }

        IsInstalled = fxCount > 0 || envCount > 0 || aoCount > 0;
        if (IsInstalled)
        {
            context.Logger.Info(
                $"dynamicweather: installed runtime asset sanitizer ({fxCount} fog shader(s), {envCount} blended .env(s), {aoCount} clean particle .ao(s)) in {sw.ElapsedMilliseconds}ms.");
        }
        return IsInstalled;
    }

    static string ComputeCacheStamp(string modVersion)
    {
        var sb = new StringBuilder();
        sb.Append(CacheVersion).Append('|').Append(modVersion).Append('\n');
        foreach (string p in FxGraphPaths) sb.Append("fx:").Append(p).Append('\n');
        foreach (string p in HideoutAndEncounterEnvPaths) sb.Append("henv:").Append(p).Append('\n');
        foreach (string p in MapAndCampaignEnvPaths) sb.Append("menv:").Append(p).Append('\n');
        foreach (CleanAoSpec s in CleanAoSpecs)
        {
            sb.Append("ao:").Append(s.SourcePath).Append("->").Append(s.TargetPath)
              .Append('|').Append(s.StripAttached)
              .Append('|').Append(s.StripRenderPasses)
              .Append('|').Append(s.StripLights)
              .Append('|').Append(s.ClearSkinMesh)
              .Append('\n');
        }
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
        return $"{CacheVersion}|{modVersion}|{hash}";
    }

    public void Dispose()
    {
        for (int i = _registrations.Count - 1; i >= 0; i--)
        {
            try { _registrations[i].Dispose(); }
            catch (Exception) { }
        }
        _registrations.Clear();
        _registeredPaths.Clear();
        IsInstalled = false;
    }

    static byte[]? ReadStockOrOverlay(IFileOverlayService files, string path)
    {
        try { return files.ReadStockGameFile(path) ?? files.ReadAllBytes(path); }
        catch (Exception) { return null; }
    }

    internal static string? PatchScreenspaceFogFxGraph(string text)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(text.TrimStart('\uFEFF')); }
        catch (Exception) { return null; }
        if (root is not JsonObject obj) return null;

        int? oneIndex = FindConstantFloatOneIndex(obj["nodes"] as JsonArray);
        if (oneIndex is null) return null;

        if (obj["links"] is not JsonArray links) return null;
        bool changed = false;
        var linksToRemove = new HashSet<int>();
        var bypassedAdd2Indices = new HashSet<int>();

        for (int i = 0; i < links.Count; i++)
        {
            if (links[i] is not JsonObject link) continue;
            if (link["src"] is JsonObject src &&
                string.Equals(src["type"]?.GetValue<string>(), "WindParams", StringComparison.Ordinal))
            {
                string? variable = src["variable"]?.GetValue<string>();
                if (string.Equals(variable, "opacity", StringComparison.Ordinal))
                {
                    link["src"] = new JsonObject
                    {
                        ["type"] = "ConstantFloat",
                        ["index"] = oneIndex.Value,
                        ["variable"] = "output",
                    };
                    changed = true;
                }
                else if (string.Equals(variable, "velocity", StringComparison.Ordinal))
                {
                    if (link["dst"] is JsonObject velDst &&
                        string.Equals(velDst["type"]?.GetValue<string>(), "Add2", StringComparison.Ordinal) &&
                        velDst["index"] is { } addIdxNode &&
                        TryReadInt(addIdxNode, out int addIdx))
                    {
                        bypassedAdd2Indices.Add(addIdx);
                    }
                    linksToRemove.Add(i);
                }
            }

            if (link["dst"] is JsonObject dst &&
                string.Equals(dst["type"]?.GetValue<string>(), "WindParams", StringComparison.Ordinal))
            {
                linksToRemove.Add(i);
            }
        }

        foreach (int addIdx in bypassedAdd2Indices)
        {
            JsonObject? siblingSrc = null;
            for (int i = 0; i < links.Count; i++)
            {
                if (links[i] is not JsonObject link) continue;
                if (link["dst"] is not JsonObject dst) continue;
                if (!string.Equals(dst["type"]?.GetValue<string>(), "Add2", StringComparison.Ordinal)) continue;
                if (!TryReadInt(dst["index"], out int dstIdx) || dstIdx != addIdx) continue;

                linksToRemove.Add(i);
                if (link["src"] is JsonObject src &&
                    !string.Equals(src["type"]?.GetValue<string>(), "WindParams", StringComparison.Ordinal))
                {
                    siblingSrc ??= src;
                }
            }

            if (siblingSrc is not null)
            {
                for (int i = 0; i < links.Count; i++)
                {
                    if (links[i] is not JsonObject link) continue;
                    if (link["src"] is not JsonObject src) continue;
                    if (!string.Equals(src["type"]?.GetValue<string>(), "Add2", StringComparison.Ordinal)) continue;
                    if (!TryReadInt(src["index"], out int srcIdx) || srcIdx != addIdx) continue;
                    if (!string.Equals(src["variable"]?.GetValue<string>(), "output", StringComparison.Ordinal)) continue;

                    link["src"] = siblingSrc.DeepClone();
                    changed = true;
                }
            }
        }

        if (linksToRemove.Count > 0)
        {
            var sorted = linksToRemove.ToList();
            sorted.Sort((a, b) => b.CompareTo(a));
            foreach (int idx in sorted)
                links.RemoveAt(idx);
            changed = true;
        }

        return changed ? obj.ToJsonString(PrettyJson) : null;
    }

    static bool TryReadInt(JsonNode? node, out int value)
    {
        value = 0;
        if (node is null) return false;
        try { value = node.GetValue<int>(); return true; }
        catch (Exception) { return false; }
    }

    static int? FindConstantFloatOneIndex(JsonArray? nodes)
    {
        if (nodes is null) return null;
        foreach (JsonNode? node in nodes)
        {
            if (node is not JsonObject obj) continue;
            if (!string.Equals(obj["type"]?.GetValue<string>(), "ConstantFloat", StringComparison.Ordinal)) continue;
            if (obj["parameters"] is not JsonArray parameters || parameters.Count == 0) continue;
            if (parameters[0] is not JsonObject p0 || p0["value"] is null) continue;
            double val;
            try { val = p0["value"]!.GetValue<double>(); }
            catch (Exception) { continue; }
            if (Math.Abs(val - 1.0) > 1e-6) continue;
            if (obj["index"] is { } idx && idx.GetValue<int>() is int nodeIndex)
                return nodeIndex;
        }
        return null;
    }

    internal static string? SanitizeEnv(string text, bool hideoutMode)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(text.TrimStart('\uFEFF')); }
        catch (Exception) { return null; }
        if (root is not JsonObject obj) return null;

        bool changed = false;

        if (hideoutMode)
        {
            if (obj.Remove("water")) changed = true;

            if (obj["camera"] is JsonObject cam)
            {
                if (cam.Remove("far_plane")) changed = true;
                if (cam.Remove("near_plane")) changed = true;
                if (cam.Count == 0 && obj.Remove("camera")) changed = true;
            }

            if (obj["directional_light"] is JsonObject dl)
            {
                foreach (string key in new[] { "cam_min_offset", "cam_max_offset", "cam_extra_z", "cam_near_percent", "cam_far_percent" })
                {
                    if (dl.Remove(key)) changed = true;
                }
                if (dl.Count == 0 && obj.Remove("directional_light")) changed = true;
            }

            if (obj["area"] is JsonObject area)
            {
                if (area.Remove("ground_scale")) changed = true;
                if (area.Count == 0 && obj.Remove("area")) changed = true;
            }

            if (obj["audio"] is JsonObject audio)
            {
                if (audio.Remove("music")) changed = true;
                if (audio.Count == 0 && obj.Remove("audio")) changed = true;
            }
        }
        else
        {
            if (obj["camera"] is JsonObject cam && TryReadDouble(cam["far_plane"], out double farPlane) && farPlane < 4800.0)
            {
                if (cam.Remove("far_plane")) changed = true;
                if (cam.Count == 0 && obj.Remove("camera")) changed = true;
            }

            if (obj["water"] is JsonObject water && TryReadDouble(water["swell_height"], out double swell) && swell > 12.0)
            {
                water["swell_height"] = 12.0;
                changed = true;
            }

            if (obj["directional_light"] is JsonObject dl &&
                ((TryReadDouble(dl["cam_max_offset"], out double cmax) && cmax < 1500.0) ||
                 (TryReadDouble(dl["cam_min_offset"], out double cmin) && cmin > -1000.0)))
            {
                foreach (string key in new[] { "cam_min_offset", "cam_max_offset", "cam_extra_z", "cam_near_percent", "cam_far_percent" })
                {
                    if (dl.Remove(key)) changed = true;
                }
                if (dl.Count == 0 && obj.Remove("directional_light")) changed = true;
            }
        }

        if (SanitizeFog(obj)) changed = true;

        return changed ? obj.ToJsonString(PrettyJson) : null;
    }

    static bool SanitizeFog(JsonObject obj)
    {
        if (obj["fog"] is not JsonObject fog) return false;
        bool changed = false;

        bool linEnabled = TryReadBool(fog["linear_fog_is_enabled"], out bool le) && le;
        bool expEnabled = TryReadBool(fog["exp_fog_is_enabled"], out bool ee) && ee;

        if (linEnabled)
        {
            if (TryReadDouble(fog["linear_fog_length"], out double ll) && ll < 2200.0)
            {
                fog["linear_fog_length"] = 2200.0;
                changed = true;
            }
            if (TryReadDouble(fog["linear_fog_post_cam"], out double lpc) && lpc > 0.35)
            {
                fog["linear_fog_post_cam"] = 0.35;
                changed = true;
            }
        }
        else
        {
            bool hadStaleLinGeom = false;
            if (fog.Remove("linear_fog_length")) hadStaleLinGeom = true;
            if (fog.Remove("linear_fog_height")) hadStaleLinGeom = true;
            if (fog.Remove("linear_fog_post_cam")) hadStaleLinGeom = true;
            if (hadStaleLinGeom) changed = true;

            if (hadStaleLinGeom || expEnabled)
            {
                if (!(TryReadBool(fog["linear_fog_is_enabled"], out bool curLin) && !curLin))
                {
                    fog["linear_fog_is_enabled"] = false;
                    changed = true;
                }
                if (fog.Remove("linear_fog_colour")) changed = true;
            }
        }

        if (expEnabled)
        {
            if (TryReadDouble(fog["exp_fog_length"], out double el) && el < 1800.0)
            {
                fog["exp_fog_length"] = 1800.0;
                changed = true;
            }
            if (TryReadDouble(fog["exp_fog_post_cam"], out double epc) && epc > 0.35)
            {
                fog["exp_fog_post_cam"] = 0.35;
                changed = true;
            }
        }
        else
        {
            bool hadStaleExpGeom = false;
            if (fog.Remove("exp_fog_length")) hadStaleExpGeom = true;
            if (fog.Remove("exp_fog_height")) hadStaleExpGeom = true;
            if (fog.Remove("exp_fog_exponent")) hadStaleExpGeom = true;
            if (fog.Remove("exp_fog_post_cam")) hadStaleExpGeom = true;
            if (hadStaleExpGeom) changed = true;

            if (hadStaleExpGeom || linEnabled)
            {
                if (!(TryReadBool(fog["exp_fog_is_enabled"], out bool curExp) && !curExp))
                {
                    fog["exp_fog_is_enabled"] = false;
                    changed = true;
                }
                if (fog.Remove("exp_fog_colour")) changed = true;
            }
        }

        return changed;
    }

    static bool TryReadBool(JsonNode? node, out bool value)
    {
        value = false;
        if (node is null) return false;
        try { value = node.GetValue<bool>(); return true; }
        catch (Exception) { return false; }
    }

    static bool TryReadDouble(JsonNode? node, out double value)
    {
        value = 0;
        if (node is null) return false;
        try { value = node.GetValue<double>(); return true; }
        catch (Exception) { return false; }
    }

    static string TransformAo(string text, CleanAoSpec spec)
    {
        string result = text.TrimStart('\uFEFF');
        if (spec.StripAttached)
            result = RemoveAoBlock(result, "AttachedAnimatedObject");
        if (spec.StripRenderPasses)
            result = RemoveRenderPassesProperty(result);
        if (spec.StripLights)
            result = RemoveAoBlock(result, "Lights");
        if (spec.ClearSkinMesh)
            result = ReplaceAoBlockEmpty(result, "SkinMesh");
        return result;
    }

    static string RemoveAoBlock(string text, string blockName)
    {
        while (TryFindAoBlock(text, blockName, out int start, out int openBrace, out int closeBrace))
        {
            int removeEnd = closeBrace + 1;
            while (removeEnd < text.Length && (text[removeEnd] == ' ' || text[removeEnd] == '\t')) removeEnd++;
            if (removeEnd < text.Length && text[removeEnd] == '\r') removeEnd++;
            if (removeEnd < text.Length && text[removeEnd] == '\n') removeEnd++;
            text = text.Remove(start, removeEnd - start);
            _ = openBrace;
        }
        return text;
    }

    static string ReplaceAoBlockEmpty(string text, string blockName)
    {
        if (!TryFindAoBlock(text, blockName, out _, out int openBrace, out int closeBrace))
            return text;
        int lineStart = openBrace;
        while (lineStart > 0 && text[lineStart - 1] != '\n') lineStart--;
        var indent = new StringBuilder();
        for (int i = lineStart; i < openBrace && (text[i] == ' ' || text[i] == '\t'); i++)
            indent.Append(text[i]);
        string ind = indent.ToString();
        return text[..openBrace] + "{\r\n" + ind + "}" + text[(closeBrace + 1)..];
    }

    static bool TryFindAoBlock(string text, string blockName, out int blockStart, out int openBrace, out int closeBrace)
    {
        blockStart = -1;
        openBrace = -1;
        closeBrace = -1;

        int i = 0;
        while (i < text.Length)
        {
            int lineStart = i;
            int lineEnd = text.IndexOf('\n', i);
            if (lineEnd < 0) lineEnd = text.Length;
            string line = text[lineStart..lineEnd].Trim();
            i = lineEnd + 1;

            if (!string.Equals(line, blockName, StringComparison.Ordinal))
                continue;

            int j = i;
            while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
            if (j >= text.Length || text[j] != '{')
                continue;

            int end = FindMatchingBrace(text, j);
            if (end < 0) return false;
            blockStart = lineStart;
            openBrace = j;
            closeBrace = end;
            return true;
        }
        return false;
    }

    static string RemoveRenderPassesProperty(string text)
    {
        const string prop = "RenderPasses";
        int searchFrom = 0;
        while (searchFrom < text.Length)
        {
            int idx = text.IndexOf(prop, searchFrom, StringComparison.Ordinal);
            if (idx < 0) break;

            int lineStart = idx;
            while (lineStart > 0 && text[lineStart - 1] != '\n') lineStart--;
            bool onlyIndentBefore = true;
            for (int k = lineStart; k < idx; k++)
            {
                if (text[k] != ' ' && text[k] != '\t') { onlyIndentBefore = false; break; }
            }
            if (!onlyIndentBefore)
            {
                searchFrom = idx + prop.Length;
                continue;
            }

            int p = idx + prop.Length;
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            if (p >= text.Length || text[p] != '=')
            {
                searchFrom = idx + prop.Length;
                continue;
            }
            p++;
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            if (p >= text.Length) break;

            int valueEnd;
            if (text[p] == '\'' || text[p] == '"')
            {
                char quote = text[p];
                valueEnd = p + 1;
                while (valueEnd < text.Length)
                {
                    char c = text[valueEnd];
                    if (quote == '"' && c == '\\') { valueEnd += 2; continue; }
                    if (c == quote) { valueEnd++; break; }
                    valueEnd++;
                }
            }
            else if (text[p] == '{')
            {
                valueEnd = FindMatchingBrace(text, p);
                if (valueEnd < 0) break;
                valueEnd++;
            }
            else
            {
                int nl = text.IndexOf('\n', p);
                valueEnd = nl < 0 ? text.Length : nl + 1;
            }

            while (valueEnd < text.Length && (text[valueEnd] == ' ' || text[valueEnd] == '\t')) valueEnd++;
            if (valueEnd < text.Length && text[valueEnd] == '\r') valueEnd++;
            if (valueEnd < text.Length && text[valueEnd] == '\n') valueEnd++;
            text = text.Remove(lineStart, valueEnd - lineStart);
            searchFrom = lineStart;
        }
        return text;
    }

    static int FindMatchingBrace(string text, int openBrace)
    {
        int depth = 0;
        bool inSingle = false;
        bool inDouble = false;
        for (int k = openBrace; k < text.Length; k++)
        {
            char c = text[k];
            if (inSingle)
            {
                if (c == '\'') inSingle = false;
                continue;
            }
            if (inDouble)
            {
                if (c == '\\') { k++; continue; }
                if (c == '"') inDouble = false;
                continue;
            }
            if (c == '\'') { inSingle = true; continue; }
            if (c == '"') { inDouble = true; continue; }
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return k;
            }
        }
        return -1;
    }
}
