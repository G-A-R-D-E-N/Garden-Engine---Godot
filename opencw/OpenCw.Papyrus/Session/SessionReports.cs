using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Session;

public sealed record AttachIssue(string Owner, string Script, string? Property, string Reason)
{
    public override string ToString() =>
        $"owner {Owner}{(Script.Length == 0 ? "" : " script " + Script)}{(Property is null ? "" : " property " + Property)}: {Reason}";
}

public sealed record ReferenceAttachResult(IReadOnlyList<ScriptInstance> Instances,
    IReadOnlyList<VmResult> Initialization, string? Refusal, string? Detail = null)
{
    public IReadOnlyList<AttachIssue> Issues { get; init; } = Array.Empty<AttachIssue>();

    public bool Partial => Refusal is null && Issues.Count > 0;

    public bool Ready => Refusal is null && Initialization.All(init => init.Completed || init.Reason == VmStopReason.Waiting);
}

public sealed record RanFragment(string Quest, int Stage, string Script, string Function)
{
    public override string ToString() => $"quest {Quest} stage {Stage} fragment {Script}.{Function} ran";
}
