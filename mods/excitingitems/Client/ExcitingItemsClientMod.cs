using System.Reflection;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.ExcitingItems.Client;

/// <summary>
/// LECE client half of <c>excitingitems</c>. Appends custom implicit &amp; twisted mod description blocks onto
/// <c>Metadata/StatDescriptions/stat_descriptions.txt</c> at runtime via <see cref="IFileOverlayService"/> without
/// clobbering stock descriptions or other mods' overlays.
/// </summary>
public sealed class ExcitingItemsClientMod : IClientMod
{
    private const string StatDescriptionsPath = "Metadata/StatDescriptions/stat_descriptions.txt";
    private const string CustomImplicitsAnchor = "local_display_trigger_level_x_blade_vortex_every_second";
    private const string TwistedModsAnchor = "local_mtx_weapon_effect_soul_stun_effect";

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        IFileOverlayService files = context.Game.Files;

        string? source = null;
        try
        {
            source = files.ReadAllText(StatDescriptionsPath);
        }
        catch (Exception ex)
        {
            context.Logger.Warn($"excitingitems: could not read stock '{StatDescriptionsPath}': {ex.Message}");
        }

        if (string.IsNullOrEmpty(source))
        {
            context.Logger.Warn($"excitingitems: '{StatDescriptionsPath}' is empty/unavailable; skipping stat description append.");
            return;
        }

        if (source.Contains(CustomImplicitsAnchor, StringComparison.Ordinal) &&
            source.Contains(TwistedModsAnchor, StringComparison.Ordinal))
        {
            context.Logger.Info("excitingitems: custom stat descriptions already present.");
            return;
        }

        string appendText = ReadEmbeddedResource("stat_descriptions_append.txt");
        if (string.IsNullOrWhiteSpace(appendText))
        {
            context.Logger.Warn("excitingitems: embedded stat_descriptions_append.txt was empty.");
            return;
        }

        string trimmedSource = source.TrimEnd('\r', '\n');
        string normalizedAppend = appendText.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
        string merged = trimmedSource + "\r\n\r\n" + normalizedAppend.TrimStart('\r', '\n');

        context.TrackDisposable(files.RegisterVirtualTextFile(StatDescriptionsPath, merged, priority: 50));
        context.Logger.Info("excitingitems: registered merged Metadata/StatDescriptions/stat_descriptions.txt overlay.");

        TryRegisterSunItemSymbol(context);
    }

    private static void TryRegisterSunItemSymbol(IClientContext context)
    {
        try
        {
            ITooltipService? tooltips = context.Game.Tooltips;
            if (tooltips is null)
            {
                return;
            }

            MethodInfo? register =
                typeof(ITooltipService).GetMethod("RegisterItemSymbol", [typeof(string), typeof(string)]) ??
                tooltips.GetType().GetMethod("RegisterItemSymbol", [typeof(string), typeof(string)]);

            if (register is null)
            {
                context.Logger.Info("excitingitems: ITooltipService.RegisterItemSymbol unavailable on this LECE host; skipping sun item symbol.");
                return;
            }

            if (register.Invoke(tooltips, ["LocalExileExcitingMarker", "Art/2DArt/UIImages/InGame/LocalExileSunItemSymbol"]) is IDisposable handle)
            {
                context.TrackDisposable(handle);
                context.Logger.Info("excitingitems: registered LocalExileExcitingMarker sun item symbol.");
            }
        }
        catch (Exception ex)
        {
            Exception inner = ex is TargetInvocationException { InnerException: { } tieInner } ? tieInner : ex;
            context.Logger.Info($"excitingitems: custom item symbols unavailable on this LECE host ({inner.GetType().Name}: {inner.Message}); skipping.");
        }
    }

    private static string ReadEmbeddedResource(string logicalName)
    {
        using Stream? stream = typeof(ExcitingItemsClientMod).Assembly.GetManifestResourceStream(logicalName);
        if (stream is null) return string.Empty;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
