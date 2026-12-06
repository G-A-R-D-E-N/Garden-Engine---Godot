using GDShrapt.Reader;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Launcher;

internal sealed record GraphNode(string Id, string Name, string Kind, string Path, int Line);
internal sealed record GraphEdge(string Source, string Target, string Kind);
internal sealed record GraphSnapshot(string Root, IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges, IReadOnlyList<string> Errors);

internal static class CodeGraph
{
    public const int IndexerVersion = 2;

    sealed record PendingCall(string Source, string Path, string Language, string Name, int Position, string? Receiver = null);
    sealed record PendingResource(string Path, string Resource);
    sealed record PendingSignal(string ScenePath, string MethodName);
    sealed record GdBinding(string Path, string Name, string Resource);
    static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
        { ".git", ".godot", ".probe", ".codegraph", "node_modules", "bin", "obj", "target" };

    public static GraphSnapshot Build(string root, CancellationToken cancellation = default)
    {
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var nodes = new List<GraphNode> { new("/", Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), "folder", "", 0) };
        var edges = new List<GraphEdge>();
        var errors = new List<string>();
        var calls = new List<PendingCall>();
        var resources = new List<PendingResource>();
        var signals = new List<PendingSignal>();
        var bindings = new List<GdBinding>();
        var gdStatic = new HashSet<string>();
        var csharp = new List<SyntaxTree>();
        var directories = new Stack<string>();
        directories.Push(root);
        while (directories.TryPop(out var directory))
        {
            cancellation.ThrowIfCancellationRequested();
            string parent = Relative(root, directory);
            string parentId = parent.Length == 0 ? "/" : "d:" + parent;
            try
            {
                foreach (string child in Directory.EnumerateDirectories(directory))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (Excluded.Contains(Path.GetFileName(child)) || (File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0 || File.Exists(Path.Combine(child, ".git")) || Directory.Exists(Path.Combine(child, ".git"))) continue;
                    string relative = Relative(root, child);
                    string id = "d:" + relative;
                    nodes.Add(new(id, Path.GetFileName(child), "folder", relative, 0));
                    edges.Add(new(parentId, id, "contains"));
                    directories.Push(child);
                }
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                    string relative = Relative(root, file);
                    string fileId = "f:" + relative;
                    nodes.Add(new(fileId, Path.GetFileName(file), "file", relative, 0));
                    edges.Add(new(parentId, fileId, "contains"));
                    try
                    {
                        bool isCs = file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
                        bool isGd = file.EndsWith(".gd", StringComparison.OrdinalIgnoreCase);
                        bool isScene = file.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".tres", StringComparison.OrdinalIgnoreCase);
                        if (!isCs && !isGd && !isScene) continue;
                        if (new FileInfo(file).Length > 2_000_000) { errors.Add(relative + ": file exceeds 2 MB"); continue; }
                        if (isCs) AddCSharp(File.ReadAllText(file), relative, fileId, nodes, edges, calls, csharp);
                        else if (isGd) AddGdScript(File.ReadAllText(file), relative, fileId, nodes, edges, calls, resources, bindings, gdStatic, errors);
                        else AddSceneOrResource(File.ReadAllText(file), relative, resources, signals);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add(relative + ": " + ex.Message); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(parent + ": " + ex.Message); }
        }
        var resolved = CSharpGraph.Resolve(csharp, nodes, edges, cancellation);
        var resourceTargets = AddResources(root, nodes, edges, resources, cancellation);
        AddSignals(nodes, edges, signals, resourceTargets);
        AddCalls(nodes, edges, calls, resolved, bindings, gdStatic, resourceTargets, cancellation);
        return new(root, nodes, edges.Distinct().ToArray(), errors);
    }

    static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/') is "." ? "" : Path.GetRelativePath(root, path).Replace('\\', '/');

    static void AddCSharp(string text, string path, string parent, List<GraphNode> nodes, List<GraphEdge> edges, List<PendingCall> calls, List<SyntaxTree> trees)
    {
        var tree = CSharpSyntaxTree.ParseText(text, path: path);
        trees.Add(tree);
        var root = tree.GetRoot();
        var methods = new Dictionary<MethodDeclarationSyntax, string>();
        foreach (var declaration in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            int line = declaration.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            string id = $"s:{path}:{line}:{declaration.SpanStart}";
            nodes.Add(new(id, declaration.Identifier.ValueText, "method", path, line));
            edges.Add(new(parent, id, "contains"));
            methods.Add(declaration, id);
        }
        foreach (var (method, id) in methods)
        foreach (var call in method.DescendantNodes(node => node is not LocalFunctionStatementSyntax and not AnonymousFunctionExpressionSyntax).OfType<InvocationExpressionSyntax>())
        {
            string? name = null;
            string? receiver = null;
            switch (call.Expression)
            {
                case IdentifierNameSyntax identifier:
                    name = identifier.Identifier.ValueText;
                    break;
                case MemberAccessExpressionSyntax member:
                    name = member.Name.Identifier.ValueText;
                    receiver = member.Expression.ToString();
                    break;
            }
            if (!string.IsNullOrEmpty(name)) calls.Add(new(id, path, "cs", name, call.SpanStart, receiver));
        }
    }

    static void AddGdScript(string text, string path, string parent, List<GraphNode> nodes, List<GraphEdge> edges, List<PendingCall> calls, List<PendingResource> resources, List<GdBinding> bindings, HashSet<string> gdStatic, List<string> errors)
    {
        GDClassDeclaration script;
        try { script = new GDScriptReader().ParseFileContent(text); }
        catch (InvalidOperationException)
        {
            string recovered = MaskGdNodePaths(text);
            if (recovered == text) throw;
            script = new GDScriptReader().ParseFileContent(recovered);
            errors.Add(path + ": parsed with recovery; node-path expressions are omitted");
        }
        string? Resource(string? expression)
        {
            var match = Regex.Match(expression ?? "", "^\\s*['\"]((?:res|uid)://[^'\"]+)['\"]\\s*(?:,|$)", RegexOptions.CultureInvariant);
            return match.Success ? match.Groups[1].Value : null;
        }
        void AddResource(string? expression) { if (Resource(expression) is string resource) resources.Add(new(path, resource)); }
        AddResource(script.Extends?.Type?.ToString());
        foreach (var call in script.AllNodes.OfType<GDCallExpression>())
            if (call.CallerExpression?.ToString().Trim() is "load" or "preload") AddResource(call.Parameters.ToString());
        foreach (var variable in script.Variables.Where(v => v.IsConstant))
            if (variable.Initializer is GDCallExpression call && call.CallerExpression?.ToString().Trim() == "preload" && Resource(call.Parameters.ToString()) is string resource && variable.Identifier is not null)
                bindings.Add(new(path, variable.Identifier.ToString(), resource));
        var methods = script.Methods.ToArray();
        var ids = new Dictionary<GDMethodDeclaration, string>();
        foreach (var method in methods)
        {
            int line = method.StartLine + 1;
            string name = method.Identifier?.ToString() ?? "(unnamed)";
            string id = $"s:{path}:{line}:{name}";
            nodes.Add(new(id, name, "method", path, line));
            edges.Add(new(parent, id, "contains"));
            ids.Add(method, id);
            if (method.IsStatic) gdStatic.Add(id);
        }
        foreach (var method in methods)
        foreach (var call in method.AllNodes.OfType<GDCallExpression>())
        {
            string expression = call.CallerExpression?.ToString().Trim() ?? "";
            string name = expression.Split('.').Last();
            string? receiver = call.CallerExpression is GDMemberOperatorExpression member ? member.CallerExpression?.ToString().Trim() : null;
            if (receiver is not null && (Regex.IsMatch(method.Parameters.ToString(), "(?:^|,)\\s*" + Regex.Escape(receiver) + "\\s*(?::|=|,|$)") || Regex.IsMatch(method.ToString(), "\\b(?:var|const|for)\\s+" + Regex.Escape(receiver) + "\\b") || Regex.IsMatch(method.ToString(), "\\bfunc\\s*\\([^)]*\\b" + Regex.Escape(receiver) + "\\b"))) receiver = null;
            if (name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_'))
                calls.Add(new(ids[method], path, "gd", name, -1, receiver));
        }
    }

    internal static string MaskGdNodePaths(string text)
    {
        char[] result = text.ToCharArray();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '#') { while (i < text.Length && text[i] != '\n') i++; continue; }
            if (c is '\'' or '"')
            {
                char quote = c;
                bool triple = i + 2 < text.Length && text[i + 1] == quote && text[i + 2] == quote;
                i += triple ? 3 : 1;
                while (i < text.Length)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == quote && (!triple || (i + 2 < text.Length && text[i + 1] == quote && text[i + 2] == quote))) { if (triple) i += 2; break; }
                    i++;
                }
                continue;
            }
            if (c != '$' || i + 1 >= text.Length) continue;
            int end = i + 1;
            if (text[end] is '\'' or '"')
            {
                char quote = text[end++];
                bool closed = false;
                while (end < text.Length && text[end] != '\n' && text[end] != '\r')
                {
                    if (text[end] == '\\' && end + 1 < text.Length) { end += 2; continue; }
                    if (text[end++] == quote) { closed = true; break; }
                }
                if (!closed) continue;
            }
            else while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '/' or '%')) end++;
            if (end == i + 1) continue;
            result[i] = '_';
            for (int j = i + 1; j < end; j++) result[j] = '_';
            i = end - 1;
        }
        return new string(result);
    }

    static Dictionary<(string Path, string Resource), string> AddResources(string root, List<GraphNode> nodes, List<GraphEdge> edges, List<PendingResource> resources, CancellationToken cancellation)
    {
        var resolved = new Dictionary<(string, string), string>();
        var paths = nodes.Where(n => n.Kind == "file").ToDictionary(n => n.Path, StringComparer.Ordinal);
        string? ProjectFor(string path)
        {
            string? directory = Path.GetDirectoryName(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory, "project.godot"))) return directory;
                if (string.Equals(Path.TrimEndingDirectorySeparator(directory), Path.TrimEndingDirectorySeparator(root), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) break;
                directory = Path.GetDirectoryName(directory);
            }
            return null;
        }
        var uids = new Dictionary<(string Project, string Uid), List<string>>();
        foreach (var node in paths.Values)
        {
            cancellation.ThrowIfCancellationRequested();
            string? target = null, uid = null;
            string full = Path.Combine(root, node.Path.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (node.Path.EndsWith(".uid", StringComparison.OrdinalIgnoreCase) && paths.ContainsKey(node.Path[..^4]) && new FileInfo(full).Length <= 1024)
                {
                    target = node.Path[..^4];
                    uid = File.ReadAllText(full).Trim();
                }
                else if (node.Path.EndsWith(".import", StringComparison.OrdinalIgnoreCase) && paths.ContainsKey(node.Path[..^7]) && new FileInfo(full).Length <= 65_536)
                {
                    var match = Regex.Match(File.ReadAllText(full), "(?m)^\\s*uid=[\"'](uid://[a-z0-9]+)[\"']\\s*$", RegexOptions.CultureInvariant);
                    if (match.Success) { target = node.Path[..^7]; uid = match.Groups[1].Value; }
                }
                else if ((node.Path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || node.Path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase)) && new FileInfo(full).Length <= 2_000_000)
                {
                    using var reader = new StreamReader(full);
                    var match = Regex.Match(reader.ReadLine() ?? "", "^\\[gd_(?:scene|resource)\\b[^\\]]*\\buid=[\"'](uid://[a-z0-9]+)[\"']", RegexOptions.CultureInvariant);
                    if (match.Success) { target = node.Path; uid = match.Groups[1].Value; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (target is null || uid is null || !Regex.IsMatch(uid, "^uid://[a-z0-9]+$", RegexOptions.CultureInvariant)) continue;
            string? project = ProjectFor(target);
            if (project is null) continue;
            var key = (project, uid);
            if (!uids.TryGetValue(key, out var targets)) uids[key] = targets = new();
            if (!targets.Contains(target, StringComparer.Ordinal)) targets.Add(target);
        }
        foreach (var resource in resources)
        {
            cancellation.ThrowIfCancellationRequested();
            string? project = ProjectFor(resource.Path);
            if (project is null) continue;
            string target;
            if (resource.Resource.StartsWith("uid://", StringComparison.Ordinal))
            {
                if (!uids.TryGetValue((project, resource.Resource), out var targets) || targets.Count != 1) continue;
                target = targets[0];
            }
            else
            {
                try { target = Relative(root, Path.GetFullPath(Path.Combine(project, resource.Resource[6..].Replace('/', Path.DirectorySeparatorChar)))); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            }
            if (paths.TryGetValue(target, out var node)) { edges.Add(new("f:" + resource.Path, node.Id, "loads resource")); resolved[(resource.Path, resource.Resource)] = target; }
        }
        return resolved;
    }

    static void AddSceneOrResource(string text, string path, List<PendingResource> resources, List<PendingSignal> signals)
    {
        foreach (Match m in Regex.Matches(text, @"\[ext_resource\b[^\]]*\bpath=""((?:res|uid)://[^""]+)""", RegexOptions.CultureInvariant))
            resources.Add(new(path, m.Groups[1].Value));
        foreach (Match m in Regex.Matches(text, @"\[ext_resource\b[^\]]*\buid=""(uid://[^""]+)""", RegexOptions.CultureInvariant))
            resources.Add(new(path, m.Groups[1].Value));
        if (!path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)) return;
        foreach (Match m in Regex.Matches(text, @"\[connection\b[^\]]*\bmethod=""([^""]+)""", RegexOptions.CultureInvariant))
            signals.Add(new(path, m.Groups[1].Value));
    }

    static void AddSignals(List<GraphNode> nodes, List<GraphEdge> edges, List<PendingSignal> signals, Dictionary<(string Path, string Resource), string> resourceTargets)
    {
        if (signals.Count == 0) return;
        var scriptsByScene = resourceTargets
            .GroupBy(kv => kv.Key.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(kv => kv.Value).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var methodsByFile = nodes.Where(n => n.Kind == "method")
            .GroupBy(n => n.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        foreach (var sig in signals)
        {
            if (!scriptsByScene.TryGetValue(sig.ScenePath, out var targets)) continue;
            foreach (string scriptPath in targets)
            {
                if (!methodsByFile.TryGetValue(scriptPath, out var methods)) continue;
                foreach (var m in methods.Where(m => m.Name == sig.MethodName))
                {
                    edges.Add(new("f:" + sig.ScenePath, m.Id, "connects signal"));
                    edges.Add(new("f:" + sig.ScenePath, "f:" + scriptPath, "connects signal"));
                }
            }
        }
    }

    static void AddCalls(List<GraphNode> nodes, List<GraphEdge> edges, List<PendingCall> calls, HashSet<(string Source, int Position)> resolved, List<GdBinding> bindings, HashSet<string> gdStatic, Dictionary<(string Path, string Resource), string> resources, CancellationToken cancellation)
    {
        var methods = nodes.Where(n => n.Kind == "method")
            .GroupBy(n => (Language: Path.GetExtension(n.Path).TrimStart('.').ToLowerInvariant(), n.Name))
            .ToDictionary(group => group.Key, group => group.ToArray());
        foreach (var call in calls)
        {
            cancellation.ThrowIfCancellationRequested();
            if (call.Language == "cs" || resolved.Contains((call.Source, call.Position))) continue;
            if (!methods.TryGetValue((call.Language, call.Name), out var candidates)) continue;
            if (call.Language == "gd" && call.Receiver is not null)
            {
                var matching = bindings.Where(b => b.Path == call.Path && b.Name == call.Receiver).ToArray();
                if (matching.Length == 1 && resources.TryGetValue((call.Path, matching[0].Resource), out string? targetPath))
                {
                    var targets = candidates.Where(n => n.Path == targetPath && gdStatic.Contains(n.Id)).ToArray();
                    if (targets.Length == 1)
                    {
                        edges.Add(new(call.Source, targets[0].Id, "calls"));
                        if (targetPath != call.Path) edges.Add(new("f:" + call.Path, "f:" + targetPath, "calls between files"));
                        continue;
                    }
                }
            }
            var local = candidates.Where(n => n.Path == call.Path).ToArray();
            var target = local.Length == 1 ? local[0] : local.Length == 0 && candidates.Length == 1 ? candidates[0] : null;
            if (target is null) continue;
            edges.Add(new(call.Source, target.Id, "possible call"));
            if (target.Path != call.Path)
                edges.Add(new("f:" + call.Path, "f:" + target.Path, "possible call between files"));
        }
    }
}
