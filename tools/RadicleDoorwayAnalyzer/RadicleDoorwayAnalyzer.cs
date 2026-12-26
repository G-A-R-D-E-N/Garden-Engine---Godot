using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RadicleDoorway;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RadicleDoorwayAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        Rules.Ba2, Rules.Environment, Rules.Native, Rules.RawRead, Rules.Magic, Rules.Subrecord, Rules.FormId, Rules.Signature);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            string? assembly = start.Compilation.AssemblyName;
            if (assembly != null && (assembly.StartsWith("Radicle.Interop", StringComparison.Ordinal) || assembly.EndsWith(".Tests", StringComparison.Ordinal))) return;
            var magicFiles = new ConcurrentDictionary<SyntaxTree, bool>();
            start.RegisterOperationAction(CallRules.OnCall, OperationKind.Invocation, OperationKind.ObjectCreation);
            start.RegisterOperationAction(CompareRules.OnCompare, OperationKind.Binary, OperationKind.IsPattern, OperationKind.CaseClause,
                OperationKind.PropertySubpattern, OperationKind.SwitchExpressionArm);
            start.RegisterOperationBlockAction(block => ReadRules.OnBlock(block, magicFiles));
            start.RegisterSyntaxNodeAction(MagicRules.OnToken, SyntaxKind.StringLiteralExpression, SyntaxKind.Utf8StringLiteralExpression,
                SyntaxKind.NumericLiteralExpression, SyntaxKind.InterpolatedStringText, SyntaxKind.ArrayInitializerExpression,
                SyntaxKind.CollectionExpression);
            start.RegisterSyntaxNodeAction(CallRules.OnAttribute, SyntaxKind.Attribute);
        });
    }
}
