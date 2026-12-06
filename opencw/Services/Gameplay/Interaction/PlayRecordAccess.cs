using System.IO;
using System.Linq;
using System.Text;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Vats;

namespace OpenCommonwealth;

public sealed class RecordReadScope : IDisposable
{
    private bool _ownsLock;

    internal RecordReadScope()
    {
        _ownsLock = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (_ownsLock) GameLoader.EnvLifetime.EnterReadLock();
    }

    public RecordSource Records => GameLoader.Records;

    public void Dispose()
    {
        if (!_ownsLock) return;
        _ownsLock = false;
        GameLoader.EnvLifetime.ExitReadLock();
    }
}

internal static class PlayRecordAccess
{
    public static bool HasRecords => GameLoader.HasLoadOrder;

    public static int RecordSessionId => GameLoader.SessionId;

    public static bool IsRecordLockHeld =>
        GameLoader.EnvLifetime.IsReadLockHeld || GameLoader.EnvLifetime.IsWriteLockHeld;

    public static Encoding RecordEncoding => GameLoader.Cp1252;

    public static bool TryParseFormKey(string text, out Radicle.Interop.FormKey key) =>
        GameLoader.TryParseKey(text, out key);

    public static bool TryReadRecords(Action<RecordSource> read, Action<Exception>? onError = null)
    {
        var take = !IsRecordLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try
        {
            if (!GameLoader.HasLoadOrder) return false;
            read(GameLoader.Records);
            return true;
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            return false;
        }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    public static bool TryReadRecords<T>(Func<RecordSource, T> read, out T value, Action<Exception>? onError = null)
    {
        value = default!;
        var take = !IsRecordLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try
        {
            if (!GameLoader.HasLoadOrder) return false;
            value = read(GameLoader.Records);
            return true;
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            return false;
        }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    public static bool TryReadActiveRecords<T>(Func<RecordSource, T> read, out T value, Action<Exception>? onError = null)
    {
        value = default!;
        var take = !IsRecordLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try
        {
            if (GameLoader.ActiveRecords is not { } records || !LoadSession.IsCurrent(records.Environment)) return false;
            value = read(records);
            return true;
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            return false;
        }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    public static ITerminalRecords CreateTerminalRecords(RadicleLockFacts? lockFacts) =>
        new RadicleTerminalRecords(GameLoader.Records, lockFacts);

    public static IBodyPartSource CreateBodyPartSource() =>
        new LockedBodyParts(new RadicleBodyPartSource(GameLoader.Records));

    public static CharGenCatalog LoadCharGenCatalog()
    {
        CharGenCatalog.TypedFaceGenProvider ??= CharGenCatalog.FromTypedFaceGen;
        return TryReadRecords(records => CharGenCatalog.FromRadicle(records.Environment, records.Strings), out var catalog,
            ex => GD.PushWarning($"PlayHost.LoadCharGenCatalog record read failed: {ex.Message}"))
            ? catalog
            : CharGenCatalog.Empty;
    }

    public static string? ReadDataText(string relativePath, out Exception? archiveError)
    {
        archiveError = null;
        var localPath = relativePath.Replace('/', Path.DirectorySeparatorChar);
        string? path = GameLoader.DataRoots.Select(root => Path.Combine(root, localPath)).FirstOrDefault(File.Exists);
        if (path is not null)
            return File.ReadAllText(path);
        try
        {
            if (GameLoader.RadicleArchives.Read(relativePath) is { } bytes)
                return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            archiveError = ex;
        }
        return null;
    }

    private sealed class LockedBodyParts(IBodyPartSource inner) : IBodyPartSource
    {
        public IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey)
        {
            var take = !IsRecordLockHeld;
            if (take) GameLoader.EnvLifetime.EnterReadLock();
            try { return inner.Parts(actorBaseKey); }
            finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
        }
    }
}
