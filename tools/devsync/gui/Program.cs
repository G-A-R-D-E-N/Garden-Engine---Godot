using System.Runtime.InteropServices;
using System;
using System.Windows.Forms;

namespace GardenDevLauncher;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // --check/--sync run the same engine without a window, which is how a
        // scheduled task uses it and how the git behaviour is checked on a real
        // repository.
        if (args.Length >= 2 && (args[0] == "--check" || args[0] == "--sync"))
        {
            return Headless.Run(args[0] == "--check", args[1], args.Length >= 3 ? args[2] : "main");
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
        return 0;
    }
}

internal static class Headless
{
    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processId);

    public static int Run(bool checkOnly, string repo, string baseBranch)
    {
        try
        {
            AttachConsole(AttachParentProcess);
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        var engine = new SyncEngine(repo, line => Console.WriteLine(line), baseBranch: baseBranch);
        try
        {
            var outcome = checkOnly ? engine.Check() : engine.Sync();
            Console.WriteLine($"garden-dev: {outcome.Summary}");
            return checkOnly && !outcome.Snapshot.UpToDate ? 1 : 0;
        }
        catch (RefusedException error)
        {
            Console.WriteLine($"garden-dev: {error.Message}");
            return 1;
        }
        catch (Exception error)
        {
            Console.WriteLine($"garden-dev: {error.Message}");
            return 1;
        }
    }
}
