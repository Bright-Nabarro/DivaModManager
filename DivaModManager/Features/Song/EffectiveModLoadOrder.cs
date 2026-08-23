using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tomlyn;
using Tomlyn.Model;

#nullable enable

namespace DivaModManager.Features.Song
{
    public sealed class EffectiveModLoadResult
    {
        public IReadOnlyList<EffectiveSongMod> Mods { get; init; } = Array.Empty<EffectiveSongMod>();
        public IReadOnlyList<string> EnabledModNames { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    public static class EffectiveModLoadOrder
    {
        private static readonly string[] DatabaseNames =
        {
            "mod_pv_db.txt",
            "pv_db.txt",
            "mdata_pv_db.txt",
        };

        public static EffectiveModLoadResult Load(string modsDirectory)
        {
            var warnings = new List<string>();
            var mods = new List<EffectiveSongMod>();
            var enabledModNames = new List<string>();
            if (string.IsNullOrWhiteSpace(modsDirectory) || !Directory.Exists(modsDirectory))
            {
                warnings.Add($"Mods directory was not found: {modsDirectory}");
                return new EffectiveModLoadResult { Warnings = warnings };
            }

            modsDirectory = Path.GetFullPath(modsDirectory);
            var rootConfigPath = Path.Combine(Directory.GetParent(modsDirectory)?.FullName ?? string.Empty, "config.toml");
            var modNames = ReadPriority(rootConfigPath, modsDirectory, warnings, out var loaderEnabled);
            if (!loaderEnabled)
                return new EffectiveModLoadResult { Warnings = warnings };

            for (var priority = 0; priority < modNames.Count; priority++)
            {
                var modName = modNames[priority];
                var modDirectory = Path.Combine(modsDirectory, modName);
                if (!Directory.Exists(modDirectory))
                    continue;

                var configPath = Path.Combine(modDirectory, "config.toml");
                if (!TryReadToml(configPath, out var config, out var diagnostic))
                {
                    warnings.Add($"Skipped '{modName}': {diagnostic}");
                    continue;
                }

                if (config.TryGetValue("enabled", out var enabledValue)
                    && enabledValue is bool enabled
                    && !enabled)
                    continue;

                enabledModNames.Add(modName);

                var includeRoots = ReadStringArray(config, "include")
                    .Where(include => !string.IsNullOrWhiteSpace(include))
                    .Select(include => TryResolveIncludeRoot(modDirectory, include, warnings))
                    .Where(path => path != null && Directory.Exists(path))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (includeRoots.Count == 0)
                    continue;

                mods.Add(new EffectiveSongMod
                {
                    Name = modName,
                    DirectoryPath = Path.GetFullPath(modDirectory),
                    Priority = priority,
                    IncludeRoots = includeRoots,
                });
            }

            return new EffectiveModLoadResult
            {
                Mods = mods,
                EnabledModNames = enabledModNames,
                Warnings = warnings,
            };
        }

        public static IReadOnlyList<SongDatabaseFile> EnumerateSongDatabases(EffectiveSongMod mod)
        {
            var databases = new List<SongDatabaseFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var includeRoot in mod.IncludeRoots)
            {
                var romDirectories = new List<string> { Path.Combine(includeRoot, "rom") };
                try
                {
                    romDirectories.AddRange(Directory.EnumerateDirectories(includeRoot, "rom_*", SearchOption.TopDirectoryOnly)
                        .Select(regionDirectory => Path.Combine(regionDirectory, "rom")));
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var romDirectory in romDirectories.Where(Directory.Exists))
                {
                    foreach (var databaseName in DatabaseNames)
                    {
                        var databasePath = Path.Combine(romDirectory, databaseName);
                        if (!File.Exists(databasePath))
                            continue;

                        databasePath = Path.GetFullPath(databasePath);
                        if (!seen.Add(databasePath))
                            continue;

                        databases.Add(new SongDatabaseFile
                        {
                            Mod = mod,
                            IncludeRoot = includeRoot,
                            FilePath = databasePath,
                            RelativePath = Path.GetRelativePath(mod.DirectoryPath, databasePath),
                            Kind = GetDatabaseKind(databaseName),
                        });
                    }
                }
            }

            return databases;
        }

        private static IReadOnlyList<string> ReadPriority(
            string rootConfigPath,
            string modsDirectory,
            ICollection<string> warnings,
            out bool loaderEnabled)
        {
            loaderEnabled = true;
            if (TryReadToml(rootConfigPath, out var rootConfig, out var diagnostic))
            {
                if (rootConfig.TryGetValue("enabled", out var enabledValue)
                    && enabledValue is bool enabled)
                {
                    loaderEnabled = enabled;
                    if (!loaderEnabled)
                        return Array.Empty<string>();
                }

                var priority = ReadStringArray(rootConfig, "priority");
                if (priority.Count > 0)
                    return priority;
            }
            else
            {
                warnings.Add($"Could not read DML config; using alphabetical order: {diagnostic}");
            }

            try
            {
                return Directory.EnumerateDirectories(modsDirectory, "*", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Cast<string>()
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Could not enumerate mods: {exception.Message}");
                return Array.Empty<string>();
            }
        }

        private static bool TryReadToml(string filePath, out TomlTable table, out string diagnostic)
        {
            table = new TomlTable();
            diagnostic = string.Empty;
            try
            {
                if (!File.Exists(filePath))
                {
                    diagnostic = $"config.toml was not found at '{filePath}'";
                    return false;
                }

                if (!Toml.TryToModel<TomlTable>(File.ReadAllText(filePath), out var parsedTable, out var diagnostics)
                    || parsedTable == null)
                {
                    diagnostic = diagnostics?.ToString() ?? "TOML parsing failed without diagnostics.";
                    return false;
                }

                table = parsedTable;
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                diagnostic = exception.Message;
                return false;
            }
        }

        private static IReadOnlyList<string> ReadStringArray(TomlTable table, string key)
        {
            if (!table.TryGetValue(key, out var value) || value is not TomlArray array)
                return Array.Empty<string>();

            return array.OfType<string>().ToList();
        }

        private static string? TryResolveIncludeRoot(
            string modDirectory,
            string include,
            ICollection<string> warnings)
        {
            try
            {
                var modRoot = Path.GetFullPath(modDirectory);
                var includeRoot = Path.GetFullPath(Path.Combine(modRoot, include.Replace('/', Path.DirectorySeparatorChar)));
                var relative = Path.GetRelativePath(modRoot, includeRoot);
                if (Path.IsPathRooted(relative)
                    || relative.Equals("..", StringComparison.Ordinal)
                    || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    warnings.Add($"Ignored include path outside mod directory: {includeRoot}");
                    return null;
                }

                return includeRoot;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                warnings.Add($"Ignored invalid include path '{include}': {exception.Message}");
                return null;
            }
        }

        private static SongDatabaseKind GetDatabaseKind(string fileName)
        {
            return fileName.ToLowerInvariant() switch
            {
                "mod_pv_db.txt" => SongDatabaseKind.ModPvDb,
                "mdata_pv_db.txt" => SongDatabaseKind.MdataPvDb,
                _ => SongDatabaseKind.PvDb,
            };
        }
    }
}
