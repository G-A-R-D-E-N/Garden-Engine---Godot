using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RadicleDoorway;

internal static class Ops
{
    internal static readonly Regex NativeAllow = new Regex(@"/RadicleNativePath\.cs$");

    internal static bool Skip(SyntaxTree tree, Regex? allow = null)
    {
        string path = (tree.FilePath ?? "").Replace('\\', '/');
        return path.Contains("/Radicle.Interop") || path.Contains("/obj/") || path.Contains("/tests/") || (allow != null && allow.IsMatch(path));
    }

    internal static IOperation Strip(IOperation op)
    {
        while (op is IConversionOperation conversion) op = conversion.Operand;
        return op;
    }

    internal static string Member(IOperation op)
    {
        switch (Strip(op))
        {
            case IPropertyReferenceOperation property: return property.Property.Name;
            case IFieldReferenceOperation field: return field.Field.Name;
            case ILocalReferenceOperation local: return local.Local.Name;
            case IParameterReferenceOperation parameter: return parameter.Parameter.Name;
            case IInvocationOperation call: return call.TargetMethod.Name;
            default: return "";
        }
    }

    internal static string Owner(IOperation op)
    {
        switch (Strip(op))
        {
            case IPropertyReferenceOperation property: return property.Property.ContainingType.Name;
            case IFieldReferenceOperation field: return field.Field.ContainingType.Name;
            default: return "";
        }
    }

    internal static bool IsNonZeroInteger(IOperation op)
    {
        if (!op.ConstantValue.HasValue) return false;
        switch (op.ConstantValue.Value)
        {
            case int i: return i != 0;
            case uint u: return u != 0;
            case long l: return l != 0;
            case ulong ul: return ul != 0;
            case short s: return s != 0;
            case ushort us: return us != 0;
            case byte b: return b != 0;
            default: return false;
        }
    }

    internal static string? ConstantString(IOperation op) => op.ConstantValue.HasValue ? op.ConstantValue.Value as string : null;

    internal static void Report(OperationAnalysisContext context, DiagnosticDescriptor rule, SyntaxNode node) =>
        context.ReportDiagnostic(Diagnostic.Create(rule, node.GetLocation()));

    internal static void Report(SyntaxNodeAnalysisContext context, DiagnosticDescriptor rule, SyntaxNode node) =>
        context.ReportDiagnostic(Diagnostic.Create(rule, node.GetLocation()));
}
