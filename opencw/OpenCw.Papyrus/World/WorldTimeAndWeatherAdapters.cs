namespace OpenCommonwealth.Services.Papyrus.World
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class GameTimeNativeAdapters
{
    public const string SystemKey = "system.game_time";
    public static readonly GameplayNativeFamily PassTimeFamily = NativeBinding.Family("game-time", SystemKey, "Game", "PassTime");

    public static AdapterReport BindPassTime(IScriptHost host, EvidenceGate gate, Action<long> advance) =>
        NativeBinding.Bind(host, gate, SystemKey, "bound to the live game clock", NativeTargetKind.Static, null,
            new NativeBinding.Native(PassTimeFamily, (_, arguments) => Pass(arguments, advance)));

    private static PapyrusValue Pass(IReadOnlyList<PapyrusValue> arguments, Action<long> advance)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int) throw new InvalidOperationException("Game.PassTime takes one int of hours");
        if (arguments[0].Integer < 0) throw new InvalidOperationException($"Game.PassTime cannot pass {arguments[0].Integer} hours");
        advance(arguments[0].Integer);
        return PapyrusValue.None;
    }
}
}
