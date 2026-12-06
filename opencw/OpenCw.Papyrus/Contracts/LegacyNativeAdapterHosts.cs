using System;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed class AliasReferenceCallbacks(Func<string, EngineObjectReference?> reference) : IAliasReferenceHost
{
    public EngineObjectReference? ResolveReference(string key) => reference(key);
}

internal sealed class DelegateEnableHost(Action<string, bool> setEnabled, Action<string>? deleteReference,
        Func<string, bool>? isEnabled, Func<string, int, string?>? resolveAlias) : IEnableNativeHost
    {
        public void SetEnabled(string reference, bool enabled) => setEnabled(reference, enabled);
        public bool CanDelete => deleteReference is not null;
        public void DeleteReference(string reference) => deleteReference!(reference);
        public bool CanQueryEnabled => isEnabled is not null;
        public bool IsEnabled(string reference) => isEnabled!(reference);
        public bool CanResolveAlias => resolveAlias is not null;
        public string? ResolveAlias(string quest, int aliasId) => resolveAlias?.Invoke(quest, aliasId);
    }


internal sealed class DelegateActivationHost(Action<string, bool, bool> setBlock, Func<string, bool> isBlocked,
        Func<string, int, string?>? resolveAlias) : IActivationNativeHost
    {
        public void SetBlocked(string reference, bool blocked, bool defaultProcessingOnly) => setBlock(reference, blocked, defaultProcessingOnly);
        public bool IsBlocked(string reference) => isBlocked(reference);
        public bool CanResolveAlias => resolveAlias is not null;
        public string? ResolveAlias(string quest, int aliasId) => resolveAlias?.Invoke(quest, aliasId);
    }


internal sealed class DelegateLooksMenuHost(Func<int, Action, bool> open) : ILooksMenuNativeHost
    {
        public bool Open(int mode, Action closed) => open(mode, closed);
    }
