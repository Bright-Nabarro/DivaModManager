using System;
using System.Collections.Generic;
using System.Linq;

#nullable enable

namespace DivaModManager.Features.Song
{
    public sealed class SongConflictInfo
    {
        public uint PvId { get; init; }
        public IReadOnlyList<SongContribution> ActiveContributions { get; init; } = Array.Empty<SongContribution>();
        public IReadOnlyList<string> ActiveModNames { get; init; } = Array.Empty<string>();
        public bool HasConflict => ActiveModNames.Count >= 2;
    }

    public static class SongConflictService
    {
        public static SongConflictInfo Analyze(SongEntry song)
        {
            var activeContributions = song.Contributions
                .Where(contribution => contribution.Kind == SongContributionKind.Song
                    && !contribution.IsDisabled)
                .OrderBy(contribution => contribution.Priority)
                .ThenBy(contribution => contribution.ModName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new SongConflictInfo
            {
                PvId = song.PvId,
                ActiveContributions = activeContributions,
                ActiveModNames = activeContributions
                    .Select(contribution => contribution.ModName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
            };
        }
    }
}
