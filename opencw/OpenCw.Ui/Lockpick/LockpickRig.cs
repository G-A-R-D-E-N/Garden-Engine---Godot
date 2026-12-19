namespace OpenCommonwealth.Services.Ui.Lockpick
{
using System.Numerics;
using OpenCommonwealth.Services.Papyrus.Events;

public sealed record LockpickRigNode(string Name, string? Parent, Matrix4x4 Rest);

public static class LockpickIni
{
    public const float WideAspect = 4f / 3f;
    public const float LightRadius = 480f;
    public const float Brightness = 2.5f;
    public const float DiffuseR = 0.95f;
    public const float DiffuseG = 0.984f;
    public const float DiffuseB = 0.9f;

    public static readonly Vector3 LightPos = new(30, -25, 100);
    public static readonly Vector3 RotCenterOffset = new(-0.2f, 0, 1.4f);

    public static Vector3 LockPosition(double aspect) => new(0, aspect > WideAspect ? 70 : -10, 1);
}

public static class LockpickRig
{
    public const float PickSignUnverified = 1f;

    public static Matrix4x4 Local(Vector3 translation, Vector4 rawRotation, float scale) =>
        Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(RootPoseTrack.FromNif(rawRotation)) * Matrix4x4.CreateTranslation(translation);

    public static Matrix4x4 AxisChange(float metersPerUnit) =>
        new(metersPerUnit, 0, 0, 0, 0, 0, -metersPerUnit, 0, 0, metersPerUnit, 0, 0, 0, 0, 0, 1);

    public static Dictionary<string, Matrix4x4> RestWorlds(IReadOnlyList<LockpickRigNode> nodes) =>
        Worlds(nodes, new Dictionary<string, Matrix4x4>());

    public static string MeshKey(string name) => string.Concat(name.Where(char.IsLetterOrDigit));

    public static string?[] ShapeParents(IReadOnlyList<(string Shape, string? Parent)> shapes, IReadOnlyList<string> meshNames)
    {
        var queues = new Dictionary<string, Queue<string?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (shape, parent) in shapes)
        {
            var key = MeshKey(shape);
            if (!queues.TryGetValue(key, out var queue))
                queues[key] = queue = new Queue<string?>();
            queue.Enqueue(parent);
        }
        var last = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var result = new string?[meshNames.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var key = MeshKey(meshNames[i]);
            if (queues.TryGetValue(key, out var queue) && queue.Count > 0)
                last[key] = queue.Dequeue();
            result[i] = last.GetValueOrDefault(key);
        }
        return result;
    }

    public static Vector3 ToGodotAxes(Vector3 nif, float metersPerUnit) => new Vector3(nif.X, nif.Z, -nif.Y) * metersPerUnit;

    public static Dictionary<string, Matrix4x4> Deltas(IReadOnlyList<LockpickRigNode> nodes, IReadOnlyDictionary<string, Matrix4x4> posed, float metersPerUnit,
        IReadOnlyDictionary<string, Matrix4x4>? restWorlds = null)
    {
        var rest = restWorlds ?? RestWorlds(nodes);
        var live = Worlds(nodes, posed);
        var axis = AxisChange(metersPerUnit);
        var result = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);
        if (!Matrix4x4.Invert(axis, out var axisBack))
            return result;
        foreach (var node in nodes)
        {
            var delta = rest.TryGetValue(node.Name, out var restWorld) && Matrix4x4.Invert(restWorld, out var back)
                ? back * live[node.Name]
                : Matrix4x4.Identity;
            result[node.Name] = axisBack * delta * axis;
        }
        return result;
    }

    public static Vector3 Pivot(IReadOnlyList<LockpickRigNode> nodes, IReadOnlyDictionary<string, Matrix4x4> posed, string name, float metersPerUnit)
    {
        var worlds = Worlds(nodes, posed);
        if (!worlds.TryGetValue(name, out var world))
            return Vector3.Zero;
        return ToGodotAxes(world.Translation, metersPerUnit);
    }

    public static Matrix4x4 PickTurn(Vector3 pivot, double pickDegrees) =>
        Matrix4x4.CreateTranslation(-pivot)
        * Matrix4x4.CreateRotationZ((float)(pickDegrees * Math.PI / 180.0) * PickSignUnverified)
        * Matrix4x4.CreateTranslation(pivot);

    private static Dictionary<string, Matrix4x4> Worlds(IReadOnlyList<LockpickRigNode> nodes, IReadOnlyDictionary<string, Matrix4x4> posed)
    {
        var byName = new Dictionary<string, LockpickRigNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
            byName[node.Name] = node;
        var worlds = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
            World(node, byName, posed, worlds, nodes.Count);
        return worlds;
    }

    private static Matrix4x4 World(LockpickRigNode node, Dictionary<string, LockpickRigNode> byName, IReadOnlyDictionary<string, Matrix4x4> posed,
        Dictionary<string, Matrix4x4> worlds, int budget)
    {
        if (worlds.TryGetValue(node.Name, out var known))
            return known;
        var local = posed.TryGetValue(node.Name, out var live) ? live : node.Rest;
        var parent = budget > 0 && node.Parent is { } name && byName.TryGetValue(name, out var up) ? World(up, byName, posed, worlds, budget - 1) : Matrix4x4.Identity;
        return worlds[node.Name] = local * parent;
    }
}

public enum LockpickPinClip { Intro, Hold, Damage, Break }

public sealed class LockpickAnimator
{
    public const string IntroName = "Intro";
    public const string DamageName = "PickDamage";
    public const string BreakName = "PickBreak";
    public const string TurnName = "Rotate";
    public const double FullCondition = 100;

    private readonly double _lockIntro;
    private readonly double _intro;
    private readonly double _damage;
    private readonly double _break;
    private readonly double _turn;
    private double _time;
    private double _lockTime;
    private double _condition = FullCondition;

    public LockpickAnimator(double lockIntroSeconds, double introSeconds, double damageSeconds, double breakSeconds, double turnSeconds)
    {
        _lockIntro = SanitizeDuration(lockIntroSeconds);
        _intro = SanitizeDuration(introSeconds);
        _damage = SanitizeDuration(damageSeconds);
        _break = SanitizeDuration(breakSeconds);
        _turn = SanitizeDuration(turnSeconds);
    }

    private static double SanitizeDuration(double seconds) =>
        double.IsFinite(seconds) && seconds > 0 ? seconds : 0;

    public LockpickPinClip Clip { get; private set; } = LockpickPinClip.Intro;

    public bool PickFollows => Clip != LockpickPinClip.Break;

    public string PinSequence => Clip switch
    {
        LockpickPinClip.Damage => DamageName,
        LockpickPinClip.Break => BreakName,
        _ => IntroName,
    };

    public double PinTime => Clip switch
    {
        LockpickPinClip.Intro => Math.Min(_time, _intro),
        LockpickPinClip.Hold => _intro,
        LockpickPinClip.Damage => (1 - _condition / FullCondition) * _damage,
        _ => Math.Min(_time, _break),
    };

    public string LockSequence => _lockTime < _lockIntro ? IntroName : TurnName;

    public void Open()
    {
        _lockTime = 0;
        Restart();
    }

    public void Restart()
    {
        Clip = LockpickPinClip.Intro;
        _time = 0;
    }

    public void Break()
    {
        Clip = LockpickPinClip.Break;
        _time = 0;
    }

    public bool Tick(double seconds, bool stressed, double condition = FullCondition)
    {
        _condition = double.IsFinite(condition) ? Math.Clamp(condition, 0, FullCondition) : FullCondition;
        if (!double.IsFinite(seconds) || seconds <= 0)
            return false;
        var restarted = false;
        _time += seconds;
        _lockTime += seconds;
        if (Clip == LockpickPinClip.Intro && _time >= _intro)
            Enter(LockpickPinClip.Hold);
        else if (Clip == LockpickPinClip.Break && _time >= _break)
        {
            Restart();
            restarted = true;
        }
        if (Clip is LockpickPinClip.Hold or LockpickPinClip.Damage)
        {
            var wanted = stressed ? LockpickPinClip.Damage : LockpickPinClip.Hold;
            if (wanted != Clip)
                Enter(wanted);
        }
        return restarted;
    }

    public double LockTime(double turnAngle) =>
        _lockTime < _lockIntro
            ? _lockTime
            : (double.IsFinite(turnAngle) ? Math.Clamp(turnAngle / BobbyPinSession.MaxTurn, 0, 1) : 0) * _turn;

    private void Enter(LockpickPinClip clip)
    {
        Clip = clip;
        _time = 0;
    }
}
}
