using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IScriptSenseHost : IScriptNativeHost
{
    void Rumble(double smallMotor, double bigMotor, double seconds);
    void MakeNoise(string atRefKey, string ownerRefKey, double level);
}

public sealed class SenseNativeAdapters(IScriptHost host, IScriptSenseHost senses) : ScriptNativeBinding(host, senses)
{
    // Constraint: replaces the log-only chargen rumble answer, so this binds after it.
    public void Bind()
    {
        Register("Game", "ShakeController", NativeTargetKind.Static, PapyrusValue.None, (_, args) =>
        {
            senses.Rumble(Number(Argument(args, 0)), Number(Argument(args, 1)), Number(Argument(args, 2)));
            return PapyrusValue.None;
        });
        Member("ObjectReference", "CreateDetectionEvent", PapyrusValue.None, (self, args) =>
        {
            senses.MakeNoise(Ref(self), Ref(Argument(args, 0)), args.Count > 1 ? Number(args[1]) : 0);
            return PapyrusValue.None;
        });
    }
}
