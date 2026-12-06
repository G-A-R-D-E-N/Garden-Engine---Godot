using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using Radicle.Interop;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public static class WorkbenchInteraction
{
    public static bool Open(Node3D furniture)
    {
        if (!furniture.HasMeta("fo4_base_form_key") || !GameLoader.HasLoadOrder) return false;
        var ui = GameUI.Current;
        var sources = UiRecordSources.Current();
        if (ui is null || sources is null || !GameLoader.TryParseKey(furniture.GetMeta("fo4_base_form_key").AsString(), out var key)) return false;
        WorkbenchReadResult? read;
        using (LoadSession.Hold())
        {
            try
            {
                read = GameLoader.HasLoadOrder ? WorkbenchRecipeReader.Read(sources, key) : null;
            }
            catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException)
            {
                GD.PushWarning($"[Workbench] {key}: keywords unavailable: {ex.Message}");
                return false;
            }
        }
        if (read is null) return false;
        var notice = read.Bench?.Notice ?? read.Notice;
        if (notice is not null)
        {
            ui.Hud.Toasts.Post(notice, ToastKind.Info);
            return true;
        }
        if (read.Bench is not { } bench) return false;
        var controller = new WorkbenchController(bench);
        MenuView menu = SwfWorkbenchMenu.CanDraw() ? new SwfWorkbenchMenu(controller) : ListDetailMenu.Create(controller, "workbench_menu");
        bench.Crafted += materials =>
        {
            try { foreach (var sound in BenchSounds.Resolve(sources.Records, read.Type, read.Keywords, materials)) MenuSounds.PlayEditorId(menu, sound); }
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or RadicleException) { GD.PushWarning($"bench craft sound skipped: {e.Message}"); }
        };
        if (ui.OpenMenu(menu)) return true;
        menu.QueueFree();
        return false;
    }
}

internal sealed record WorkbenchReadResult(RecordBenchRecipes? Bench, string? Notice, int? Type, string[] Keywords);

internal static class WorkbenchRecipeReader
{
    internal static WorkbenchReadResult? Read(UiDataSources sources, FormKey key)
    {
        var env = LoadSession.Records.Environment;
        if (env.Winner(key) is not { } furn || env.Info(furn).Signature is not ("FURN" or "ACTI")) return null;
        var keywords = env.RecordKeywords(furn).Select(RecordKey.Format).ToArray();
        var furniture = FurnitureInfo.Of(LoadSession.Records, key);
        var benchType = BenchRules.EffectiveType(sources.Records, furniture?.BenchType, keywords, furniture?.IsPowerArmorFrame == true);
        if (BenchRules.Notice(benchType) is { } robot) return new WorkbenchReadResult(null, robot, benchType, keywords);
        if (keywords.Length == 0 && BenchKinds.ItemSignature(benchType) is null) return null;
        var workshop = UiDataSources.WorkbenchKeywordEditorIds
            .Select(name => sources.Records.FindEditorId(name, "KYWD")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keywords.Any(workshop.Contains)) return null;
        var title = sources.Records.Name(RecordKey.Format(key)) ?? sources.Records.EditorId(RecordKey.Format(key)) ?? "Workbench";
        var recipes = new RecordBenchRecipes(
            sources.Records,
            PlayerItems.Current,
            keywords,
            title,
            new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current),
            benchType,
            BenchRules.PieceKeyword(sources.Records, benchType));
        return recipes.RecipeCount == 0 && recipes.HiddenCount == 0 ? null : new WorkbenchReadResult(recipes, null, benchType, keywords);
    }
}
