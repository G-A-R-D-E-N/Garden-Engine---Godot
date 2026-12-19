using System;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using LockKind = Radicle.Interop.Native.LockKind;

namespace OpenCommonwealth.Services.Interaction;

public class RadicleLockFacts(IRecordReader records, Func<string, bool> holdsItem) : ILockFacts
{
    public LockKind Lock(string refKey) => Read(refKey) is { } data ? (data.HasLockData ? data.Kind : LockKind.None) : LockKind.Inaccessible;

    public int? Level(string refKey) => Read(refKey) is { } data
        ? (ScriptedLockLevels.Current.TryGet(refKey, out var scripted) ? scripted : data.HasLockData ? data.Level : 0)
        : null;

    public int? RecordLevel(string refKey) => Read(refKey) is { } data ? (data.HasLockData ? data.Level : 0) : null;

    public bool HasKey(string refKey) =>
        Read(refKey) is { Key: { } key } && holdsItem(RecordKey.Format(key));

    public bool TryKey(string refKey, out FormKey? key)
    {
        var data = Read(refKey);
        key = data?.Key;
        return data is not null;
    }

    private LockData? Read(string refKey)
    {
        var take = !GameLoader.EnvLifetime.IsReadLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try { return records.Lock(refKey); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }
}
