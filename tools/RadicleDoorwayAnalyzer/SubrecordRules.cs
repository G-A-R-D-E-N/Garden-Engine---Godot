using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static RadicleDoorway.Ops;
using static RadicleDoorway.Provenance;

namespace RadicleDoorway;

internal static class SubrecordRules
{
    private static bool IsSubrecordBytes(IOperation op) =>
        (Member(op) == "Bytes" || Member(op) == "Data" || Member(op) == "Payload") && (Owner(op) == "Subrecord" || Owner(op) == "RecordPayload");

    internal static void ReportSubrecordDecoding(OperationBlockAnalysisContext context, List<IOperation> operations)
    {
        if (!operations.Any(IsSubrecordBytes)) return;
        var bytes = Taint(operations, IsSubrecordBytes);
        foreach (var op in operations)
        {
            if (DecodesBytes(op, bytes)) context.ReportDiagnostic(Diagnostic.Create(Rules.Subrecord, op.Syntax.GetLocation()));
        }
    }

    private static bool IsSourceBuffer(IArgumentOperation argument) =>
        argument.Parameter?.Ordinal == 0 && argument.Parameter.Type.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Int64);

    private static bool DecodesBytes(IOperation op, HashSet<ILocalSymbol> bytes)
    {
        switch (op)
        {
            case IInvocationOperation call when call.TargetMethod.ContainingType.Name is "BinaryPrimitives" or "BitConverter" or "MemoryMarshal":
                return call.Arguments.Any(argument => IsSourceBuffer(argument) && IsTainted(argument.Value, bytes, IsSubrecordBytes));
            case IObjectCreationOperation creation when creation.Type?.Name is "BinaryReader" or "MemoryStream":
                return creation.Arguments.Any(argument => IsSourceBuffer(argument) && IsTainted(argument.Value, bytes, IsSubrecordBytes));
            case IArrayElementReferenceOperation element:
                return IsTainted(element.ArrayReference, bytes, IsSubrecordBytes);
            case IPropertyReferenceOperation index when index.Property.IsIndexer && index.Instance?.Type?.Name is "Span" or "ReadOnlySpan":
                return IsTainted(index.Instance!, bytes, IsSubrecordBytes);
            default:
                return false;
        }
    }
}
