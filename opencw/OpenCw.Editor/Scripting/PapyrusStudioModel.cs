using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.Scripting;

public enum PapyrusDiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record PapyrusDiagnostic(
    int Line,
    int Column,
    PapyrusDiagnosticSeverity Severity,
    string Code,
    string Message);

public sealed class PapyrusDocument
{
    public string ScriptName { get; set; }
    public string ExtendsType { get; set; }
    public string SourceText { get; set; }
    public string FilePath { get; set; }
    public bool IsDirty { get; set; }

    public PapyrusDocument(
        string scriptName,
        string extendsType = "ScriptObject",
        string sourceText = "",
        string filePath = "",
        bool isDirty = false)
    {
        ScriptName = scriptName ?? string.Empty;
        ExtendsType = extendsType ?? string.Empty;
        SourceText = sourceText ?? string.Empty;
        FilePath = filePath ?? string.Empty;
        IsDirty = isDirty;
    }

    public void UpdateSource(string sourceText)
    {
        var next = sourceText ?? string.Empty;
        if (!string.Equals(SourceText, next, StringComparison.Ordinal))
        {
            SourceText = next;
            IsDirty = true;
        }
    }

    public void MarkClean() => IsDirty = false;
}

public sealed record VmadPropertyBinding(
    string Name,
    string TypeName,
    string Value,
    FormKey? FormKey = null);

public sealed class VmadScriptAttachment
{
    public string ScriptName { get; set; }
    public List<VmadPropertyBinding> Properties { get; } = [];

    public VmadScriptAttachment(string scriptName, IEnumerable<VmadPropertyBinding>? properties = null)
    {
        ScriptName = scriptName ?? string.Empty;
        if (properties is not null)
        {
            Properties.AddRange(properties);
        }
    }

    public void SetProperty(VmadPropertyBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        int idx = Properties.FindIndex(p => string.Equals(p.Name, binding.Name, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            Properties[idx] = binding;
        }
        else
        {
            Properties.Add(binding);
        }
    }

    public bool RemoveProperty(string name)
    {
        int idx = Properties.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
            return false;
        Properties.RemoveAt(idx);
        return true;
    }
}

public sealed record PapyrusCompileResult(
    bool Succeeded,
    IReadOnlyList<PapyrusDiagnostic> Diagnostics,
    byte[]? PexBytes = null,
    string? Summary = null);

public sealed record PapyrusDecompileResult(
    bool Succeeded,
    string SourceText,
    IReadOnlyList<PapyrusDiagnostic> Diagnostics,
    string? Summary = null);

public sealed record SeqExportEntry(
    FormKey QuestFormKey,
    string EditorId,
    bool StartGameEnabled);

/// <summary>
/// Pure domain model for Papyrus script authoring, static pre-checking,
/// native Radicle compiler/decompiler delegation, VMAD property bindings,
/// and SEQ start-game-enabled quest export manifests.
/// </summary>
public sealed partial class PapyrusStudioModel
{
    private readonly List<PapyrusDocument> _documents = [];
    private readonly List<PapyrusDiagnostic> _diagnostics = [];
    private readonly List<VmadScriptAttachment> _attachments = [];
    private readonly List<SeqExportEntry> _seqEntries = [];

    public IReadOnlyList<PapyrusDocument> Documents => _documents;
    public PapyrusDocument? ActiveDocument { get; private set; }
    public IReadOnlyList<PapyrusDiagnostic> Diagnostics => _diagnostics;
    public IReadOnlyList<VmadScriptAttachment> Attachments => _attachments;
    public IReadOnlyList<SeqExportEntry> SeqEntries => _seqEntries;

    /// <summary>
    /// Native Radicle compiler adapter: (scriptName, sourceText, importDirs) -> result.
    /// External compiler executables are intentionally never invoked; compilation uses Radicle.
    /// </summary>
    public Func<string, string, IReadOnlyList<string>, PapyrusCompileResult>? CompileAdapter { get; set; }

    /// <summary>
    /// Native Radicle decompiler adapter: (pexBytes, scriptName) -> result.
    /// </summary>
    public Func<byte[], string, PapyrusDecompileResult>? DecompileAdapter { get; set; }

    public PapyrusDocument AddDocument(PapyrusDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        int existing = _documents.FindIndex(d =>
            string.Equals(d.ScriptName, document.ScriptName, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            _documents[existing] = document;
        }
        else
        {
            _documents.Add(document);
        }

        ActiveDocument ??= document;
        return document;
    }

    public bool SelectDocument(string scriptName)
    {
        var found = _documents.FirstOrDefault(d =>
            string.Equals(d.ScriptName, scriptName, StringComparison.OrdinalIgnoreCase));
        if (found is null)
            return false;
        ActiveDocument = found;
        return true;
    }

    public bool RemoveDocument(string scriptName)
    {
        int idx = _documents.FindIndex(d =>
            string.Equals(d.ScriptName, scriptName, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
            return false;
        var removed = _documents[idx];
        _documents.RemoveAt(idx);
        if (ReferenceEquals(ActiveDocument, removed))
        {
            ActiveDocument = _documents.Count > 0 ? _documents[0] : null;
        }
        return true;
    }

    public PapyrusCompileResult CompileActive(IReadOnlyList<string>? importDirectories = null)
    {
        _diagnostics.Clear();
        if (ActiveDocument is null)
        {
            var diag = new PapyrusDiagnostic(1, 1, PapyrusDiagnosticSeverity.Error, "PAP000", "No active Papyrus document selected.");
            _diagnostics.Add(diag);
            return new PapyrusCompileResult(false, [diag], null, "No active document.");
        }

        var syntaxDiagnostics = ValidateSyntax(ActiveDocument);
        _diagnostics.AddRange(syntaxDiagnostics);
        if (syntaxDiagnostics.Any(d => d.Severity == PapyrusDiagnosticSeverity.Error))
        {
            return new PapyrusCompileResult(false, _diagnostics.ToArray(), null, "Syntax validation failed.");
        }

        if (CompileAdapter is null)
        {
            var diag = new PapyrusDiagnostic(
                1,
                1,
                PapyrusDiagnosticSeverity.Error,
                "RAD000",
                "No native Radicle Papyrus compiler adapter is registered.");
            _diagnostics.Add(diag);
            return new PapyrusCompileResult(false, _diagnostics.ToArray(), null, diag.Message);
        }

        var result = CompileAdapter(
            ActiveDocument.ScriptName,
            ActiveDocument.SourceText,
            importDirectories ?? Array.Empty<string>());
        if (result.Diagnostics is { Count: > 0 })
        {
            _diagnostics.AddRange(result.Diagnostics);
        }

        if (result.Succeeded)
        {
            ActiveDocument.MarkClean();
        }

        return new PapyrusCompileResult(result.Succeeded, _diagnostics.ToArray(), result.PexBytes, result.Summary);
    }

    public PapyrusDecompileResult DecompilePex(byte[] pexBytes, string scriptName)
    {
        ArgumentNullException.ThrowIfNull(pexBytes);
        _diagnostics.Clear();

        if (DecompileAdapter is null)
        {
            var diag = new PapyrusDiagnostic(
                1,
                1,
                PapyrusDiagnosticSeverity.Error,
                "RAD001",
                "No native Radicle Papyrus decompiler adapter is registered.");
            _diagnostics.Add(diag);
            return new PapyrusDecompileResult(false, string.Empty, _diagnostics.ToArray(), diag.Message);
        }

        var result = DecompileAdapter(pexBytes, scriptName);
        if (result.Diagnostics is { Count: > 0 })
        {
            _diagnostics.AddRange(result.Diagnostics);
        }

        if (result.Succeeded)
        {
            var doc = new PapyrusDocument(
                scriptName: string.IsNullOrWhiteSpace(scriptName) ? "DecompiledScript" : scriptName,
                extendsType: ExtractExtendsType(result.SourceText),
                sourceText: result.SourceText,
                filePath: string.Empty,
                isDirty: false);
            AddDocument(doc);
            ActiveDocument = doc;
        }

        return new PapyrusDecompileResult(result.Succeeded, result.SourceText, _diagnostics.ToArray(), result.Summary);
    }

    public void AddAttachment(VmadScriptAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        int idx = _attachments.FindIndex(a =>
            string.Equals(a.ScriptName, attachment.ScriptName, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            _attachments[idx] = attachment;
        }
        else
        {
            _attachments.Add(attachment);
        }
    }

    public VmadScriptAttachment GetOrCreateAttachment(string scriptName)
    {
        var existing = _attachments.FirstOrDefault(a =>
            string.Equals(a.ScriptName, scriptName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return existing;
        var created = new VmadScriptAttachment(scriptName);
        _attachments.Add(created);
        return created;
    }

    public bool RemoveAttachment(string scriptName)
    {
        int idx = _attachments.FindIndex(a =>
            string.Equals(a.ScriptName, scriptName, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
            return false;
        _attachments.RemoveAt(idx);
        return true;
    }

    public void AddOrUpdateSeqEntry(SeqExportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        int idx = _seqEntries.FindIndex(e => e.QuestFormKey.Equals(entry.QuestFormKey));
        if (idx >= 0)
        {
            _seqEntries[idx] = entry;
        }
        else
        {
            _seqEntries.Add(entry);
        }
    }

    public bool RemoveSeqEntry(FormKey questFormKey)
    {
        int idx = _seqEntries.FindIndex(e => e.QuestFormKey.Equals(questFormKey));
        if (idx < 0)
            return false;
        _seqEntries.RemoveAt(idx);
        return true;
    }

    public IReadOnlyList<FormKey> BuildSeqExportFormKeys()
    {
        return _seqEntries
            .Where(e => e.StartGameEnabled)
            .Select(e => e.QuestFormKey)
            .Distinct()
            .OrderBy(k => k.Plugin, StringComparer.OrdinalIgnoreCase)
            .ThenBy(k => k.LocalId)
            .ToArray();
    }

    public string BuildSeqManifestText()
    {
        var sb = new StringBuilder();
        var enabled = _seqEntries
            .Where(e => e.StartGameEnabled)
            .OrderBy(e => e.QuestFormKey.Plugin, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.QuestFormKey.LocalId);
        foreach (var entry in enabled)
        {
            sb.Append(entry.QuestFormKey)
              .Append('\t')
              .Append(entry.EditorId)
              .Append('\n');
        }
        return sb.ToString();
    }

    public static bool TryParseFormKey(string raw, out FormKey formKey)
    {
        formKey = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        int sep = raw.IndexOf(':');
        if (sep <= 0 || sep >= raw.Length - 1)
            return false;

        string left = raw[..sep].Trim();
        string right = raw[(sep + 1)..].Trim();

        // Standard Radicle format: LocalIdHex:Plugin.esm
        if (TryParseHexId(left, out uint idFromLeft) && right.Length > 0)
        {
            formKey = new FormKey(right, idFromLeft);
            return true;
        }

        // Alternate format: Plugin.esm:0xLocalIdHex
        if (TryParseHexId(right, out uint idFromRight) && left.Length > 0)
        {
            formKey = new FormKey(left, idFromRight);
            return true;
        }

        return false;
    }

    private static bool TryParseHexId(string text, out uint id)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
        }
        return uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out id);
    }

    public static IReadOnlyList<PapyrusDiagnostic> ValidateSyntax(PapyrusDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var diagnostics = new List<PapyrusDiagnostic>();
        var text = document.SourceText ?? string.Empty;
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        bool foundHeader = false;
        bool inBlockComment = false;
        int blockCommentLine = 0;
        bool inDocComment = false;
        int docCommentLine = 0;
        var openBlocks = new Stack<(string Kind, int Line)>();

        for (int i = 0; i < lines.Length; i++)
        {
            int lineNo = i + 1;
            string raw = lines[i];
            string code = StripCommentsAndCheckStrings(raw, lineNo, diagnostics, ref inBlockComment, ref blockCommentLine, ref inDocComment, ref docCommentLine);
            string trimmed = code.Trim();
            if (trimmed.Length == 0)
                continue;

            // Check balanced parentheses on the code portion (outside string literals)
            CheckParentheses(code, lineNo, diagnostics);

            var headerMatch = ScriptHeaderRegex().Match(trimmed);
            if (headerMatch.Success)
            {
                foundHeader = true;
                string declaredName = headerMatch.Groups[1].Value;
                if (!string.IsNullOrWhiteSpace(document.ScriptName) &&
                    !string.Equals(declaredName, document.ScriptName, StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add(new PapyrusDiagnostic(
                        lineNo,
                        1,
                        PapyrusDiagnosticSeverity.Warning,
                        "PAP102",
                        $"Declared Scriptname '{declaredName}' does not match document name '{document.ScriptName}'."));
                }
                continue;
            }

            if (StartsWithKeyword(trimmed, "Function") || StartsWithKeyword(trimmed, "Global"))
            {
                if (FunctionHeaderRegex().IsMatch(trimmed) && !IsNativeOrAbstractDeclaration(trimmed))
                {
                    openBlocks.Push(("Function", lineNo));
                }
                continue;
            }

            if (StartsWithKeyword(trimmed, "Event"))
            {
                if (!IsNativeOrAbstractDeclaration(trimmed))
                {
                    openBlocks.Push(("Event", lineNo));
                }
                continue;
            }

            if (StartsWithKeyword(trimmed, "If"))
            {
                openBlocks.Push(("If", lineNo));
                continue;
            }

            if (StartsWithKeyword(trimmed, "While"))
            {
                openBlocks.Push(("While", lineNo));
                continue;
            }

            if (StartsWithKeyword(trimmed, "State") || StartsWithKeyword(trimmed, "Auto"))
            {
                if (StateHeaderRegex().IsMatch(trimmed))
                {
                    openBlocks.Push(("State", lineNo));
                }
                continue;
            }

            if (StartsWithKeyword(trimmed, "Struct"))
            {
                openBlocks.Push(("Struct", lineNo));
                continue;
            }

            if (StartsWithKeyword(trimmed, "Group"))
            {
                openBlocks.Push(("Group", lineNo));
                continue;
            }

            TryCloseBlock(trimmed, "EndFunction", "Function", lineNo, openBlocks, diagnostics);
            TryCloseBlock(trimmed, "EndEvent", "Event", lineNo, openBlocks, diagnostics);
            TryCloseBlock(trimmed, "EndIf", "If", lineNo, openBlocks, diagnostics);
            TryCloseBlock(trimmed, "EndWhile", "While", lineNo, openBlocks, diagnostics);
            TryCloseBlock(trimmed, "EndState", "State", lineNo, openBlocks, diagnostics);
            TryCloseBlock(trimmed, "EndStruct", "Struct", lineNo, openBlocks, diagnostics);
            TryCloseBlock(trimmed, "EndGroup", "Group", lineNo, openBlocks, diagnostics);
        }

        if (!foundHeader)
        {
            diagnostics.Add(new PapyrusDiagnostic(
                1,
                1,
                PapyrusDiagnosticSeverity.Error,
                "PAP101",
                "Missing 'Scriptname <Name>' header."));
        }

        if (inBlockComment)
        {
            diagnostics.Add(new PapyrusDiagnostic(
                blockCommentLine,
                1,
                PapyrusDiagnosticSeverity.Error,
                "PAP110",
                "Unclosed block comment ';/' reached end of file."));
        }

        if (inDocComment)
        {
            diagnostics.Add(new PapyrusDiagnostic(
                docCommentLine,
                1,
                PapyrusDiagnosticSeverity.Error,
                "PAP111",
                "Unclosed doc comment '{' reached end of file."));
        }

        while (openBlocks.Count > 0)
        {
            var (kind, line) = openBlocks.Pop();
            diagnostics.Add(new PapyrusDiagnostic(
                line,
                1,
                PapyrusDiagnosticSeverity.Error,
                "PAP120",
                $"Unclosed '{kind}' block (missing 'End{kind}')."));
        }

        return diagnostics;
    }

    private static string ExtractExtendsType(string sourceText)
    {
        if (string.IsNullOrEmpty(sourceText))
            return "ScriptObject";
        var match = ExtendsRegex().Match(sourceText);
        return match.Success ? match.Groups[1].Value : "ScriptObject";
    }

    private static bool StartsWithKeyword(string trimmed, string keyword)
    {
        if (!trimmed.StartsWith(keyword, StringComparison.OrdinalIgnoreCase))
            return false;
        if (trimmed.Length == keyword.Length)
            return true;
        char next = trimmed[keyword.Length];
        return char.IsWhiteSpace(next) || next == '(';
    }

    private static bool IsNativeOrAbstractDeclaration(string trimmed)
    {
        var tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return tokens.Any(t => string.Equals(t, "Native", StringComparison.OrdinalIgnoreCase));
    }

    private static void TryCloseBlock(
        string trimmed,
        string endKeyword,
        string expectedKind,
        int lineNo,
        Stack<(string Kind, int Line)> openBlocks,
        List<PapyrusDiagnostic> diagnostics)
    {
        if (!StartsWithKeyword(trimmed, endKeyword))
            return;

        if (openBlocks.Count == 0)
        {
            diagnostics.Add(new PapyrusDiagnostic(
                lineNo,
                1,
                PapyrusDiagnosticSeverity.Error,
                "PAP121",
                $"Unexpected '{endKeyword}' with no matching '{expectedKind}'."));
            return;
        }

        var top = openBlocks.Pop();
        if (!string.Equals(top.Kind, expectedKind, StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(new PapyrusDiagnostic(
                lineNo,
                1,
                PapyrusDiagnosticSeverity.Error,
                "PAP122",
                $"Mismatched '{endKeyword}'; expected 'End{top.Kind}' for block opened on line {top.Line}."));
        }
    }

    private static string StripCommentsAndCheckStrings(
        string line,
        int lineNo,
        List<PapyrusDiagnostic> diagnostics,
        ref bool inBlockComment,
        ref int blockCommentLine,
        ref bool inDocComment,
        ref int docCommentLine)
    {
        var sb = new StringBuilder(line.Length);
        bool inString = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            char next = i + 1 < line.Length ? line[i + 1] : '\0';

            if (inBlockComment)
            {
                if (c == '/' && next == ';')
                {
                    inBlockComment = false;
                    i++;
                }
                continue;
            }

            if (inDocComment)
            {
                if (c == '}')
                {
                    inDocComment = false;
                }
                continue;
            }

            if (inString)
            {
                if (c == '\\' && next != '\0')
                {
                    i++;
                    continue;
                }
                if (c == '"')
                {
                    inString = false;
                }
                sb.Append(' ');
                continue;
            }

            if (c == ';' && next == '/')
            {
                inBlockComment = true;
                blockCommentLine = lineNo;
                i++;
                continue;
            }

            if (c == ';')
            {
                break;
            }

            if (c == '{')
            {
                inDocComment = true;
                docCommentLine = lineNo;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                sb.Append(' ');
                continue;
            }

            sb.Append(c);
        }

        if (inString)
        {
            diagnostics.Add(new PapyrusDiagnostic(
                lineNo,
                1,
                PapyrusDiagnosticSeverity.Error,
                "PAP130",
                "Unclosed string literal."));
        }

        return sb.ToString();
    }

    private static void CheckParentheses(string code, int lineNo, List<PapyrusDiagnostic> diagnostics)
    {
        int depth = 0;
        for (int i = 0; i < code.Length; i++)
        {
            if (code[i] == '(')
            {
                depth++;
            }
            else if (code[i] == ')')
            {
                depth--;
                if (depth < 0)
                {
                    diagnostics.Add(new PapyrusDiagnostic(
                        lineNo,
                        i + 1,
                        PapyrusDiagnosticSeverity.Error,
                        "PAP140",
                        "Unexpected closing parenthesis ')'."));
                    return;
                }
            }
        }

        if (depth > 0)
        {
            diagnostics.Add(new PapyrusDiagnostic(
                lineNo,
                code.Length,
                PapyrusDiagnosticSeverity.Error,
                "PAP141",
                "Unclosed opening parenthesis '('."));
        }
    }

    [GeneratedRegex(@"^Scriptname\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptHeaderRegex();

    [GeneratedRegex(@"^Scriptname\s+[A-Za-z_][A-Za-z0-9_]*\s+extends\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.IgnoreCase)]
    private static partial Regex ExtendsRegex();

    [GeneratedRegex(@"^(?:(?:Global|Native)\s+)*(?:[A-Za-z_][A-Za-z0-9_]*(?:\[\])?\s+)?Function\s+[A-Za-z_][A-Za-z0-9_]*", RegexOptions.IgnoreCase)]
    private static partial Regex FunctionHeaderRegex();

    [GeneratedRegex(@"^(?:Auto\s+)?State\s+[A-Za-z_][A-Za-z0-9_]*", RegexOptions.IgnoreCase)]
    private static partial Regex StateHeaderRegex();
}
