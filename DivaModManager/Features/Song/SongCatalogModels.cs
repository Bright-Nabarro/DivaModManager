using System;
using System.Collections.Generic;
using System.Linq;

#nullable enable

namespace DivaModManager.Features.Song
{
    public enum SongDatabaseKind
    {
        ModPvDb,
        PvDb,
        MdataPvDb,
    }

    public enum SongContributionKind
    {
        Song,
        MetadataOnly,
    }

    public sealed class EffectiveSongMod
    {
        public string Name { get; init; } = string.Empty;
        public string DirectoryPath { get; init; } = string.Empty;
        public int Priority { get; init; }
        public IReadOnlyList<string> IncludeRoots { get; init; } = Array.Empty<string>();
    }

    public sealed class SongDatabaseFile
    {
        public EffectiveSongMod Mod { get; init; } = new();
        public string IncludeRoot { get; init; } = string.Empty;
        public string FilePath { get; init; } = string.Empty;
        public string RelativePath { get; init; } = string.Empty;
        public SongDatabaseKind Kind { get; init; }
        public bool IsEditable => Kind == SongDatabaseKind.ModPvDb;
    }

    public sealed class SongResourceReference
    {
        public string Key { get; init; } = string.Empty;
        public string RelativePath { get; init; } = string.Empty;
        public string FullPath { get; init; } = string.Empty;
        public bool Exists { get; init; }
    }

    public sealed class SongVariant
    {
        public int Index { get; init; }
        public string Name { get; init; } = string.Empty;
        public string VocalDisplayName { get; init; } = string.Empty;
        public string AudioPath { get; init; } = string.Empty;
        public string ResolvedAudioPath { get; init; } = string.Empty;
        public bool IsAudioAvailable => !string.IsNullOrWhiteSpace(ResolvedAudioPath);
    }

    public sealed class SongContribution
    {
        public uint PvId { get; init; }
        public string RawPvId { get; init; } = string.Empty;
        public string ModName { get; init; } = string.Empty;
        public string ModDirectoryPath { get; init; } = string.Empty;
        public string IncludeRoot { get; init; } = string.Empty;
        public int Priority { get; init; }
        public string DatabasePath { get; init; } = string.Empty;
        public string DatabaseRelativePath { get; init; } = string.Empty;
        public SongDatabaseKind DatabaseKind { get; init; }
        public string DatabaseSha256 { get; init; } = string.Empty;
        public IReadOnlyDictionary<string, string> Fields { get; init; } = new Dictionary<string, string>();
        public IReadOnlyList<PvDbRecord> Records { get; init; } = Array.Empty<PvDbRecord>();
        public IReadOnlyList<SongResourceReference> Resources { get; init; } = Array.Empty<SongResourceReference>();
        public IReadOnlyList<SongVariant> Variants { get; init; } = Array.Empty<SongVariant>();
        public long ResourceSizeBytes { get; init; }
        public SongContributionKind Kind { get; init; }
        public bool IsDisabled { get; init; }
        public bool IsPartiallyDisabled { get; init; }
        public bool IsRecoveredFromBackup { get; init; }
        public string RecoverySnapshotPath { get; init; } = string.Empty;
        public string RecoverySnapshotSha256 { get; init; } = string.Empty;

        public bool IsEditable => DatabaseKind == SongDatabaseKind.ModPvDb;
        public string Title => GetField("song_name");
        public string EnglishTitle => GetField("song_name_en");
        public string Reading => GetField("song_name_reading");
        public string Music => GetField("songinfo.music");
        public string Lyrics => GetField("songinfo.lyrics");
        public string Arranger => GetField("songinfo.arranger");
        public string Manipulator => GetField("songinfo.manipulator");
        public string AudioPath => GetField("song_file_name");
        public string ResolvedAudioPath => Resources
            .FirstOrDefault(resource => resource.Key == "song_file_name" && resource.Exists)?.FullPath ?? string.Empty;
        public bool HasAvailableCoreResource => Resources.Any(resource => resource.Exists);

        public string Performers => string.Join(", ", Fields
            .Where(pair => pair.Key.StartsWith("performer.", StringComparison.Ordinal)
                && pair.Key.EndsWith(".chara", StringComparison.Ordinal))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase));

        public string GetField(string key)
        {
            return Fields.TryGetValue(key, out var value) ? value : string.Empty;
        }
    }

    public sealed class SongEntry
    {
        public uint PvId { get; init; }
        public IReadOnlyList<SongContribution> Contributions { get; init; } = Array.Empty<SongContribution>();

        public SongContribution? EffectiveContribution => Contributions
            .Where(contribution => !contribution.IsDisabled)
            .OrderBy(contribution => contribution.Priority)
            .FirstOrDefault()
            ?? Contributions.OrderBy(contribution => contribution.Priority).FirstOrDefault();

        public string DisplayPvId => PvId.ToString();
        public string Reading => Contributions
            .Where(contribution => !contribution.IsDisabled)
            .OrderBy(contribution => contribution.Priority)
            .Select(contribution => contribution.Reading)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?? Contributions.OrderBy(contribution => contribution.Priority)
                .Select(contribution => contribution.Reading)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?? string.Empty;
        public string Title => Contributions
            .Where(contribution => !contribution.IsDisabled)
            .OrderBy(contribution => contribution.Priority)
            .Select(contribution => contribution.Title)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?? Contributions.OrderBy(contribution => contribution.Priority)
                .Select(contribution => contribution.Title)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?? $"PV {PvId}";

        public string ModSources => string.Join(", ", Contributions
            .OrderBy(contribution => contribution.Priority)
            .Select(contribution => contribution.ModName)
            .Distinct(StringComparer.OrdinalIgnoreCase));

        public int SourceCount => Contributions
            .Select(contribution => contribution.ModName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
    }

    public sealed class SongCatalogResult
    {
        public IReadOnlyList<SongEntry> Songs { get; init; } = Array.Empty<SongEntry>();
        public IReadOnlyList<EffectiveSongMod> ActiveMods { get; init; } = Array.Empty<EffectiveSongMod>();
        public IReadOnlyList<string> EnabledModNames { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public int ScannedDatabaseCount { get; init; }
        public int ParsedContributionCount { get; init; }
        public int FilteredMetadataContributionCount { get; init; }
        public int RecoveredBackupContributionCount { get; init; }
    }
}
