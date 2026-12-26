using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Character;

/// <summary>
/// Native Wheel Menu radial quick-select model backed by favorite entries.
/// </summary>
public sealed class WheelMenuModel
{
    public const string SettingId = "gameplay.wheel_menu";
    public const int DefaultSectorCount = 8;
    public const int MaxSectorCount = 12;

    private readonly List<FavoriteEntry?> _sectors;

    public WheelMenuModel(int sectorCount = DefaultSectorCount)
    {
        var clamped = Math.Clamp(sectorCount, 4, MaxSectorCount);
        _sectors = Enumerable.Repeat<FavoriteEntry?>(null, clamped).ToList();
    }

    public int SectorCount => _sectors.Count;

    public bool IsOpen { get; private set; }

    public int SelectedSector { get; private set; } = -1;

    public IReadOnlyList<FavoriteEntry?> Sectors => _sectors;

    public FavoriteEntry? SelectedEntry =>
        SelectedSector >= 0 && SelectedSector < _sectors.Count ? _sectors[SelectedSector] : null;

    public event Action<int, FavoriteEntry>? Activated;
    public event Action? Closed;

    public void Open(IReadOnlyList<FavoriteEntry?> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        for (int i = 0; i < _sectors.Count; i++)
            _sectors[i] = i < entries.Count ? entries[i] : null;
        IsOpen = true;
        SelectedSector = _sectors.FindIndex(e => e is { Available: true });
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        SelectedSector = -1;
        Closed?.Invoke();
    }

    /// <summary>
    /// Selects the radial sector matching the stick/mouse vector (dx, dy),
    /// where (0, -1) is 12 o'clock (sector 0) and angles advance clockwise.
    /// </summary>
    public int SelectFromVector(double dx, double dy, double deadzone = 0.25)
    {
        if (!IsOpen || !double.IsFinite(dx) || !double.IsFinite(dy))
            return SelectedSector;

        var mag = Math.Sqrt(dx * dx + dy * dy);
        if (mag < deadzone)
            return SelectedSector;

        // Angle clockwise from 12 o'clock (0, -1) in [0, 2*pi).
        var angle = Math.Atan2(dx, -dy);
        if (angle < 0) angle += Math.Tau;

        var sectorWidth = Math.Tau / _sectors.Count;
        var index = (int)Math.Floor(((angle + sectorWidth * 0.5) % Math.Tau) / sectorWidth);
        SelectedSector = Math.Clamp(index, 0, _sectors.Count - 1);
        return SelectedSector;
    }

    public void Rotate(int step)
    {
        if (!IsOpen || _sectors.Count == 0)
            return;
        var start = SelectedSector < 0 ? 0 : SelectedSector;
        SelectedSector = ((start + step) % _sectors.Count + _sectors.Count) % _sectors.Count;
    }

    public bool Confirm()
    {
        if (!IsOpen || SelectedEntry is not { Available: true } entry)
            return false;
        var sector = SelectedSector;
        Close();
        Activated?.Invoke(sector, entry);
        return true;
    }
}
