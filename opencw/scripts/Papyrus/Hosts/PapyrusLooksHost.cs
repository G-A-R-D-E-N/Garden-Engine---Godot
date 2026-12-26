using System;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal sealed class PapyrusLooksHost : ILooksMenuNativeHost
{
    private readonly Action<CharGenResult> _recordCharGenResult;

    internal PapyrusLooksHost(Action<CharGenResult> recordCharGenResult)
    {
        ArgumentNullException.ThrowIfNull(recordCharGenResult);
        _recordCharGenResult = recordCharGenResult;
    }

    public string? ActiveMenuTarget { get; private set; }
    public string? ActiveVendor { get; private set; }

    public void SetMenuSpouses(string? femaleRefKey, string? maleRefKey)
    {
        if (!string.IsNullOrWhiteSpace(femaleRefKey)) PlayerController.CharGenSpouseFemaleRefKey = femaleRefKey;
        if (!string.IsNullOrWhiteSpace(maleRefKey)) PlayerController.CharGenSpouseMaleRefKey = maleRefKey;
    }

    public void SetMenuVendor(string? menuTarget, string? vendor)
    {
        ActiveMenuTarget = menuTarget;
        ActiveVendor = vendor;
    }

    public bool Open(int mode, Action closed)
    {
        bool shown = false;
        void OnClosed()
        {
            SetMenuVendor(null, null);
            closed();
        }
        try
        {
            shown = OpenMenu(mode, OnClosed);
            return shown;
        }
        finally
        {
            if (!shown)
            {
                SetMenuSpouses(null, null);
                SetMenuVendor(null, null);
            }
        }
    }

    private bool OpenMenu(int mode, Action closed)
    {
        if (UiRuntimeHost.Current is not { } ui) return false;
        if (mode == 0)
        {
            return ui.OpenCharGen(result =>
            {
                _recordCharGenResult(result);
                closed();
            });
        }
        // mode 1 = Remake (CharGen edit set without sex swap), mode 2 = Haircut chair, others = BodyMod (including mode 3 Plastic Surgery).
        if (mode == 1)
        {
            ui.BeginVaultExitRebuild();
            var opened = ui.OpenLooks(() =>
            {
                ui.CompleteVaultExitRebuild();
                closed();
            }, LooksEdit.CharGen);
            if (!opened) ui.CompleteVaultExitRebuild();
            return opened;
        }
        var edit = mode == 2 ? LooksEdit.Haircut : LooksEdit.BodyMod;
        return ui.OpenLooks(closed, edit);
    }
}
