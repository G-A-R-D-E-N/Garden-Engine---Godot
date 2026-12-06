using Godot;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using Radicle.Interop;
using System;

namespace OpenCommonwealth.UI.Terminals;

internal static class TerminalFragmentRunner
{
    private const string DictionaryPath = "Interface/FalloutDict.txt";

    public static void RunEntry(TerminalEntryRun run)
    {
        if (run.ItemId is null)
            return;
        try
        {
            if (!PlayHost.TryReadActiveRecords(records =>
            {
                var env = records.Environment;
                if (!RecordKey.TryParse(run.TerminalKey, out var plugin, out var local) || env.Winner(new FormKey(plugin, local)) is not { } record)
                    return (Parse: InfoVmadParse.Failed("TERM record is unavailable"), Row: (TerminalFragment?)null, Failure: (string?)null);
                var result = env.TerminalFragments(record);
                var parse = InfoVmad.Of(result, raw => env.ResolveFormId(record, raw) is { } key ? RecordKey.Format(key) : null);
                var selected = InfoVmad.TerminalRow(result, run.ItemId.Value);
                return (Parse: parse, Row: selected.Row, Failure: selected.Failure);
            }, out var decoded, ex => GD.PushWarning($"[Terminal] {run.RefKey}: record read failed: {ex.Message}")))
            {
                GD.PushWarning($"[Terminal] {run.RefKey}: active records are unavailable");
                return;
            }
            if (decoded.Parse.Failure is { } failure)
            {
                GD.PushWarning($"[Terminal] {run.RefKey}: {failure}");
                return;
            }
            if (decoded.Failure is { } selectionFailure)
            {
                GD.PushWarning($"[Terminal] {run.RefKey}: {selectionFailure}");
                return;
            }
            if (decoded.Row is not { } row)
                return;
            var runtime = PlayHost.RuntimeOf(GameUI.Current);
            if (runtime?.Session is not { } session)
            {
                GD.PushWarning($"[Terminal] {run.RefKey}: Papyrus session is unavailable");
                return;
            }
            var result = session.RunTerminalFragment(run.RefKey, run.TerminalKey, decoded.Parse, row.Script, row.Function);
            if (!result.Completed)
                GD.PushWarning($"[Terminal] {run.RefKey}: {result.Detail}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[Terminal] {run.RefKey}: {ex.Message}");
        }
    }

    public static string? ReadDictionary()
    {
        string? text = PlayHost.ReadDataText(DictionaryPath, out var archiveError);
        if (archiveError is not null)
            GD.PushWarning($"[Terminal] {DictionaryPath}: archive read failed: {archiveError.Message}");
        if (text is null)
            GD.PushWarning($"[Terminal] {DictionaryPath} was not found in the data roots or the game archives; locked terminals cannot be hacked.");
        return text;
    }
}
