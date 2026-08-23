using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

#nullable enable

namespace DivaModManager.Features.Song
{
    public sealed class SongCatalogService
    {
        private static readonly Regex VariantFieldRegex = new(
            @"^another_song\.(?<index>\d+)\.(?<field>.+)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public Task<SongCatalogResult> LoadAsync(string modsDirectory, CancellationToken cancellationToken = default)
        {
            return Task.Run(() => Load(modsDirectory, cancellationToken), cancellationToken);
        }

        public SongCatalogResult Load(string modsDirectory, CancellationToken cancellationToken = default)
        {
            var loadResult = EffectiveModLoadOrder.Load(modsDirectory);
            var warnings = loadResult.Warnings.ToList();
            var songContributions = new List<SongContribution>();
            var parsedContributionCount = 0;
            var filteredMetadataCount = 0;
            var scannedDatabaseCount = 0;

            foreach (var mod in loadResult.Mods)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var database in EffectiveModLoadOrder.EnumerateSongDatabases(mod))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    scannedDatabaseCount++;
                    PvDbDocument document;
                    try
                    {
                        document = PvDbDocument.Load(database.FilePath);
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException
                        or DecoderFallbackException)
                    {
                        warnings.Add($"Could not read '{database.FilePath}': {exception.Message}");
                        continue;
                    }

                    foreach (var records in document.Records.GroupBy(record => record.PvId))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        parsedContributionCount++;
                        var contribution = BuildContribution(database, document, records.ToList());
                        if (contribution.Kind != SongContributionKind.Song)
                        {
                            filteredMetadataCount++;
                            continue;
                        }

                        songContributions.Add(contribution);
                    }
                }
            }

            var songs = songContributions
                .GroupBy(contribution => contribution.PvId)
                .Select(group => new SongEntry
                {
                    PvId = group.Key,
                    Contributions = group
                        .OrderBy(contribution => contribution.Priority)
                        .ThenBy(contribution => contribution.ModName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(contribution => contribution.DatabaseRelativePath, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                })
                .OrderBy(song => song.PvId)
                .ToList();

            return new SongCatalogResult
            {
                Songs = songs,
                ActiveMods = loadResult.Mods,
                EnabledModNames = loadResult.EnabledModNames,
                Warnings = warnings,
                ScannedDatabaseCount = scannedDatabaseCount,
                ParsedContributionCount = parsedContributionCount,
                FilteredMetadataContributionCount = filteredMetadataCount,
            };
        }

        private static SongContribution BuildContribution(
            SongDatabaseFile database,
            PvDbDocument document,
            IReadOnlyList<PvDbRecord> records)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var record in records)
                fields[record.Key] = record.Value;

            var resources = fields
                .Where(field => IsCoreResourceKey(field.Key))
                .Select(field => ResolveResource(database.IncludeRoot, field.Key, field.Value))
                .Where(resource => resource != null)
                .Cast<SongResourceReference>()
                .ToList();

            var hasPrimaryDefinition = fields.Keys.Any(IsPrimaryDefinitionKey);
            var isSong = hasPrimaryDefinition && resources.Any(resource => resource.Exists);
            var disabledRecordCount = records.Count(record => record.IsManagerDisabled);

            return new SongContribution
            {
                PvId = records[0].PvId,
                RawPvId = records[0].RawPvId,
                ModName = database.Mod.Name,
                ModDirectoryPath = database.Mod.DirectoryPath,
                IncludeRoot = database.IncludeRoot,
                Priority = database.Mod.Priority,
                DatabasePath = database.FilePath,
                DatabaseRelativePath = database.RelativePath,
                DatabaseKind = database.Kind,
                DatabaseSha256 = document.Sha256,
                Fields = fields,
                Records = records,
                Resources = resources,
                Variants = BuildVariants(fields, resources),
                ResourceSizeBytes = GetResourceSize(resources),
                Kind = isSong ? SongContributionKind.Song : SongContributionKind.MetadataOnly,
                IsDisabled = disabledRecordCount > 0 && disabledRecordCount == records.Count,
                IsPartiallyDisabled = disabledRecordCount > 0 && disabledRecordCount != records.Count,
            };
        }

        private static IReadOnlyList<SongVariant> BuildVariants(
            IReadOnlyDictionary<string, string> fields,
            IReadOnlyList<SongResourceReference> resources)
        {
            var variants = new Dictionary<int, Dictionary<string, string>>();
            foreach (var field in fields)
            {
                var match = VariantFieldRegex.Match(field.Key);
                if (!match.Success || !int.TryParse(match.Groups["index"].Value, out var index))
                    continue;

                if (!variants.TryGetValue(index, out var variantFields))
                {
                    variantFields = new Dictionary<string, string>(StringComparer.Ordinal);
                    variants[index] = variantFields;
                }

                variantFields[match.Groups["field"].Value] = field.Value;
            }

            return variants
                .OrderBy(variant => variant.Key)
                .Select(variant =>
                {
                    variant.Value.TryGetValue("song_file_name", out var audioPath);
                    var resourceKey = $"another_song.{variant.Key}.song_file_name";
                    var resolvedAudioPath = resources
                        .FirstOrDefault(resource => resource.Key == resourceKey && resource.Exists)?.FullPath
                        ?? string.Empty;
                    return new SongVariant
                    {
                        Index = variant.Key,
                        Name = GetValue(variant.Value, "name"),
                        VocalDisplayName = GetValue(variant.Value, "vocal_disp_name"),
                        AudioPath = audioPath ?? string.Empty,
                        ResolvedAudioPath = resolvedAudioPath,
                    };
                })
                .ToList();
        }

        private static long GetResourceSize(IReadOnlyList<SongResourceReference> resources)
        {
            long total = 0;
            foreach (var filePath in resources
                .Where(resource => resource.Exists && !string.IsNullOrWhiteSpace(resource.FullPath))
                .Select(resource => resource.FullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    total = checked(total + new FileInfo(filePath).Length);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or OverflowException
                    or NotSupportedException)
                {
                    // Size is supplementary preview information and must not hide a valid song.
                }
            }

            return total;
        }

        private static bool IsPrimaryDefinitionKey(string key)
        {
            return key == "song_name"
                || key == "song_file_name"
                || (key.StartsWith("difficulty.", StringComparison.Ordinal)
                    && key.EndsWith(".script_file_name", StringComparison.Ordinal));
        }

        private static bool IsCoreResourceKey(string key)
        {
            return key == "song_file_name"
                || key == "movie_file_name"
                || (key.StartsWith("another_song.", StringComparison.Ordinal)
                    && key.EndsWith(".song_file_name", StringComparison.Ordinal))
                || (key.StartsWith("difficulty.", StringComparison.Ordinal)
                    && key.EndsWith(".script_file_name", StringComparison.Ordinal));
        }

        private static SongResourceReference? ResolveResource(string includeRoot, string key, string value)
        {
            value = value.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(value) || value == "-")
                return null;

            try
            {
                var relativePath = value.Replace('/', Path.DirectorySeparatorChar);
                if (Path.IsPathRooted(relativePath))
                    return new SongResourceReference { Key = key, RelativePath = value };

                var fullPath = Path.GetFullPath(Path.Combine(includeRoot, relativePath));
                var relativeToRoot = Path.GetRelativePath(includeRoot, fullPath);
                if (Path.IsPathRooted(relativeToRoot)
                    || relativeToRoot.Equals("..", StringComparison.Ordinal)
                    || relativeToRoot.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    return new SongResourceReference { Key = key, RelativePath = value };

                return new SongResourceReference
                {
                    Key = key,
                    RelativePath = value,
                    FullPath = fullPath,
                    Exists = File.Exists(fullPath),
                };
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
            {
                return new SongResourceReference { Key = key, RelativePath = value };
            }
        }

        private static string GetValue(IReadOnlyDictionary<string, string> fields, string key)
        {
            return fields.TryGetValue(key, out var value) ? value : string.Empty;
        }
    }
}
