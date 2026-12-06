using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using static OpenCommonwealth.Generators.CompatibilityRegistryGenerator;

namespace OpenCommonwealth.Generators;

internal static class CompatibilityRegistryEmitter
{
    internal static string RenderRegistryClass(string className, List<EntryModel> entries)
    {
        var papyrusEntries = entries.Where(static e => e.Surface == SurfaceKind.PapyrusNative).ToList();
        var ctdaEntries = entries.Where(static e => e.Surface == SurfaceKind.CtdaCondition).ToList();
        var consoleEntries = entries.Where(static e => e.Surface == SurfaceKind.ConsoleCommand).ToList();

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
        foreach (var entry in papyrusEntries.Where(static e => e.Parameters.Any(static p => p.Kind == ParamKind.Receiver || p.Kind == ParamKind.Context)))
            sb.Append("            ").Append(EscapeStringLiteral(entry.PrimaryKey.ToLowerInvariant())).AppendLine(" => true,");
        sb.AppendLine("            _ => false,");
        sb.AppendLine("        };");
        sb.AppendLine();

        EmitStringDispatcher(
            sb,
            "TryDispatchPapyrusNative",
            "string scriptName, string functionName",
            "scriptName, functionName",
            "(scriptName ?? string.Empty) + \".\" + (functionName ?? string.Empty)",
            papyrusEntries,
            includeAlias: false,
            includeContext: false);

        EmitStringDispatcher(
            sb,
            "TryDispatchCtdaCondition",
            "string functionName",
            "functionName",
            "functionName ?? string.Empty",
            ctdaEntries,
            includeAlias: false,
            includeContext: false);

        EmitCtdaByIdDispatcher(sb, ctdaEntries);

        EmitStringDispatcher(
            sb,
            "TryDispatchConsoleCommand",
            "string commandName",
            "commandName",
            "commandName ?? string.Empty",
            consoleEntries,
            includeAlias: true,
            includeContext: true);

        sb.AppendLine("}");
        return sb.ToString();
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

    private static void EmitStringDispatcher(
        StringBuilder sb,
        string methodName,
        string keyParams,
        string keyArgs,
        string keyExpr,
        List<EntryModel> entries,
        bool includeAlias,
        bool includeContext)
    {
        if (methodName == "TryDispatchPapyrusNative")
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
        else if (includeContext)
        {
            if (!entries.Any(static entry => entry.Parameters.Any(static parameter => parameter.Kind == ParamKind.CommandContext)))
            {
                sb.Append("    public static bool ").Append(methodName).Append('(').Append(keyParams).AppendLine(",");
                sb.AppendLine("        IEngineServices? services, IReadOnlyList<EngineValue> arguments, out EngineValue result) =>");
                sb.Append("        ").Append(methodName).Append('(').Append(keyArgs).AppendLine(", null, services, arguments, out result);");
                sb.AppendLine();
            }
            sb.Append("    public static bool ").Append(methodName).Append('(').Append(keyParams).AppendLine(",");
            sb.AppendLine("        ConsoleCommandContext? context, IEngineServices? services, IReadOnlyList<EngineValue> arguments, out EngineValue result)");
            sb.AppendLine("    {");
        }
        else
        {
            sb.Append("    public static bool ").Append(methodName).Append('(').Append(keyParams).AppendLine(",");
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
            sb.Append("        switch ((").Append(keyExpr).AppendLine(").ToLowerInvariant())");
            sb.AppendLine("        {");
            foreach (var entry in entries)
            {
                sb.Append("            case ").Append(EscapeStringLiteral(entry.PrimaryKey.ToLowerInvariant())).AppendLine(":");
                if (includeAlias && !string.IsNullOrWhiteSpace(entry.SecondaryKey))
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
        var withIds = entries.Where(static e => e.NumericId != 0).ToList();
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
        if (entry.Parameters.Any(static parameter => parameter.Kind == ParamKind.CommandContext))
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
}
