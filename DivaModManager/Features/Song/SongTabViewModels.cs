using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

#nullable enable

namespace DivaModManager.Features.Song
{
    public sealed class SongListItem : INotifyPropertyChanged
    {
        public SongListItem(SongEntry song)
        {
            Song = song;
            Conflict = SongConflictService.Analyze(song);
            var kanaCategory = SongKanaCategoryService.Classify(song.Reading);
            KanaTag = kanaCategory.Tag;
            KanaSortOrder = kanaCategory.SortOrder;
            var effectiveContribution = song.EffectiveContribution;
            Sources = song.Contributions
                .OrderBy(contribution => contribution.Priority)
                .ThenBy(contribution => contribution.ModName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(contribution => contribution.DatabaseRelativePath, StringComparer.OrdinalIgnoreCase)
                .Select(contribution => new SongSourceListItem(
                    contribution,
                    ReferenceEquals(contribution, effectiveContribution)))
                .ToList();
            foreach (var source in Sources)
                source.PropertyChanged += Source_PropertyChanged;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public SongEntry Song { get; }
        public SongConflictInfo Conflict { get; }
        public IReadOnlyList<SongSourceListItem> Sources { get; }
        public uint PvId => Song.PvId;
        public string KanaTag { get; }
        public int KanaSortOrder { get; }
        public string Title => Song.Title;
        public bool HasConflict => Conflict.HasConflict;
        public string ConflictLabel => HasConflict
            ? HasPendingChange ? "PV ID CONFLICT · PENDING" : "PV ID CONFLICT"
            : HasPendingChange ? "PENDING" : string.Empty;
        public int ActiveSourceCount => Conflict.ActiveModNames.Count;
        public string ModSources => string.Join(", ", Song.Contributions
            .OrderBy(contribution => contribution.Priority)
            .Select(contribution => contribution.ModName)
            .Distinct(StringComparer.OrdinalIgnoreCase));
        public string EffectiveModName => Song.EffectiveContribution?.ModName ?? string.Empty;
        public int EffectivePriority => (Song.EffectiveContribution?.Priority ?? -1) + 1;
        public bool HasAudio => Song.EffectiveContribution?.Resources.Any(IsExistingAudio) == true;
        public int ChartCount => Song.EffectiveContribution?.Resources.Count(IsExistingChart) ?? 0;
        public SongSourceListItem? DirectSource => Sources.Count == 1 ? Sources[0] : null;
        public bool IsEnabled => DirectSource?.IsEnabled == true;
        public bool CanToggleDirectly => DirectSource?.CanEdit == true;
        public bool HasPendingChange => Sources.Any(source => source.HasPendingChange);
        public string ToggleToolTip => Sources.Count > 1
            ? "Select the row and use the per-source checkboxes on the right."
            : DirectSource?.EditToolTip ?? string.Empty;

        public bool Matches(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return true;

            query = query.Trim();
            return PvId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)
                || KanaTag.Contains(query, StringComparison.OrdinalIgnoreCase)
                || Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || ModSources.Contains(query, StringComparison.OrdinalIgnoreCase)
                || Sources.Any(source => source.DatabaseRelativePath.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool IsExistingAudio(SongResourceReference resource)
        {
            return resource.Exists
                && (resource.Key == "song_file_name"
                    || (resource.Key.StartsWith("another_song.", StringComparison.Ordinal)
                        && resource.Key.EndsWith(".song_file_name", StringComparison.Ordinal)));
        }

        internal static bool IsExistingChart(SongResourceReference resource)
        {
            return resource.Exists
                && resource.Key.StartsWith("difficulty.", StringComparison.Ordinal)
                && resource.Key.EndsWith(".script_file_name", StringComparison.Ordinal);
        }

        private void Source_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(SongSourceListItem.IsEnabled)
                or nameof(SongSourceListItem.HasPendingChange)
                or nameof(SongSourceListItem.Status))
            {
                OnPropertyChanged(nameof(IsEnabled));
                OnPropertyChanged(nameof(HasPendingChange));
                OnPropertyChanged(nameof(ConflictLabel));
            }
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public sealed class SongSourceListItem : INotifyPropertyChanged
    {
        public SongSourceListItem(SongContribution contribution, bool isEffective)
        {
            Contribution = contribution;
            IsEffective = isEffective;
            OriginalEnabled = !contribution.IsDisabled;
            isEnabled = OriginalEnabled;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private bool isEnabled;

        public SongContribution Contribution { get; }
        public string ModName => Contribution.ModName;
        public string Title => string.IsNullOrWhiteSpace(Contribution.Title)
            ? $"PV {Contribution.PvId}"
            : Contribution.Title;
        public int Priority => Contribution.Priority + 1;
        public string DatabaseRelativePath => Contribution.DatabaseRelativePath;
        public string DatabaseKind => Contribution.DatabaseKind switch
        {
            SongDatabaseKind.ModPvDb => "mod_pv_db",
            SongDatabaseKind.MdataPvDb => "mdata_pv_db",
            _ => "pv_db",
        };
        public bool IsEffective { get; }
        public bool OriginalEnabled { get; }
        public bool IsEnabled => isEnabled;
        public bool HasPendingChange => IsEnabled != OriginalEnabled;
        public string EffectiveLabel => IsEffective && IsEnabled ? "Effective" : string.Empty;
        public bool CanEdit => Contribution.IsEditable && !Contribution.IsPartiallyDisabled;
        public string EditToolTip => !Contribution.IsEditable
            ? "This source is read-only because it is not stored in mod_pv_db.txt."
            : Contribution.IsPartiallyDisabled
                ? "This source is only partially marked. Restore its database backup before editing it again."
                : Contribution.IsRecoveredFromBackup
                    ? "This disabled song source was recovered from a verified DivaModManager backup."
                : IsEnabled ? "Disable this song source." : "Restore this song source.";
        public string Status => HasPendingChange
            ? IsEnabled ? "Pending On" : "Pending Off"
            : Contribution.IsPartiallyDisabled
            ? "Partial"
            : Contribution.IsDisabled
                ? Contribution.IsRecoveredFromBackup ? "Disabled (Backup)" : "Disabled"
                : "Enabled";
        public int AudioCount => Contribution.Resources.Count(SongListItem.IsExistingAudio);
        public int ChartCount => Contribution.Resources.Count(SongListItem.IsExistingChart);
        public int VideoCount => Contribution.Resources.Count(resource => resource.Exists && resource.Key == "movie_file_name");
        public string ResourceSummary => $"Audio: {AudioCount}   DSC: {ChartCount}   Video: {VideoCount}";

        public void StageEnabled(bool enabled)
        {
            if (!CanEdit || isEnabled == enabled)
                return;

            isEnabled = enabled;
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(HasPendingChange));
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(EffectiveLabel));
        }

        public void DiscardPendingChange() => StageEnabled(OriginalEnabled);

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public sealed class SongPreviewAudioTrack
    {
        public string DisplayName { get; init; } = string.Empty;
        public string FilePath { get; init; } = string.Empty;
        public string RelativePath { get; init; } = string.Empty;
    }

    public sealed class SongPreviewModel
    {
        public SongPreviewModel(SongContribution contribution)
        {
            Contribution = contribution;
            AudioTracks = BuildAudioTracks(contribution);
        }

        public SongContribution Contribution { get; }
        public uint PvId => Contribution.PvId;
        public string Title => Display(Contribution.Title, $"PV {PvId}");
        public string EnglishTitle => Display(Contribution.EnglishTitle);
        public string Reading => Display(Contribution.Reading);
        public string ModName => Contribution.ModName;
        public string ResourceSize => $"{Contribution.ResourceSizeBytes / (1024d * 1024d):N2} MB";
        public string DatabasePath => Contribution.DatabaseRelativePath;
        public string Music => Display(First(Contribution, "songinfo.music", "songinfo_en.music"));
        public string Lyrics => Display(First(Contribution, "songinfo.lyrics", "songinfo_en.lyrics"));
        public string Arranger => Display(First(Contribution, "songinfo.arranger", "songinfo_en.arranger"));
        public string Manipulator => Display(First(Contribution, "songinfo.manipulator", "songinfo_en.manipulator"));
        public string Performers => Display(Contribution.Performers);
        public string VocalVersions => Display(string.Join(", ", Contribution.Variants
            .Select(variant => !string.IsNullOrWhiteSpace(variant.VocalDisplayName)
                ? variant.VocalDisplayName
                : variant.Name)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)));
        public IReadOnlyList<SongPreviewAudioTrack> AudioTracks { get; }
        public bool HasAudio => AudioTracks.Count > 0;

        private static IReadOnlyList<SongPreviewAudioTrack> BuildAudioTracks(SongContribution contribution)
        {
            var tracks = new List<SongPreviewAudioTrack>();
            var mainAudio = contribution.Resources
                .FirstOrDefault(resource => resource.Key == "song_file_name" && resource.Exists);
            if (mainAudio != null)
            {
                tracks.Add(new SongPreviewAudioTrack
                {
                    DisplayName = "Main audio",
                    FilePath = mainAudio.FullPath,
                    RelativePath = mainAudio.RelativePath,
                });
            }

            foreach (var variant in contribution.Variants.Where(variant => variant.IsAudioAvailable))
            {
                var displayName = !string.IsNullOrWhiteSpace(variant.VocalDisplayName)
                    ? variant.VocalDisplayName
                    : !string.IsNullOrWhiteSpace(variant.Name)
                        ? variant.Name
                        : $"Alternate {variant.Index + 1}";
                tracks.Add(new SongPreviewAudioTrack
                {
                    DisplayName = displayName,
                    FilePath = variant.ResolvedAudioPath,
                    RelativePath = variant.AudioPath,
                });
            }

            return tracks
                .GroupBy(track => track.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();
        }

        private static string First(SongContribution contribution, params string[] keys)
        {
            return keys
                .Select(contribution.GetField)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
                ?? string.Empty;
        }

        private static string Display(string value, string fallback = "—")
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
    }
}
