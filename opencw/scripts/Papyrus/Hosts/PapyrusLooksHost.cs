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

    public void SetMenuSpouses(string? femaleRefKey, string? maleRefKey)
    {
        if (!string.IsNullOrWhiteSpace(femaleRefKey)) PlayerController.CharGenSpouseFemaleRefKey = femaleRefKey;
        if (!string.IsNullOrWhiteSpace(maleRefKey)) PlayerController.CharGenSpouseMaleRefKey = maleRefKey;
    }

    public bool Open(int mode, Action closed)
    {
        bool shown = false;
        try
        {
            shown = OpenMenu(mode, closed);
            return shown;
        }
        finally
        {
            if (!shown) SetMenuSpouses(null, null);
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
        var edit = mode == 1 ? LooksEdit.CharGen : mode == 2 ? LooksEdit.Haircut : LooksEdit.BodyMod;
        return ui.OpenLooks(closed, edit);
    }
}
