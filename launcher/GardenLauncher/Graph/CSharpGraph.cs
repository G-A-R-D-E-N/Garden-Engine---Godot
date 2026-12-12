using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace OpenCommonwealth.Launcher;

internal static class CSharpGraph
{
    public static HashSet<(string Source, int Position)> Resolve(List<SyntaxTree> trees, List<GraphNode> nodes, List<GraphEdge> edges, CancellationToken cancellation)
    {
        var resolved = new HashSet<(string, int)>();
        if (trees.Count == 0) return resolved;
        var references = new List<MetadataReference>();
        foreach (string path in ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            cancellation.ThrowIfCancellationRequested();
            try { if (File.Exists(path)) references.Add(MetadataReference.CreateFromFile(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException) { }
        }
        var compilation = CSharpCompilation.Create("GardenCodeGraph", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var ids = nodes.Where(n => n.Kind == "method" && n.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToDictionary(n => n.Id);
        var fileIds = nodes.Where(n => n.Kind == "file" && n.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var methodsBySymbol = new Dictionary<IMethodSymbol, (string Id, string FilePath)>(SymbolEqualityComparer.Default);
        var methodsByType = new Dictionary<INamedTypeSymbol, Dictionary<string, List<(string Id, string FilePath)>>>(SymbolEqualityComparer.Default);
        var methodsByQualifiedName = new Dictionary<string, Dictionary<string, List<(string Id, string FilePath)>>>(StringComparer.Ordinal);
        var semanticModels = new Dictionary<SyntaxTree, SemanticModel>(trees.Count);

        foreach (var tree in trees)
        {
            cancellation.ThrowIfCancellationRequested();
            var model = compilation.GetSemanticModel(tree);
            semanticModels[tree] = model;
            var root = tree.GetRoot(cancellation);
            foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                cancellation.ThrowIfCancellationRequested();
                if (model.GetDeclaredSymbol(method, cancellation) is not IMethodSymbol methodSymbol) continue;
                string methodId = Id(tree.FilePath, method);
                if (!ids.ContainsKey(methodId)) continue;
                var defMethod = methodSymbol.OriginalDefinition;
                methodsBySymbol[defMethod] = (methodId, tree.FilePath);
                if (defMethod.ContainingType is INamedTypeSymbol containingType)
                {
                    var defType = containingType.OriginalDefinition;
                    if (!methodsByType.TryGetValue(defType, out var byName))
                        methodsByType[defType] = byName = new(StringComparer.Ordinal);
                    if (!byName.TryGetValue(defMethod.Name, out var list))
                        byName[defMethod.Name] = list = new();
                    list.Add((methodId, tree.FilePath));

                    string qualified = QualifiedTypeName(defType);
                    if (!methodsByQualifiedName.TryGetValue(qualified, out var byQualName))
                        methodsByQualifiedName[qualified] = byQualName = new(StringComparer.Ordinal);
                    if (!byQualName.TryGetValue(defMethod.Name, out var qualList))
                        byQualName[defMethod.Name] = qualList = new();
                    qualList.Add((methodId, tree.FilePath));
                }
            }
        }

        foreach (var tree in trees)
        {
            cancellation.ThrowIfCancellationRequested();
            var model = semanticModels[tree];
            var root = tree.GetRoot(cancellation);

            foreach (var typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                cancellation.ThrowIfCancellationRequested();
                if (model.GetDeclaredSymbol(typeDecl, cancellation) is not INamedTypeSymbol typeSymbol) continue;
                string srcFileId = "f:" + tree.FilePath;
                if (!fileIds.Contains(srcFileId)) continue;

                if (typeSymbol.BaseType is INamedTypeSymbol baseType && baseType.SpecialType == SpecialType.None)
                {
                    foreach (var decl in baseType.OriginalDefinition.DeclaringSyntaxReferences)
                    {
                        string targetFileId = "f:" + decl.SyntaxTree.FilePath;
                        if (targetFileId != srcFileId && fileIds.Contains(targetFileId))
                            edges.Add(new(srcFileId, targetFileId, "inherits"));
                    }
                }

                foreach (var iface in typeSymbol.Interfaces)
                {
                    foreach (var decl in iface.OriginalDefinition.DeclaringSyntaxReferences)
                    {
                        string targetFileId = "f:" + decl.SyntaxTree.FilePath;
                        if (targetFileId != srcFileId && fileIds.Contains(targetFileId))
                            edges.Add(new(srcFileId, targetFileId, "implements"));
                    }
                }
            }

            foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                string source = Id(tree.FilePath, method);
                foreach (var call in method.DescendantNodes(node => node is not LocalFunctionStatementSyntax and not AnonymousFunctionExpressionSyntax).OfType<InvocationExpressionSyntax>())
                {
                    cancellation.ThrowIfCancellationRequested();
                    resolved.Add((source, call.SpanStart));
                    var symbolInfo = model.GetSymbolInfo(call, cancellation);
                    if (symbolInfo.Symbol is IMethodSymbol symbol)
                    {
                        AddResolvedCall(source, tree.FilePath, (symbol.ReducedFrom ?? symbol).OriginalDefinition, "calls", "calls between files", methodsBySymbol, ids, edges, cancellation);
                        continue;
                    }

                    var candidateTargets = symbolInfo.CandidateSymbols
                        .OfType<IMethodSymbol>()
                        .Select(m => (m.ReducedFrom ?? m).OriginalDefinition)
                        .Distinct(SymbolEqualityComparer.Default)
                        .OfType<IMethodSymbol>()
                        .Where(methodsBySymbol.ContainsKey)
                        .ToArray();
                    if (candidateTargets.Length == 1)
                    {
                        AddResolvedCall(source, tree.FilePath, candidateTargets[0], "possible call", "possible call between files", methodsBySymbol, ids, edges, cancellation);
                        continue;
                    }

                    if (call.Expression is MemberAccessExpressionSyntax member)
                    {
                        var match = ResolveByReceiverType(model, member.Expression, member.Name.Identifier.ValueText, methodsByType, methodsByQualifiedName, cancellation);
                        if (match is { } target)
                        {
                            edges.Add(new(source, target.Id, "possible call"));
                            if (tree.FilePath != target.FilePath)
                                edges.Add(new("f:" + tree.FilePath, "f:" + target.FilePath, "possible call between files"));
                        }
                    }
                }
            }
        }
        return resolved;
    }

    static string QualifiedTypeName(INamedTypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    static void AddResolvedCall(
        string source,
        string sourcePath,
        IMethodSymbol symbol,
        string edgeKind,
        string fileEdgeKind,
        Dictionary<IMethodSymbol, (string Id, string FilePath)> methodsBySymbol,
        Dictionary<string, GraphNode> ids,
        List<GraphEdge> edges,
        CancellationToken cancellation)
    {
        if (methodsBySymbol.TryGetValue(symbol, out var entry))
        {
            edges.Add(new(source, entry.Id, edgeKind));
            if (sourcePath != entry.FilePath)
                edges.Add(new("f:" + sourcePath, "f:" + entry.FilePath, fileEdgeKind));
            return;
        }
        var declaration = symbol.DeclaringSyntaxReferences.FirstOrDefault();
        if (declaration?.GetSyntax(cancellation) is not MethodDeclarationSyntax targetMethod) return;
        string target = Id(declaration.SyntaxTree.FilePath, targetMethod);
        if (!ids.ContainsKey(target)) return;
        edges.Add(new(source, target, edgeKind));
        if (sourcePath != declaration.SyntaxTree.FilePath)
            edges.Add(new("f:" + sourcePath, "f:" + declaration.SyntaxTree.FilePath, fileEdgeKind));
    }

    static (string Id, string FilePath)? ResolveByReceiverType(
        SemanticModel model,
        ExpressionSyntax receiverExpr,
        string methodName,
        Dictionary<INamedTypeSymbol, Dictionary<string, List<(string Id, string FilePath)>>> methodsByType,
        Dictionary<string, Dictionary<string, List<(string Id, string FilePath)>>> methodsByQualifiedName,
        CancellationToken cancellation)
    {
        var exprSymbol = model.GetSymbolInfo(receiverExpr, cancellation).Symbol;
        var exprType = exprSymbol as ITypeSymbol ?? model.GetTypeInfo(receiverExpr, cancellation).Type;
        if (exprType is not INamedTypeSymbol namedType || namedType.TypeKind == TypeKind.Error)
            return null;

        for (var cur = namedType; cur is not null && cur.SpecialType == SpecialType.None; cur = cur.BaseType)
        {
            if (TryLookupMethod(cur.OriginalDefinition, methodName, methodsByType, methodsByQualifiedName, out var found))
                return found;
        }
        if (namedType.TypeKind == TypeKind.Interface)
        {
            foreach (var iface in namedType.AllInterfaces)
            {
                if (TryLookupMethod(iface.OriginalDefinition, methodName, methodsByType, methodsByQualifiedName, out var found))
                    return found;
            }
        }
        return null;
    }

    static bool TryLookupMethod(
        INamedTypeSymbol type,
        string methodName,
        Dictionary<INamedTypeSymbol, Dictionary<string, List<(string Id, string FilePath)>>> methodsByType,
        Dictionary<string, Dictionary<string, List<(string Id, string FilePath)>>> methodsByQualifiedName,
        out (string Id, string FilePath)? found)
    {
        List<(string Id, string FilePath)>? list = null;
        if (!(methodsByType.TryGetValue(type, out var byName) && byName.TryGetValue(methodName, out list)))
        {
            string qualified = QualifiedTypeName(type);
            if (!(methodsByQualifiedName.TryGetValue(qualified, out var byQualName) && byQualName.TryGetValue(methodName, out list)))
            {
                found = null;
                return false;
            }
        }
        if (list is { Count: 1 })
            found = list[0];
        else
            found = null;
        return true;
    }

    static string Id(string path, MethodDeclarationSyntax method) => $"s:{path}:{method.GetLocation().GetLineSpan().StartLinePosition.Line + 1}:{method.SpanStart}";
}
