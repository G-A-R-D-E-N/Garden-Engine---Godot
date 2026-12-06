using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace OpenCommonwealth.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class CompatibilityRegistryGenerator : IIncrementalGenerator
{
    private const string PapyrusAttr = "OpenCommonwealth.Core.PapyrusNativeAttribute";
    private const string CtdaAttr = "OpenCommonwealth.Core.CtdaConditionAttribute";
    private const string ConsoleAttr = "OpenCommonwealth.Core.ConsoleCommandAttribute";
    private const string EmptyKeyError = "attribute registration key cannot be empty";

    private static readonly DiagnosticDescriptor DuplicateKeyRule = new(
        "OCW001", "Duplicate compatibility registration key",
        "Duplicate {0} compatibility key '{1}' (first declared on {2})",
        "OpenCw.Compatibility", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedParamRule = new(
        "OCW002", "Unsupported compatibility method signature",
        "Compatibility method '{0}' has an unsupported signature: {1}",
        "OpenCw.Compatibility", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MissingStrictRefusalRule = new(
        "OCW003", "Compatibility stub missing StrictRefusal",
        "Compatibility stub '{0}' must fail closed via StrictRefusal or UnimplementedNativeException: {1}",
        "OpenCw.Compatibility", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor StackedStubMismatchRule = new(
        "OCW004", "Stacked compatibility surfaces disagree on the stub flag",
        "Compatibility method '{0}' is stacked on several surfaces that disagree on IsUnimplementedStub; mark every surface a stub or none",
        "OpenCw.Compatibility", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly Dictionary<string, string?> ServiceInterfaces = new(StringComparer.Ordinal)
    {
        { "global::OpenCommonwealth.Core.IEngineServices", null },
        { "global::OpenCommonwealth.Core.IWorldQueryService", "global::OpenCommonwealth.Core.EngineServiceSlot.WorldQuery" },
        { "global::OpenCommonwealth.Core.IWorldMutationService", "global::OpenCommonwealth.Core.EngineServiceSlot.WorldMutation" },
        { "global::OpenCommonwealth.Core.IActorStateService", "global::OpenCommonwealth.Core.EngineServiceSlot.ActorState" },
        { "global::OpenCommonwealth.Core.IActorPresentationService", "global::OpenCommonwealth.Core.EngineServiceSlot.ActorPresentation" },
        { "global::OpenCommonwealth.Core.IFactionService", "global::OpenCommonwealth.Core.EngineServiceSlot.Faction" },
        { "global::OpenCommonwealth.Core.IInputLayerService", "global::OpenCommonwealth.Core.EngineServiceSlot.InputLayer" },
        { "global::OpenCommonwealth.Core.IInventoryService", "global::OpenCommonwealth.Core.EngineServiceSlot.Inventory" },
        { "global::OpenCommonwealth.Core.IQuestSceneService", "global::OpenCommonwealth.Core.EngineServiceSlot.QuestScene" },
        { "global::OpenCommonwealth.Core.IAudioVisualService", "global::OpenCommonwealth.Core.EngineServiceSlot.AudioVisual" },
        { "global::OpenCommonwealth.Core.IUiMenuService", "global::OpenCommonwealth.Core.EngineServiceSlot.UiMenu" },
        { "global::OpenCommonwealth.Core.IScriptHostStateService", "global::OpenCommonwealth.Core.EngineServiceSlot.ScriptHostState" },
        { "global::OpenCommonwealth.Core.IEnvironmentAtmosphereQuery", null },
        { "global::OpenCommonwealth.Core.INpcStateSnapshotSource", null },
        { "global::OpenCommonwealth.Core.INavDoorVerdictSink", null },
        { "global::OpenCommonwealth.Core.IActorNavHost", null },
        { "global::OpenCommonwealth.Core.ICellLightSink", null },
        { "global::OpenCommonwealth.Core.IPocketProbeSink", null },
        { "global::OpenCommonwealth.Core.IWaterSurfaceHost", null },
        { "global::OpenCommonwealth.Core.IGameSaveOrchestrator", null },
    };

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<EntryModel?> Provider(string attrName, SurfaceKind surface) =>
            context.SyntaxProvider
                .ForAttributeWithMetadataName(
                    attrName,
                    static (node, _) => node is MethodDeclarationSyntax,
                    (ctx, ct) => ExtractEntry(ctx, surface, ct))
                .Where(static entry => entry is not null);

        var combined = context.CompilationProvider
            .Select(static (compilation, _) => compilation.AssemblyName ?? "OpenCw")
            .Combine(Provider(PapyrusAttr, SurfaceKind.PapyrusNative).Collect())
            .Combine(Provider(CtdaAttr, SurfaceKind.CtdaCondition).Collect())
            .Combine(Provider(ConsoleAttr, SurfaceKind.ConsoleCommand).Collect());

        context.RegisterSourceOutput(combined, static (spc, data) =>
            Emit(spc, data.Left.Left.Left, data.Left.Left.Right, data.Left.Right, data.Right));
    }

    private static EntryModel? ExtractEntry(
        GeneratorAttributeSyntaxContext ctx,
        SurfaceKind surface,
        CancellationToken ct)
    {
        if (ctx.TargetNode is not MethodDeclarationSyntax methodSyntax ||
            ctx.TargetSymbol is not IMethodSymbol methodSymbol ||
            ctx.Attributes.Length == 0)
        {
            return null;
        }

        var attr = ctx.Attributes[0];
        var location = attr.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? methodSyntax.Identifier.GetLocation();
        var mapped = location.GetLineSpan();
        var filePath = mapped.Path ?? string.Empty;
        var textSpan = location.SourceSpan;
        var lineSpan = mapped.Span;

        var scopeKey = string.Empty;
        var memberKey = string.Empty;
        var primaryKey = string.Empty;
        string? secondaryKey = null;
        ushort numericId = 0;
        var isStub = false;

        switch (surface)
        {
            case SurfaceKind.PapyrusNative:
                scopeKey = ReadStringArg(attr.ConstructorArguments, 0);
                memberKey = ReadStringArg(attr.ConstructorArguments, 1);
                primaryKey = scopeKey + "." + memberKey;
                isStub = ReadNamedBool(attr.NamedArguments, "IsUnimplementedStub");
                break;
            case SurfaceKind.CtdaCondition:
                if (attr.ConstructorArguments.Length == 1)
                {
                    memberKey = ReadStringArg(attr.ConstructorArguments, 0);
                }
                else if (attr.ConstructorArguments.Length >= 2)
                {
                    numericId = ReadUInt16Arg(attr.ConstructorArguments, 0);
                    memberKey = ReadStringArg(attr.ConstructorArguments, 1);
                }
                primaryKey = memberKey;
                isStub = ReadNamedBool(attr.NamedArguments, "IsUnimplementedStub");
                break;
            case SurfaceKind.ConsoleCommand:
                memberKey = ReadStringArg(attr.ConstructorArguments, 0);
                primaryKey = memberKey;
                secondaryKey = ReadNamedString(attr.NamedArguments, "Alias");
                isStub = ReadNamedBool(attr.NamedArguments, "IsUnimplementedStub");
                break;
        }

        string? signatureError = null;
        if (string.IsNullOrWhiteSpace(memberKey) ||
            (surface == SurfaceKind.PapyrusNative && string.IsNullOrWhiteSpace(scopeKey)))
        {
            signatureError = EmptyKeyError;
        }
        else if (!methodSymbol.IsStatic)
        {
            signatureError = "compatibility method must be static";
        }
        else if (methodSymbol.IsGenericMethod)
        {
            signatureError = "generic methods are not supported";
        }
        else if (!IsAccessible(methodSymbol))
        {
            signatureError = "compatibility method and its containing types must be public or internal and non-generic";
        }

        var paramModels = new List<ParamModel>(methodSymbol.Parameters.Length);
        var hasRawList = false;
        var hasValueArgs = false;
        var hasReceiver = false;
        var hasContext = false;
        var hasCommandContext = false;
        if (signatureError is null)
        {
            foreach (var param in methodSymbol.Parameters)
            {
                if (param.RefKind != RefKind.None)
                {
                    signatureError = "parameter '" + param.Name + "' cannot use ref, out, or in";
                    break;
                }
                if (!TryClassifyParam(param, surface, out var paramModel, out var paramError))
                {
                    signatureError = paramError;
                    break;
                }
                if (paramModel.Kind is ParamKind.Receiver or ParamKind.Context or ParamKind.CommandContext)
                {
                    if ((paramModel.Kind == ParamKind.Receiver && hasReceiver) ||
                        (paramModel.Kind == ParamKind.Context && hasContext) ||
                        (paramModel.Kind == ParamKind.CommandContext && hasCommandContext))
                    {
                        signatureError = "duplicate receiver, context, or command context parameter";
                        break;
                    }
                    hasReceiver |= paramModel.Kind == ParamKind.Receiver;
                    hasContext |= paramModel.Kind == ParamKind.Context;
                    hasCommandContext |= paramModel.Kind == ParamKind.CommandContext;
                }
                else if (paramModel.Kind == ParamKind.RawArgList)
                {
                    if (hasRawList || hasValueArgs)
                    {
                        signatureError = "IReadOnlyList<EngineValue> cannot be combined with other value parameters";
                        break;
                    }
                    hasRawList = true;
                }
                else if (paramModel.Kind != ParamKind.Service && paramModel.Kind != ParamKind.CommandContext)
                {
                    hasValueArgs = true;
                    if (hasRawList)
                    {
                        signatureError = "IReadOnlyList<EngineValue> cannot be combined with other value parameters";
                        break;
                    }
                }
                paramModels.Add(paramModel);
            }
        }

        var returnKind = ReturnKind.Void;
        if (signatureError is null && !TryClassifyReturn(methodSymbol.ReturnType, out returnKind, out var returnError))
        {
            signatureError = returnError;
        }

        var stubError = CheckStrictRefusal(methodSyntax, methodSymbol, ctx.SemanticModel, isStub, ct);

        var declaringTypeDisplay = methodSymbol.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var declaringTypePlain = methodSymbol.ContainingType.ToDisplayString();

        return new EntryModel(
            surface,
            primaryKey,
            secondaryKey,
            scopeKey,
            memberKey,
            numericId,
            declaringTypeDisplay,
            declaringTypePlain,
            methodSymbol.Name,
            methodSymbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
            isStub,
            signatureError,
            stubError,
            filePath,
            textSpan,
            lineSpan,
            paramModels.ToImmutableArray(),
            returnKind);
    }

    private static string? CheckStrictRefusal(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        SemanticModel semanticModel,
        bool isStub,
        CancellationToken ct)
    {
        SyntaxNode? bodyNode = (SyntaxNode?)methodSyntax.Body ?? methodSyntax.ExpressionBody;
        if (bodyNode is null)
        {
            return methodSymbol.IsExtern ? null : "method has no implementation body";
        }

        if (methodSyntax.Body is { Statements: { Count: 0 } })
        {
            return "empty method body; stubs must fail closed with StrictRefusal or UnimplementedNativeException";
        }

        var referencesRefusal = false;
        foreach (var node in bodyNode.DescendantNodes())
        {
            if (node is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax)
            {
                var created = semanticModel.GetTypeInfo(node, ct).Type;
                if (created is not null)
                {
                    var fullName = created.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    if (fullName == "global::System.NotImplementedException" ||
                        fullName == "global::System.NotSupportedException")
                    {
                        return "throws " + created.Name + " instead of StrictRefusal or UnimplementedNativeException";
                    }
                    if (fullName == "global::OpenCommonwealth.Core.UnimplementedNativeException")
                    {
                        referencesRefusal = true;
                    }
                }
            }
            else if (node is IdentifierNameSyntax identifier)
            {
                var symbol = semanticModel.GetSymbolInfo(identifier, ct).Symbol;
                var typeSymbol = symbol as ITypeSymbol ?? symbol?.ContainingType;
                if (typeSymbol is not null)
                {
                    var fullName = typeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    if (fullName == "global::OpenCommonwealth.Core.StrictRefusal" ||
                        fullName == "global::OpenCommonwealth.Core.UnimplementedNativeException")
                    {
                        referencesRefusal = true;
                    }
                }
            }
        }

        if (isStub && !referencesRefusal)
        {
            return "marked IsUnimplementedStub = true without invoking StrictRefusal or throwing UnimplementedNativeException";
        }

        return null;
    }

    private static bool IsAccessible(IMethodSymbol method)
    {
        if (method.DeclaredAccessibility != Accessibility.Public &&
            method.DeclaredAccessibility != Accessibility.Internal)
        {
            return false;
        }
        var current = method.ContainingType;
        while (current is not null)
        {
            if (current.IsGenericType)
            {
                return false;
            }
            if (current.DeclaredAccessibility != Accessibility.Public &&
                current.DeclaredAccessibility != Accessibility.Internal)
            {
                return false;
            }
            current = current.ContainingType;
        }
        return true;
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

    private static bool TryClassifyParam(IParameterSymbol param, SurfaceKind surface, out ParamModel model, out string? error)
    {
        model = default!;
        error = null;
        var type = param.Type;
        if (type.IsRefLikeType || type.TypeKind == TypeKind.Pointer || type.TypeKind == TypeKind.FunctionPointer || type.TypeKind == TypeKind.TypeParameter)
        {
            error = "parameter '" + param.Name + "' uses unsupported type '" + type.ToDisplayString() + "'";
            return false;
        }

        var typeDisplay = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var isReceiver = param.GetAttributes().Any(static a =>
            a.AttributeClass?.ToDisplayString() == "OpenCommonwealth.Core.PapyrusReceiverAttribute");
        if (isReceiver)
        {
            if (surface != SurfaceKind.PapyrusNative || typeDisplay != "global::OpenCommonwealth.Core.EngineValue" || param.HasExplicitDefaultValue)
            {
                error = "PapyrusReceiver requires a non-optional EngineValue parameter on a Papyrus native";
                return false;
            }
            model = new ParamModel(ParamKind.Receiver, typeDisplay, null, false, "default");
            return true;
        }
        if (typeDisplay == "global::OpenCommonwealth.Core.PapyrusNativeContext")
        {
            if (surface != SurfaceKind.PapyrusNative || param.HasExplicitDefaultValue)
            {
                error = "PapyrusNativeContext requires a non-optional parameter on a Papyrus native";
                return false;
            }
            model = new ParamModel(ParamKind.Context, typeDisplay, null, false, "default");
            return true;
        }

        if (typeDisplay == "global::OpenCommonwealth.Core.ConsoleCommandContext")
        {
            if (surface != SurfaceKind.ConsoleCommand || param.HasExplicitDefaultValue)
            {
                error = "ConsoleCommandContext requires a non-optional parameter on a console command";
                return false;
            }
            model = new ParamModel(ParamKind.CommandContext, typeDisplay, null, false, "default");
            return true;
        }

        if (ServiceInterfaces.TryGetValue(typeDisplay, out var slotExpr))
        {
            model = new ParamModel(ParamKind.Service, typeDisplay, slotExpr, false, "default");
            return true;
        }

        if (typeDisplay == "global::System.Collections.Generic.IReadOnlyList<global::OpenCommonwealth.Core.EngineValue>")
        {
            model = new ParamModel(ParamKind.RawArgList, typeDisplay, null, false, "default");
            return true;
        }

        if (!ScalarTypes.TryGetValue(typeDisplay, out var spec))
        {
            error = "parameter '" + param.Name + "' has unsupported type '" + type.ToDisplayString() + "'";
            return false;
        }

        var isNullableString = type.SpecialType == SpecialType.System_String && type.NullableAnnotation == NullableAnnotation.Annotated;
        var kind = isNullableString ? ParamKind.NullableString : spec.Param;
        var defaultLiteral = param.HasExplicitDefaultValue
            ? FormatDefaultLiteral(kind, param.ExplicitDefaultValue)
            : (isNullableString ? "null" : spec.Fallback);

        model = new ParamModel(kind, typeDisplay, null, param.HasExplicitDefaultValue, defaultLiteral);
        return true;
    }

    private static bool TryClassifyReturn(ITypeSymbol returnType, out ReturnKind kind, out string? error)
    {
        error = null;
        if (returnType.SpecialType == SpecialType.System_Void)
        {
            kind = ReturnKind.Void;
            return true;
        }
        if (returnType.IsRefLikeType || returnType.TypeKind == TypeKind.Pointer || returnType.TypeKind == TypeKind.FunctionPointer || returnType.TypeKind == TypeKind.TypeParameter)
        {
            kind = ReturnKind.Unsupported;
            error = "return type '" + returnType.ToDisplayString() + "' is not supported";
            return false;
        }

        var display = returnType.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (ScalarTypes.TryGetValue(display, out var spec) && spec.Return != ReturnKind.Unsupported)
        {
            kind = spec.Return;
            return true;
        }

        kind = ReturnKind.Unsupported;
        error = "return type '" + returnType.ToDisplayString() + "' is not supported";
        return false;
    }

    private static string FormatDefaultLiteral(ParamKind kind, object? value)
    {
        if (value is null)
        {
            return kind == ParamKind.String ? "string.Empty" : "default";
        }
        return kind switch
        {
            ParamKind.Bool => (bool)value ? "true" : "false",
            ParamKind.Int32 => Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ParamKind.UInt32 => Convert.ToUInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "u",
            ParamKind.Int64 => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "L",
            ParamKind.UInt64 => Convert.ToUInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "UL",
            ParamKind.Int16 => "(short)" + Convert.ToInt16(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ParamKind.UInt16 => "(ushort)" + Convert.ToUInt16(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ParamKind.Byte => "(byte)" + Convert.ToByte(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ParamKind.SByte => "(sbyte)" + Convert.ToSByte(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ParamKind.Single => FormatFloatLiteral(Convert.ToSingle(value, CultureInfo.InvariantCulture)),
            ParamKind.Double => FormatDoubleLiteral(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
            ParamKind.Decimal => Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString("G", CultureInfo.InvariantCulture) + "m",
            ParamKind.String or ParamKind.NullableString => CompatibilityRegistryEmitter.EscapeStringLiteral(value.ToString() ?? string.Empty),
            _ => "default",
        };
    }

    private static string FormatFloatLiteral(float value) =>
        float.IsNaN(value) ? "float.NaN"
        : float.IsPositiveInfinity(value) ? "float.PositiveInfinity"
        : float.IsNegativeInfinity(value) ? "float.NegativeInfinity"
        : value.ToString("R", CultureInfo.InvariantCulture) + "f";

    private static string FormatDoubleLiteral(double value) =>
        double.IsNaN(value) ? "double.NaN"
        : double.IsPositiveInfinity(value) ? "double.PositiveInfinity"
        : double.IsNegativeInfinity(value) ? "double.NegativeInfinity"
        : value.ToString("R", CultureInfo.InvariantCulture) + "d";

    private static void Emit(
        SourceProductionContext spc, string assemblyName,
        ImmutableArray<EntryModel?> papyrus,
        ImmutableArray<EntryModel?> ctda, ImmutableArray<EntryModel?> console)
    {
        var all = new List<EntryModel>(papyrus.Length + ctda.Length + console.Length);
        AddRange(all, papyrus);
        AddRange(all, ctda);
        AddRange(all, console);

        all.Sort(EntryModelComparer.Instance);

        var valid = new List<EntryModel>(all.Count);
        var seenKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seenCtdaIds = new Dictionary<ushort, string>();
        var seenConsoleNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var reportedErrors = new HashSet<(string Method, string Rule, string Error)>();
        var mixedStubMethods = new HashSet<string>(
            all.GroupBy(static e => e.MethodIdentity)
                .Where(static g => g.Select(static e => e.IsUnimplementedStub).Distinct().Count() > 1)
                .Select(static g => g.Key),
            StringComparer.Ordinal);

        foreach (var entry in all)
        {
            var loc = string.IsNullOrEmpty(entry.FilePath)
                ? Location.None
                : Location.Create(entry.FilePath, entry.TextSpan, entry.LineSpan);
            var methodLabel = entry.DeclaringTypePlain + "." + entry.MethodName;

            if (entry.SignatureError is not null)
            {
                if (entry.SignatureError == EmptyKeyError ||
                    reportedErrors.Add((entry.MethodIdentity, "OCW002", entry.SignatureError)))
                {
                    spc.ReportDiagnostic(Diagnostic.Create(UnsupportedParamRule, loc, methodLabel, entry.SignatureError));
                }
                continue;
            }
            if (entry.StubError is not null)
            {
                if (reportedErrors.Add((entry.MethodIdentity, "OCW003", entry.StubError)))
                {
                    spc.ReportDiagnostic(Diagnostic.Create(MissingStrictRefusalRule, loc, methodLabel, entry.StubError));
                }
                continue;
            }

            if (mixedStubMethods.Contains(entry.MethodIdentity))
            {
                if (reportedErrors.Add((entry.MethodIdentity, "OCW004", string.Empty)))
                {
                    spc.ReportDiagnostic(Diagnostic.Create(StackedStubMismatchRule, loc, methodLabel));
                }
                continue;
            }

            var compositeKey = ((int)entry.Surface).ToString(CultureInfo.InvariantCulture) + "|" + entry.PrimaryKey;
            if (seenKeys.TryGetValue(compositeKey, out var firstOwner))
            {
                spc.ReportDiagnostic(Diagnostic.Create(DuplicateKeyRule, loc, SurfaceLabel(entry.Surface), entry.PrimaryKey, firstOwner));
                continue;
            }

            if (entry.Surface == SurfaceKind.CtdaCondition && entry.NumericId != 0)
            {
                if (seenCtdaIds.TryGetValue(entry.NumericId, out var firstIdOwner))
                {
                    spc.ReportDiagnostic(Diagnostic.Create(
                        DuplicateKeyRule,
                        loc,
                        "CTDA condition id",
                        entry.NumericId.ToString(CultureInfo.InvariantCulture),
                        firstIdOwner));
                    continue;
                }
                seenCtdaIds[entry.NumericId] = methodLabel;
            }

            if (entry.Surface == SurfaceKind.ConsoleCommand)
            {
                if (seenConsoleNames.TryGetValue(entry.PrimaryKey, out var firstCmdOwner))
                {
                    spc.ReportDiagnostic(Diagnostic.Create(DuplicateKeyRule, loc, "console command", entry.PrimaryKey, firstCmdOwner));
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(entry.SecondaryKey))
                {
                    if (string.Equals(entry.PrimaryKey, entry.SecondaryKey, StringComparison.OrdinalIgnoreCase))
                    {
                        spc.ReportDiagnostic(Diagnostic.Create(DuplicateKeyRule, loc, "console command alias", entry.SecondaryKey!, methodLabel));
                        continue;
                    }
                    if (seenConsoleNames.TryGetValue(entry.SecondaryKey!, out var firstAliasOwner))
                    {
                        spc.ReportDiagnostic(Diagnostic.Create(DuplicateKeyRule, loc, "console command alias", entry.SecondaryKey!, firstAliasOwner));
                        continue;
                    }
                    seenConsoleNames[entry.SecondaryKey!] = methodLabel;
                }
                seenConsoleNames[entry.PrimaryKey] = methodLabel;
            }

            seenKeys[compositeKey] = methodLabel;
            valid.Add(entry);
        }

        var className = SanitizeIdentifier(assemblyName) + "GeneratedRegistry";
        var source = CompatibilityRegistryEmitter.RenderRegistryClass(className, valid);
        spc.AddSource(className + ".g.cs", SourceText.From(source, Encoding.UTF8));
    }

    private static void AddRange(List<EntryModel> target, ImmutableArray<EntryModel?> source)
    {
        foreach (var item in source)
        {
            if (item is not null)
            {
                target.Add(item);
            }
        }
    }

    private static string SurfaceLabel(SurfaceKind surface) => surface switch
    {
        SurfaceKind.PapyrusNative => "Papyrus native",
        SurfaceKind.CtdaCondition => "CTDA condition",
        SurfaceKind.ConsoleCommand => "console command",
        _ => "compatibility",
    };

    private static string SanitizeIdentifier(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(ch);
            }
        }
        if (sb.Length == 0 || char.IsDigit(sb[0]))
        {
            sb.Insert(0, '_');
        }
        return sb.ToString();
    }

    private static string ReadStringArg(ImmutableArray<TypedConstant> args, int index) =>
        index < args.Length && args[index].Value is string text ? text : string.Empty;

    private static ushort ReadUInt16Arg(ImmutableArray<TypedConstant> args, int index) =>
        index < args.Length && args[index].Value is not null
            ? Convert.ToUInt16(args[index].Value, CultureInfo.InvariantCulture)
            : (ushort)0;

    private static bool ReadNamedBool(ImmutableArray<KeyValuePair<string, TypedConstant>> named, string name)
    {
        foreach (var item in named)
        {
            if (item.Key == name && item.Value.Value is bool flag) return flag;
        }
        return false;
    }

    private static string? ReadNamedString(ImmutableArray<KeyValuePair<string, TypedConstant>> named, string name)
    {
        foreach (var item in named)
        {
            if (item.Key == name) return item.Value.Value as string;
        }
        return null;
    }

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

    private sealed class EntryModelComparer : IComparer<EntryModel>
    {
        public static readonly EntryModelComparer Instance = new();

        public int Compare(EntryModel? x, EntryModel? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            var c = x.Surface.CompareTo(y.Surface);
            if (c != 0) return c;
            c = StringComparer.Ordinal.Compare(x.PrimaryKey, y.PrimaryKey);
            if (c != 0) return c;
            c = StringComparer.Ordinal.Compare(x.DeclaringTypePlain, y.DeclaringTypePlain);
            if (c != 0) return c;
            c = StringComparer.Ordinal.Compare(x.MethodName, y.MethodName);
            if (c != 0) return c;
            c = StringComparer.Ordinal.Compare(x.FilePath, y.FilePath);
            if (c != 0) return c;
            return x.TextSpan.Start.CompareTo(y.TextSpan.Start);
        }
    }
}
