using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenCommonwealth.Launcher;
using System.Reflection;
using System.Diagnostics;

bool fixture = args.Length == 0;
bool main = !fixture && args[0] == "--main";
string root = fixture ? Path.Combine(Path.GetTempPath(), "garden-graph-ui-" + Guid.NewGuid().ToString("N")) : main ? "" : Path.GetFullPath(args[0]);
try
{
    if (fixture)
    {
        Directory.CreateDirectory(Path.Combine(root, "first"));
        Directory.CreateDirectory(Path.Combine(root, "second"));
        File.WriteAllText(Path.Combine(root, "project.godot"), "[application]\n");
        File.WriteAllText(Path.Combine(root, "first", "caller.gd"), "extends Node\nconst Target = preload(\"uid://target1\")\nfunc run():\n    Target.go()\n");
        File.WriteAllText(Path.Combine(root, "second", "target.gd"), "extends Node\nstatic func go():\n    pass\n");
        File.WriteAllText(Path.Combine(root, "second", "target.gd.uid"), "uid://target1\n");
    }
    AppBuilder.Configure<GraphTestApplication>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    var timing = Stopwatch.StartNew();
    var window = main ? new GraphWindow() : new GraphWindow(root);
    window.Show();
    var deadline = DateTime.UtcNow.AddSeconds(fixture ? 45 : 360);
    while (window.Graph is null)
    {
        if (DateTime.UtcNow > deadline) throw new InvalidOperationException("The project overview did not appear.");
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(20);
    }
    if (window.Canvas.DisplayedNodes == 0) throw new InvalidOperationException("The project map has no file nodes.");
    Console.WriteLine($"GRAPH_LOAD_MS:{timing.ElapsedMilliseconds} NODES:{window.Canvas.DisplayedNodes} CONNECTIONS:{window.Canvas.DisplayedConnections}");
    if (fixture && window.Canvas.DisplayedConnections == 0) throw new InvalidOperationException("The project connection was not included in the canvas.");
    if (main && !window.Graph!.Root.Contains("#main@", StringComparison.Ordinal)) throw new InvalidOperationException("The graph did not load GitHub main.");
    if (main) foreach (string notice in window.Graph!.Errors) Console.WriteLine("GRAPH_NOTICE:" + notice);
    if (!fixture && !main)
    {
        var parser = typeof(CodeGraph).GetMethod("AddGdScript", BindingFlags.Static | BindingFlags.NonPublic)!;
        var parameters = parser.GetParameters();
        string file = "recovery.gd";
        object?[] input = { "func _ready():\n\tplayer = $Player\n", file, "f:" + file, new List<GraphNode>(), new List<GraphEdge>(), Activator.CreateInstance(parameters[5].ParameterType), Activator.CreateInstance(parameters[6].ParameterType), Activator.CreateInstance(parameters[7].ParameterType), new HashSet<string>(), new List<string>() };
        try { parser.Invoke(null, input); }
        catch (TargetInvocationException ex) { throw new InvalidOperationException("Could not index " + file, ex.InnerException); }
        if (!((List<GraphNode>)input[3]!).Any(n => n.Name == "_ready")) throw new InvalidOperationException("Parser recovery omitted methods from " + file);
        if (!((List<string>)input[9]!).Any(e => e.Contains("parsed with recovery", StringComparison.Ordinal))) throw new InvalidOperationException("Parser recovery was not reported for " + file);
    }
    timing.Restart();
    using (var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No graph frame was rendered."))
    using (var bytes = new MemoryStream())
    {
        frame.Save(bytes);
        Console.WriteLine($"GRAPH_RENDER_MS:{timing.ElapsedMilliseconds}");
        string encoded = Convert.ToBase64String(bytes.ToArray());
        for (int offset = 0; offset < encoded.Length; offset += 512)
            Console.WriteLine((fixture ? "GRAPH_FRAME_PART:" : main ? "GRAPH_MAIN_PART:" : "GRAPH_PROJECT_PART:") + encoded.Substring(offset, Math.Min(512, encoded.Length - offset)));
    }
    void Click(string name)
    {
        var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content?.ToString()?.Contains(name, StringComparison.Ordinal) == true)
            ?? throw new InvalidOperationException("Missing graph button: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
    if (fixture)
    {
        int selections = 0;
        window.Canvas.NodeSelected += _ => selections++;
        window.Canvas.FocusNode("f:first/caller.gd");
        if (window.ConnectionCount == 0) throw new InvalidOperationException("The selected file has no visible connections.");
        var point = window.Canvas.TranslatePoint(new Point(window.Canvas.Bounds.Width / 2, window.Canvas.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        if (window.Canvas.SelectedId != "f:first/caller.gd" || selections < 2) throw new InvalidOperationException("Canvas node selection failed.");
        double beforeZoom = window.Canvas.ZoomLevel;
        window.MouseWheel(point, new Vector(0, 1));
        if (window.Canvas.ZoomLevel <= beforeZoom) throw new InvalidOperationException("Canvas zoom failed.");
        Point beforePan = window.Canvas.PanOffset;
        window.MouseDown(point, MouseButton.Left);
        window.MouseMove(new Point(point.X + 30, point.Y + 20));
        window.MouseUp(new Point(point.X + 30, point.Y + 20), MouseButton.Left);
        if (window.Canvas.PanOffset == beforePan) throw new InvalidOperationException("Canvas pan failed.");
        Click("Symbols");
        if (window.Canvas.DisplayedNodes == 0) throw new InvalidOperationException("The symbol map has no nodes.");
        Click("Files");
    }
    if (main)
    {
        string first = window.Graph!.Nodes.First(n => n.Kind == "file").Id;
        timing.Restart();
        window.Canvas.FocusNode(first);
        using var focused = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Could not render the focused map.");
        Console.WriteLine($"GRAPH_FOCUS_RENDER_MS:{timing.ElapsedMilliseconds}");
        timing.Restart();
        Click("Symbols");
        using var symbols = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Could not render the symbol map.");
        Console.WriteLine($"GRAPH_SYMBOL_MAP_MS:{timing.ElapsedMilliseconds} NODES:{window.Canvas.DisplayedNodes} CONNECTIONS:{window.Canvas.DisplayedConnections}");
    }
    window.Close();
    Console.WriteLine(fixture ? "Graph overview, connection and navigation verified." : main ? "GitHub main graph rendered with project nodes." : "Garden Engine overview rendered with project nodes.");
}
finally { if (fixture) Directory.Delete(root, true); }

public sealed class GraphTestApplication : Application
{
    public override void Initialize() { Styles.Add(new FluentTheme()); RequestedThemeVariant = ThemeVariant.Dark; }
}
