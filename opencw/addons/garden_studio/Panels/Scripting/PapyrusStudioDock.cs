#if TOOLS
using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Editor.Scripting;
using FormKey = Radicle.Interop.FormKey;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Scripting;

/// <summary>
/// Native Radicle Papyrus Studio dock: script explorer, Papyrus-highlighted CodeEdit,
/// Compile (Radicle) / Decompile .pex / Generate SEQ toolbar, diagnostics list,
/// and VMAD property binder pane.
/// </summary>
[Tool]
public partial class PapyrusStudioDock : VBoxContainer
{
    public const string PanelId = "garden_studio.papyrus_studio";

    private readonly PapyrusStudioModel _model = new();
    private readonly Tree _scriptTree;
    private readonly CodeEdit _codeEdit;
    private readonly Tree _diagnosticsTree;
    private readonly Tree _vmadTree;
    private readonly LineEdit _vmadNameEdit;
    private readonly LineEdit _vmadTypeEdit;
    private readonly LineEdit _vmadValueEdit;
    private readonly LineEdit _vmadFormKeyEdit;
    private readonly Label _statusPill;

    private bool _suppressCodeChange;

    public PapyrusStudioModel Model => _model;

    public event Action<PapyrusCompileResult>? CompileCompleted;
    public event Action<PapyrusDecompileResult>? DecompileCompleted;
    public event Action<string>? SeqGenerated;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Papyrus Studio",
        IconName = "script",
        FallbackEditorIcon = "Script",
        Category = StudioCategory.ScriptsUi,
        DefaultSlot = EditorDock.DockSlot.LeftUl,
        Workspaces = [StudioWorkspaceId.Scripting],
        Order = 10,
        Factory = () => new PapyrusStudioDock(),
    };

    public PapyrusStudioDock()
    {
        Name = "PapyrusStudioDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        AddChild(StudioTheme.HelperBanner(
            "Papyrus Studio",
            "Write, compile, and decompile Papyrus scripts natively with Radicle, generate SEQ files, and inspect VMAD property bindings.",
            StudioTheme.CatScripts));

        // Toolbar
        var toolbar = new HBoxContainer();
        toolbar.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var compileBtn = StudioTheme.PrimaryButton("Compile (Radicle)", StudioTheme.CategoryAccent(StudioCategory.ScriptsUi), 130);
        compileBtn.Pressed += OnCompilePressed;
        toolbar.AddChild(compileBtn);

        var decompileBtn = StudioTheme.SecondaryButton("Decompile .pex");
        decompileBtn.Pressed += OnDecompilePressed;
        toolbar.AddChild(decompileBtn);

        var seqBtn = StudioTheme.SecondaryButton("Generate SEQ");
        seqBtn.Pressed += OnGenerateSeqPressed;
        toolbar.AddChild(seqBtn);

        var newScriptBtn = StudioTheme.SecondaryButton("New Script");
        newScriptBtn.Pressed += OnNewScriptPressed;
        toolbar.AddChild(newScriptBtn);

        var spacer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        toolbar.AddChild(spacer);

        _statusPill = StudioTheme.StatusPill("Ready", StudioTheme.StatusInfo);
        toolbar.AddChild(_statusPill);
        AddChild(toolbar);

        // Main horizontal split: Script Explorer | Editor + Diagnostics + VMAD
        var mainSplit = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SplitOffsets = [StudioTheme.Px(190)],
        };

        var leftPane = new VBoxContainer { CustomMinimumSize = new Vector2(StudioTheme.Px(160), 0) };
        leftPane.AddChild(StudioTheme.SectionTitle("Scripts", StudioCategory.ScriptsUi));
        _scriptTree = new Tree
        {
            HideRoot = true,
            Columns = 1,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        StudioTheme.StyleGrid(_scriptTree);
        _scriptTree.ItemSelected += OnScriptSelected;
        leftPane.AddChild(_scriptTree);
        mainSplit.AddChild(leftPane);

        // Right side: CodeEdit over bottom Diagnostics/VMAD tabs
        var rightSplit = new VSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SplitOffsets = [StudioTheme.Px(280)],
        };

        _codeEdit = new CodeEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            GuttersDrawLineNumbers = true,
            SyntaxHighlighter = CreatePapyrusHighlighter(),
            PlaceholderText = "Scriptname MyScript extends ScriptObject\n\nEvent OnInit()\nEndEvent",
        };
        _codeEdit.AddThemeFontOverride("font", StudioTheme.MonoFont());
        _codeEdit.AddThemeFontSizeOverride("font_size", StudioTheme.Px(12));
        _codeEdit.TextChanged += OnCodeChanged;
        rightSplit.AddChild(_codeEdit);

        var bottomTabs = new TabContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(140)),
        };

        // Diagnostics tab
        var diagBox = new VBoxContainer { Name = "Diagnostics" };
        _diagnosticsTree = new Tree
        {
            HideRoot = true,
            Columns = 4,
            ColumnTitlesVisible = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SelectMode = Tree.SelectModeEnum.Row,
        };
        _diagnosticsTree.SetColumnTitle(0, "Sev");
        _diagnosticsTree.SetColumnTitle(1, "Line");
        _diagnosticsTree.SetColumnTitle(2, "Code");
        _diagnosticsTree.SetColumnTitle(3, "Message");
        _diagnosticsTree.SetColumnExpand(0, false);
        _diagnosticsTree.SetColumnExpand(1, false);
        _diagnosticsTree.SetColumnExpand(2, false);
        _diagnosticsTree.SetColumnExpand(3, true);
        _diagnosticsTree.SetColumnCustomMinimumWidth(0, StudioTheme.Px(64));
        _diagnosticsTree.SetColumnCustomMinimumWidth(1, StudioTheme.Px(52));
        _diagnosticsTree.SetColumnCustomMinimumWidth(2, StudioTheme.Px(76));
        StudioTheme.StyleGrid(_diagnosticsTree);
        _diagnosticsTree.ItemActivated += OnDiagnosticActivated;
        diagBox.AddChild(_diagnosticsTree);
        bottomTabs.AddChild(diagBox);

        // VMAD Property Binder tab
        var vmadBox = new VBoxContainer { Name = "VMAD Properties" };
        vmadBox.AddThemeConstantOverride("separation", StudioTheme.Px(4));

        _vmadTree = new Tree
        {
            HideRoot = true,
            Columns = 4,
            ColumnTitlesVisible = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SelectMode = Tree.SelectModeEnum.Row,
        };
        _vmadTree.SetColumnTitle(0, "Name");
        _vmadTree.SetColumnTitle(1, "Type");
        _vmadTree.SetColumnTitle(2, "Value");
        _vmadTree.SetColumnTitle(3, "FormKey");
        _vmadTree.SetColumnExpand(0, true);
        _vmadTree.SetColumnExpand(1, false);
        _vmadTree.SetColumnExpand(2, true);
        _vmadTree.SetColumnExpand(3, true);
        _vmadTree.SetColumnCustomMinimumWidth(1, StudioTheme.Px(88));
        StudioTheme.StyleGrid(_vmadTree);
        vmadBox.AddChild(_vmadTree);

        var vmadForm = new HBoxContainer();
        vmadForm.AddThemeConstantOverride("separation", StudioTheme.Px(4));
        _vmadNameEdit = StudioTheme.Field("Property Name");
        _vmadTypeEdit = StudioTheme.Field("Type (Int/Float/Object...)");
        _vmadValueEdit = StudioTheme.Field("Value");
        _vmadFormKeyEdit = StudioTheme.Field("FormKey (000123:Plugin.esm)");
        var bindBtn = StudioTheme.SecondaryButton("Bind");
        bindBtn.Pressed += OnBindVmadProperty;
        vmadForm.AddChild(_vmadNameEdit);
        vmadForm.AddChild(_vmadTypeEdit);
        vmadForm.AddChild(_vmadValueEdit);
        vmadForm.AddChild(_vmadFormKeyEdit);
        vmadForm.AddChild(bindBtn);
        vmadBox.AddChild(vmadForm);

        bottomTabs.AddChild(vmadBox);
        rightSplit.AddChild(bottomTabs);
        mainSplit.AddChild(rightSplit);
        AddChild(mainSplit);

        // Seed with one starter document so the dock is immediately usable
        _model.AddDocument(new PapyrusDocument(
            "SampleQuestScript",
            "Quest",
            "Scriptname SampleQuestScript extends Quest\n\nEvent OnInit()\n    ; Native Radicle Papyrus Studio\nEndEvent\n"));
        RefreshAll();
    }

    public static CodeHighlighter CreatePapyrusHighlighter()
    {
        var hl = new CodeHighlighter
        {
            NumberColor = Color.FromHtml("B5CEA8"),
            SymbolColor = Color.FromHtml("D4D4D4"),
            FunctionColor = Color.FromHtml("DCDCAA"),
            MemberVariableColor = Color.FromHtml("9CDCFE"),
        };

        Color keywordColor = Color.FromHtml("C586C0");
        string[] keywords =
        [
            "Scriptname", "extends", "Event", "EndEvent", "Function", "EndFunction",
            "If", "ElseIf", "Else", "EndIf", "While", "EndWhile", "Return",
            "State", "EndState", "Auto", "AutoReadOnly", "Property", "EndProperty",
            "Struct", "EndStruct", "Group", "EndGroup", "Import", "Global", "Native",
            "Const", "Mandatory", "Hidden", "Conditional", "Self", "Parent", "None",
            "True", "False", "New", "As", "Is", "Length",
        ];
        foreach (string kw in keywords)
        {
            hl.AddKeywordColor(kw, keywordColor);
            hl.AddKeywordColor(kw.ToLowerInvariant(), keywordColor);
        }

        Color typeColor = Color.FromHtml("4EC9B0");
        string[] types =
        [
            "ScriptObject", "ObjectReference", "Actor", "Quest", "Form", "GlobalVariable",
            "MiscObject", "Weapon", "Armor", "Spell", "Faction", "Location", "Keyword",
            "Int", "Float", "Bool", "String", "Var",
        ];
        foreach (string type in types)
        {
            hl.AddKeywordColor(type, typeColor);
            hl.AddKeywordColor(type.ToLowerInvariant(), typeColor);
        }

        hl.AddColorRegion(";", "", Color.FromHtml("6A9955"), lineOnly: true);
        hl.AddColorRegion(";/", "/;", Color.FromHtml("6A9955"));
        hl.AddColorRegion("\"", "\"", Color.FromHtml("CE9178"));
        hl.AddColorRegion("{", "}", Color.FromHtml("608B4E"));
        return hl;
    }

    public void RefreshAll()
    {
        RefreshScriptTree();
        RefreshEditor();
        RefreshDiagnostics();
        RefreshVmadTree();
    }

    public void CompileCurrent() => OnCompilePressed();

    private void RefreshScriptTree()
    {
        _scriptTree.Clear();
        var root = _scriptTree.CreateItem();
        foreach (var doc in _model.Documents)
        {
            var item = _scriptTree.CreateItem(root);
            string dirty = doc.IsDirty ? " *" : string.Empty;
            item.SetText(0, $"{doc.ScriptName}{dirty}");
            item.SetMetadata(0, doc.ScriptName);
            if (ReferenceEquals(_model.ActiveDocument, doc))
            {
                item.Select(0);
            }
        }
    }

    private void RefreshEditor()
    {
        _suppressCodeChange = true;
        _codeEdit.Text = _model.ActiveDocument?.SourceText ?? string.Empty;
        _suppressCodeChange = false;
    }

    private void RefreshDiagnostics()
    {
        _diagnosticsTree.Clear();
        var root = _diagnosticsTree.CreateItem();
        foreach (var diag in _model.Diagnostics)
        {
            var item = _diagnosticsTree.CreateItem(root);
            item.SetText(0, diag.Severity.ToString());
            item.SetText(1, diag.Line.ToString());
            item.SetText(2, diag.Code);
            item.SetText(3, diag.Message);
            item.SetMetadata(0, diag.Line);

            Color color = StudioTheme.StatusInfo;
            if (diag.Severity == PapyrusDiagnosticSeverity.Error) color = StudioTheme.StatusError;
            else if (diag.Severity == PapyrusDiagnosticSeverity.Warning) color = StudioTheme.StatusWarning;
            item.SetCustomColor(0, color);
        }
    }

    private void RefreshVmadTree()
    {
        _vmadTree.Clear();
        var root = _vmadTree.CreateItem();
        var activeName = _model.ActiveDocument?.ScriptName;
        if (string.IsNullOrEmpty(activeName))
            return;

        foreach (var att in _model.Attachments)
        {
            if (!string.Equals(att.ScriptName, activeName, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var prop in att.Properties)
            {
                var item = _vmadTree.CreateItem(root);
                item.SetText(0, prop.Name);
                item.SetText(1, prop.TypeName);
                item.SetText(2, prop.Value);
                item.SetText(3, prop.FormKey?.ToString() ?? string.Empty);
            }
        }
    }

    private void OnScriptSelected()
    {
        var item = _scriptTree.GetSelected();
        if (item is null)
            return;
        string name = item.GetMetadata(0).AsString();
        if (_model.SelectDocument(name))
        {
            RefreshEditor();
            RefreshVmadTree();
            SetStatus($"Opened {name}", StudioTheme.StatusInfo);
        }
    }

    private void OnCodeChanged()
    {
        if (_suppressCodeChange || _model.ActiveDocument is null)
            return;
        _model.ActiveDocument.UpdateSource(_codeEdit.Text);
        RefreshScriptTree();
    }

    private void OnCompilePressed()
    {
        var result = _model.CompileActive();
        RefreshDiagnostics();
        RefreshScriptTree();
        SetStatus(
            result.Succeeded ? "Compiled (Radicle)" : $"Compile failed ({result.Diagnostics.Count})",
            result.Succeeded ? StudioTheme.StatusOk : StudioTheme.StatusError);
        CompileCompleted?.Invoke(result);
    }

    private void OnDecompilePressed()
    {
        var activeName = _model.ActiveDocument?.ScriptName ?? "DecompiledScript";
        var result = _model.DecompilePex([], activeName);
        RefreshAll();
        SetStatus(
            result.Succeeded ? $"Decompiled {activeName}" : "Decompile adapter required",
            result.Succeeded ? StudioTheme.StatusOk : StudioTheme.StatusWarning);
        DecompileCompleted?.Invoke(result);
    }

    private void OnGenerateSeqPressed()
    {
        string manifest = _model.BuildSeqManifestText();
        int count = _model.BuildSeqExportFormKeys().Count;
        SetStatus($"SEQ manifest: {count} quests", StudioTheme.StatusOk);
        SeqGenerated?.Invoke(manifest);
    }

    private void OnNewScriptPressed()
    {
        int next = _model.Documents.Count + 1;
        string name = $"NewScript{next}";
        _model.AddDocument(new PapyrusDocument(
            name,
            "ScriptObject",
            $"Scriptname {name} extends ScriptObject\n\nEvent OnInit()\nEndEvent\n",
            isDirty: true));
        _model.SelectDocument(name);
        RefreshAll();
        SetStatus($"Created {name}", StudioTheme.StatusInfo);
    }

    private void OnDiagnosticActivated()
    {
        var item = _diagnosticsTree.GetSelected();
        if (item is null)
            return;
        int line = Math.Max(0, item.GetMetadata(0).AsInt32() - 1);
        _codeEdit.SetCaretLine(line);
        _codeEdit.GrabFocus();
    }

    private void OnBindVmadProperty()
    {
        var activeName = _model.ActiveDocument?.ScriptName;
        string propName = _vmadNameEdit.Text.Trim();
        if (string.IsNullOrEmpty(activeName) || string.IsNullOrEmpty(propName))
            return;

        string typeName = string.IsNullOrWhiteSpace(_vmadTypeEdit.Text) ? "Int" : _vmadTypeEdit.Text.Trim();
        string value = _vmadValueEdit.Text.Trim();
        FormKey? fk = null;
        string rawKey = _vmadFormKeyEdit.Text.Trim();
        if (rawKey.Length > 0 && PapyrusStudioModel.TryParseFormKey(rawKey, out var parsed))
        {
            fk = parsed;
        }

        var attachment = _model.GetOrCreateAttachment(activeName);
        attachment.SetProperty(new VmadPropertyBinding(propName, typeName, value, fk));
        _vmadNameEdit.Text = string.Empty;
        _vmadValueEdit.Text = string.Empty;
        _vmadFormKeyEdit.Text = string.Empty;
        RefreshVmadTree();
        SetStatus($"Bound VMAD {propName}", StudioTheme.StatusOk);
    }

    private void SetStatus(string text, Color accent)
    {
        _statusPill.Text = text;
        _statusPill.AddThemeColorOverride("font_color", accent);
    }
}
#endif
