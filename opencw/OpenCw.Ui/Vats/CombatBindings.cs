using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;

namespace OpenCommonwealth.Services.Combat;

public sealed class PlayerVitalsBinding(PlayerVitals vitals, Func<AidKind, string?> aidItem, Func<string, InventoryActionResult> use)
{
    public const string StimpakObject = "StimpackObject_DO";
    public const string RadAwayObject = "RadAwayObject_DO";

    public event Action<AidKind, InventoryActionResult>? AidResolved;

    public static string? AidItem(IRecordReader reader, AidKind kind) =>
        reader.FindEditorId(kind == AidKind.Stimpak ? StimpakObject : RadAwayObject, "DFOB") is { } dfob
        && RecordRows.Format(reader.Scalar(dfob, "DFOB\\Object")) is { } item ? item : null;

    public static AidSupply? Supply(IRecordReader reader, PlayerItems items, AidKind kind) =>
        AidItem(reader, kind) is { } item ? new AidSupply(reader.Name(item) ?? reader.EditorId(item) ?? item, items.CountOf(item)) : null;

    public void Attach(PlayerStatusModel status) => status.AidRequested += OnAid;

    public void Attach(VatsMenuModel vats) => vats.Accepted += OnAccepted;

    private void OnAid(AidKind kind)
    {
        var result = aidItem(kind) is { } item ? use(item) : new InventoryActionResult(InventoryActionStatus.Refused, "no item for this aid");
        AidResolved?.Invoke(kind, result);
    }

    private void OnAccepted(IReadOnlyList<VatsQueued> queue) => vitals.SpendActionPoints(queue.Sum(q => q.Cost));
}

public static class WeaponHudBinding
{
    public static void SyncHud(this WeaponController weapon, HudState hud) => weapon.SyncHud(hud, null);

    public static void SyncHud(this WeaponController weapon, HudState hud, int? throwables)
    {
        hud.Instruments.SetSecondaryCount(weapon.IsDrawn ? throwables : null);
        if (!weapon.IsDrawn || weapon.Weapon is null) { hud.ClearAmmo(); return; }
        switch (weapon.Weapon.Kind)
        {
            case WeaponKind.Ranged: hud.SetAmmo(weapon.Clip, weapon.Reserve); break;
            case WeaponKind.Thrown or WeaponKind.Mine: hud.SetAmmo(weapon.Reserve, 0); break;
            default: hud.ClearAmmo(); break;
        }
    }
}
