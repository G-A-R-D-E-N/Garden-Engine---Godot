using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static RadicleDoorway.Ops;
using static RadicleDoorway.Provenance;

namespace RadicleDoorway;

internal static class ReadRules
{
    private static readonly Regex GameRootName = new Regex(@"^(game|fo4|fallout4)?data(root|roots|dir|directory|folder)s?$|^fallout4(root|dir|path)$|^(game|fo4)root$", RegexOptions.IgnoreCase);
    private static readonly Regex GameExtension = new Regex(@"\.(nif|hkx|swf|pex|esm|esp|esl|ba2|bsa|dds|bgsm|bgem|wav|xwm|fuz|gfuz|lip|strings|dlstrings|ilstrings|ogg)\b", RegexOptions.IgnoreCase);
    private static readonly Regex ExtensionLiteral = new Regex(@"^\*?\.(nif|hkx|swf|pex|esm|esp|esl|ba2|bsa|dds|bgsm|bgem|wav|xwm|fuz|gfuz|lip|strings|dlstrings|ilstrings|ogg)$", RegexOptions.IgnoreCase);
    private static readonly Regex NameTokens = new Regex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z0-9]+|[0-9]+");
    private static readonly Regex Loader = new Regex(@"^(Try)?(Open|Read|Load|Parse|Decode)");
    private static readonly Regex PathParameter = new Regex(@"^(abs|file)?path$|^file(name)?$", RegexOptions.IgnoreCase);

    private const int FileAccessWrite = 2;
    private const int FileModeAppend = 6;

    private static readonly HashSet<string> FormatTokens = new HashSet<string>
    {
        "hkx", "nif", "ba2", "swf", "pex", "esm", "esp", "esl", "dds", "bgsm", "bgem", "wav", "xwm", "xwma", "fuz", "gfuz",
    };

    private static readonly HashSet<string> FileReads = new HashSet<string>
    {
        "ReadAllBytes", "ReadAllBytesAsync", "ReadAllText", "ReadAllTextAsync", "ReadAllLines", "ReadAllLinesAsync",
        "ReadLines", "ReadLinesAsync", "OpenRead", "Open", "OpenText", "OpenHandle",
    };

    internal static void OnBlock(OperationBlockAnalysisContext context, ConcurrentDictionary<SyntaxTree, bool> magicFiles)
    {
        foreach (var block in context.OperationBlocks)
        {
            if (Skip(block.Syntax.SyntaxTree)) continue;
            var operations = block.DescendantsAndSelf().ToList();
            ReportRawReads(context, operations, magicFiles);
            SubrecordRules.ReportSubrecordDecoding(context, operations);
        }
    }

    private static bool IsGameRoot(IOperation op) => GameRootName.IsMatch(Member(op));

    private static bool IsGameFileName(IOperation op) => ConstantString(op) is { } text && GameExtension.IsMatch(text);

    private static bool IsGameSource(IOperation op) => IsGameRoot(op) || IsGameFileName(op);

    private static void ReportRawReads(OperationBlockAnalysisContext context, List<IOperation> operations, ConcurrentDictionary<SyntaxTree, bool> magicFiles)
    {
        var reads = operations.Where(op => ReadSink(op) != null || LoaderSink(op) != null).ToList();
        if (reads.Count == 0) return;
        var sources = Taint(operations, IsGameSource);
        foreach (var op in reads)
        {
            var path = ReadSink(op);
            bool hit = path != null
                ? IsTainted(path, sources, IsGameSource) || FormatFile(op.Syntax, magicFiles)
                : IsTainted(LoaderSink(op)!, sources, IsGameSource);
            if (hit) context.ReportDiagnostic(Diagnostic.Create(Rules.RawRead, op.Syntax.GetLocation()));
        }
    }

    private static IOperation? ReadSink(IOperation op)
    {
        switch (op)
        {
            case IInvocationOperation call:
                string type = call.TargetMethod.ContainingType.ToDisplayString();
                if (type == "System.IO.File" && FileReads.Contains(call.TargetMethod.Name)) return WriteOnly(call.Arguments) ? null : PathArgument(call.Arguments);
                if (type == "System.IO.MemoryMappedFiles.MemoryMappedFile" && call.TargetMethod.Name == "CreateFromFile") return PathArgument(call.Arguments);
                return null;
            case IObjectCreationOperation creation:
                string created = creation.Type?.ToDisplayString() ?? "";
                var path = (created == "System.IO.FileStream" && !WriteOnly(creation.Arguments)) || created == "System.IO.StreamReader" ? PathArgument(creation.Arguments) : null;
                return path?.Type?.SpecialType == SpecialType.System_String ? path : null;
            default:
                return null;
        }
    }

    private static bool IsConstant(IOperation op, int value) => op.ConstantValue is { HasValue: true } constant && constant.Value is int number && number == value;

    private static bool WriteOnly(ImmutableArray<IArgumentOperation> arguments)
    {
        string TypeOf(IArgumentOperation argument) => argument.Parameter?.Type.ToDisplayString() ?? "";
        bool explicitAccess = arguments.Any(argument => TypeOf(argument) == "System.IO.FileAccess");
        return arguments.Any(argument => TypeOf(argument) switch
        {
            "System.IO.FileAccess" => IsConstant(argument.Value, FileAccessWrite),
            "System.IO.FileMode" => !explicitAccess && IsConstant(argument.Value, FileModeAppend),
            "System.IO.FileStreamOptions" => Strip(argument.Value) is IObjectCreationOperation { Initializer: { } initializer }
                && initializer.Initializers.OfType<ISimpleAssignmentOperation>().Any(assignment => assignment.Target is IPropertyReferenceOperation { Property.Name: "Access" } && IsConstant(assignment.Value, FileAccessWrite)),
            _ => false,
        });
    }

    private static IOperation? PathArgument(ImmutableArray<IArgumentOperation> arguments) =>
        arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)?.Value;

    private static IOperation? LoaderSink(IOperation op)
    {
        if (!(op is IInvocationOperation call)) return null;
        string assembly = call.TargetMethod.ContainingAssembly?.Name ?? "";
        if (assembly == "mscorlib" || assembly.StartsWith("System", StringComparison.Ordinal) || IsRadicleName(assembly)) return null;
        if (IsRadicleName(call.TargetMethod.ContainingNamespace.ToDisplayString())) return null;
        if (!Loader.IsMatch(call.TargetMethod.Name)) return null;
        return call.Arguments.FirstOrDefault(argument => argument.Parameter != null && argument.Parameter.Type.SpecialType == SpecialType.System_String && PathParameter.IsMatch(argument.Parameter.Name))?.Value;
    }

    private static bool IsRadicleName(string name) =>
        name == "Radicle" || name.StartsWith("Radicle.", StringComparison.Ordinal);

    private static bool FormatFile(SyntaxNode sink, ConcurrentDictionary<SyntaxTree, bool> magicFiles)
    {
        var tree = sink.SyntaxTree;
        if (magicFiles.GetOrAdd(tree, t => MagicRules.HasMagic(t.GetRoot()))) return true;
        var type = sink.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault();
        if (type != null)
        {
            var names = new List<string> { type.Identifier.ValueText };
            foreach (var member in type.ChildNodes().OfType<MemberDeclarationSyntax>())
            {
                switch (member)
                {
                    case MethodDeclarationSyntax method: names.Add(method.Identifier.ValueText); break;
                    case PropertyDeclarationSyntax property: names.Add(property.Identifier.ValueText); break;
                    case FieldDeclarationSyntax field: names.AddRange(field.Declaration.Variables.Select(variable => variable.Identifier.ValueText)); break;
                }
            }
            if (names.Any(HasFormatToken)) return true;
        }
        var owner = sink.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault();
        return owner != null && owner.DescendantTokens().Any(token => token.IsKind(SyntaxKind.StringLiteralToken) && ExtensionLiteral.IsMatch(token.ValueText));
    }

    private static bool HasFormatToken(string name) => NameTokens.Matches(name).Cast<Match>().Any(token => FormatTokens.Contains(token.Value.ToLowerInvariant()));
}
