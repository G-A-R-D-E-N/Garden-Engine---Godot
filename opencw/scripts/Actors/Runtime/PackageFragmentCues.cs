using System.Collections.Generic;
using PackageFragmentKind = Radicle.Interop.PackageFragmentKind;

namespace OpenCommonwealth;

public sealed class PackageFragmentCues
{
    private string? _current;
    private bool _ended;
    private string? _quiet;

    public IReadOnlyList<(string Package, PackageFragmentKind Kind)> Switch(string? next)
    {
        var cues = new List<(string, PackageFragmentKind)>();
        if (next == _current) return cues;
        if (_current is { } previous && !_ended) cues.Add((previous, PackageFragmentKind.OnChange));
        _current = next;
        _ended = false;
        if (next is not null && next != _quiet) cues.Add((next, PackageFragmentKind.OnBegin));
        _quiet = null;
        return cues;
    }

    public (string Package, PackageFragmentKind Kind)? Complete()
    {
        if (_current is not { } package || _ended) return null;
        _ended = true;
        return (package, PackageFragmentKind.OnEnd);
    }

    public (string Package, PackageFragmentKind Kind)? Arrive(PackageProcedureKind kind, PackageSeatOutcome? seat, bool activated)
    {
        var done = kind switch
        {
            PackageProcedureKind.Activate => activated,
            PackageProcedureKind.Sleep or PackageProcedureKind.Eat or PackageProcedureKind.Sit or PackageProcedureKind.UseIdleMarker => seat is { } found && found != PackageSeatOutcome.NoSeat,
            PackageProcedureKind.Sandbox or PackageProcedureKind.Wander or PackageProcedureKind.Patrol or PackageProcedureKind.Follow or PackageProcedureKind.UseWeapon => false,
            _ => true,
        };
        return done ? Complete() : null;
    }

    public void Quiet()
    {
        _quiet = _current;
        _current = null;
        _ended = false;
    }
}
