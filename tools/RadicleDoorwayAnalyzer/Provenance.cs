using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using static RadicleDoorway.Ops;

namespace RadicleDoorway;

internal static class Provenance
{
    internal static HashSet<ILocalSymbol> Taint(List<IOperation> operations, Func<IOperation, bool> source)
    {
        var locals = new HashSet<ILocalSymbol>();
        if (!operations.Any(source)) return locals;
        bool changed;
        do
        {
            changed = false;
            foreach (var op in operations) changed |= Spread(op, locals, source);
        } while (changed);
        return locals;
    }

    private static bool Spread(IOperation op, HashSet<ILocalSymbol> locals, Func<IOperation, bool> source)
    {
        switch (op)
        {
            case IVariableDeclaratorOperation declarator when declarator.Initializer != null && IsTainted(declarator.Initializer.Value, locals, source):
                return locals.Add(declarator.Symbol);
            case ISimpleAssignmentOperation assignment when Strip(assignment.Target) is ILocalReferenceOperation target && IsTainted(assignment.Value, locals, source):
                return locals.Add(target.Local);
            case IDeconstructionAssignmentOperation deconstruction:
                return SpreadDeconstruction(deconstruction.Target, deconstruction.Value, locals, source);
            case ICompoundAssignmentOperation compound when Strip(compound.Target) is ILocalReferenceOperation target && IsTainted(compound.Value, locals, source):
                return locals.Add(target.Local);
            case IForEachLoopOperation loop when IsTainted(loop.Collection, locals, source):
                return SpreadToLoopVariables(loop, locals);
            case IIsPatternOperation isPattern when IsTainted(isPattern.Value, locals, source):
                return AddDeclared(isPattern.Pattern, locals);
            case IPropertySubpatternOperation subpattern when IsTainted(subpattern.Member, locals, source):
                return AddDeclared(subpattern.Pattern, locals);
            case ISwitchExpressionArmOperation arm when arm.Parent is ISwitchExpressionOperation expression && IsTainted(expression.Value, locals, source):
                return AddDeclared(arm.Pattern, locals);
            case IPatternCaseClauseOperation clause when clause.Parent?.Parent is ISwitchOperation block && IsTainted(block.Value, locals, source):
                return AddDeclared(clause.Pattern, locals);
            default:
                return false;
        }
    }

    private static IOperation Unwrap(IOperation op)
    {
        op = Strip(op);
        return op is IDeclarationExpressionOperation declaration ? Unwrap(declaration.Expression) : op;
    }

    private static bool SpreadDeconstruction(IOperation target, IOperation value, HashSet<ILocalSymbol> locals, Func<IOperation, bool> source)
    {
        target = Unwrap(target);
        if (target is ITupleOperation targets)
        {
            if (Unwrap(value) is ITupleOperation values && values.Elements.Length == targets.Elements.Length)
            {
                bool changed = false;
                for (int i = 0; i < targets.Elements.Length; i++) changed |= SpreadDeconstruction(targets.Elements[i], values.Elements[i], locals, source);
                return changed;
            }
            return targets.Elements.Aggregate(false, (changed, element) => SpreadDeconstruction(element, value, locals, source) | changed);
        }
        return target is ILocalReferenceOperation local && IsTainted(value, locals, source) && locals.Add(local.Local);
    }

    private static bool SpreadToLoopVariables(IForEachLoopOperation loop, HashSet<ILocalSymbol> locals)
    {
        bool changed = false;
        foreach (var local in loop.Locals) changed |= locals.Add(local);
        foreach (var variable in loop.LoopControlVariable.DescendantsAndSelf())
        {
            if (variable is IVariableDeclaratorOperation loopVariable) changed |= locals.Add(loopVariable.Symbol);
            else if (variable is ILocalReferenceOperation reference) changed |= locals.Add(reference.Local);
        }
        return changed;
    }

    private static bool AddDeclared(IPatternOperation pattern, HashSet<ILocalSymbol> locals)
    {
        switch (pattern)
        {
            case IDeclarationPatternOperation declaration:
                return declaration.DeclaredSymbol is ILocalSymbol declared && locals.Add(declared);
            case IRecursivePatternOperation recursive:
                return recursive.DeclaredSymbol is ILocalSymbol bound && locals.Add(bound);
            case IBinaryPatternOperation binary:
                bool left = AddDeclared(binary.LeftPattern, locals);
                return AddDeclared(binary.RightPattern, locals) | left;
            default:
                return false;
        }
    }

    internal static bool IsTainted(IOperation op, HashSet<ILocalSymbol> locals, Func<IOperation, bool>? source)
    {
        if (source != null && source(op)) return true;
        if (op is ILocalReferenceOperation reference && locals.Contains(reference.Local)) return true;
        if (op is IPropertyReferenceOperation { Property.Name: "Length" or "Count" }) return false;
        return op.ChildOperations.Any(child => IsTainted(child, locals, source));
    }
}
