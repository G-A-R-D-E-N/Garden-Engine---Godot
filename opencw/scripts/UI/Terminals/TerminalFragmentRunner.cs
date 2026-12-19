using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using System;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using ScriptAttachments = OpenCommonwealth.Services.Papyrus.ScriptAttachments;

namespace OpenCommonwealth.UI.Terminals;

internal static class TerminalFragmentRunner
{
    public static ITerminalSource CreateSource(GameUI ui, Func<double> clock) =>
        TerminalSourceFactory.CreateSource(ui, clock, RunEntry);

    public static void RunEntry(TerminalEntryRun run)
    {
        if (run.ItemId is not { } item)
            return;
        try
        {
            if (!PlayRecordAccess.TryReadActiveRecords(records =>
            {
                var env = records.Environment;
                if (!RecordKey.TryParse(run.TerminalKey, out var plugin, out var local) || env.Winner(new Radicle.Interop.FormKey(plugin, local)) is not { } record)
                    return (Parse: InfoVmadParse.Failed("TERM record is unavailable"), Row: (Radicle.Interop.TerminalFragment?)null, Failure: (string?)null, Scripts: new BaseScripts.Result(null, false));
                var result = env.TerminalFragments(record);
                var parse = InfoVmad.Of(result, raw => env.ResolveFormId(record, raw) is { } key ? RecordKey.Format(key) : null);
                var selected = InfoVmad.TerminalRow(result, item);
                return (Parse: parse, Row: selected.Row, Failure: selected.Failure, Scripts: BaseScripts.Read(RecordEnvironmentAdapter.Of(env), record));
            }, out var decoded, ex => GD.PushWarning($"[Terminal] {run.RefKey}: record read failed: {ex.Message}")))
            {
                GD.PushWarning($"[Terminal] {run.RefKey}: active records are unavailable");
                return;
            }
            var runtime = ScriptRuntimeAccess.Of(GameUI.Current);
            if (runtime?.Session is not { } session)
            {
                GD.PushWarning($"[Terminal] {run.RefKey}: Papyrus session is unavailable");
                return;
            }
            if ((decoded.Parse.Failure ?? decoded.Failure) is { } failure)
                GD.PushWarning($"[Terminal] {run.RefKey}: {failure}");
            else if (decoded.Row is { } row)
                Warn(run, session.RunTerminalFragment(run.RefKey, run.TerminalKey, decoded.Parse, row.Script, row.Function));
            if (decoded.Scripts.Incomplete)
                GD.PushWarning($"[Terminal] {run.RefKey}: the scripts of {run.TerminalKey} could not be read");
            var scripts = decoded.Scripts.Incomplete || decoded.Scripts.Scripts is null
                ? Array.Empty<OpenCommonwealth.Services.Papyrus.ScriptAttachment>()
                : ScriptAttachments.Parse(JsonConvert.SerializeObject(PlacedRefJson.Scripts(decoded.Scripts.Scripts)));
            Warn(run, session.RunTerminalMenuItem(run.TerminalKey, scripts, item, run.RefKey));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[Terminal] {run.RefKey}: {ex.Message}");
        }
    }

    public static string? ReadDictionary() => TerminalSourceFactory.ReadDictionary();

    private static void Warn(TerminalEntryRun run, (bool Completed, string Detail) result)
    {
        if (!result.Completed)
            GD.PushWarning($"[Terminal] {run.RefKey}: {result.Detail}");
    }
}
