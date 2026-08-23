using DivaModManager.Common.Config;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

#nullable enable

namespace DivaModManager.Features.Song
{
    public static class SongBackupOperations
    {
        public const string AutomaticBaseline = "AutomaticBaseline";
    }

    public sealed class SongBackupManifest
    {
        public string OperationId { get; init; } = string.Empty;
        public string Operation { get; init; } = string.Empty;
        public DateTimeOffset TimestampUtc { get; init; }
        public uint PvId { get; init; }
        public string ModName { get; init; } = string.Empty;
        public string ModDirectoryPath { get; init; } = string.Empty;
        public string GameDirectoryPath { get; init; } = string.Empty;
        public string OriginalFilePath { get; init; } = string.Empty;
        public string DatabaseRelativePath { get; init; } = string.Empty;
        public SongDatabaseKind DatabaseKind { get; init; }
        public string SnapshotFileName { get; init; } = string.Empty;
        public string OriginalSha256 { get; init; } = string.Empty;
        public string ResultSha256 { get; init; } = string.Empty;
        public long OriginalLength { get; init; }
        public string EncodingName { get; init; } = string.Empty;
        public bool HasByteOrderMark { get; init; }
        public int ChangedLineCount { get; init; }
        public IReadOnlyList<SongBackupSongState> ResultSongStates { get; init; } = Array.Empty<SongBackupSongState>();
    }

    public sealed class SongBackupSongState
    {
        public uint PvId { get; init; }
        public bool Enabled { get; init; }
    }

    public sealed class SongAutomaticBackupResult
    {
        public int CreatedCount { get; init; }
        public int ExistingCount { get; init; }
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    public sealed class SongBackupRecord
    {
        public SongBackupManifest Manifest { get; init; } = new();
        public string ManifestPath { get; init; } = string.Empty;
        public string SnapshotPath { get; init; } = string.Empty;
    }

    public sealed class SongBackupService
    {
        private static readonly object BackupLock = new();
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
        };

        public static string BackupRoot => Path.Combine(ConfigStorage.DirectoryPath, "backup", "Songs");
        private static string LegacyBackupRoot => Path.Combine(ConfigStorage.DirectoryPath, "SongBackups");

        public SongAutomaticBackupResult EnsureAutomaticBackups(IEnumerable<EffectiveSongMod> mods)
        {
            var createdCount = 0;
            var existingCount = 0;
            var warnings = new List<string>();

            foreach (var database in mods.SelectMany(EffectiveModLoadOrder.EnumerateSongDatabases))
            {
                try
                {
                    if (EnsureAutomaticBackup(database))
                        createdCount++;
                    else
                        existingCount++;
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or InvalidDataException
                    or ArgumentException
                    or NotSupportedException)
                {
                    warnings.Add($"Could not create the automatic Songs backup for '{database.FilePath}': {exception.Message}");
                }
            }

            return new SongAutomaticBackupResult
            {
                CreatedCount = createdCount,
                ExistingCount = existingCount,
                Warnings = warnings,
            };
        }

        public bool HasInvasiveEditHistory(string modsDirectory)
        {
            EnsureBackupRootAndMigrateLegacy();
            var fullModsDirectory = Path.GetFullPath(modsDirectory);
            var roots = new[] { BackupRoot, LegacyBackupRoot }
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                IEnumerable<string> manifestPaths;
                try
                {
                    manifestPaths = Directory.EnumerateFiles(root, "manifest.json", SearchOption.AllDirectories).ToList();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var manifestPath in manifestPaths)
                {
                    if (!TryReadRecord(manifestPath, out var record)
                        || record.Manifest.Operation.Equals(SongBackupOperations.AutomaticBaseline, StringComparison.Ordinal))
                        continue;
                    if (IsPathInside(fullModsDirectory, record.Manifest.OriginalFilePath))
                        return true;
                }
            }

            return false;
        }

        private bool EnsureAutomaticBackup(SongDatabaseFile database)
        {
            var originalBytes = File.ReadAllBytes(database.FilePath);
            var document = PvDbDocument.Load(database.FilePath);
            var originalSha256 = CalculateSha256(originalBytes);
            if (!document.Sha256.Equals(originalSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The database SHA-256 did not match the decoded document.");

            var gameDirectory = GetGameDirectory(database.Mod.DirectoryPath);
            var backupDirectory = Path.Combine(
                GetDatabaseBackupRoot(gameDirectory, database.Mod.Name, database.Mod.DirectoryPath, database.FilePath),
                "baseline",
                originalSha256);
            var snapshotFileName = $"{Path.GetFileName(database.FilePath)}.original";
            var snapshotPath = Path.Combine(backupDirectory, snapshotFileName);
            var manifestPath = Path.Combine(backupDirectory, "manifest.json");

            lock (BackupLock)
            {
                EnsureBackupRootAndMigrateLegacy();
                if (TryReadRecord(manifestPath, out var existing)
                    && File.Exists(existing.SnapshotPath)
                    && existing.Manifest.Operation.Equals(SongBackupOperations.AutomaticBaseline, StringComparison.Ordinal)
                    && existing.Manifest.OriginalSha256.Equals(originalSha256, StringComparison.OrdinalIgnoreCase)
                    && CalculateSha256(File.ReadAllBytes(existing.SnapshotPath)).Equals(originalSha256, StringComparison.OrdinalIgnoreCase))
                    return false;

                Directory.CreateDirectory(backupDirectory);
                File.WriteAllBytes(snapshotPath, originalBytes);
                var manifest = CreateManifest(
                    database.Mod.Name,
                    database.Mod.DirectoryPath,
                    gameDirectory,
                    database.FilePath,
                    database.RelativePath,
                    database.Kind,
                    document,
                    originalBytes,
                    originalBytes,
                    SongBackupOperations.AutomaticBaseline,
                    $"baseline-{originalSha256[..16]}",
                    0,
                    snapshotFileName,
                    DateTimeOffset.UtcNow);
                File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions), new UTF8Encoding(false));
                return true;
            }
        }

        public SongBackupRecord CreateBackup(
            SongContribution contribution,
            PvDbDocument originalDocument,
            byte[] originalBytes,
            byte[] resultBytes,
            string operation,
            string operationId,
            int changedLineCount,
            IReadOnlyDictionary<uint, bool>? resultSongStates = null)
        {
            var timestamp = DateTimeOffset.UtcNow;
            var gameDirectory = GetGameDirectory(contribution.ModDirectoryPath);
            var backupDirectory = Path.Combine(
                GetDatabaseBackupRoot(
                    gameDirectory,
                    contribution.ModName,
                    contribution.ModDirectoryPath,
                    contribution.DatabasePath),
                "history",
                $"{timestamp:yyyyMMdd-HHmmssfff}-{operationId}");
            lock (BackupLock)
            {
                EnsureBackupRootAndMigrateLegacy();
                Directory.CreateDirectory(backupDirectory);
            }

            var snapshotFileName = $"{Path.GetFileName(contribution.DatabasePath)}.original";
            var snapshotPath = Path.Combine(backupDirectory, snapshotFileName);
            var manifestPath = Path.Combine(backupDirectory, "manifest.json");
            File.WriteAllBytes(snapshotPath, originalBytes);

            var manifest = CreateManifest(
                contribution.ModName,
                contribution.ModDirectoryPath,
                gameDirectory,
                contribution.DatabasePath,
                contribution.DatabaseRelativePath,
                contribution.DatabaseKind,
                originalDocument,
                originalBytes,
                resultBytes,
                operation,
                operationId,
                changedLineCount,
                snapshotFileName,
                timestamp,
                contribution.PvId,
                resultSongStates);
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions), new UTF8Encoding(false));

            return new SongBackupRecord
            {
                Manifest = manifest,
                ManifestPath = manifestPath,
                SnapshotPath = snapshotPath,
            };
        }

        public IReadOnlyList<SongBackupRecord> FindBackups(string databasePath)
        {
            var fullDatabasePath = Path.GetFullPath(databasePath);
            var indexed = FindBackupsForDatabases(new[] { fullDatabasePath });
            return indexed.TryGetValue(fullDatabasePath, out var backups)
                ? backups
                : Array.Empty<SongBackupRecord>();
        }

        public IReadOnlyDictionary<string, IReadOnlyList<SongBackupRecord>> FindBackupsForDatabases(
            IEnumerable<string> databasePaths)
        {
            EnsureBackupRootAndMigrateLegacy();
            var requestedPaths = databasePaths
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = requestedPaths.ToDictionary(
                path => path,
                _ => new List<SongBackupRecord>(),
                StringComparer.OrdinalIgnoreCase);
            if (requestedPaths.Count == 0)
                return result.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<SongBackupRecord>)pair.Value);

            var roots = new[] { BackupRoot, LegacyBackupRoot }
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (roots.Count == 0)
                return result.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<SongBackupRecord>)pair.Value);

            IEnumerable<string> manifests;
            try
            {
                manifests = roots.SelectMany(root => Directory.EnumerateFiles(root, "manifest.json", SearchOption.AllDirectories)).ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return result.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<SongBackupRecord>)pair.Value);
            }

            foreach (var manifestPath in manifests)
            {
                try
                {
                    if (!TryReadRecord(manifestPath, out var record))
                        continue;
                    var manifest = record.Manifest;
                    if (manifest == null)
                        continue;
                    var originalFilePath = Path.GetFullPath(manifest.OriginalFilePath);
                    if (requestedPaths.Contains(originalFilePath))
                        result[originalFilePath].Add(record);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or JsonException
                    or ArgumentException)
                {
                    // A damaged backup entry must not prevent other valid backups from being restored.
                }
            }

            return result.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<SongBackupRecord>)pair.Value
                    .OrderByDescending(backup => backup.Manifest.TimestampUtc)
                    .ToList(),
                StringComparer.OrdinalIgnoreCase);
        }

        public static string CalculateSha256(byte[] bytes)
        {
            return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }

        private static SongBackupManifest CreateManifest(
            string modName,
            string modDirectoryPath,
            string gameDirectoryPath,
            string databasePath,
            string databaseRelativePath,
            SongDatabaseKind databaseKind,
            PvDbDocument originalDocument,
            byte[] originalBytes,
            byte[] resultBytes,
            string operation,
            string operationId,
            int changedLineCount,
            string snapshotFileName,
            DateTimeOffset timestamp,
            uint pvId = 0,
            IReadOnlyDictionary<uint, bool>? resultSongStates = null)
        {
            return new SongBackupManifest
            {
                OperationId = operationId,
                Operation = operation,
                TimestampUtc = timestamp,
                PvId = pvId,
                ModName = modName,
                ModDirectoryPath = Path.GetFullPath(modDirectoryPath),
                GameDirectoryPath = Path.GetFullPath(gameDirectoryPath),
                OriginalFilePath = Path.GetFullPath(databasePath),
                DatabaseRelativePath = databaseRelativePath,
                DatabaseKind = databaseKind,
                SnapshotFileName = snapshotFileName,
                OriginalSha256 = originalDocument.Sha256,
                ResultSha256 = CalculateSha256(resultBytes),
                OriginalLength = originalBytes.LongLength,
                EncodingName = originalDocument.Encoding.WebName,
                HasByteOrderMark = originalDocument.HasByteOrderMark,
                ChangedLineCount = changedLineCount,
                ResultSongStates = resultSongStates == null
                    ? Array.Empty<SongBackupSongState>()
                    : resultSongStates
                        .OrderBy(state => state.Key)
                        .Select(state => new SongBackupSongState
                        {
                            PvId = state.Key,
                            Enabled = state.Value,
                        })
                        .ToList(),
            };
        }

        private static bool TryReadRecord(string manifestPath, out SongBackupRecord record)
        {
            record = new SongBackupRecord();
            try
            {
                var manifest = JsonSerializer.Deserialize<SongBackupManifest>(File.ReadAllText(manifestPath));
                if (manifest == null)
                    return false;

                var manifestDirectory = Path.GetDirectoryName(manifestPath) ?? string.Empty;
                var snapshotPath = Path.GetFullPath(Path.Combine(manifestDirectory, manifest.SnapshotFileName));
                var relativeSnapshotPath = Path.GetRelativePath(manifestDirectory, snapshotPath);
                if (Path.IsPathRooted(relativeSnapshotPath)
                    || relativeSnapshotPath.Equals("..", StringComparison.Ordinal)
                    || relativeSnapshotPath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || !File.Exists(snapshotPath))
                    return false;

                record = new SongBackupRecord
                {
                    Manifest = manifest,
                    ManifestPath = manifestPath,
                    SnapshotPath = snapshotPath,
                };
                return true;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or JsonException
                or ArgumentException)
            {
                return false;
            }
        }

        private static string GetDatabaseBackupRoot(
            string gameDirectory,
            string modName,
            string modDirectory,
            string databasePath)
        {
            var safeModName = GetSafePathSegment(modName);
            var safeDatabaseName = GetSafePathSegment(Path.GetFileName(databasePath));
            return Path.Combine(
                BackupRoot,
                $"game-{GetPathHash(gameDirectory)}",
                $"{safeModName}-{GetPathHash(modDirectory)}",
                $"{safeDatabaseName}-{GetPathHash(databasePath)}");
        }

        private static string GetGameDirectory(string modDirectory)
        {
            return Directory.GetParent(Directory.GetParent(modDirectory)?.FullName ?? string.Empty)?.FullName
                ?? Directory.GetParent(modDirectory)?.FullName
                ?? modDirectory;
        }

        private static string GetSafePathSegment(string value)
        {
            var invalid = Path.GetInvalidFileNameChars().ToHashSet();
            var safe = new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray()).Trim();
            return string.IsNullOrWhiteSpace(safe) ? "unknown" : safe;
        }

        private static void EnsureBackupRootAndMigrateLegacy()
        {
            lock (BackupLock)
            {
                Directory.CreateDirectory(BackupRoot);
                if (!Directory.Exists(LegacyBackupRoot))
                    return;

                var legacyDestination = Path.Combine(BackupRoot, "legacy-import");
                if (!Directory.Exists(legacyDestination))
                {
                    Directory.Move(LegacyBackupRoot, legacyDestination);
                    return;
                }

                foreach (var directory in Directory.EnumerateDirectories(LegacyBackupRoot))
                {
                    var destination = Path.Combine(legacyDestination, Path.GetFileName(directory));
                    if (Directory.Exists(destination))
                        destination = $"{destination}-{Guid.NewGuid():N}";
                    Directory.Move(directory, destination);
                }

                foreach (var file in Directory.EnumerateFiles(LegacyBackupRoot))
                {
                    var destination = Path.Combine(legacyDestination, Path.GetFileName(file));
                    if (File.Exists(destination))
                        destination = $"{destination}-{Guid.NewGuid():N}";
                    File.Move(file, destination);
                }

                if (!Directory.EnumerateFileSystemEntries(LegacyBackupRoot).Any())
                    Directory.Delete(LegacyBackupRoot);
            }
        }

        private static string GetPathHash(string path)
        {
            var normalizedPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath));
            return Convert.ToHexString(hash).ToLowerInvariant()[..16];
        }

        private static bool IsPathInside(string rootPath, string candidatePath)
        {
            try
            {
                var relative = Path.GetRelativePath(Path.GetFullPath(rootPath), Path.GetFullPath(candidatePath));
                return !Path.IsPathRooted(relative)
                    && !relative.Equals("..", StringComparison.Ordinal)
                    && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }
    }
}
