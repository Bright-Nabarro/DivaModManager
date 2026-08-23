using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

#nullable enable

namespace DivaModManager.Features.Song
{
    public sealed class SongEditResult
    {
        public bool Changed { get; init; }
        public bool IsEnabled { get; init; }
        public int ChangedLineCount { get; init; }
        public string ResultSha256 { get; init; } = string.Empty;
        public SongBackupRecord? Backup { get; init; }
    }

    public sealed class SongBatchEditResult
    {
        public int DatabaseCount { get; init; }
        public int SongCount { get; init; }
        public int ChangedLineCount { get; init; }
    }

    public sealed class SongContributionState
    {
        public SongContribution Contribution { get; init; } = new();
        public bool Enabled { get; init; }
    }

    public sealed class SongEditService
    {
        private readonly SongBackupService backupService = new();

        public SongEditResult SetContributionEnabled(SongContribution contribution, bool enabled)
        {
            EnsureGameIsStopped();
            ValidateEditableTarget(contribution);

            var originalBytes = File.ReadAllBytes(contribution.DatabasePath);
            var document = PvDbDocument.Load(contribution.DatabasePath);
            EnsureExpectedVersion(contribution, document);
            var targetRecords = document.Records
                .Where(record => record.PvId == contribution.PvId)
                .ToList();
            var recoveryRecords = targetRecords.Count == 0 && enabled
                ? LoadRecoveryRecords(contribution)
                : Array.Empty<PvDbRecord>();
            if (targetRecords.Count == 0 && recoveryRecords.Count == 0)
                throw new InvalidOperationException($"PV ID {contribution.PvId} no longer exists in the selected database or a verified Manager backup.");

            var recordsToChange = targetRecords
                .Where(record => enabled ? record.IsManagerDisabled : !record.IsManagerDisabled)
                .ToList();
            if (recordsToChange.Count == 0 && recoveryRecords.Count == 0)
            {
                return new SongEditResult
                {
                    Changed = false,
                    IsEnabled = enabled,
                    ResultSha256 = document.Sha256,
                };
            }

            var operationId = Guid.NewGuid().ToString("N");
            var lineContents = document.Lines.Select(line => line.Content).ToList();
            var changedIndexes = new HashSet<int>();
            foreach (var record in recordsToChange)
            {
                var lineIndex = record.LineNumber - 1;
                lineContents[lineIndex] = enabled
                    ? record.ActiveContent
                    : $"{PvDbDocument.DisabledMarker}{operationId} {record.OriginalContent}";
                changedIndexes.Add(lineIndex);
            }

            EnsureOnlySelectedLinesChanged(document, lineContents, changedIndexes);
            var recoveryLines = recoveryRecords.Select(record => record.ActiveContent).ToList();
            var resultBytes = recoveryLines.Count > 0
                ? document.EncodeWithAppendedLines(lineContents, recoveryLines)
                : document.Encode(lineContents);
            var temporaryPath = CreateTemporaryPath(contribution.DatabasePath, operationId);
            SongBackupRecord? backup = null;
            try
            {
                File.WriteAllBytes(temporaryPath, resultBytes);
                ValidateEditedDocument(temporaryPath, contribution.PvId, enabled);
                backup = backupService.CreateBackup(
                    contribution,
                    document,
                    originalBytes,
                    resultBytes,
                    enabled ? "EnableSong" : "DisableSong",
                    operationId,
                    changedIndexes.Count + recoveryLines.Count,
                    new Dictionary<uint, bool> { [contribution.PvId] = enabled });
                ReplaceWithRollback(
                    temporaryPath,
                    contribution.DatabasePath,
                    originalBytes,
                    backup,
                    SongBackupService.CalculateSha256(resultBytes));
            }
            finally
            {
                TryDeleteTemporaryFile(temporaryPath);
            }

            return new SongEditResult
            {
                Changed = true,
                IsEnabled = enabled,
                ChangedLineCount = changedIndexes.Count + recoveryLines.Count,
                ResultSha256 = SongBackupService.CalculateSha256(resultBytes),
                Backup = backup,
            };
        }

        public SongEditResult RestoreLatestDatabaseBackup(SongContribution contribution)
        {
            EnsureGameIsStopped();
            ValidateEditableTarget(contribution);

            var currentBytes = File.ReadAllBytes(contribution.DatabasePath);
            var currentDocument = PvDbDocument.Load(contribution.DatabasePath);
            EnsureExpectedVersion(contribution, currentDocument);
            var backups = backupService.FindBackups(contribution.DatabasePath);
            if (backups.Count == 0)
                throw new InvalidOperationException("No DivaModManager song backup exists for this database.");

            SongBackupRecord? sourceBackup = null;
            byte[]? snapshotBytes = null;
            var hasCurrentStateSnapshot = false;
            foreach (var candidate in backups
                .OrderBy(backup => GetRestorePreference(backup, currentDocument.Sha256))
                .ThenByDescending(backup => backup.Manifest.TimestampUtc))
            {
                try
                {
                    var candidateBytes = ReadVerifiedSnapshot(candidate);
                    if (SongBackupService.CalculateSha256(candidateBytes).Equals(
                        currentDocument.Sha256,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        hasCurrentStateSnapshot = true;
                        continue;
                    }

                    snapshotBytes = candidateBytes;
                    sourceBackup = candidate;
                    break;
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or InvalidDataException
                    or DecoderFallbackException)
                {
                    // Continue to an older complete snapshot if one backup entry is damaged.
                }
            }

            if (sourceBackup == null || snapshotBytes == null)
            {
                if (hasCurrentStateSnapshot)
                {
                    return new SongEditResult
                    {
                        Changed = false,
                        ResultSha256 = currentDocument.Sha256,
                    };
                }
                throw new InvalidDataException("No complete DivaModManager snapshot for this database passed integrity validation.");
            }

            var snapshotSha256 = SongBackupService.CalculateSha256(snapshotBytes);

            var operationId = Guid.NewGuid().ToString("N");
            var temporaryPath = CreateTemporaryPath(contribution.DatabasePath, operationId);
            SongBackupRecord? restoreBackup = null;
            try
            {
                File.WriteAllBytes(temporaryPath, snapshotBytes);
                _ = PvDbDocument.Load(temporaryPath);
                restoreBackup = backupService.CreateBackup(
                    contribution,
                    currentDocument,
                    currentBytes,
                    snapshotBytes,
                    "RestoreDatabase",
                    operationId,
                    CountChangedLines(currentDocument, temporaryPath));
                ReplaceWithRollback(
                    temporaryPath,
                    contribution.DatabasePath,
                    currentBytes,
                    restoreBackup,
                    snapshotSha256);
            }
            finally
            {
                TryDeleteTemporaryFile(temporaryPath);
            }

            return new SongEditResult
            {
                Changed = true,
                ChangedLineCount = restoreBackup?.Manifest.ChangedLineCount ?? 0,
                ResultSha256 = snapshotSha256,
                Backup = restoreBackup,
            };
        }

        public SongBatchEditResult RestoreManagerDisabledSongs(
            IEnumerable<SongContribution> contributions,
            string operation)
        {
            EnsureGameIsStopped();
            var candidates = contributions
                .Where(contribution => contribution.IsEditable
                    && (contribution.IsDisabled || contribution.IsPartiallyDisabled))
                .GroupBy(contribution => contribution.DatabasePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (candidates.Count == 0)
                throw new InvalidOperationException("No Manager-disabled editable song sources were found in this scope.");

            var databaseCount = 0;
            var songCount = 0;
            var changedLineCount = 0;
            foreach (var databaseGroup in candidates)
            {
                var representative = databaseGroup.First();
                ValidateEditableTarget(representative);
                var originalBytes = File.ReadAllBytes(representative.DatabasePath);
                var document = PvDbDocument.Load(representative.DatabasePath);
                EnsureExpectedVersion(representative, document);
                var targetIds = databaseGroup.Select(contribution => contribution.PvId).ToHashSet();
                var contributionByPvId = databaseGroup
                    .GroupBy(contribution => contribution.PvId)
                    .ToDictionary(group => group.Key, group => group.First());
                var recordsToChange = document.Records
                    .Where(record => targetIds.Contains(record.PvId) && record.IsManagerDisabled)
                    .ToList();
                var currentIds = document.Records.Select(record => record.PvId).ToHashSet();
                var recoveryRecords = targetIds
                    .Where(pvId => !currentIds.Contains(pvId))
                    .SelectMany(pvId => LoadRecoveryRecords(contributionByPvId[pvId]))
                    .ToList();
                if (recordsToChange.Count == 0 && recoveryRecords.Count == 0)
                    continue;

                var operationId = Guid.NewGuid().ToString("N");
                var lineContents = document.Lines.Select(line => line.Content).ToList();
                var changedIndexes = new HashSet<int>();
                foreach (var record in recordsToChange)
                {
                    var lineIndex = record.LineNumber - 1;
                    lineContents[lineIndex] = record.ActiveContent;
                    changedIndexes.Add(lineIndex);
                }

                EnsureOnlySelectedLinesChanged(document, lineContents, changedIndexes);
                var recoveryLines = recoveryRecords.Select(record => record.ActiveContent).ToList();
                var resultBytes = recoveryLines.Count > 0
                    ? document.EncodeWithAppendedLines(lineContents, recoveryLines)
                    : document.Encode(lineContents);
                var temporaryPath = CreateTemporaryPath(representative.DatabasePath, operationId);
                try
                {
                    File.WriteAllBytes(temporaryPath, resultBytes);
                    ValidateEnabledIds(temporaryPath, targetIds);
                    var backup = backupService.CreateBackup(
                        representative,
                        document,
                        originalBytes,
                        resultBytes,
                        operation,
                        operationId,
                        changedIndexes.Count + recoveryLines.Count,
                        targetIds.ToDictionary(pvId => pvId, _ => true));
                    ReplaceWithRollback(
                        temporaryPath,
                        representative.DatabasePath,
                        originalBytes,
                        backup,
                        SongBackupService.CalculateSha256(resultBytes));
                }
                finally
                {
                    TryDeleteTemporaryFile(temporaryPath);
                }

                databaseCount++;
                songCount += targetIds.Count;
                changedLineCount += changedIndexes.Count + recoveryLines.Count;
            }

            return new SongBatchEditResult
            {
                DatabaseCount = databaseCount,
                SongCount = songCount,
                ChangedLineCount = changedLineCount,
            };
        }

        public SongBatchEditResult ApplyContributionStates(
            IEnumerable<SongContributionState> states,
            string operation)
        {
            EnsureGameIsStopped();
            var requestedStates = states.ToList();
            if (requestedStates.Any(state => state.Contribution.IsPartiallyDisabled))
                throw new InvalidOperationException("Partially disabled song sources cannot be changed by a loadout.");
            if (requestedStates.Any(state => !state.Contribution.IsEditable))
                throw new InvalidOperationException("A Songs loadout can only change mod_pv_db.txt sources.");

            var changedStates = requestedStates
                .Where(state => state.Enabled == state.Contribution.IsDisabled)
                .ToList();
            if (changedStates.Count == 0)
                return new SongBatchEditResult();

            var prepared = new List<PreparedDatabaseEdit>();
            try
            {
                foreach (var databaseGroup in changedStates.GroupBy(
                    state => state.Contribution.DatabasePath,
                    StringComparer.OrdinalIgnoreCase))
                {
                    var representative = databaseGroup.First().Contribution;
                    ValidateEditableTarget(representative);
                    var originalBytes = File.ReadAllBytes(representative.DatabasePath);
                    var document = PvDbDocument.Load(representative.DatabasePath);
                    EnsureExpectedVersion(representative, document);
                    if (databaseGroup.Any(state => !state.Contribution.DatabaseSha256.Equals(document.Sha256, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("The Songs loadout references inconsistent versions of one database.");

                    var stateByPvId = databaseGroup.ToDictionary(state => state.Contribution.PvId);
                    var desiredByPvId = stateByPvId.ToDictionary(pair => pair.Key, pair => pair.Value.Enabled);
                    var targetRecords = document.Records.Where(record => desiredByPvId.ContainsKey(record.PvId)).ToList();
                    var currentTargetIds = targetRecords.Select(record => record.PvId).ToHashSet();
                    var recoveryRecords = new List<PvDbRecord>();
                    foreach (var desired in desiredByPvId.Where(desired => !currentTargetIds.Contains(desired.Key)))
                    {
                        var state = stateByPvId[desired.Key];
                        if (!desired.Value || !state.Contribution.IsRecoveredFromBackup)
                            throw new InvalidOperationException("A song referenced by the requested state no longer exists in its database or a verified Manager backup.");
                        recoveryRecords.AddRange(LoadRecoveryRecords(state.Contribution));
                    }

                    var lineContents = document.Lines.Select(line => line.Content).ToList();
                    var changedIndexes = new HashSet<int>();
                    var operationId = Guid.NewGuid().ToString("N");
                    foreach (var record in targetRecords)
                    {
                        var shouldEnable = desiredByPvId[record.PvId];
                        if (shouldEnable && record.IsManagerDisabled)
                        {
                            lineContents[record.LineNumber - 1] = record.ActiveContent;
                            changedIndexes.Add(record.LineNumber - 1);
                        }
                        else if (!shouldEnable && !record.IsManagerDisabled)
                        {
                            lineContents[record.LineNumber - 1] = $"{PvDbDocument.DisabledMarker}{operationId} {record.OriginalContent}";
                            changedIndexes.Add(record.LineNumber - 1);
                        }
                    }

                    EnsureOnlySelectedLinesChanged(document, lineContents, changedIndexes);
                    var recoveryLines = recoveryRecords.Select(record => record.ActiveContent).ToList();
                    var resultBytes = recoveryLines.Count > 0
                        ? document.EncodeWithAppendedLines(lineContents, recoveryLines)
                        : document.Encode(lineContents);
                    var temporaryPath = CreateTemporaryPath(representative.DatabasePath, operationId);
                    File.WriteAllBytes(temporaryPath, resultBytes);
                    try
                    {
                        ValidateDesiredStates(temporaryPath, desiredByPvId);
                        var backup = backupService.CreateBackup(
                            representative,
                            document,
                            originalBytes,
                            resultBytes,
                            operation,
                            operationId,
                            changedIndexes.Count + recoveryLines.Count,
                            desiredByPvId);
                        prepared.Add(new PreparedDatabaseEdit
                        {
                            TargetPath = representative.DatabasePath,
                            TemporaryPath = temporaryPath,
                            OriginalBytes = originalBytes,
                            ResultSha256 = SongBackupService.CalculateSha256(resultBytes),
                            Backup = backup,
                            SongCount = desiredByPvId.Count,
                            ChangedLineCount = changedIndexes.Count + recoveryLines.Count,
                        });
                    }
                    catch
                    {
                        TryDeleteTemporaryFile(temporaryPath);
                        throw;
                    }
                }

                var replaced = new List<PreparedDatabaseEdit>();
                try
                {
                    foreach (var edit in prepared)
                    {
                        ReplaceWithRollback(
                            edit.TemporaryPath,
                            edit.TargetPath,
                            edit.OriginalBytes,
                            edit.Backup,
                            edit.ResultSha256);
                        replaced.Add(edit);
                    }
                }
                catch (Exception writeException)
                {
                    var rollbackErrors = new List<Exception>();
                    foreach (var edit in replaced.AsEnumerable().Reverse())
                    {
                        try
                        {
                            File.WriteAllBytes(edit.TargetPath, edit.OriginalBytes);
                        }
                        catch (Exception rollbackException)
                        {
                            rollbackErrors.Add(rollbackException);
                        }
                    }

                    if (rollbackErrors.Count > 0)
                        throw new AggregateException("Loading the Songs loadout failed and at least one database could not be rolled back. Use the generated backup snapshots.", new[] { writeException }.Concat(rollbackErrors));
                    throw new IOException("Loading the Songs loadout failed; all already changed databases were rolled back.", writeException);
                }

                return new SongBatchEditResult
                {
                    DatabaseCount = prepared.Count,
                    SongCount = prepared.Sum(edit => edit.SongCount),
                    ChangedLineCount = prepared.Sum(edit => edit.ChangedLineCount),
                };
            }
            finally
            {
                foreach (var edit in prepared)
                    TryDeleteTemporaryFile(edit.TemporaryPath);
            }
        }

        private static int GetRestorePreference(SongBackupRecord backup, string currentSha256)
        {
            if (!string.Equals(backup.Manifest.Operation, SongBackupOperations.AutomaticBaseline, StringComparison.Ordinal)
                && string.Equals(backup.Manifest.ResultSha256, currentSha256, StringComparison.OrdinalIgnoreCase))
                return 0;
            return string.Equals(backup.Manifest.Operation, SongBackupOperations.AutomaticBaseline, StringComparison.Ordinal)
                ? 2
                : 1;
        }

        private static byte[] ReadVerifiedSnapshot(SongBackupRecord backup)
        {
            var snapshotBytes = File.ReadAllBytes(backup.SnapshotPath);
            var snapshotSha256 = SongBackupService.CalculateSha256(snapshotBytes);
            if (!snapshotSha256.Equals(backup.Manifest.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The selected song backup snapshot failed its SHA-256 check.");

            var snapshotDocument = PvDbDocument.Load(backup.SnapshotPath);
            if (!snapshotDocument.Sha256.Equals(backup.Manifest.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The selected song backup document failed its SHA-256 check.");
            return snapshotBytes;
        }

        private static IReadOnlyList<PvDbRecord> LoadRecoveryRecords(SongContribution contribution)
        {
            if (!contribution.IsRecoveredFromBackup
                || string.IsNullOrWhiteSpace(contribution.RecoverySnapshotPath)
                || string.IsNullOrWhiteSpace(contribution.RecoverySnapshotSha256))
                throw new InvalidOperationException($"PV ID {contribution.PvId} has no verified Manager recovery source.");

            var snapshotBytes = File.ReadAllBytes(contribution.RecoverySnapshotPath);
            var snapshotSha256 = SongBackupService.CalculateSha256(snapshotBytes);
            if (!snapshotSha256.Equals(contribution.RecoverySnapshotSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The recovery snapshot for PV ID {contribution.PvId} failed its SHA-256 check.");

            var snapshot = PvDbDocument.Load(contribution.RecoverySnapshotPath);
            var records = snapshot.Records
                .Where(record => record.PvId == contribution.PvId)
                .OrderBy(record => record.LineNumber)
                .ToList();
            if (records.Count == 0)
                throw new InvalidDataException($"PV ID {contribution.PvId} is missing from its recovery snapshot.");
            return records;
        }

        private static void EnsureGameIsStopped()
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName("DivaMegaMix");
            }
            catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
            {
                throw new InvalidOperationException("The game process state could not be checked, so the song database was not modified.", exception);
            }

            try
            {
                if (processes.Length > 0)
                    throw new InvalidOperationException("Close Hatsune Miku: Project DIVA Mega Mix+ before changing song availability.");
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
        }

        private static void ValidateEditableTarget(SongContribution contribution)
        {
            if (!contribution.IsEditable
                || !Path.GetFileName(contribution.DatabasePath).Equals("mod_pv_db.txt", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Only mod_pv_db.txt song sources can be edited in the first Songs version.");
            }
            if (!File.Exists(contribution.DatabasePath))
                throw new FileNotFoundException("The selected song database no longer exists.", contribution.DatabasePath);

            EnsurePathInside(contribution.ModDirectoryPath, contribution.IncludeRoot, "include root");
            EnsurePathInside(contribution.IncludeRoot, contribution.DatabasePath, "song database");
            EnsureNoReparsePoints(contribution.ModDirectoryPath, contribution.DatabasePath);
        }

        private static void EnsureExpectedVersion(SongContribution contribution, PvDbDocument document)
        {
            if (!document.Sha256.Equals(contribution.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The song database changed after the Songs scan. Refresh the page before editing; the newer file was not overwritten.");
            }
        }

        private static void EnsureOnlySelectedLinesChanged(
            PvDbDocument document,
            IReadOnlyList<string> lineContents,
            IReadOnlySet<int> changedIndexes)
        {
            if (lineContents.Count != document.Lines.Count)
                throw new InvalidOperationException("The song database line count changed unexpectedly.");

            for (var index = 0; index < lineContents.Count; index++)
            {
                var changed = !lineContents[index].Equals(document.Lines[index].Content, StringComparison.Ordinal);
                if (changed != changedIndexes.Contains(index))
                    throw new InvalidOperationException("A non-target PV database line would be changed, so the edit was cancelled.");
            }
        }

        private static void ValidateEditedDocument(string filePath, uint pvId, bool enabled)
        {
            var editedDocument = PvDbDocument.Load(filePath);
            var targetRecords = editedDocument.Records.Where(record => record.PvId == pvId).ToList();
            if (targetRecords.Count == 0)
                throw new InvalidDataException("The edited PV ID could not be parsed from the temporary database.");
            if (enabled && targetRecords.Any(record => record.IsManagerDisabled))
                throw new InvalidDataException("Not all Manager markers were removed from the selected song.");
            if (!enabled && targetRecords.Any(record => !record.IsManagerDisabled))
                throw new InvalidDataException("Not all selected song records were disabled in the temporary database.");
        }

        private static void ValidateEnabledIds(string filePath, IReadOnlySet<uint> pvIds)
        {
            var editedDocument = PvDbDocument.Load(filePath);
            if (editedDocument.Records.Any(record => pvIds.Contains(record.PvId) && record.IsManagerDisabled))
                throw new InvalidDataException("Not all Manager markers were removed from the selected song scope.");
        }

        private static void ValidateDesiredStates(string filePath, IReadOnlyDictionary<uint, bool> desiredByPvId)
        {
            var editedDocument = PvDbDocument.Load(filePath);
            foreach (var desired in desiredByPvId)
            {
                var records = editedDocument.Records.Where(record => record.PvId == desired.Key).ToList();
                if (records.Count == 0
                    || (desired.Value && records.Any(record => record.IsManagerDisabled))
                    || (!desired.Value && records.Any(record => !record.IsManagerDisabled)))
                    throw new InvalidDataException($"PV ID {desired.Key} did not reach the requested loadout state.");
            }
        }

        private static void ReplaceWithRollback(
            string temporaryPath,
            string targetPath,
            byte[] originalBytes,
            SongBackupRecord backup,
            string expectedResultSha256)
        {
            var replaced = false;
            try
            {
                File.Move(temporaryPath, targetPath, overwrite: true);
                replaced = true;
                var resultDocument = PvDbDocument.Load(targetPath);
                if (!resultDocument.Sha256.Equals(expectedResultSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The song database failed verification after replacement.");
            }
            catch (Exception writeException)
            {
                if (!replaced)
                    throw;

                try
                {
                    var rollbackPath = CreateTemporaryPath(targetPath, $"rollback-{Guid.NewGuid():N}");
                    File.WriteAllBytes(rollbackPath, originalBytes);
                    File.Move(rollbackPath, targetPath, overwrite: true);
                }
                catch (Exception rollbackException)
                {
                    throw new AggregateException(
                        $"Song database replacement and rollback both failed. The external backup is at '{backup.SnapshotPath}'.",
                        writeException,
                        rollbackException);
                }

                throw new IOException("Song database replacement failed and the original bytes were restored.", writeException);
            }
        }

        private static int CountChangedLines(PvDbDocument currentDocument, string snapshotPath)
        {
            var snapshotDocument = PvDbDocument.Load(snapshotPath);
            var commonLineCount = Math.Min(currentDocument.Lines.Count, snapshotDocument.Lines.Count);
            var changedLineCount = Math.Abs(currentDocument.Lines.Count - snapshotDocument.Lines.Count);
            for (var index = 0; index < commonLineCount; index++)
            {
                if (!currentDocument.Lines[index].Content.Equals(snapshotDocument.Lines[index].Content, StringComparison.Ordinal)
                    || !currentDocument.Lines[index].LineEnding.Equals(snapshotDocument.Lines[index].LineEnding, StringComparison.Ordinal))
                    changedLineCount++;
            }

            return changedLineCount;
        }

        private static void EnsurePathInside(string rootPath, string candidatePath, string description)
        {
            var root = Path.GetFullPath(rootPath);
            var candidate = Path.GetFullPath(candidatePath);
            var relative = Path.GetRelativePath(root, candidate);
            if (Path.IsPathRooted(relative)
                || relative.Equals("..", StringComparison.Ordinal)
                || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                throw new InvalidOperationException($"The {description} is outside the selected Mod directory.");
        }

        private static void EnsureNoReparsePoints(string modDirectory, string targetPath)
        {
            var modRoot = Path.GetFullPath(modDirectory);
            var relative = Path.GetRelativePath(modRoot, Path.GetFullPath(targetPath));
            var currentPath = modRoot;
            foreach (var segment in relative.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries))
            {
                currentPath = Path.Combine(currentPath, segment);
                if ((File.GetAttributes(currentPath) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Song database edits through symbolic links or junctions are not allowed.");
            }
        }

        private static string CreateTemporaryPath(string targetPath, string operationId)
        {
            var directory = Path.GetDirectoryName(targetPath)
                ?? throw new InvalidOperationException("The song database directory could not be resolved.");
            return Path.Combine(directory, $".{Path.GetFileName(targetPath)}.dmm-{operationId}.tmp");
        }

        private static void TryDeleteTemporaryFile(string temporaryPath)
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A stale temporary file is harmless and must not hide the original edit result.
            }
        }

        private sealed class PreparedDatabaseEdit
        {
            public string TargetPath { get; init; } = string.Empty;
            public string TemporaryPath { get; init; } = string.Empty;
            public byte[] OriginalBytes { get; init; } = Array.Empty<byte>();
            public string ResultSha256 { get; init; } = string.Empty;
            public SongBackupRecord Backup { get; init; } = new();
            public int SongCount { get; init; }
            public int ChangedLineCount { get; init; }
        }
    }
}
