using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static RadicleDoorway.Ops;

namespace RadicleDoorway;

internal static class CallRules
{
    private static readonly Regex Ba2Allow = new Regex(@"/opencw/Services/Assets/AssetLibrary/Ba2ExtractorService\.cs$");
    private static readonly Regex EnvironmentAllow = new Regex(@"/(GameLoader|Mo2ProfileLoader|EditorRadicleGateway)\.cs$|/opencw/(tools|probes)/");
    private static readonly Regex PluginName = new Regex(@"^[^/\\]+\.(esm|esp|esl)$", RegexOptions.IgnoreCase);
    private static readonly Regex FormParameter = new Regex(@"form_?(id|key)", RegexOptions.IgnoreCase);

    private static bool IsFormType(ITypeSymbol? type) => type != null && (type.Name == "FormKey" || type.Name == "FormId" || type.Name == "FormID");

    internal static void OnCall(OperationAnalysisContext context)
    {
        var tree = context.Operation.Syntax.SyntaxTree;
        if (Skip(tree)) return;
        if (context.Operation is IInvocationOperation call)
        {
            string type = call.TargetMethod.ContainingType.Name, name = call.TargetMethod.Name;
            if (type == "Ba2Archive" && name == "Open" && !Skip(tree, Ba2Allow)) Report(context, Rules.Ba2, call.Syntax);
            if (type == "RadicleEnvironment" && (name == "Load" || name == "Open") && !Skip(tree, EnvironmentAllow)) Report(context, Rules.Environment, call.Syntax);
            if (type == "NativeLibrary" && !Skip(tree, NativeAllow)
                && call.Arguments.Any(argument => argument.Value.DescendantsAndSelf().Any(op => ConstantString(op)?.IndexOf("radicle", StringComparison.OrdinalIgnoreCase) >= 0)))
                Report(context, Rules.Native, call.Syntax);
            if (FormArguments(call.Arguments, null)) Report(context, Rules.FormId, call.Syntax);
        }
        else if (context.Operation is IObjectCreationOperation creation && FormArguments(creation.Arguments, creation.Type)) Report(context, Rules.FormId, creation.Syntax);
    }

    private static bool FormArguments(ImmutableArray<IArgumentOperation> arguments, ITypeSymbol? created)
    {
        bool creatingForm = IsFormType(created);
        foreach (var argument in arguments)
        {
            var parameter = argument.Parameter;
            bool formParameter = creatingForm || (parameter != null && (IsFormType(parameter.Type) || FormParameter.IsMatch(parameter.Name)));
            if (!formParameter) continue;
            if (IsNonZeroInteger(argument.Value)) return true;
            if (creatingForm && ConstantString(argument.Value) is { } text && PluginName.IsMatch(text)) return true;
        }
        return false;
    }

    internal static void OnAttribute(SyntaxNodeAnalysisContext context)
    {
        var attribute = (AttributeSyntax)context.Node;
        var tree = attribute.SyntaxTree;
        if (Skip(tree, NativeAllow) || attribute.ArgumentList == null || attribute.ArgumentList.Arguments.Count == 0) return;
        if (!(context.SemanticModel.GetSymbolInfo(attribute).Symbol is IMethodSymbol ctor)) return;
        if (ctor.ContainingType.Name != "DllImportAttribute" && ctor.ContainingType.Name != "LibraryImportAttribute") return;
        var library = context.SemanticModel.GetConstantValue(attribute.ArgumentList.Arguments[0].Expression);
        if (library.HasValue && library.Value is string name && name.IndexOf("radicle", StringComparison.OrdinalIgnoreCase) >= 0)
            context.ReportDiagnostic(Diagnostic.Create(Rules.Native, attribute.GetLocation()));
    }
}
