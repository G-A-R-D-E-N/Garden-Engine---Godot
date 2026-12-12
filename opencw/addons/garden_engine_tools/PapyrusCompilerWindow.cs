#if TOOLS
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus;

namespace OpenCommonwealth;

public partial class PapyrusCompilerWindow : Window
{
    private const string SettingsPath = "user://papyrus_compiler.cfg";
    private static PapyrusCompilerWindow? _instance;
    private readonly Dictionary<string, LineEdit> _fields = new();
    private Button _compile = null!;
    private TextEdit _output = null!;

    public static void ShowWindow()
    {
        if (_instance == null || !GodotObject.IsInstanceValid(_instance))
        {
            _instance = new PapyrusCompilerWindow();
            EditorInterface.Singleton.GetBaseControl().AddChild(_instance);
        }
        _instance.PopupCentered();
    }

    public override void _Ready()
    {
        Visible = false;
        Title = "Papyrus Compiler";
        Size = new Vector2I(EditorUx.Px(760), EditorUx.Px(620));
        CloseRequested += Hide;
        var column = new VBoxContainer { AnchorRight = 1, AnchorBottom = 1 };
        AddChild(column);
        var settings = new ConfigFile();
        settings.Load(SettingsPath);
        foreach (var (key, label) in new[]
        {
            ("compiler", "Installed PapyrusCompiler.exe"), ("source", "Local .psc source file"),
            ("flags", "Compiler flags file (.flg)"), ("imports", "Additional import directories (separated by semicolons)"),
            ("output", "Local output directory")
        })
        {
            column.AddChild(EditorUx.FieldLabel(label));
            var field = EditorUx.Field(label);
            field.Text = (string)settings.GetValue("compiler", key, "");
            column.AddChild(field);
            _fields.Add(key, field);
        }
        _compile = EditorUx.PrimaryButton("Compile");
        _compile.Pressed += Compile;
        column.AddChild(_compile);
        _output = new TextEdit { Editable = false, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        column.AddChild(_output);
    }

    private async void Compile()
    {
        _compile.Disabled = true;
        _output.Text = "Compiling...";
        try
        {
            var output = _fields["output"].Text.Trim();
            var start = PapyrusSourceCompiler.CreateStartInfo(_fields["compiler"].Text.Trim(),
                _fields["source"].Text.Trim(), _fields["flags"].Text.Trim(),
                _fields["imports"].Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), output);
            Directory.CreateDirectory(output);
            var settings = new ConfigFile();
            foreach (var (key, field) in _fields) settings.SetValue("compiler", key, field.Text);
            var saved = settings.Save(SettingsPath);
            if (saved != Error.Ok) throw new IOException("Cannot save compiler settings: " + saved);
            var result = await Task.Run(() => ProcessRunner.Run(start, TimeSpan.FromMinutes(2)));
            if (!GodotObject.IsInstanceValid(this)) return;
            _output.Text = $"Started: {result.Started}; timed out: {result.TimedOut}; exit code: {result.ExitCode}\n\n{result.StdOut}\nStandard error:\n{result.StdErr}";
        }
        catch (Exception error)
        {
            if (GodotObject.IsInstanceValid(this)) _output.Text = error.Message;
        }
        finally
        {
            if (GodotObject.IsInstanceValid(this)) _compile.Disabled = false;
        }
    }
}
#endif
