using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static RadicleDoorway.Ops;

namespace RadicleDoorway;

internal static class CompareRules
{
    private static readonly Regex FormIdMember = new Regex(@"^(Base)?FormI[dD]$");

    internal static void OnCompare(OperationAnalysisContext context)
    {
        if (Skip(context.Operation.Syntax.SyntaxTree)) return;
        switch (context.Operation)
        {
            case IBinaryOperation binary when binary.OperatorKind == BinaryOperatorKind.Equals || binary.OperatorKind == BinaryOperatorKind.NotEquals:
                CheckValue(context, binary.LeftOperand, binary.RightOperand, binary.Syntax);
                CheckValue(context, binary.RightOperand, binary.LeftOperand, binary.Syntax);
                break;
            case IIsPatternOperation pattern:
                CheckPattern(context, pattern.Value, pattern.Pattern, pattern.Syntax);
                break;
            case ISingleValueCaseClauseOperation clause when clause.Parent?.Parent is ISwitchOperation block:
                CheckValue(context, block.Value, clause.Value, clause.Syntax);
                break;
            case IPatternCaseClauseOperation patternClause when patternClause.Parent?.Parent is ISwitchOperation patternBlock:
                CheckPattern(context, patternBlock.Value, patternClause.Pattern, patternClause.Syntax);
                break;
            case ISwitchExpressionArmOperation arm when arm.Parent is ISwitchExpressionOperation expression:
                CheckPattern(context, expression.Value, arm.Pattern, arm.Syntax);
                break;
            case IPropertySubpatternOperation subpattern:
                CheckPattern(context, subpattern.Member, subpattern.Pattern, subpattern.Syntax);
                break;
        }
    }

    private static void CheckValue(OperationAnalysisContext context, IOperation value, IOperation literal, SyntaxNode node)
    {
        if (IsFormIdValue(value) && IsNonZeroInteger(literal)) Report(context, Rules.FormId, node);
        if (IsSignature(value, literal)) Report(context, Rules.Signature, node);
    }

    private static void CheckPattern(OperationAnalysisContext context, IOperation value, IPatternOperation pattern, SyntaxNode node)
    {
        var constants = ConstantPatterns(pattern).ToList();
        if (IsFormIdValue(value) && constants.Any(constant => IsNonZeroInteger(constant.Value))) Report(context, Rules.FormId, node);
        if (constants.Any(constant => IsSignature(value, constant.Value))) Report(context, Rules.Signature, node);
    }

    private static bool IsFormIdValue(IOperation op) => FormIdMember.IsMatch(Member(op)) && (Strip(op) is IPropertyReferenceOperation || Strip(op) is IFieldReferenceOperation);

    private static bool IsSignature(IOperation value, IOperation literal) =>
        Member(value) == "Signature" && Owner(value) == "Subrecord" && ConstantString(literal) is { Length: 4 };

    private static IEnumerable<IConstantPatternOperation> ConstantPatterns(IPatternOperation pattern)
    {
        switch (pattern)
        {
            case IConstantPatternOperation constant:
                yield return constant;
                break;
            case IBinaryPatternOperation binary:
                foreach (var left in ConstantPatterns(binary.LeftPattern)) yield return left;
                foreach (var right in ConstantPatterns(binary.RightPattern)) yield return right;
                break;
            case INegatedPatternOperation negated:
                foreach (var inner in ConstantPatterns(negated.Pattern)) yield return inner;
                break;
        }
    }
}
