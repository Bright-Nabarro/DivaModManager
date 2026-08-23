using DivaModManager.Common.Config;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

#nullable enable

namespace DivaModManager.Features.Song
{
    public sealed class SongLoadoutMod
    {
        public string Name { get; init; } = string.Empty;
        public int Priority { get; init; }
    }

    public sealed class SongLoadoutEntry
    {
        public string ModName { get; init; } = string.Empty;
        public string DatabaseRelativePath { get; init; } = string.Empty;
        public uint PvId { get; init; }
        public bool Enabled { get; init; }
    }

    public sealed class SongLoadoutDocument
    {
        public int FormatVersion { get; init; } = 1;
        public string Name { get; init; } = string.Empty;
        public DateTimeOffset SavedAtUtc { get; init; }
        public IReadOnlyList<SongLoadoutMod> EnabledMods { get; init; } = Array.Empty<SongLoadoutMod>();
        public IReadOnlyList<SongLoadoutEntry> Songs { get; init; } = Array.Empty<SongLoadoutEntry>();
    }

    public sealed class SongLoadoutInfo
    {
        public string Name { get; init; } = string.Empty;
        public string FilePath { get; init; } = string.Empty;
        public DateTimeOffset SavedAtUtc { get; init; }
        public override string ToString() => Name;
    }

    public sealed class SongLoadoutApplyResult
    {
        public string Name { get; init; } = string.Empty;
        public int ChangedDatabaseCount { get; init; }
        public int ChangedSongCount { get; init; }
    }

    public sealed class SongLoadoutService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
        };

        public static string LoadoutRoot => Path.Combine(ConfigStorage.DirectoryPath, "loadouts", "Songs");

        public IReadOnlyList<SongLoadoutInfo> GetLoadouts()
        {
            if (!Directory.Exists(LoadoutRoot))
                return Array.Empty<SongLoadoutInfo>();

            var loadouts = new List<SongLoadoutInfo>();
            foreach (var filePath in Directory.EnumerateFiles(LoadoutRoot, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var document = ReadDocument(filePath);
                    loadouts.Add(new SongLoadoutInfo
                    {
                        Name = document.Name,
                        FilePath = filePath,
                        SavedAtUtc = document.SavedAtUtc,
                    });
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or JsonException
                    or InvalidDataException)
                {
                    // A damaged loadout is ignored; it cannot be applied safely.
                }
            }

            return loadouts
                .OrderBy(loadout => loadout.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public SongLoadoutInfo Save(string name, SongCatalogResult catalog, bool overwrite = false)
        {
            name = ValidateName(name);
            var editableContributions = GetEditableContributions(catalog).ToList();
            if (editableContributions.Any(contribution => contribution.IsPartiallyDisabled))
                throw new InvalidOperationException("Partially disabled song sources cannot be saved. Restore the affected database first.");

            Directory.CreateDirectory(LoadoutRoot);
            var filePath = GetLoadoutPath(name);
            if (File.Exists(filePath) && !overwrite)
                throw new InvalidOperationException($"A Songs loadout named '{name}' already exists.");

            var document = new SongLoadoutDocument
            {
                Name = name,
                SavedAtUtc = DateTimeOffset.UtcNow,
                EnabledMods = catalog.EnabledModNames
                    .Select((modName, priority) => new SongLoadoutMod { Name = modName, Priority = priority })
                    .ToList(),
                Songs = editableContributions
                    .OrderBy(contribution => contribution.ModName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(contribution => contribution.DatabaseRelativePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(contribution => contribution.PvId)
                    .Select(contribution => new SongLoadoutEntry
                    {
                        ModName = contribution.ModName,
                        DatabaseRelativePath = NormalizeRelativePath(contribution.DatabaseRelativePath),
                        PvId = contribution.PvId,
                        Enabled = !contribution.IsDisabled,
                    })
                    .ToList(),
            };

            var temporaryPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(document, JsonOptions), new UTF8Encoding(false));
                _ = ReadDocument(temporaryPath);
                File.Move(temporaryPath, filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }

            return new SongLoadoutInfo
            {
                Name = name,
                FilePath = filePath,
                SavedAtUtc = document.SavedAtUtc,
            };
        }

        public SongLoadoutApplyResult Apply(SongLoadoutInfo loadout, string modsDirectory)
        {
            var document = ReadDocument(loadout.FilePath);
            var currentCatalog = new SongCatalogService().Load(modsDirectory);
            EnsureSameEnabledMods(document, currentCatalog);

            var currentContributions = GetEditableContributions(currentCatalog).ToList();
            if (currentContributions.Any(contribution => contribution.IsPartiallyDisabled))
                throw new InvalidOperationException("The current Songs catalog contains a partially disabled source. Restore it before loading a Songs loadout.");

            var savedEntries = document.Songs.ToDictionary(GetKey, StringComparer.OrdinalIgnoreCase);
            var currentEntries = currentContributions.ToDictionary(GetKey, StringComparer.OrdinalIgnoreCase);
            var missing = savedEntries.Keys.Except(currentEntries.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(key => key).ToList();
            var added = currentEntries.Keys.Except(savedEntries.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(key => key).ToList();
            if (missing.Count > 0 || added.Count > 0)
            {
                throw new InvalidOperationException(
                    "The editable song sources no longer match this loadout. No files were changed."
                    + FormatDifference("Missing now", missing)
                    + FormatDifference("Not saved", added));
            }

            var states = savedEntries
                .Select(pair => new SongContributionState
                {
                    Contribution = currentEntries[pair.Key],
                    Enabled = pair.Value.Enabled,
                })
                .ToList();
            var editResult = new SongEditService().ApplyContributionStates(states, "LoadSongLoadout");
            return new SongLoadoutApplyResult
            {
                Name = document.Name,
                ChangedDatabaseCount = editResult.DatabaseCount,
                ChangedSongCount = editResult.SongCount,
            };
        }

        private static void EnsureSameEnabledMods(SongLoadoutDocument document, SongCatalogResult currentCatalog)
        {
            var saved = document.EnabledMods.OrderBy(mod => mod.Priority).Select(mod => mod.Name).ToList();
            var current = currentCatalog.EnabledModNames.ToList();
            if (saved.SequenceEqual(current, StringComparer.OrdinalIgnoreCase))
                return;

            var missing = saved.Except(current, StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToList();
            var added = current.Except(saved, StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToList();
            var sameSet = missing.Count == 0 && added.Count == 0;
            throw new InvalidOperationException(
                "The enabled Mods do not exactly match this Songs loadout. No files were changed."
                + (sameSet ? "\nThe Mod priority order is different." : string.Empty)
                + FormatDifference("Disabled or missing", missing)
                + FormatDifference("Enabled only now", added));
        }

        private static SongLoadoutDocument ReadDocument(string filePath)
        {
            var document = JsonSerializer.Deserialize<SongLoadoutDocument>(File.ReadAllText(filePath), JsonOptions)
                ?? throw new InvalidDataException("The Songs loadout is empty.");
            if (document.FormatVersion != 1)
                throw new InvalidDataException($"Unsupported Songs loadout format version: {document.FormatVersion}.");
            if (string.IsNullOrWhiteSpace(document.Name))
                throw new InvalidDataException("The Songs loadout has no name.");
            if (document.EnabledMods == null || document.Songs == null)
                throw new InvalidDataException("The Songs loadout is missing required lists.");
            if (document.EnabledMods.Select(mod => mod.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != document.EnabledMods.Count)
                throw new InvalidDataException("The Songs loadout contains duplicate enabled Mods.");
            if (document.Songs.Select(GetKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() != document.Songs.Count)
                throw new InvalidDataException("The Songs loadout contains duplicate song sources.");
            return document;
        }

        private static IEnumerable<SongContribution> GetEditableContributions(SongCatalogResult catalog)
        {
            return catalog.Songs
                .SelectMany(song => song.Contributions)
                .Where(contribution => contribution.IsEditable);
        }

        private static string GetKey(SongLoadoutEntry entry)
        {
            return $"{entry.ModName}\u001f{NormalizeRelativePath(entry.DatabaseRelativePath)}\u001f{entry.PvId}";
        }

        private static string GetKey(SongContribution contribution)
        {
            return $"{contribution.ModName}\u001f{NormalizeRelativePath(contribution.DatabaseRelativePath)}\u001f{contribution.PvId}";
        }

        private static string NormalizeRelativePath(string path) => path.Replace('\\', '/').TrimStart('/');

        private static string FormatDifference(string heading, IReadOnlyList<string> values)
        {
            if (values.Count == 0)
                return string.Empty;
            var displayed = values.Take(5).Select(value => value.Replace('\u001f', '/'));
            return $"\n{heading}: {string.Join(", ", displayed)}{(values.Count > 5 ? $" (+{values.Count - 5} more)" : string.Empty)}";
        }

        private static string ValidateName(string name)
        {
            name = name.Trim();
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("Enter a name for the Songs loadout.");
            if (name.Length > 80)
                throw new InvalidOperationException("Songs loadout names must be 80 characters or fewer.");
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
                throw new InvalidOperationException("The Songs loadout name contains invalid file-name characters.");
            return name;
        }

        private static string GetLoadoutPath(string name)
        {
            var path = Path.GetFullPath(Path.Combine(LoadoutRoot, $"{name}.json"));
            var relative = Path.GetRelativePath(LoadoutRoot, path);
            if (Path.IsPathRooted(relative)
                || relative.Equals("..", StringComparison.Ordinal)
                || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                throw new InvalidOperationException("The Songs loadout path is outside the Manager config directory.");
            return path;
        }
    }
}
