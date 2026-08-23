using DivaModManager;
using DivaModManager.Features.Song;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System.Diagnostics;
using System.Text;

namespace DivaModManager.SongRegressionTests;

internal static class Program
{
    private static int assertionCount;

    private static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length == 2 && args[0].Equals("--scan", StringComparison.OrdinalIgnoreCase))
            return RunReadOnlyCatalogScan(args[1]);

        var testRoot = Path.Combine(Path.GetTempPath(), $"DmmSongRegression-{Guid.NewGuid():N}");
        Directory.CreateDirectory(testRoot);

        // SongBackupService resolves this lazily. Point it at the isolated fixture before first use.
        Global.assemblyLocation = Path.Combine(testRoot, "app");
        Directory.CreateDirectory(Global.assemblyLocation);

        try
        {
            TestCatalogFilteringLoadOrderAndConflicts(testRoot, out var gameDirectory);
            TestAlphabeticalFallback(testRoot);
            TestLosslessEncodingRoundTrips(testRoot);
            TestReversibleEditsAndBackups(gameDirectory);
            TestBackupCatalogRecovery(testRoot);
            TestStrictSongLoadouts(gameDirectory);
            TestKanaCategories();
            TestMultichannelDownmix();

            Console.WriteLine($"PASS: {assertionCount} song regression assertions.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("FAIL: Songs regression test failed.");
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    private static int RunReadOnlyCatalogScan(string modsDirectory)
    {
        try
        {
            var result = new SongCatalogService().Load(modsDirectory);
            var conflicts = result.Songs.Count(song => SongConflictService.Analyze(song).HasConflict);
            Console.WriteLine($"Active Mods: {result.ActiveMods.Count}");
            Console.WriteLine($"Databases: {result.ScannedDatabaseCount}");
            Console.WriteLine($"Parsed PV groups: {result.ParsedContributionCount}");
            Console.WriteLine($"Filtered metadata/patch groups: {result.FilteredMetadataContributionCount}");
            Console.WriteLine($"Songs: {result.Songs.Count}");
            Console.WriteLine($"PV ID conflicts: {conflicts}");
            foreach (var warning in result.Warnings)
                Console.WriteLine($"Warning: {warning}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void TestCatalogFilteringLoadOrderAndConflicts(string testRoot, out string gameDirectory)
    {
        gameDirectory = Path.Combine(testRoot, "PriorityGame");
        var modsDirectory = Path.Combine(gameDirectory, "mods");
        Directory.CreateDirectory(modsDirectory);
        File.WriteAllText(
            Path.Combine(gameDirectory, "config.toml"),
            "enabled = true\npriority = [\"Song B\", \"Song A\", \"Localization\", \"Movie Patch\", \"Utility\", \"Disabled\"]\n",
            new UTF8Encoding(false));

        var songADatabase = CreateMod(modsDirectory, "Song A", enabled: true, new[]
        {
            "pv_0007.song_name=Song A",
            "pv_0007.song_file_name=rom/sound/pv_007.ogg",
            "pv_0007.songinfo.music=Composer A",
            "pv_9.song_name=Song Nine",
            "pv_9.difficulty.easy.0.script_file_name=rom/script/pv_009_easy.dsc",
            "unrelated.setting=keep exactly",
        });
        CreateResource(songADatabase.IncludeRoot, "rom/sound/pv_007.ogg");
        CreateResource(songADatabase.IncludeRoot, "rom/script/pv_009_easy.dsc");

        var songBDatabase = CreateMod(modsDirectory, "Song B", enabled: true, new[]
        {
            "pv_7.difficulty.normal.0.script_file_name=rom/script/pv_007_normal.dsc",
        });
        CreateResource(songBDatabase.IncludeRoot, "rom/script/pv_007_normal.dsc");

        _ = CreateMod(modsDirectory, "Localization", enabled: true, new[]
        {
            "pv_7.song_name=Translated title only",
            "pv_7.songinfo.music=Translated credit",
        });

        var moviePatchDatabase = CreateMod(modsDirectory, "Movie Patch", enabled: true, new[]
        {
            "pv_7.movie_file_name=rom/movie/pv_007.usm",
        });
        CreateResource(moviePatchDatabase.IncludeRoot, "rom/movie/pv_007.usm");

        var disabledDatabase = CreateMod(modsDirectory, "Disabled", enabled: false, new[]
        {
            "pv_10.song_name=Disabled song",
            "pv_10.song_file_name=rom/sound/pv_010.ogg",
        });
        CreateResource(disabledDatabase.IncludeRoot, "rom/sound/pv_010.ogg");

        var utilityDirectory = Path.Combine(modsDirectory, "Utility");
        Directory.CreateDirectory(utilityDirectory);
        File.WriteAllText(
            Path.Combine(utilityDirectory, "config.toml"),
            "enabled = true\ninclude = []\n",
            new UTF8Encoding(false));

        var omittedDatabase = CreateMod(modsDirectory, "Omitted From Priority", enabled: true, new[]
        {
            "pv_11.song_name=Omitted song",
            "pv_11.song_file_name=rom/sound/pv_011.ogg",
        });
        CreateResource(omittedDatabase.IncludeRoot, "rom/sound/pv_011.ogg");

        var result = new SongCatalogService().Load(modsDirectory);
        SequenceEqual(new[] { "Song B", "Song A", "Localization", "Movie Patch" }, result.ActiveMods.Select(mod => mod.Name),
            "DML priority and per-Mod enabled state must define the effective Mod set.");
        SequenceEqual(new[] { "Song B", "Song A", "Localization", "Movie Patch", "Utility" }, result.EnabledModNames,
            "The loadout signature must include every enabled Mod in exact DML order, even if it contributes no song files.");
        Equal(4, result.ScannedDatabaseCount, "Only effective Mods should be scanned.");
        Equal(5, result.ParsedContributionCount, "Every PV group in effective databases should be classified.");
        Equal(2, result.FilteredMetadataContributionCount,
            "A translation-only group and a movie-only patch must both be filtered.");
        SequenceEqual(new uint[] { 7, 9 }, result.Songs.Select(song => song.PvId),
            "Only strict, resource-backed song contributions should enter Songs.");

        var pv7 = Single(result.Songs, song => song.PvId == 7, "PV 7 must exist.");
        SequenceEqual(new[] { "Song B", "Song A" }, pv7.Contributions.Select(source => source.ModName),
            "Rows must preserve effective Mod priority and expose only actual song sources.");
        Equal("Song B, Song A", pv7.ModSources, "The row must label all contributing Mods.");
        var pv7Conflict = SongConflictService.Analyze(pv7);
        True(pv7Conflict.HasConflict, "Leading-zero and plain numeric PV IDs must collide.");
        SequenceEqual(new[] { "Song B", "Song A" }, pv7Conflict.ActiveModNames,
            "Only actual active song Mods should appear in a conflict.");

        var pv9 = Single(result.Songs, song => song.PvId == 9, "PV 9 must exist.");
        False(SongConflictService.Analyze(pv9).HasConflict, "A single source must not be marked as a conflict.");
        Equal("Song A", pv9.ModSources, "A single song row must expose its Mod source.");
        Equal(3L, pv9.EffectiveContribution!.ResourceSizeBytes,
            "Song size must sum the existing unpacking-free core resources.");
    }

    private static void TestAlphabeticalFallback(string testRoot)
    {
        var gameDirectory = Path.Combine(testRoot, "AlphabeticalGame");
        var modsDirectory = Path.Combine(gameDirectory, "mods");
        Directory.CreateDirectory(modsDirectory);
        File.WriteAllText(Path.Combine(gameDirectory, "config.toml"), "enabled = true\n", new UTF8Encoding(false));
        _ = CreateMod(modsDirectory, "zebra", enabled: true, Array.Empty<string>());
        _ = CreateMod(modsDirectory, "Alpha", enabled: true, Array.Empty<string>());
        Directory.CreateDirectory(Path.Combine(modsDirectory, "Broken Without Config"));

        var loadResult = EffectiveModLoadOrder.Load(modsDirectory);
        SequenceEqual(new[] { "Alpha", "zebra" }, loadResult.Mods.Select(mod => mod.Name),
            "An empty root priority must fall back to case-insensitive alphabetical directory order.");
        True(loadResult.Warnings.Any(warning => warning.Contains("Broken Without Config", StringComparison.Ordinal)),
            "A malformed Mod must be skipped with a diagnostic.");
    }

    private static void TestLosslessEncodingRoundTrips(string testRoot)
    {
        const string databaseText = "pv_42.song_name=初音ミク\r\npv_42.song_file_name=rom/sound/test.ogg\n# final comment\r";
        var cases = new[]
        {
            (Name: "utf8-bom", Encoding: (Encoding)new UTF8Encoding(true, true), Bom: true),
            (Name: "utf16-le", Encoding: (Encoding)new UnicodeEncoding(false, true, true), Bom: true),
            (Name: "cp932", Encoding: Encoding.GetEncoding(932), Bom: false),
        };

        foreach (var testCase in cases)
        {
            var path = Path.Combine(testRoot, $"encoding-{testCase.Name}.txt");
            var bytes = Encode(databaseText, testCase.Encoding, testCase.Bom);
            File.WriteAllBytes(path, bytes);
            var document = PvDbDocument.Load(path);
            var roundTrip = document.Encode(document.Lines.Select(line => line.Content));

            True(bytes.SequenceEqual(roundTrip), $"{testCase.Name} bytes and mixed line endings must round-trip exactly.");
            Equal(testCase.Bom, document.HasByteOrderMark, $"{testCase.Name} BOM state must be retained.");
            Equal(2, document.Records.Count, $"{testCase.Name} records must parse.");
            True(document.Records.All(record => record.PvId == 42), $"{testCase.Name} PV IDs must parse.");
        }
    }

    private static void TestReversibleEditsAndBackups(string gameDirectory)
    {
        if (Process.GetProcessesByName("DivaMegaMix").Length > 0)
            throw new InvalidOperationException("Close DivaMegaMix before running the song edit regression test.");

        var modsDirectory = Path.Combine(gameDirectory, "mods");
        var editService = new SongEditService();
        var originalCatalog = new SongCatalogService().Load(modsDirectory);
        var automaticBackupResult = new SongBackupService().EnsureAutomaticBackups(originalCatalog.ActiveMods);
        True(automaticBackupResult.CreatedCount > 0,
            "Entering Songs must create automatic baseline backups for active song databases.");
        var secondAutomaticBackupResult = new SongBackupService().EnsureAutomaticBackups(originalCatalog.ActiveMods);
        Equal(0, secondAutomaticBackupResult.CreatedCount,
            "Repeating an unchanged Songs scan must not duplicate automatic baseline backups.");
        False(new SongBackupService().HasInvasiveEditHistory(modsDirectory),
            "Automatic baseline backups must not count as invasive song edits.");
        True(SongBackupService.BackupRoot.EndsWith(Path.Combine("config", "backup", "Songs"), StringComparison.OrdinalIgnoreCase),
            "All new Songs backups must live under config/backup/Songs.");
        var originalContribution = FindContribution(originalCatalog, 9, "Song A");
        var databasePath = originalContribution.DatabasePath;
        var originalBytes = File.ReadAllBytes(databasePath);
        var stagedSong = new SongListItem(Single(originalCatalog.Songs, song => song.PvId == 9, "PV 9 must be stageable."));
        stagedSong.DirectSource!.StageEnabled(false);
        True(stagedSong.HasPendingChange && !stagedSong.IsEnabled,
            "Clicking Enabled must stage a visible change without editing the database.");
        True(originalBytes.SequenceEqual(File.ReadAllBytes(databasePath)),
            "Staging Enabled changes must not write or refresh song files.");
        stagedSong.DirectSource.DiscardPendingChange();
        False(stagedSong.HasPendingChange, "Discard must restore the scanned Enabled state in memory.");

        var disableResult = editService.SetContributionEnabled(originalContribution, enabled: false);
        True(new SongBackupService().HasInvasiveEditHistory(modsDirectory),
            "A successful song database write must suppress the first-edit warning in future sessions.");
        True(disableResult.Changed && disableResult.ChangedLineCount == 2,
            "Disabling must mark every selected PV line and only those lines.");
        True(disableResult.Backup != null
            && File.Exists(disableResult.Backup.SnapshotPath)
            && File.Exists(disableResult.Backup.ManifestPath),
            "A complete snapshot and manifest must exist before replacement.");
        var disabledDocument = PvDbDocument.Load(databasePath);
        True(disabledDocument.Records.Where(record => record.PvId == 9).All(record => record.IsManagerDisabled),
            "All selected PV records must carry Manager markers.");
        False(disabledDocument.Records.Where(record => record.PvId == 7).Any(record => record.IsManagerDisabled),
            "Other songs in the same database must remain active.");

        var disabledCatalog = new SongCatalogService().Load(modsDirectory);
        var disabledContribution = FindContribution(disabledCatalog, 9, "Song A");
        True(disabledContribution.IsDisabled,
            "A Manager-disabled, resource-backed song must stay visible so it can be restored.");
        var enableResult = editService.SetContributionEnabled(disabledContribution, enabled: true);
        True(enableResult.Changed, "A disabled contribution must be re-enableable.");
        True(originalBytes.SequenceEqual(File.ReadAllBytes(databasePath)),
            "Disable then enable must restore the original database bytes exactly.");

        var refreshed = new SongCatalogService().Load(modsDirectory);
        _ = editService.SetContributionEnabled(FindContribution(refreshed, 9, "Song A"), enabled: false);
        var afterSecondDisable = new SongCatalogService().Load(modsDirectory);
        var restoreResult = editService.RestoreLatestDatabaseBackup(FindContribution(afterSecondDisable, 9, "Song A"));
        True(restoreResult.Changed && originalBytes.SequenceEqual(File.ReadAllBytes(databasePath)),
            "Database restore must select a chain-compatible snapshot and recover exact bytes.");

        var beforeBatch = new SongCatalogService().Load(modsDirectory);
        _ = editService.SetContributionEnabled(FindContribution(beforeBatch, 7, "Song A"), enabled: false);
        var betweenBatch = new SongCatalogService().Load(modsDirectory);
        _ = editService.SetContributionEnabled(FindContribution(betweenBatch, 9, "Song A"), enabled: false);
        var disabledForBatch = new SongCatalogService().Load(modsDirectory);
        var batchSources = new[]
        {
            FindContribution(disabledForBatch, 7, "Song A"),
            FindContribution(disabledForBatch, 9, "Song A"),
        };
        var batchResult = editService.RestoreManagerDisabledSongs(batchSources, "RegressionRestoreAll");
        Equal(1, batchResult.DatabaseCount, "Batch restore should rewrite a shared database once.");
        Equal(2, batchResult.SongCount, "Batch restore should report both selected PV IDs.");
        True(originalBytes.SequenceEqual(File.ReadAllBytes(databasePath)),
            "Batch restore must recover all Manager-disabled records without changing unrelated bytes.");

        var staleContribution = FindContribution(new SongCatalogService().Load(modsDirectory), 9, "Song A");
        File.AppendAllText(databasePath, "# external change\n", new UTF8Encoding(false));
        Throws<InvalidOperationException>(
            () => editService.SetContributionEnabled(staleContribution, enabled: false),
            exception => exception.Message.Contains("changed after", StringComparison.Ordinal),
            "An externally changed database must fail the expected-SHA check.");
        File.WriteAllBytes(databasePath, originalBytes);

        True(Directory.Exists(SongBackupService.BackupRoot)
            && Directory.EnumerateFiles(SongBackupService.BackupRoot, "manifest.json", SearchOption.AllDirectories).Any(),
            "Song backups must be stored under the Manager config directory.");
    }

    private static void TestMultichannelDownmix()
    {
        var eightChannels = new ArraySampleProvider(
            44100,
            8,
            new[] { 0.01f, 0.02f, 0.03f, 0.04f, 0.05f, 0.06f, 0.07f, 0.08f });
        var downmixer = new MultiChannelToStereoSampleProvider(eightChannels);
        var stereo = new float[2];
        Equal(2, downmixer.Read(stereo, 0, stereo.Length), "One eight-channel frame must produce one stereo frame.");
        Near(0.16f, stereo[0], 0.00001f, "Even multichannel left stems must be summed dynamically.");
        Near(0.20f, stereo[1], 0.00001f, "Even multichannel right stems must be summed dynamically.");

        var mono = new MultiChannelToStereoSampleProvider(new ArraySampleProvider(48000, 1, new[] { 0.25f }));
        Array.Clear(stereo);
        Equal(2, mono.Read(stereo, 0, stereo.Length), "One mono frame must produce one stereo frame.");
        Near(0.25f, stereo[0], 0.00001f, "Mono must be copied to the left channel.");
        Near(0.25f, stereo[1], 0.00001f, "Mono must be copied to the right channel.");

        var softwareVolume = new VolumeSampleProvider(
            new ArraySampleProvider(48000, 1, new[] { 0.5f }))
        {
            Volume = 0.4f,
        };
        var volumeSample = new float[1];
        Equal(1, softwareVolume.Read(volumeSample, 0, 1), "Software volume must preserve the sample count.");
        Near(0.2f, volumeSample[0], 0.00001f,
            "Preview volume must be applied to PCM samples without calling the WinMM output-volume API.");
    }

    private static void TestBackupCatalogRecovery(string testRoot)
    {
        var gameDirectory = Path.Combine(testRoot, "BackupRecoveryGame");
        var modsDirectory = Path.Combine(gameDirectory, "mods");
        Directory.CreateDirectory(modsDirectory);
        File.WriteAllText(
            Path.Combine(gameDirectory, "config.toml"),
            "enabled = true\npriority = [\"Recovery Mod\"]\n",
            new UTF8Encoding(false));

        var database = CreateMod(modsDirectory, "Recovery Mod", enabled: true, new[]
        {
            "pv_100.song_name=Recover Me",
            "pv_100.song_name_reading=りかばーみー",
            "pv_100.song_file_name=rom/sound/pv_100.ogg",
            "pv_101.song_name=Keep Me",
            "pv_101.song_file_name=rom/sound/pv_101.ogg",
            "unrelated.setting=keep",
        });
        CreateResource(database.IncludeRoot, "rom/sound/pv_100.ogg");
        CreateResource(database.IncludeRoot, "rom/sound/pv_101.ogg");

        var initialCatalog = new SongCatalogService().Load(modsDirectory);
        var missingContribution = FindContribution(initialCatalog, 100, "Recovery Mod");
        var originalBytes = File.ReadAllBytes(database.DatabasePath);
        var originalDocument = PvDbDocument.Load(database.DatabasePath);
        var removedLineNumbers = originalDocument.Records
            .Where(record => record.PvId == 100)
            .Select(record => record.LineNumber)
            .ToHashSet();
        var removedLines = originalDocument.Lines
            .Select(line => removedLineNumbers.Contains(line.LineNumber)
                ? $"# legacy Manager removed PV 100 line {line.LineNumber}"
                : line.Content)
            .ToList();
        var removedBytes = originalDocument.Encode(removedLines);
        var backup = new SongBackupService().CreateBackup(
            missingContribution,
            originalDocument,
            originalBytes,
            removedBytes,
            "DisableSong",
            Guid.NewGuid().ToString("N"),
            removedLineNumbers.Count,
            new Dictionary<uint, bool> { [100] = false });
        True(File.Exists(backup.SnapshotPath), "A recovery history entry must contain a complete snapshot.");

        File.WriteAllBytes(database.DatabasePath, removedBytes);
        File.AppendAllText(database.DatabasePath, "\r\nexternal.setting=preserve", new UTF8Encoding(false));
        var divergentBytes = File.ReadAllBytes(database.DatabasePath);
        var divergentSha256 = SongBackupService.CalculateSha256(divergentBytes);

        var recoveredCatalog = new SongCatalogService().Load(modsDirectory);
        Equal(1, recoveredCatalog.RecoveredBackupContributionCount,
            "A Manager-disabled PV missing from the current TXT must be rebuilt from backup metadata.");
        var recoveredContribution = FindContribution(recoveredCatalog, 100, "Recovery Mod");
        True(recoveredContribution.IsDisabled && recoveredContribution.IsRecoveredFromBackup,
            "A backup-only song must be visible as an unchecked source.");
        Equal(divergentSha256, recoveredContribution.DatabaseSha256,
            "Backup-only sources must still guard writes with the current database SHA-256.");

        var restoreResult = new SongEditService().RestoreLatestDatabaseBackup(
            FindContribution(recoveredCatalog, 101, "Recovery Mod"));
        True(restoreResult.Changed, "Whole-database restore must accept a complete snapshot after history divergence.");
        True(originalBytes.SequenceEqual(File.ReadAllBytes(database.DatabasePath)),
            "Whole-database restore must recover the complete pre-disable snapshot.");
        var restoreSafetyBackup = new SongBackupService().FindBackups(database.DatabasePath)
            .First(record => record.Manifest.Operation == "RestoreDatabase");
        Equal(divergentSha256, SongBackupService.CalculateSha256(File.ReadAllBytes(restoreSafetyBackup.SnapshotPath)),
            "Whole-database restore must first preserve the divergent current file as an undo snapshot.");

        File.WriteAllBytes(database.DatabasePath, divergentBytes);
        var recoveredAgain = new SongCatalogService().Load(modsDirectory);
        recoveredContribution = FindContribution(recoveredAgain, 100, "Recovery Mod");
        var applyResult = new SongEditService().ApplyContributionStates(
            new[]
            {
                new SongContributionState
                {
                    Contribution = recoveredContribution,
                    Enabled = true,
                },
            },
            "RegressionRecoverMissingSong");
        Equal(1, applyResult.SongCount, "Rechecking a backup-only song must restore exactly one PV source.");
        var restoredDocument = PvDbDocument.Load(database.DatabasePath);
        Equal(3, restoredDocument.Records.Count(record => record.PvId == 100),
            "Every backed-up record for the recovered PV must be restored.");
        False(restoredDocument.Records.Any(record => record.PvId == 100 && record.IsManagerDisabled),
            "Recovered PV records must be active after Apply.");
        True(File.ReadAllText(database.DatabasePath).Contains("external.setting=preserve", StringComparison.Ordinal),
            "Per-song recovery must preserve unrelated external database changes.");

        File.WriteAllBytes(database.DatabasePath, divergentBytes);
        var restoreAllCatalog = new SongCatalogService().Load(modsDirectory);
        var restoreAllResult = new SongEditService().RestoreManagerDisabledSongs(
            new[] { FindContribution(restoreAllCatalog, 100, "Recovery Mod") },
            "RegressionRestoreBackupOnly");
        Equal(1, restoreAllResult.SongCount,
            "Restore Manager-disabled songs must also reinsert a backup-only PV source.");
        True(File.ReadAllText(database.DatabasePath).Contains("external.setting=preserve", StringComparison.Ordinal),
            "Restore Manager-disabled songs must preserve unrelated external database changes.");

        var finalCatalog = new SongCatalogService().Load(modsDirectory);
        Equal(0, finalCatalog.RecoveredBackupContributionCount,
            "A restored PV must return to the current-database catalog rather than remain backup-only.");
        False(FindContribution(finalCatalog, 100, "Recovery Mod").IsDisabled,
            "A restored source must be shown as checked after a fresh scan.");
        var recoveryManifest = new SongBackupService().FindBackups(database.DatabasePath)
            .First(record => record.Manifest.Operation == "RegressionRecoverMissingSong")
            .Manifest;
        True(recoveryManifest.ResultSongStates.Any(state => state.PvId == 100 && state.Enabled),
            "New backup manifests must record each affected PV's resulting checkbox state.");
    }

    private static void TestKanaCategories()
    {
        Equal("あ", SongKanaCategoryService.Classify("あいことば").Tag,
            "A-row readings must use the game's kana group.");
        Equal("か", SongKanaCategoryService.Classify("ぎおん").Tag,
            "Voiced kana must use the corresponding unvoiced row.");
        Equal("さ", SongKanaCategoryService.Classify("ジョーカー").Tag,
            "Katakana readings must be normalized before grouping.");
        Equal("た", SongKanaCategoryService.Classify("っぽい").Tag,
            "Small kana must use its gojuon row.");
        Equal("は", SongKanaCategoryService.Classify("ぱずる").Tag,
            "Semi-voiced kana must use the corresponding unvoiced row.");
        Equal("わ", SongKanaCategoryService.Classify("ん").Tag,
            "The terminal kana must use the game's final kana row.");
        Equal("わ", SongKanaCategoryService.Classify("Wake up!").Tag,
            "English readings must use the closest gojuon consonant row.");
        Equal("か", SongKanaCategoryService.Classify("Gion2").Tag,
            "Romanized voiced consonants must use the corresponding unvoiced row.");
        Equal("は", SongKanaCategoryService.Classify("hobo mizu no awa").Tag,
            "Romanized readings must remain in the gojuon groups.");
        Equal("其他", SongKanaCategoryService.Classify(null).Tag,
            "Missing readings must have an explicit fallback tag.");

        var orderedTags = new[] { "あ", "か", "さ", "た", "な", "は", "ま", "や", "ら", "わ", "4" }
            .Select(reading => SongKanaCategoryService.Classify(reading))
            .Select(category => category.SortOrder)
            .ToList();
        SequenceEqual(Enumerable.Range(0, 11), orderedTags,
            "Kana tags must sort in the same row order as the game, with fallback last.");
    }

    private static void TestStrictSongLoadouts(string gameDirectory)
    {
        var modsDirectory = Path.Combine(gameDirectory, "mods");
        var service = new SongLoadoutService();
        var originalCatalog = new SongCatalogService().Load(modsDirectory);
        var saved = service.Save("Regression Songs", originalCatalog);
        True(File.Exists(saved.FilePath), "A Songs loadout must be saved as a readable file.");
        True(service.GetLoadouts().Any(loadout => loadout.Name == "Regression Songs"),
            "Saved Songs loadouts must be discoverable after restart.");

        var editService = new SongEditService();
        _ = editService.SetContributionEnabled(FindContribution(originalCatalog, 9, "Song A"), enabled: false);
        var applyResult = service.Apply(saved, modsDirectory);
        True(applyResult.ChangedDatabaseCount == 1 && applyResult.ChangedSongCount == 1,
            "Loading a Songs loadout must restore its per-song source state.");
        False(FindContribution(new SongCatalogService().Load(modsDirectory), 9, "Song A").IsDisabled,
            "The loaded song state must be observable in a fresh scan.");

        var songAConfig = Path.Combine(modsDirectory, "Song A", "config.toml");
        var originalConfig = File.ReadAllText(songAConfig);
        File.WriteAllText(songAConfig, originalConfig.Replace("enabled = true", "enabled = false"), new UTF8Encoding(false));
        Throws<InvalidOperationException>(
            () => service.Apply(saved, modsDirectory),
            exception => exception.Message.Contains("enabled Mods do not exactly match", StringComparison.Ordinal),
            "A Songs loadout must be refused before editing when enabled Mods differ.");
        File.WriteAllText(songAConfig, originalConfig, new UTF8Encoding(false));
    }

    private static FixtureDatabase CreateMod(
        string modsDirectory,
        string modName,
        bool enabled,
        IReadOnlyList<string> databaseLines)
    {
        var modDirectory = Path.Combine(modsDirectory, modName);
        var includeRoot = Path.Combine(modDirectory, "content");
        var databasePath = Path.Combine(includeRoot, "rom", "mod_pv_db.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        File.WriteAllText(
            Path.Combine(modDirectory, "config.toml"),
            $"enabled = {enabled.ToString().ToLowerInvariant()}\ninclude = [\"content\"]\n",
            new UTF8Encoding(false));
        File.WriteAllText(databasePath, string.Join("\r\n", databaseLines), new UTF8Encoding(false));
        return new FixtureDatabase(includeRoot, databasePath);
    }

    private static void CreateResource(string includeRoot, string relativePath)
    {
        var path = Path.Combine(includeRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[] { 0x44, 0x4D, 0x4D });
    }

    private static SongContribution FindContribution(SongCatalogResult catalog, uint pvId, string modName)
    {
        var song = Single(catalog.Songs, candidate => candidate.PvId == pvId, $"PV {pvId} must exist.");
        return Single(song.Contributions, source => source.ModName == modName,
            $"PV {pvId} must have source '{modName}'.");
    }

    private static byte[] Encode(string text, Encoding encoding, bool includePreamble)
    {
        var payload = encoding.GetBytes(text);
        if (!includePreamble)
            return payload;

        var preamble = encoding.GetPreamble();
        var bytes = new byte[preamble.Length + payload.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(payload, 0, bytes, preamble.Length, payload.Length);
        return bytes;
    }

    private static T Single<T>(IEnumerable<T> source, Func<T, bool> predicate, string message)
    {
        var matches = source.Where(predicate).ToList();
        if (matches.Count != 1)
            throw new InvalidOperationException($"{message} Expected one match, found {matches.Count}.");
        assertionCount++;
        return matches[0];
    }

    private static void True(bool condition, string message)
    {
        assertionCount++;
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void False(bool condition, string message) => True(!condition, message);

    private static void Equal<T>(T expected, T actual, string message) where T : notnull
    {
        assertionCount++;
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message} Expected '{expected}', found '{actual}'.");
    }

    private static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string message)
    {
        assertionCount++;
        var expectedList = expected.ToList();
        var actualList = actual.ToList();
        if (!expectedList.SequenceEqual(actualList))
        {
            throw new InvalidOperationException(
                $"{message} Expected [{string.Join(", ", expectedList)}], found [{string.Join(", ", actualList)}].");
        }
    }

    private static void Near(float expected, float actual, float tolerance, string message)
    {
        assertionCount++;
        if (Math.Abs(expected - actual) > tolerance)
            throw new InvalidOperationException($"{message} Expected {expected}, found {actual}.");
    }

    private static void Throws<TException>(Action action, Func<TException, bool> predicate, string message)
        where TException : Exception
    {
        assertionCount++;
        try
        {
            action();
        }
        catch (TException exception) when (predicate(exception))
        {
            return;
        }

        throw new InvalidOperationException(message);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Temp fixture cleanup must not obscure the test result.
        }
        catch (UnauthorizedAccessException)
        {
            // Temp fixture cleanup must not obscure the test result.
        }
    }

    private sealed record FixtureDatabase(string IncludeRoot, string DatabasePath);

    private sealed class ArraySampleProvider : ISampleProvider
    {
        private readonly float[] samples;
        private int position;

        public ArraySampleProvider(int sampleRate, int channels, float[] samples)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            this.samples = samples;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            var available = Math.Min(count, samples.Length - position);
            Array.Copy(samples, position, buffer, offset, available);
            position += available;
            return available;
        }
    }
}
