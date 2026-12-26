namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Text;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;
public static class ActivationTexts
{
    public const string BaseType = "Activator";
    public const string RecordSignature = "ACTI";
    public const string TextPath = "ACTI\\ActivateText";

    public static string? Read(RadicleEnvironment env, StringTables strings, Record record)
    {
        try
        {
            if (env.Info(record).Signature != RecordSignature) return null;
            return Clean(strings.RecordText(record, TextPath));
        }
        catch (Exception ex) when (ex is RadicleException or ArgumentException or InvalidOperationException or DecoderFallbackException)
        {
            return null;
        }
    }

    public static string? Read(IRecordReader reader, string formKey)
    {
        if (reader is null || string.IsNullOrEmpty(formKey)) return null;
        try
        {
            if (reader.Signature(formKey) != RecordSignature) return null;
            return Clean(reader.Text(formKey, TextPath));
        }
        catch (Exception ex) when (ex is RadicleException or ArgumentException or InvalidOperationException or DecoderFallbackException)
        {
            return null;
        }
    }

    public static string? Clean(string? text)
    {
        var trimmed = text?.TrimEnd((char)0).Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
public sealed record ActivatorOpener(string Name, Func<ActivationTarget, bool> Open);

public sealed class ActivatorActivation(IReadOnlyList<ActivatorOpener> openers) : IActivationHandler
{
    public bool HandlesTarget(ActivationTarget target) => target.BaseType == "Activator";

    public ActivationResult ActivateTarget(ActivationTarget target)
    {
        foreach (var opener in openers)
            if (opener.Open(target)) return new(ActivationStatus.Handled, opener.Name);
        return new(ActivationStatus.Handled, "no default action");
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
public static class ScriptActivation
{
    public static bool ByNonPlayer(
        ActivationTarget target, Func<string, bool> locked, Func<string, bool> toggleDoor, IReadOnlyList<ActivatorOpener> openers)
    {
        if (target.Groups.Contains("teleport_doors")) return false;
        if (target.Groups.Contains("doors")) return !locked(target.RefKey) && toggleDoor(target.RefKey);
        return target.BaseType == "Activator" && openers.Any(opener => opener.Open(target));
    }
}

public static class LinkedRefActivation
{
    public static ActivatorOpener Opener(
        Func<ActivationTarget, bool> scripted, Func<ActivationTarget, IReadOnlyList<string>> linksOf, Func<ActivationTarget, string, bool> activate) =>
        new("linked ref", target =>
        {
            if (scripted(target)) return false;
            var opened = false;
            foreach (var link in linksOf(target).Distinct(StringComparer.OrdinalIgnoreCase))
                if (!string.Equals(link, target.RefKey, StringComparison.OrdinalIgnoreCase)) opened |= activate(target, link);
            return opened;
        });
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Trade;
public static class LockpickResults
{
    public static Action<bool> ForContainer(ContainerLedger ledger, string refKey, Action open) => unlocked =>
    {
        if (!unlocked) return;
        ledger.MarkUnlocked(refKey);
        open();
    };
}
}
