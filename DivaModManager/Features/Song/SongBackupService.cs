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
    public sealed class SongBackupManifest
    {
        public string OperationId { get; init; } = string.Empty;
        public string Operation { get; init; } = string.Empty;
        public DateTimeOffset TimestampUtc { get; init; }
        public uint PvId { get; init; }
        public string ModName { get; init; } = string.Empty;
        public string OriginalFilePath { get; init; } = string.Empty;
        public string DatabaseRelativePath { get; init; } = string.Empty;
        public string SnapshotFileName { get; init; } = string.Empty;
        public string OriginalSha256 { get; init; } = string.Empty;
        public string ResultSha256 { get; init; } = string.Empty;
        public long OriginalLength { get; init; }
        public string EncodingName { get; init; } = string.Empty;
        public bool HasByteOrderMark { get; init; }
        public int ChangedLineCount { get; init; }
    }

    public sealed class SongBackupRecord
    {
        public SongBackupManifest Manifest { get; init; } = new();
        public string ManifestPath { get; init; } = string.Empty;
        public string SnapshotPath { get; init; } = string.Empty;
    }

    public sealed class SongBackupService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
        };

        public static string BackupRoot => Path.Combine(ConfigStorage.DirectoryPath, "SongBackups");

        public SongBackupRecord CreateBackup(
            SongContribution contribution,
            PvDbDocument originalDocument,
            byte[] originalBytes,
            byte[] resultBytes,
            string operation,
            string operationId,
            int changedLineCount)
        {
            var timestamp = DateTimeOffset.UtcNow;
            var gameDirectory = Directory.GetParent(Directory.GetParent(contribution.ModDirectoryPath)?.FullName ?? string.Empty)?.FullName
                ?? Directory.GetParent(contribution.ModDirectoryPath)?.FullName
                ?? contribution.ModDirectoryPath;
            var backupDirectory = Path.Combine(
                BackupRoot,
                GetPathHash(gameDirectory),
                GetPathHash(contribution.ModDirectoryPath),
                $"{timestamp:yyyyMMdd-HHmmssfff}-{operationId}");
            Directory.CreateDirectory(backupDirectory);

            const string snapshotFileName = "mod_pv_db.original";
            var snapshotPath = Path.Combine(backupDirectory, snapshotFileName);
            var manifestPath = Path.Combine(backupDirectory, "manifest.json");
            File.WriteAllBytes(snapshotPath, originalBytes);

            var manifest = new SongBackupManifest
            {
                OperationId = operationId,
                Operation = operation,
                TimestampUtc = timestamp,
                PvId = contribution.PvId,
                ModName = contribution.ModName,
                OriginalFilePath = Path.GetFullPath(contribution.DatabasePath),
                DatabaseRelativePath = contribution.DatabaseRelativePath,
                SnapshotFileName = snapshotFileName,
                OriginalSha256 = originalDocument.Sha256,
                ResultSha256 = CalculateSha256(resultBytes),
                OriginalLength = originalBytes.LongLength,
                EncodingName = originalDocument.Encoding.WebName,
                HasByteOrderMark = originalDocument.HasByteOrderMark,
                ChangedLineCount = changedLineCount,
            };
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
            if (!Directory.Exists(BackupRoot))
                return Array.Empty<SongBackupRecord>();

            var fullDatabasePath = Path.GetFullPath(databasePath);
            var backups = new List<SongBackupRecord>();
            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(BackupRoot, "manifest.json", SearchOption.AllDirectories).ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<SongBackupRecord>();
            }

            foreach (var manifestPath in manifests)
            {
                try
                {
                    var manifest = JsonSerializer.Deserialize<SongBackupManifest>(File.ReadAllText(manifestPath));
                    if (manifest == null
                        || !Path.GetFullPath(manifest.OriginalFilePath).Equals(fullDatabasePath, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var manifestDirectory = Path.GetDirectoryName(manifestPath) ?? string.Empty;
                    var snapshotPath = Path.GetFullPath(Path.Combine(manifestDirectory, manifest.SnapshotFileName));
                    var relativeSnapshotPath = Path.GetRelativePath(manifestDirectory, snapshotPath);
                    if (Path.IsPathRooted(relativeSnapshotPath)
                        || relativeSnapshotPath.Equals("..", StringComparison.Ordinal)
                        || relativeSnapshotPath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        || !File.Exists(snapshotPath))
                        continue;

                    backups.Add(new SongBackupRecord
                    {
                        Manifest = manifest,
                        ManifestPath = manifestPath,
                        SnapshotPath = snapshotPath,
                    });
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or JsonException
                    or ArgumentException)
                {
                    // A damaged backup entry must not prevent other valid backups from being restored.
                }
            }

            return backups
                .OrderByDescending(backup => backup.Manifest.TimestampUtc)
                .ToList();
        }

        public static string CalculateSha256(byte[] bytes)
        {
            return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }

        private static string GetPathHash(string path)
        {
            var normalizedPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath));
            return Convert.ToHexString(hash).ToLowerInvariant()[..16];
        }
    }
}
