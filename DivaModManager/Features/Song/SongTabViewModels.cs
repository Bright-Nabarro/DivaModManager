using System;
using System.Collections.Generic;
using System.Linq;

#nullable enable

namespace DivaModManager.Features.Song
{
    public sealed class SongListItem
    {
        public SongListItem(SongEntry song)
        {
            Song = song;
            Conflict = SongConflictService.Analyze(song);
            var effectiveContribution = song.EffectiveContribution;
            Sources = song.Contributions
                .OrderBy(contribution => contribution.Priority)
                .ThenBy(contribution => contribution.ModName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(contribution => contribution.DatabaseRelativePath, StringComparer.OrdinalIgnoreCase)
                .Select(contribution => new SongSourceListItem(
                    contribution,
                    ReferenceEquals(contribution, effectiveContribution)))
                .ToList();
        }

        public SongEntry Song { get; }
        public SongConflictInfo Conflict { get; }
        public IReadOnlyList<SongSourceListItem> Sources { get; }
        public uint PvId => Song.PvId;
        public string Title => Song.Title;
        public bool HasConflict => Conflict.HasConflict;
        public string ConflictLabel => HasConflict ? "PV ID CONFLICT" : string.Empty;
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
        public string ToggleToolTip => Sources.Count > 1
            ? "Select the row and use the per-source checkboxes below."
            : DirectSource?.EditToolTip ?? string.Empty;

        public bool Matches(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return true;

            query = query.Trim();
            return PvId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)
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
    }

    public sealed class SongSourceListItem
    {
        public SongSourceListItem(SongContribution contribution, bool isEffective)
        {
            Contribution = contribution;
            IsEffective = isEffective;
        }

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
        public bool IsEnabled => !Contribution.IsDisabled;
        public bool CanEdit => Contribution.IsEditable && !Contribution.IsPartiallyDisabled;
        public string EditToolTip => !Contribution.IsEditable
            ? "This source is read-only because it is not stored in mod_pv_db.txt."
            : Contribution.IsPartiallyDisabled
                ? "This source is only partially marked. Restore its database backup before editing it again."
                : IsEnabled ? "Disable this song source." : "Restore this song source.";
        public string Status => Contribution.IsPartiallyDisabled
            ? "Partial"
            : Contribution.IsDisabled
                ? "Disabled"
                : IsEffective ? "Effective" : "Loaded";
        public int AudioCount => Contribution.Resources.Count(SongListItem.IsExistingAudio);
        public int ChartCount => Contribution.Resources.Count(SongListItem.IsExistingChart);
        public int VideoCount => Contribution.Resources.Count(resource => resource.Exists && resource.Key == "movie_file_name");
        public string ResourceSummary => $"Audio: {AudioCount}   DSC: {ChartCount}   Video: {VideoCount}";
    }
}
