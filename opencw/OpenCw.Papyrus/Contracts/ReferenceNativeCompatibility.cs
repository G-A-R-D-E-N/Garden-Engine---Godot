using System;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

internal sealed class DelegateReferenceActivationHost(Func<string, int, string?>? resolveAlias, Func<string, PapyrusValue, bool, bool>? processDefault) : IReferenceActivationHost
{
    public bool CanResolveAlias => resolveAlias is not null;
    public string? ResolveAlias(string quest, int alias) => resolveAlias?.Invoke(quest, alias);
    public bool ProcessDefault(string refKey, PapyrusValue activator, bool defaultOnly) => processDefault?.Invoke(refKey, activator, defaultOnly) == true;
}

internal sealed class DelegateWorkshopHost(Func<string, string, bool>? isWithinBuildableArea, Action<string>? log) : IReferenceLocationWorkshopHost
{
    public bool IsWithinBuildableArea(string workshopKey, string targetKey) => isWithinBuildableArea?.Invoke(workshopKey, targetKey) ?? false;
    public void Log(string message) => log?.Invoke(message);
}
