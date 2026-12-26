using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Session;

public static class CoOpPersistenceCodec
{
    public const string WorldFileName = "world.gesave";
    public const string PlayersDirectoryName = "players";
    public const string PlayerFileExtension = ".geplayer";
    public const string WorldMetadataSection = "mp.world.meta.json";
    public const string PlayerMetadataSection = "mp.player.meta.json";
    public const int MetadataVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly IReadOnlyDictionary<string, byte[]> EmptySections = new Dictionary<string, byte[]>(0);

    private sealed record WorldMetaRecord(
        int Version,
        long SavedAtUtcTicks,
        QuestSyncMode QuestSyncMode,
        VatsMode VatsMode,
        PvpMode PvpMode,
        bool AllowGuestsAdvanceMainQuest = true,
        bool SyncQuestProgressToGuests = true);

    private sealed record Vector3Dto(double X, double Y, double Z)
    {
        public static Vector3Dto From(EngineVector3 v) => new(v.X, v.Y, v.Z);

        public EngineVector3 ToEngine() => new(X, Y, Z);
    }

    private sealed record TransformDto(Vector3Dto Origin, Vector3Dto BasisX, Vector3Dto BasisY, Vector3Dto BasisZ)
    {
        public static TransformDto From(EngineTransform t) =>
            new(Vector3Dto.From(t.Origin), Vector3Dto.From(t.BasisX), Vector3Dto.From(t.BasisY), Vector3Dto.From(t.BasisZ));

        public EngineTransform ToEngine() =>
            new(Origin.ToEngine(), BasisX.ToEngine(), BasisY.ToEngine(), BasisZ.ToEngine());
    }

    private sealed record PlayerMetaRecord(
        int Version,
        long SavedAtUtcTicks,
        string AccountId,
        string DisplayName,
        string LastCellKey,
        TransformDto LastTransform);

    public static string SanitizeAccountId(string? accountId)
    {
        var raw = (accountId ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return "player";
        }

        if (CrossPlayAccountId.TryParse(raw, out var crossPlayId) && crossPlayId.IsValid)
        {
            return crossPlayId.ToSafeFileName();
        }

        var builder = new StringBuilder(Math.Min(raw.Length, 48));
        var modified = false;
        for (var i = 0; i < raw.Length && builder.Length < 48; i++)
        {
            var c = raw[i];
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            {
                builder.Append(c);
            }
            else if (c == '.' && builder.Length > 0 && builder[^1] != '.')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('_');
                modified = true;
            }
        }

        if (raw.Length > 48)
        {
            modified = true;
        }

        var stem = builder.ToString().Trim('.');
        if (stem.Length == 0 || stem is "." or "..")
        {
            stem = "player";
            modified = true;
        }

        if (!modified)
        {
            return stem;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        var suffix = Convert.ToHexString(hash, 0, 6);
        return string.Concat(stem, "_", suffix);
    }

    public static string WorldFilePath(string rootDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDir);
        return Path.Combine(Path.GetFullPath(rootDir), WorldFileName);
    }

    public static string PlayerFilePath(string rootDir, string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDir);
        return Path.Combine(Path.GetFullPath(rootDir), PlayersDirectoryName, SanitizeAccountId(accountId) + PlayerFileExtension);
    }

    public static bool SaveWorld(
        string rootDir,
        SessionWorldContext context,
        double nowSeconds,
        IReadOnlyDictionary<string, byte[]>? extraSections,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var sections = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            CopySections(ContainerStateSave.Sections(context.ContainerLedger, new PlayerItems(), nowSeconds), sections);
            CopySections(context.ActorFactions.Sections(), sections);
            CopySections(context.GlobalVariables.Sections(), sections);
            CopySections(context.CrimeLedger.Sections(), sections);
            CopySections(context.DroppedItemStates.Sections(), sections);

            if (extraSections is not null)
            {
                CopySections(extraSections, sections);
            }

            var meta = new WorldMetaRecord(
                MetadataVersion,
                DateTimeOffset.UtcNow.UtcTicks,
                context.QuestSyncMode,
                context.VatsMode,
                context.PvpMode,
                context.AllowGuestsAdvanceMainQuest,
                context.SyncQuestProgressToGuests);
            sections[WorldMetadataSection] = JsonSerializer.SerializeToUtf8Bytes(meta, JsonOptions);

            var payload = GeSaveContainer.Write(sections);
            error = WriteAtomic(WorldFilePath(rootDir), payload);
            return error is null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool LoadWorld(
        string rootDir,
        SessionWorldContext context,
        double nowSeconds,
        out IReadOnlyDictionary<string, byte[]> sections,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        string path;
        try
        {
            path = WorldFilePath(rootDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            sections = EmptySections;
            error = ex.Message;
            return false;
        }

        if (!File.Exists(path))
        {
            sections = EmptySections;
            error = "World save file not found.";
            return false;
        }

        var read = GeSaveContainer.ReadFile(path);
        if (read.Status != GeSaveStatus.Ok)
        {
            sections = EmptySections;
            error = string.IsNullOrEmpty(read.Message) ? read.Status.ToString() : read.Message;
            return false;
        }

        try
        {
            ContainerStateSave.Apply(read.Sections, context.ContainerLedger, new PlayerItems(), nowSeconds);
            context.ActorFactions.Apply(read.Sections);
            context.GlobalVariables.Apply(read.Sections);
            context.CrimeLedger.Apply(read.Sections);
            context.DroppedItemStates.Apply(read.Sections);

            if (read.Sections.TryGetValue(WorldMetadataSection, out var metaBytes))
            {
                var meta = JsonSerializer.Deserialize<WorldMetaRecord>(metaBytes, JsonOptions);
                if (meta is not null)
                {
                    context.QuestSyncMode = meta.QuestSyncMode;
                    context.VatsMode = meta.VatsMode;
                    context.PvpMode = meta.PvpMode;
                    context.AllowGuestsAdvanceMainQuest = meta.AllowGuestsAdvanceMainQuest;
                    context.SyncQuestProgressToGuests = meta.SyncQuestProgressToGuests;
                }
            }

            sections = read.Sections;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            sections = EmptySections;
            error = ex.Message;
            return false;
        }
    }

    public static bool SavePlayer(
        string rootDir,
        PlayerProfileState profile,
        double nowSeconds,
        IReadOnlyDictionary<string, byte[]>? extraSections,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            var accountKey = !string.IsNullOrWhiteSpace(profile.AccountId) ? profile.AccountId : profile.RefKey;
            var sections = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            CopySections(ContainerStateSave.Sections(new ContainerLedger(), profile.Items, nowSeconds), sections);
            CopySections(profile.Experience.Sections(), sections);
            CopySections(profile.Perks.Sections(), sections);
            CopySections(profile.Factions.Sections(), sections);
            CopySections(profile.Stats.Sections(), sections);
            CopySections(profile.Settlements.Sections(), sections);
            CopySections(profile.CoOpQuestProgress.Sections(), sections);
            CopySections(PlayerVitalsSave.Sections(profile.Vitals.Capture(), profile.Limbs), sections);

            if (extraSections is not null)
            {
                CopySections(extraSections, sections);
            }

            var meta = new PlayerMetaRecord(
                MetadataVersion,
                DateTimeOffset.UtcNow.UtcTicks,
                accountKey,
                profile.DisplayName,
                profile.LastCellKey,
                TransformDto.From(profile.LastTransform));
            sections[PlayerMetadataSection] = JsonSerializer.SerializeToUtf8Bytes(meta, JsonOptions);

            var payload = GeSaveContainer.Write(sections);
            error = WriteAtomic(PlayerFilePath(rootDir, accountKey), payload);
            return error is null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool LoadPlayer(
        string rootDir,
        string accountId,
        PlayerProfileState target,
        double nowSeconds,
        out IReadOnlyDictionary<string, byte[]> sections,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(target);
        string path;
        try
        {
            path = PlayerFilePath(rootDir, accountId);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            sections = EmptySections;
            error = ex.Message;
            return false;
        }

        if (!File.Exists(path))
        {
            sections = EmptySections;
            error = null;
            return false;
        }

        var read = GeSaveContainer.ReadFile(path);
        if (read.Status != GeSaveStatus.Ok)
        {
            sections = EmptySections;
            error = string.IsNullOrEmpty(read.Message) ? read.Status.ToString() : read.Message;
            return false;
        }

        try
        {
            ContainerStateSave.Apply(read.Sections, new ContainerLedger(), target.Items, nowSeconds);
            target.Experience.Apply(read.Sections);
            target.Perks.Apply(read.Sections);
            target.Factions.Apply(read.Sections);
            target.Stats.Apply(read.Sections);
            target.Settlements.Apply(read.Sections);
            target.CoOpQuestProgress.Apply(read.Sections);
            PlayerVitalsSave.Apply(PlayerVitalsSave.Read(read.Sections), target.Vitals, target.Limbs);

            if (read.Sections.TryGetValue(PlayerMetadataSection, out var metaBytes))
            {
                var meta = JsonSerializer.Deserialize<PlayerMetaRecord>(metaBytes, JsonOptions);
                if (meta is not null)
                {
                    if (!string.IsNullOrWhiteSpace(meta.AccountId))
                    {
                        target.AccountId = meta.AccountId;
                    }

                    if (!string.IsNullOrWhiteSpace(meta.DisplayName))
                    {
                        target.DisplayName = meta.DisplayName;
                    }

                    target.LastCellKey = meta.LastCellKey ?? string.Empty;
                    if (meta.LastTransform is not null)
                    {
                        target.LastTransform = meta.LastTransform.ToEngine();
                    }
                }
            }

            sections = read.Sections;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            sections = EmptySections;
            error = ex.Message;
            return false;
        }
    }

    public static bool SaveAll(
        string rootDir,
        SessionWorldContext context,
        double nowSeconds,
        IReadOnlyDictionary<string, byte[]>? extraWorldSections,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!SaveWorld(rootDir, context, nowSeconds, extraWorldSections, out error))
        {
            return false;
        }

        var players = context.AllPlayers();
        for (var i = 0; i < players.Count; i++)
        {
            if (!SavePlayer(rootDir, players[i], nowSeconds, null, out error))
            {
                return false;
            }
        }

        error = null;
        return true;
    }

    public static string? WriteAtomic(string targetPath, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var fullPath = Path.GetFullPath(targetPath);
        var directory = Path.GetDirectoryName(fullPath);
        var tempPath = string.Concat(fullPath, ".", Guid.NewGuid().ToString("N"), ".tmp");
        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }

            File.Move(tempPath, fullPath, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            var deleteError = TryDelete(tempPath);
            return deleteError is null ? ex.Message : string.Concat(ex.Message, " (cleanup failed: ", deleteError, ")");
        }
    }

    private static void CopySections(IReadOnlyDictionary<string, byte[]> source, IDictionary<string, byte[]> destination)
    {
        foreach (var (name, payload) in source)
        {
            destination[name] = payload;
        }
    }

    private static string? TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }
}
