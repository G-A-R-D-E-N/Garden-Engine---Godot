using System;

namespace OpenCommonwealth.Core;

public sealed record CompatibilityEntryInfo(
    CompatibilitySurfaceKind Surface,
    string PrimaryKey,
    string? SecondaryKey,
    ushort NumericId,
    string DeclaringType,
    string MethodName,
    bool IsUnimplementedStub);

[AttributeUsage(AttributeTargets.Parameter)]
public sealed class PapyrusReceiverAttribute : Attribute
{
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class PapyrusNativeAttribute : Attribute
{
    public PapyrusNativeAttribute(string scriptName, string functionName)
    {
        ScriptName = scriptName ?? string.Empty;
        FunctionName = functionName ?? string.Empty;
    }

    public string ScriptName { get; }

    public string FunctionName { get; }

    public bool IsGlobal { get; init; }

    public bool IsLatent { get; init; }

    public string? EvidenceKey { get; init; }

    public string? RequiredScript { get; init; }

    public bool IsUnimplementedStub { get; init; }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class CtdaConditionAttribute : Attribute
{
    public CtdaConditionAttribute(string functionName)
    {
        FunctionId = 0;
        FunctionName = functionName ?? string.Empty;
    }

    public CtdaConditionAttribute(ushort functionId, string functionName)
    {
        FunctionId = functionId;
        FunctionName = functionName ?? string.Empty;
    }

    public ushort FunctionId { get; }

    public string FunctionName { get; }

    public bool FirstParamIsQuest { get; init; }

    public bool IsUnimplementedStub { get; init; }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class ConsoleCommandAttribute : Attribute
{
    public ConsoleCommandAttribute(string commandName)
    {
        CommandName = commandName ?? string.Empty;
    }

    public string CommandName { get; }

    public string? Alias { get; init; }

    public string? Usage { get; init; }

    public bool RequiresTarget { get; init; }

    public bool IsUnimplementedStub { get; init; }
}

public sealed class ConsoleCommandContext
{
    public ConsoleCommandContext(object? host)
    {
        Host = host;
    }

    public object? Host { get; }

    public object? Result { get; set; }
}
