using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class WorldServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Game", "IsPluginInstalled"),
        new("Math", "sqrt"),
        new("Math", "floor"),
        new("Math", "Ceiling"),
        new("Math", "sin"),
        new("Math", "cos"),
        new("Math", "tan"),
        new("Math", "asin"),
        new("Math", "acos"),
        new("Math", "atan"),
        new("Math", "DegreesToRadians"),
        new("Math", "RadiansToDegrees"),
        new("Math", "pow"),
        new("Math", "abs"),
        new("Utility", "RandomFloat"),
        new("Utility", "RandomInt"),
        new("FormList", "GetSize"),
        new("FormList", "Revert"),
    };

    [PapyrusNative("Game", "IsPluginInstalled", IsGlobal = true)]
    public static bool IsPluginInstalled(IWorldQueryService world, EngineValue name)
    {
        if (name.Kind != EngineValueKind.String)
            throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Game.IsPluginInstalled", "expected a plugin name", RefusalReason.InvalidArgument);
        var text = name.Text;
        return !string.IsNullOrWhiteSpace(text) && world.IsPluginInstalled(text);
    }

    [PapyrusNative("Math", "sqrt", IsGlobal = true)]
    public static double Sqrt(EngineValue value) => Finite("sqrt", Real(value), Math.Sqrt(Real(value)));

    [PapyrusNative("Math", "floor", IsGlobal = true)]
    public static int Floor(EngineValue value) => Whole(Finite("floor", Real(value), Math.Floor(Real(value))));

    [PapyrusNative("Math", "Ceiling", IsGlobal = true)]
    public static int Ceiling(EngineValue value) => Whole(Finite("Ceiling", Real(value), Math.Ceiling(Real(value))));

    [PapyrusNative("Math", "sin", IsGlobal = true)]
    public static double Sin(EngineValue value) => Finite("sin", Real(value), Math.Sin(Real(value) * Math.PI / 180));

    [PapyrusNative("Math", "cos", IsGlobal = true)]
    public static double Cos(EngineValue value) => Finite("cos", Real(value), Math.Cos(Real(value) * Math.PI / 180));

    [PapyrusNative("Math", "tan", IsGlobal = true)]
    public static double Tan(EngineValue value) => Finite("tan", Real(value), Math.Tan(Real(value) * Math.PI / 180));

    [PapyrusNative("Math", "asin", IsGlobal = true)]
    public static double Asin(EngineValue value) => Finite("asin", Real(value), Math.Asin(Real(value)) * 180 / Math.PI);

    [PapyrusNative("Math", "acos", IsGlobal = true)]
    public static double Acos(EngineValue value) => Finite("acos", Real(value), Math.Acos(Real(value)) * 180 / Math.PI);

    [PapyrusNative("Math", "atan", IsGlobal = true)]
    public static double Atan(EngineValue value) => Finite("atan", Real(value), Math.Atan(Real(value)) * 180 / Math.PI);

    [PapyrusNative("Math", "DegreesToRadians", IsGlobal = true)]
    public static double DegreesToRadians(EngineValue value) => Finite("DegreesToRadians", Real(value), Real(value) * Math.PI / 180);

    [PapyrusNative("Math", "RadiansToDegrees", IsGlobal = true)]
    public static double RadiansToDegrees(EngineValue value) => Finite("RadiansToDegrees", Real(value), Real(value) * 180 / Math.PI);

    [PapyrusNative("Math", "pow", IsGlobal = true)]
    public static double Pow(EngineValue value, EngineValue exponent)
    {
        var result = Math.Pow(Real(value), Real(exponent));
        return double.IsFinite(result) ? result : throw new InvalidOperationException($"Math.pow of {Real(value)} and {Real(exponent)} is not a finite number");
    }

    [PapyrusNative("Math", "abs", IsGlobal = true)]
    public static double Abs(EngineValue value) => Math.Abs(Real(value));

    [PapyrusNative("Utility", "RandomFloat", IsGlobal = true)]
    public static double RandomFloat(IWorldQueryService world, EngineValue minimum, EngineValue maximum)
    {
        double min = Real(minimum), max = Real(maximum);
        return min + Math.Clamp(world.NextRandomUnit(), 0, 1) * (max - min);
    }

    [PapyrusNative("Utility", "RandomInt", IsGlobal = true)]
    public static int RandomInt(IWorldQueryService world, EngineValue minimum, EngineValue maximum)
    {
        if (minimum.Kind != EngineValueKind.Int || maximum.Kind != EngineValueKind.Int)
            throw new InvalidOperationException("Utility.RandomInt takes an integer minimum and maximum");
        long min = minimum.Integer, max = maximum.Integer;
        if (min > max) throw new InvalidOperationException("Utility.RandomInt needs a minimum that is not above the maximum");
        return unchecked((int)Math.Min(max, min + (long)Math.Floor(Math.Clamp(world.NextRandomUnit(), 0, 1) * (max - min + 1))));
    }

    [PapyrusNative("FormList", "GetSize")]
    public static int GetSize(IScriptHostStateService state, EngineRefHandle receiver) => state.FormListSize(receiver.RefKey);

    [PapyrusNative("FormList", "Revert")]
    public static void Revert(IScriptHostStateService state, EngineRefHandle receiver) => state.FormListRevert(receiver.RefKey);

    private static double Real(EngineValue value)
    {
        var number = value.Kind is EngineValueKind.Float or EngineValueKind.Int ? value.Real : double.NaN;
        return double.IsFinite(number) ? number : throw new InvalidOperationException("the argument is not a finite number");
    }

    private static double Finite(string name, double input, double result) =>
        double.IsFinite(result) ? result : throw new InvalidOperationException($"Math.{name} of {input} is not a finite number");

    private static int Whole(double result)
    {
        var whole = (long)result;
        return unchecked((int)whole);
    }
}
