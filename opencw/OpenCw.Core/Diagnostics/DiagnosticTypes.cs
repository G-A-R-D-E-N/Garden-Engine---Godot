using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Diagnostics;

[Flags]
public enum DiagnosticCategory
{
    None = 0,
    FrameHitch = 1 << 0,
    AiNav = 1 << 1,
    Anim = 1 << 2,
    Interact = 1 << 3,
    Media = 1 << 4,
    Spawn = 1 << 5,
    All = FrameHitch | AiNav | Anim | Interact | Media | Spawn,
}

public enum DiagnosticSeverity
{
    Info = 0,
    Warn = 1,
    Error = 2,
}

public enum InteractRejectReason
{
    None = 0,
    NoCollider = 1,
    WrongLayer = 2,
    Disabled = 3,
    OutOfRange = 4,
    NoHandler = 5,
    Blocked = 6,
    Other = 7,
}

public enum DuplicateSpawnKind
{
    RefFormKey = 0,
    BaseActorFormKey = 1,
}

public readonly record struct DiagVector3(double X, double Y, double Z)
{
    public double DistanceSquaredTo(DiagVector3 other)
    {
        double dx = X - other.X;
        double dy = Y - other.Y;
        double dz = Z - other.Z;
        return (dx * dx) + (dy * dy) + (dz * dz);
    }

    public double DistanceTo(DiagVector3 other) => Math.Sqrt(DistanceSquaredTo(other));
}

public readonly record struct DiagnosticField(string Key, string Value);

public sealed record DiagnosticEvent(
    long Sequence,
    DateTimeOffset TimestampUtc,
    DiagnosticCategory Category,
    DiagnosticSeverity Severity,
    string Code,
    string Message,
    IReadOnlyList<DiagnosticField> Fields);
