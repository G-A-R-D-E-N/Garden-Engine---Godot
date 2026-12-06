using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IGeneratedDispatchGuard
{
    bool Allows(NativeId native, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments);
}
