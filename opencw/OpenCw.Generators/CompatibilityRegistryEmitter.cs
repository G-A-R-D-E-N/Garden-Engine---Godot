using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace OpenCommonwealth.Generators;

internal static class CompatibilityRegistryEmitter
{
    private readonly struct StringDispatcherSpec(string methodName, string keyParams, string keyArgs, string keyExpr, bool includeAlias, bool includeContext)
    {
        public string MethodName => methodName;
        public string KeyParams => keyParams;
        public string KeyArgs => keyArgs;
        public string KeyExpr => keyExpr;
        public bool IncludeAlias => includeAlias;
        public bool IncludeContext => includeContext;
    }

    internal static string RenderRegistryClass(string className, List<EntryModel> entries)
    {
        var papyrusEntries = new List<EntryModel>();
        var ctdaEntries = new List<EntryModel>();
        var consoleEntries = new List<EntryModel>();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Surface == SurfaceKind.PapyrusNative) papyrusEntries.Add(entry);
            else if (entry.Surface == SurfaceKind.CtdaCondition) ctdaEntries.Add(entry);
            else if (entry.Surface == SurfaceKind.ConsoleCommand) consoleEntries.Add(entry);
        }

        var sb = new StringBuilder(4096);
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using OpenCommonwealth.Core;");
        sb.AppendLine();
        sb.AppendLine("namespace OpenCommonwealth.Generated;");
        sb.AppendLine();
        sb.Append("public static class ").AppendLine(className);
        sb.AppendLine("{");

        EmitDescriptorArray(sb, "AllEntries", entries);
        EmitDescriptorArray(sb, "PapyrusNatives", papyrusEntries);
        EmitDescriptorArray(sb, "CtdaConditions", ctdaEntries);
        EmitDescriptorArray(sb, "ConsoleCommands", consoleEntries);

        sb.AppendLine("    public static bool PapyrusNativeUsesContextReceiver(string scriptName, string functionName) =>");
        sb.AppendLine("        ((scriptName ?? string.Empty) + \".\" + (functionName ?? string.Empty)).ToLowerInvariant() switch");
        sb.AppendLine("        {");
        for (var i = 0; i < papyrusEntries.Count; i++)
        {
            var entry = papyrusEntries[i];
            if (UsesContextReceiver(entry))
                sb.Append("            ").Append(EscapeStringLiteral(entry.PrimaryKey.ToLowerInvariant())).AppendLine(" => true,");
        }
        sb.AppendLine("            _ => false,");
        sb.AppendLine("        };");
        sb.AppendLine();

        EmitStringDispatcher(
            sb,
            new StringDispatcherSpec(
                "TryDispatchPapyrusNative",
                "string scriptName, string functionName",
                "scriptName, functionName",
                "(scriptName ?? string.Empty) + \".\" + (functionName ?? string.Empty)",
                includeAlias: false,
                includeContext: false),
            papyrusEntries);

        EmitStringDispatcher(
            sb,
            new StringDispatcherSpec(
                "TryDispatchCtdaCondition",
                "string functionName",
                "functionName",
                "functionName ?? string.Empty",
                includeAlias: false,
                includeContext: false),
            ctdaEntries);

        EmitCtdaByIdDispatcher(sb, ctdaEntries);

        EmitStringDispatcher(
            sb,
            new StringDispatcherSpec(
                "TryDispatchConsoleCommand",
                "string commandName",
                "commandName",
                "commandName ?? string.Empty",
                includeAlias: true,
                includeContext: true),
            consoleEntries);

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static bool UsesContextReceiver(EntryModel entry)
    {
        for (var i = 0; i < entry.Parameters.Length; i++)
        {
            var kind = entry.Parameters[i].Kind;
            if (kind == ParamKind.Receiver || kind == ParamKind.Context) return true;
        }
        return false;
    }

    private static bool HasParamKind(EntryModel entry, ParamKind kind)
    {
        for (var i = 0; i < entry.Parameters.Length; i++)
            if (entry.Parameters[i].Kind == kind) return true;
        return false;
    }

    private static bool AnyEntryHasCommandContext(List<EntryModel> entries)
    {
        for (var i = 0; i < entries.Count; i++)
            if (HasParamKind(entries[i], ParamKind.CommandContext)) return true;
        return false;
    }

    private static void EmitDescriptorArray(StringBuilder sb, string propertyName, List<EntryModel> entries)
    {
        sb.Append("    public static IReadOnlyList<CompatibilityEntryInfo> ").Append(propertyName).AppendLine(" { get; } = new CompatibilityEntryInfo[]");
        sb.AppendLine("    {");
        foreach (var entry in entries)
        {
            sb.Append("        new(")
              .Append(SurfaceEnumExpr(entry.Surface)).Append(", ")
              .Append(EscapeStringLiteral(entry.PrimaryKey)).Append(", ")
              .Append(entry.SecondaryKey is null ? "null" : EscapeStringLiteral(entry.SecondaryKey)).Append(", ")
              .Append(entry.NumericId.ToString(CultureInfo.InvariantCulture)).Append(", ")
              .Append(EscapeStringLiteral(entry.DeclaringTypePlain)).Append(", ")
              .Append(EscapeStringLiteral(entry.MethodName)).Append(", ")
              .Append(entry.IsUnimplementedStub ? "true" : "false")
              .AppendLine("),");
        }
        sb.AppendLine("    };");
        sb.AppendLine();
    }

    private static void EmitStringDispatcher(StringBuilder sb, StringDispatcherSpec spec, List<EntryModel> entries)
    {
        if (spec.MethodName == "TryDispatchPapyrusNative")
        {
            sb.AppendLine("    public static bool TryDispatchPapyrusNative(string scriptName, string functionName,");
            sb.AppendLine("        IEngineServices? services, IReadOnlyList<EngineValue> arguments, out EngineValue result) =>");
            sb.AppendLine("        TryDispatchPapyrusNative(scriptName, functionName, new PapyrusNativeContext(EngineValue.None, services), arguments, out result);");
            sb.AppendLine();
            sb.AppendLine("    public static bool TryDispatchPapyrusNative(string scriptName, string functionName,");
            sb.AppendLine("        PapyrusNativeContext context, IReadOnlyList<EngineValue> arguments, out EngineValue result)");
            sb.AppendLine("    {");
            sb.AppendLine("        var services = context.Services;");
        }
        else if (spec.IncludeContext)
        {
            if (!AnyEntryHasCommandContext(entries))
            {
                sb.Append("    public static bool ").Append(spec.MethodName).Append('(').Append(spec.KeyParams).AppendLine(",");
                sb.AppendLine("        IEngineServices? services, IReadOnlyList<EngineValue> arguments, out EngineValue result) =>");
                sb.Append("        ").Append(spec.MethodName).Append('(').Append(spec.KeyArgs).AppendLine(", null, services, arguments, out result);");
                sb.AppendLine();
            }
            sb.Append("    public static bool ").Append(spec.MethodName).Append('(').Append(spec.KeyParams).AppendLine(",");
            sb.AppendLine("        ConsoleCommandContext? context, IEngineServices? services, IReadOnlyList<EngineValue> arguments, out EngineValue result)");
            sb.AppendLine("    {");
        }
        else
        {
            sb.Append("    public static bool ").Append(spec.MethodName).Append('(').Append(spec.KeyParams).AppendLine(",");
            sb.AppendLine("        IEngineServices? services, IReadOnlyList<EngineValue> arguments, out EngineValue result)");
            sb.AppendLine("    {");
        }
        if (entries.Count == 0)
        {
            sb.AppendLine("        result = EngineValue.None;");
            sb.AppendLine("        return false;");
        }
        else
        {
            sb.Append("        switch ((").Append(spec.KeyExpr).AppendLine(").ToLowerInvariant())");
            sb.AppendLine("        {");
            foreach (var entry in entries)
            {
                sb.Append("            case ").Append(EscapeStringLiteral(entry.PrimaryKey.ToLowerInvariant())).AppendLine(":");
                if (spec.IncludeAlias && !string.IsNullOrWhiteSpace(entry.SecondaryKey))
                {
                    sb.Append("            case ").Append(EscapeStringLiteral(entry.SecondaryKey!.ToLowerInvariant())).AppendLine(":");
                }
                EmitInvocationBlock(sb, entry);
                sb.AppendLine("                return true;");
            }
            sb.AppendLine("            default:");
            sb.AppendLine("                result = EngineValue.None;");
            sb.AppendLine("                return false;");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitCtdaByIdDispatcher(StringBuilder sb, List<EntryModel> entries)
    {
        var withIds = new List<EntryModel>();
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].NumericId != 0) withIds.Add(entries[i]);
        sb.AppendLine("    public static bool TryDispatchCtdaConditionById(ushort functionId,");
        sb.AppendLine("        IEngineServices? services, IReadOnlyList<EngineValue> arguments, out EngineValue result)");
        sb.AppendLine("    {");
        if (withIds.Count == 0)
        {
            sb.AppendLine("        result = EngineValue.None;");
            sb.AppendLine("        return false;");
        }
        else
        {
            sb.AppendLine("        switch (functionId)");
            sb.AppendLine("        {");
            foreach (var entry in withIds)
            {
                sb.Append("            case ").Append(entry.NumericId.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
                EmitInvocationBlock(sb, entry);
                sb.AppendLine("                return true;");
            }
            sb.AppendLine("            default:");
            sb.AppendLine("                result = EngineValue.None;");
            sb.AppendLine("                return false;");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitInvocationBlock(StringBuilder sb, EntryModel entry)
    {
        var args = new List<string>(entry.Parameters.Length);
        var argIndex = 0;
        var keyLiteral = EscapeStringLiteral(entry.PrimaryKey);
        if (HasParamKind(entry, ParamKind.CommandContext))
        {
            sb.AppendLine("                if (context is null) { result = EngineValue.None; return false; }");
        }

        foreach (var param in entry.Parameters)
        {
            if (param.Kind == ParamKind.Service)
            {
                var slotExpr = param.ServiceSlotExpr ?? "null";
                args.Add("CompatibilityDispatch.RequireService<" + param.TypeDisplay + ">(services, " + slotExpr + ", " + keyLiteral + ")");
            }
            else if (param.Kind == ParamKind.Receiver)
            {
                args.Add("context.Receiver");
            }
            else if (param.Kind == ParamKind.Context)
            {
                args.Add("context");
            }
            else if (param.Kind == ParamKind.CommandContext)
            {
                args.Add("context!");
            }
            else if (param.Kind == ParamKind.RawArgList)
            {
                args.Add("arguments ?? Array.Empty<EngineValue>()");
            }
            else
            {
                args.Add(BuildArgExpression(param, argIndex++, keyLiteral));
            }
        }

        var callExpr = entry.DeclaringTypeDisplay + "." + entry.MethodName + "(" + string.Join(", ", args) + ")";
        if (entry.ReturnKind == ReturnKind.Void)
        {
            sb.Append("                ").Append(callExpr).AppendLine(";");
            sb.AppendLine("                result = EngineValue.None;");
            return;
        }
        var wrapped = entry.ReturnKind switch
        {
            ReturnKind.Bool => $"EngineValue.FromBool({callExpr})",
            ReturnKind.Int32 or ReturnKind.Int16 or ReturnKind.UInt16 or ReturnKind.Byte or ReturnKind.SByte => $"EngineValue.FromInt({callExpr})",
            ReturnKind.UInt32 or ReturnKind.Int64 => $"EngineValue.FromInt64({callExpr})",
            ReturnKind.UInt64 => $"EngineValue.FromInt64(unchecked((long){callExpr}))",
            ReturnKind.Single or ReturnKind.Double => $"EngineValue.FromFloat({callExpr})",
            ReturnKind.Decimal => $"EngineValue.FromFloat((double){callExpr})",
            ReturnKind.String => $"EngineValue.FromString({callExpr})",
            ReturnKind.EngineValue => callExpr,
            ReturnKind.EngineRefHandle => $"EngineValue.FromReference({callExpr})",
            ReturnKind.EngineFormKey => $"EngineValue.FromString({callExpr}.ToString())",
            _ => "EngineValue.None",
        };
        sb.Append("                result = ").Append(wrapped).AppendLine(";");
    }

    private static string BuildArgExpression(ParamModel param, int argIndex, string keyLiteral)
    {
        var idx = argIndex.ToString(CultureInfo.InvariantCulture);
        var hasDef = param.HasDefault ? "true" : "false";
        var listExpr = "(arguments ?? Array.Empty<EngineValue>())";
        if (param.Kind == ParamKind.NullableString)
        {
            return $"CompatibilityDispatch.ArgNullableString({listExpr}, {idx}, {hasDef}, {param.DefaultLiteral}, {keyLiteral})";
        }
        if (ScalarTypes.TryGetValue(param.TypeDisplay, out var spec))
        {
            return spec.NeedsDefault
                ? $"CompatibilityDispatch.{spec.ArgMethod}({listExpr}, {idx}, {hasDef}, {param.DefaultLiteral}, {keyLiteral})"
                : $"CompatibilityDispatch.{spec.ArgMethod}({listExpr}, {idx}, {hasDef}, {keyLiteral})";
        }
        return "default";
    }

    private static string SurfaceEnumExpr(SurfaceKind surface) => surface switch
    {
        SurfaceKind.PapyrusNative => "CompatibilitySurfaceKind.PapyrusNative",
        SurfaceKind.CtdaCondition => "CompatibilitySurfaceKind.CtdaCondition",
        SurfaceKind.ConsoleCommand => "CompatibilitySurfaceKind.ConsoleCommand",
        _ => "CompatibilitySurfaceKind.PapyrusNative",
    };

    internal static string EscapeStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(ch); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    internal static readonly Dictionary<string, (ParamKind Param, ReturnKind Return, string ArgMethod, bool NeedsDefault, string Fallback)> ScalarTypes = new(StringComparer.Ordinal)
    {
        { "bool", (ParamKind.Bool, ReturnKind.Bool, "ArgBool", true, "false") },
        { "int", (ParamKind.Int32, ReturnKind.Int32, "ArgInt32", true, "0") },
        { "uint", (ParamKind.UInt32, ReturnKind.UInt32, "ArgUInt32", true, "0") },
        { "long", (ParamKind.Int64, ReturnKind.Int64, "ArgInt64", true, "0") },
        { "ulong", (ParamKind.UInt64, ReturnKind.UInt64, "ArgUInt64", true, "0") },
        { "short", (ParamKind.Int16, ReturnKind.Int16, "ArgInt16", true, "0") },
        { "ushort", (ParamKind.UInt16, ReturnKind.UInt16, "ArgUInt16", true, "0") },
        { "byte", (ParamKind.Byte, ReturnKind.Byte, "ArgByte", true, "0") },
        { "sbyte", (ParamKind.SByte, ReturnKind.SByte, "ArgSByte", true, "0") },
        { "float", (ParamKind.Single, ReturnKind.Single, "ArgSingle", true, "0f") },
        { "double", (ParamKind.Double, ReturnKind.Double, "ArgDouble", true, "0d") },
        { "decimal", (ParamKind.Decimal, ReturnKind.Decimal, "ArgDecimal", true, "0m") },
        { "string", (ParamKind.String, ReturnKind.String, "ArgString", true, "string.Empty") },
        { "global::OpenCommonwealth.Core.EngineValue", (ParamKind.EngineValue, ReturnKind.EngineValue, "ArgValue", true, "default") },
        { "global::OpenCommonwealth.Core.EngineRefHandle", (ParamKind.EngineRefHandle, ReturnKind.EngineRefHandle, "ArgRefHandle", false, "default") },
        { "global::OpenCommonwealth.Core.EngineFormKey", (ParamKind.EngineFormKey, ReturnKind.EngineFormKey, "ArgFormKey", false, "default") },
        { "global::OpenCommonwealth.Core.EngineVector3", (ParamKind.EngineVector3, ReturnKind.Unsupported, "ArgVector3", false, "default") },
    };

    internal enum SurfaceKind { PapyrusNative, CtdaCondition, ConsoleCommand }

    internal enum ParamKind
    {
        Unsupported, Service, Receiver, Context, CommandContext, RawArgList, Bool, Int32, UInt32, Int64, UInt64, Int16, UInt16,
        Byte, SByte, Single, Double, Decimal, String, NullableString, EngineValue, EngineRefHandle, EngineFormKey, EngineVector3,
    }

    internal enum ReturnKind
    {
        Unsupported, Void, Bool, Int32, UInt32, Int64, UInt64, Int16, UInt16,
        Byte, SByte, Single, Double, Decimal, String, EngineValue, EngineRefHandle, EngineFormKey,
    }

    internal sealed class ParamModel(ParamKind kind, string typeDisplay, string? serviceSlotExpr, bool hasDefault, string defaultLiteral) : IEquatable<ParamModel>
    {
        public ParamKind Kind => kind;
        public string TypeDisplay => typeDisplay;
        public string? ServiceSlotExpr => serviceSlotExpr;
        public bool HasDefault => hasDefault;
        public string DefaultLiteral => defaultLiteral;

        public bool Equals(ParamModel? other) =>
            other is not null && Kind == other.Kind && TypeDisplay == other.TypeDisplay &&
            ServiceSlotExpr == other.ServiceSlotExpr && HasDefault == other.HasDefault && DefaultLiteral == other.DefaultLiteral;

        public override bool Equals(object? obj) => obj is ParamModel other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = (int)Kind;
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(TypeDisplay);
                hash = (hash * 397) ^ (ServiceSlotExpr is null ? 0 : StringComparer.Ordinal.GetHashCode(ServiceSlotExpr));
                hash = (hash * 397) ^ HasDefault.GetHashCode();
                return (hash * 397) ^ StringComparer.Ordinal.GetHashCode(DefaultLiteral);
            }
        }
    }

    internal sealed class EntryModel(
        SurfaceKind surface,
        string primaryKey,
        string? secondaryKey,
        string scopeKey,
        string memberKey,
        ushort numericId,
        string declaringTypeDisplay,
        string declaringTypePlain,
        string methodName,
        string methodIdentity,
        bool isUnimplementedStub,
        string? signatureError,
        string? stubError,
        string filePath,
        TextSpan textSpan,
        LinePositionSpan lineSpan,
        ImmutableArray<ParamModel> parameters,
        ReturnKind returnKind) : IEquatable<EntryModel>
    {
        public SurfaceKind Surface => surface;
        public string PrimaryKey => primaryKey;
        public string? SecondaryKey => secondaryKey;
        public string ScopeKey => scopeKey;
        public string MemberKey => memberKey;
        public ushort NumericId => numericId;
        public string DeclaringTypeDisplay => declaringTypeDisplay;
        public string DeclaringTypePlain => declaringTypePlain;
        public string MethodName => methodName;
        public string MethodIdentity => methodIdentity;
        public bool IsUnimplementedStub => isUnimplementedStub;
        public string? SignatureError => signatureError;
        public string? StubError => stubError;
        public string FilePath => filePath;
        public TextSpan TextSpan => textSpan;
        public LinePositionSpan LineSpan => lineSpan;
        public ImmutableArray<ParamModel> Parameters => parameters;
        public ReturnKind ReturnKind => returnKind;

        public bool Equals(EntryModel? other)
        {
            if (other is null) return false;
            if (Surface != other.Surface || PrimaryKey != other.PrimaryKey || SecondaryKey != other.SecondaryKey ||
                ScopeKey != other.ScopeKey || MemberKey != other.MemberKey || NumericId != other.NumericId ||
                DeclaringTypeDisplay != other.DeclaringTypeDisplay || MethodName != other.MethodName || MethodIdentity != other.MethodIdentity ||
                IsUnimplementedStub != other.IsUnimplementedStub || SignatureError != other.SignatureError ||
                StubError != other.StubError || FilePath != other.FilePath ||
                !TextSpan.Equals(other.TextSpan) || !LineSpan.Equals(other.LineSpan) ||
                ReturnKind != other.ReturnKind || Parameters.Length != other.Parameters.Length)
            {
                return false;
            }
            for (var i = 0; i < Parameters.Length; i++)
            {
                if (!Parameters[i].Equals(other.Parameters[i])) return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is EntryModel other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = (int)Surface;
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(PrimaryKey);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(DeclaringTypeDisplay);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(MethodName);
                return (hash * 397) ^ (int)ReturnKind;
            }
        }
    }
}
