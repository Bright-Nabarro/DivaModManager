using DivaModManager.Common.Helpers;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

#nullable enable

namespace DivaModManager.Features.Song
{
    public partial class SongTab : UserControl
    {
        private readonly SongCatalogService catalogService = new();
        private readonly SongBackupService backupService = new();
        private readonly SongLoadoutService loadoutService = new();
        private readonly SongPreviewPlayer previewPlayer = new();
        private readonly DispatcherTimer playbackTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private CancellationTokenSource? scanCancellation;
        private SongCatalogResult? catalog;
        private ICollectionView? songView;
        private IReadOnlyList<SongListItem> songItems = Array.Empty<SongListItem>();
        private bool isScanning;
        private bool isEditing;
        private bool isSeeking;
        private bool isUpdatingLoadouts;

        public SongTab()
        {
            InitializeComponent();
            if (DesignerProperties.GetIsInDesignMode(this))
                return;

            previewPlayer.PlaybackStateChanged += PreviewPlayer_PlaybackStateChanged;
            previewPlayer.PlaybackFailed += PreviewPlayer_PlaybackFailed;
            playbackTimer.Tick += PlaybackTimer_Tick;
            playbackTimer.Start();
        }

        public async Task RefreshAsync(bool force = false)
        {
            if ((catalog != null || isScanning) && !force)
                return;

            scanCancellation?.Cancel();
            scanCancellation?.Dispose();
            var currentCancellation = new CancellationTokenSource();
            scanCancellation = currentCancellation;
            SetScanning(true);

            try
            {
                var result = await catalogService.LoadAsync(Global.ModsFolder, currentCancellation.Token);
                if (currentCancellation.IsCancellationRequested)
                    return;

                var backupResult = await Task.Run(
                    () => backupService.EnsureAutomaticBackups(result.ActiveMods),
                    currentCancellation.Token);
                if (currentCancellation.IsCancellationRequested)
                    return;

                ApplyCatalog(result, backupResult);
            }
            catch (OperationCanceledException)
            {
                // Leaving the tab or starting another refresh intentionally cancels the current scan.
            }
            catch (Exception exception)
            {
                ShowWarnings(new[] { $"Songs scan failed: {exception.Message}" });
                StatusTextBlock.Text = "Songs scan failed.";
            }
            finally
            {
                if (ReferenceEquals(scanCancellation, currentCancellation))
                    SetScanning(false);
            }
        }

        public void Deactivate()
        {
            scanCancellation?.Cancel();
            previewPlayer.Stop();
        }

        public void Clear()
        {
            scanCancellation?.Cancel();
            scanCancellation?.Dispose();
            scanCancellation = null;
            catalog = null;
            songItems = Array.Empty<SongListItem>();
            songView = null;
            SongGrid.ItemsSource = null;
            isUpdatingLoadouts = true;
            SongLoadoutBox.ItemsSource = null;
            SongLoadoutBox.Text = string.Empty;
            isUpdatingLoadouts = false;
            ConflictOnlyCheckBox.IsChecked = false;
            ConflictOnlyCheckBox.IsEnabled = false;
            WarningBorder.Visibility = Visibility.Collapsed;
            StatusTextBlock.Text = "Open Songs to scan active Mods.";
            ClearPreview();
            SetScanning(false);
        }

        private void ApplyCatalog(SongCatalogResult result, SongAutomaticBackupResult? backupResult = null)
        {
            ClearPreview();
            catalog = result;
            songItems = result.Songs
                .Select(song => new SongListItem(song))
                .OrderBy(song => song.PvId)
                .ToList();

            songView = CollectionViewSource.GetDefaultView(songItems);
            songView.Filter = FilterSong;
            using (songView.DeferRefresh())
            {
                songView.SortDescriptions.Clear();
                songView.SortDescriptions.Add(new SortDescription(nameof(SongListItem.PvId), ListSortDirection.Ascending));
            }

            SongGrid.ItemsSource = songView;
            var conflictCount = songItems.Count(song => song.HasConflict);
            ConflictOnlyCheckBox.IsEnabled = conflictCount > 0;
            if (conflictCount == 0)
                ConflictOnlyCheckBox.IsChecked = false;

            ShowWarnings(result.Warnings.Concat(backupResult?.Warnings ?? Array.Empty<string>()).ToList());
            UpdateStatus();
            if (backupResult?.CreatedCount > 0)
                StatusTextBlock.Text += $"  ·  {backupResult.CreatedCount:N0} new backups";
            RefreshLoadoutItems();
        }

        private bool FilterSong(object item)
        {
            if (item is not SongListItem song)
                return false;
            if (ConflictOnlyCheckBox.IsChecked == true && !song.HasConflict)
                return false;

            return song.Matches(SearchTextBox.Text);
        }

        private void UpdateStatus()
        {
            if (catalog == null || songView == null)
                return;

            var visibleCount = songView.Cast<object>().Count();
            var conflictCount = songItems.Count(song => song.HasConflict);
            var pendingCount = GetPendingSources().Count;
            StatusTextBlock.Text = $"{visibleCount:N0} / {songItems.Count:N0} songs  ·  "
                + $"{catalog.ActiveMods.Count:N0} active Mods  ·  "
                + $"{catalog.FilteredMetadataContributionCount:N0} metadata/patch records filtered  ·  "
                + $"{conflictCount:N0} conflicts"
                + (catalog.RecoveredBackupContributionCount > 0
                    ? $"  ·  {catalog.RecoveredBackupContributionCount:N0} recovered from backups"
                    : string.Empty)
                + (pendingCount > 0 ? $"  ·  {pendingCount:N0} pending" : string.Empty);
        }

        private void ShowWarnings(IReadOnlyList<string> warnings)
        {
            if (warnings.Count == 0)
            {
                WarningBorder.Visibility = Visibility.Collapsed;
                WarningTextBlock.Text = string.Empty;
                return;
            }

            var remaining = warnings.Count - 1;
            WarningTextBlock.Text = remaining > 0
                ? $"{warnings[0]}  (+{remaining} more scan warnings)"
                : warnings[0];
            WarningBorder.Visibility = Visibility.Visible;
        }

        private void SetScanning(bool scanning)
        {
            isScanning = scanning;
            if (scanning)
                StatusTextBlock.Text = "Reading effective DML configuration and song resources...";
            UpdateInteractionState();
        }

        private void SetEditing(bool editing, string message = "")
        {
            isEditing = editing;
            if (editing && !string.IsNullOrWhiteSpace(message))
                StatusTextBlock.Text = message;
            UpdateInteractionState();
        }

        private void UpdateInteractionState()
        {
            var busy = isScanning || isEditing;
            var pendingCount = GetPendingSources().Count;
            LoadingTextBlock.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            LoadingTextBlock.Text = isEditing ? "Updating..." : "Scanning...";
            RefreshButton.IsEnabled = !busy && pendingCount == 0;
            SearchTextBox.IsEnabled = !busy;
            ConflictOnlyCheckBox.IsEnabled = !busy && songItems.Any(song => song.HasConflict);
            RestoreDatabaseButton.IsEnabled = !busy && pendingCount == 0
                && (GetSelectedContribution()?.IsEditable == true || HasManagerDisabledSongs());
            OpenBackupsButton.IsEnabled = !busy;
            SongLoadoutBox.IsEnabled = !busy && pendingCount == 0 && catalog != null;
            SaveSongLoadoutButton.IsEnabled = !busy && pendingCount == 0 && catalog != null;
            SongGrid.IsEnabled = !busy;
            ApplySongChangesButton.IsEnabled = !busy && pendingCount > 0;
            DiscardSongChangesButton.IsEnabled = !busy && pendingCount > 0;
            ApplySongChangesButton.Content = pendingCount > 0 ? $"Apply ({pendingCount})" : "Apply";
        }

        private void RefreshLoadoutItems(string? selectedName = null)
        {
            isUpdatingLoadouts = true;
            try
            {
                var typedName = selectedName ?? SongLoadoutBox.Text;
                var loadouts = loadoutService.GetLoadouts();
                SongLoadoutBox.ItemsSource = loadouts;
                SongLoadoutBox.SelectedItem = loadouts.FirstOrDefault(loadout =>
                    loadout.Name.Equals(typedName, StringComparison.OrdinalIgnoreCase));
                SongLoadoutBox.Text = typedName;
            }
            finally
            {
                isUpdatingLoadouts = false;
            }
        }

        private async void SaveSongLoadoutButton_Click(object sender, RoutedEventArgs e)
        {
            if (catalog == null || isScanning || isEditing)
                return;

            var name = SongLoadoutBox.Text.Trim();
            var existing = loadoutService.GetLoadouts().FirstOrDefault(loadout =>
                loadout.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                var confirm = MessageBox.Show(
                    Window.GetWindow(this),
                    $"Replace the existing Songs loadout '{existing.Name}'?",
                    "Save Songs Loadout",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.OK)
                    return;
            }

            SetEditing(true, $"Saving Songs loadout '{name}'...");
            try
            {
                var saved = await Task.Run(() => loadoutService.Save(name, catalog, overwrite: existing != null));
                SetEditing(false);
                RefreshLoadoutItems(saved.Name);
                UpdateStatus();
                StatusTextBlock.Text += $"  ·  saved '{saved.Name}'";
            }
            catch (Exception exception)
            {
                SetEditing(false);
                MessageBox.Show(
                    Window.GetWindow(this),
                    exception.Message,
                    "Save Songs Loadout Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                UpdateStatus();
            }
        }

        private async void SongLoadoutBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isUpdatingLoadouts
                || isScanning
                || isEditing
                || SongLoadoutBox.SelectedItem is not SongLoadoutInfo selected)
                return;
            if (!ConfirmFirstInvasiveSongEdit())
            {
                isUpdatingLoadouts = true;
                SongLoadoutBox.SelectedItem = null;
                isUpdatingLoadouts = false;
                return;
            }

            SetEditing(true, $"Checking Songs loadout '{selected.Name}'...");
            try
            {
                var result = await Task.Run(() => loadoutService.Apply(selected, Global.ModsFolder));
                SetEditing(false);
                catalog = null;
                await RefreshAsync(force: true);
                StatusTextBlock.Text += result.ChangedSongCount > 0
                    ? $"  ·  loaded '{result.Name}' ({result.ChangedSongCount:N0} changed)"
                    : $"  ·  '{result.Name}' already active";
            }
            catch (Exception exception)
            {
                SetEditing(false);
                MessageBox.Show(
                    Window.GetWindow(this),
                    exception.Message,
                    "Load Songs Loadout Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                UpdateStatus();
            }
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await RefreshAsync(force: true);
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            songView?.Refresh();
            UpdateStatus();
        }

        private void FilterCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            songView?.Refresh();
            UpdateStatus();
        }

        private void SongEnabledCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not CheckBox checkBox || isScanning || isEditing)
                return;

            var source = checkBox.DataContext switch
            {
                SongSourceListItem sourceItem => sourceItem,
                SongListItem songItem => songItem.DirectSource,
                _ => null,
            };
            if (source?.CanEdit != true)
                return;

            source.StageEnabled(checkBox.IsChecked == true);
            e.Handled = true;
            UpdateInteractionState();
            UpdateStatus();
        }

        private async void ApplySongChangesButton_Click(object sender, RoutedEventArgs e)
        {
            if (isScanning || isEditing)
                return;

            var pending = GetPendingSources();
            if (pending.Count == 0)
                return;

            if (!ConfirmFirstInvasiveSongEdit())
                return;

            SetEditing(true, $"Applying {pending.Count:N0} pending song change(s)...");
            try
            {
                var states = pending.Select(source => new SongContributionState
                {
                    Contribution = source.Contribution,
                    Enabled = source.IsEnabled,
                }).ToList();
                await Task.Run(() => new SongEditService().ApplyContributionStates(states, "ApplyPendingSongs"));
                SetEditing(false);
                catalog = null;
                await RefreshAsync(force: true);
            }
            catch (Exception exception)
            {
                SetEditing(false);
                MessageBox.Show(
                    Window.GetWindow(this),
                    exception.Message,
                    "Song Update Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                UpdateStatus();
            }
        }

        private bool ConfirmFirstInvasiveSongEdit()
        {
            bool hasInvasiveEditHistory;
            try
            {
                hasInvasiveEditHistory = backupService.HasInvasiveEditHistory(Global.ModsFolder);
            }
            catch (Exception exception)
            {
                MessageBox.Show(
                    Window.GetWindow(this),
                    $"The Songs edit history could not be checked, so no files were changed.\n\n{exception.Message}",
                    "Songs History Check Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }

            if (hasInvasiveEditHistory)
                return true;

            return MessageBox.Show(
                Window.GetWindow(this),
                "Songs changes directly edit third-party Mod database files.\n\n"
                + "DivaModManager will create a complete backup before every changed database is replaced. "
                + "Audio, video, and DSC files are never deleted. Continue with the first Songs change?",
                "Enable Songs Editing",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) == MessageBoxResult.OK;
        }

        private void DiscardSongChangesButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var source in GetPendingSources())
                source.DiscardPendingChange();
            UpdateInteractionState();
            UpdateStatus();
        }

        private void RestoreMenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { ContextMenu: { } menu } button)
                return;

            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private async void RestoreDatabaseMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var contribution = GetSelectedContribution();
            if (isScanning || isEditing)
                return;
            if (contribution?.IsEditable != true)
            {
                MessageBox.Show(
                    Window.GetWindow(this),
                    "Select an editable song source before restoring its database backup.",
                    "Restore Song Database",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                Window.GetWindow(this),
                $"Restore the latest chain-compatible DivaModManager backup of:\n{contribution.DatabaseRelativePath}\n\n"
                + "If the file history has diverged, the newest complete verified snapshot will be used instead. "
                + "This restores the whole database snapshot and can affect more than PV "
                + $"{contribution.PvId}. The current file will be backed up first.",
                "Restore Song Database",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.OK)
                return;

            SetEditing(true, $"Restoring the database used by {contribution.ModName}...");
            try
            {
                await Task.Run(() => new SongEditService().RestoreLatestDatabaseBackup(contribution));
                SetEditing(false);
                catalog = null;
                await RefreshAsync(force: true);
            }
            catch (Exception exception)
            {
                SetEditing(false);
                MessageBox.Show(
                    Window.GetWindow(this),
                    exception.Message,
                    "Database Restore Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                UpdateStatus();
            }
        }

        private async void RestoreModSongsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var contribution = GetSelectedContribution();
            if (isScanning || isEditing)
                return;
            if (contribution == null)
            {
                MessageBox.Show(
                    Window.GetWindow(this),
                    "Select a song from the Mod whose Manager-disabled songs you want to re-enable.",
                    "Restore Mod Songs",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var targets = GetManagerDisabledContributions()
                .Where(item => item.ModName.Equals(contribution.ModName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            await RestoreManagerDisabledSongsAsync(
                targets,
                "RestoreModSongs",
                $"Re-enable {targets.Count} Manager-disabled song source(s) in '{contribution.ModName}'?");
        }

        private async void RestoreAllSongsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (isScanning || isEditing)
                return;

            var targets = GetManagerDisabledContributions().ToList();
            await RestoreManagerDisabledSongsAsync(
                targets,
                "RestoreAllSongs",
                $"Re-enable all {targets.Count} Manager-disabled editable song source(s)?\n\n"
                + "Every database will be backed up independently before it is changed.");
        }

        private async Task RestoreManagerDisabledSongsAsync(
            IReadOnlyList<SongContribution> targets,
            string operation,
            string confirmationMessage)
        {
            if (targets.Count == 0)
            {
                MessageBox.Show(
                    Window.GetWindow(this),
                    "No Manager-disabled editable song sources were found in this scope.",
                    "Restore Songs",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                Window.GetWindow(this),
                confirmationMessage,
                "Restore Songs",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.OK)
                return;

            SetEditing(true, "Restoring Manager-disabled song sources...");
            try
            {
                await Task.Run(() => new SongEditService().RestoreManagerDisabledSongs(targets, operation));
                SetEditing(false);
                catalog = null;
                await RefreshAsync(force: true);
            }
            catch (Exception exception)
            {
                SetEditing(false);
                MessageBox.Show(
                    Window.GetWindow(this),
                    exception.Message,
                    "Song Restore Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                UpdateStatus();
            }
        }

        private void OpenBackupsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(SongBackupService.BackupRoot);
                if (!ProcessHelper.TryStartProcess(SongBackupService.BackupRoot))
                    throw new InvalidOperationException("The backup folder could not be opened.");
            }
            catch (Exception exception)
            {
                MessageBox.Show(
                    Window.GetWindow(this),
                    exception.Message,
                    "Open Backups Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void SongGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateInteractionState();
            if (SongGrid.SelectedItem is SongListItem song && song.Song.EffectiveContribution != null)
                ShowPreview(song.Song.EffectiveContribution);
        }

        private SongContribution? GetSelectedContribution()
        {
            if (SongGrid.SelectedItem is not SongListItem song)
                return null;

            return song.Song.EffectiveContribution;
        }

        private IEnumerable<SongContribution> GetManagerDisabledContributions()
        {
            return songItems
                .SelectMany(song => song.Sources)
                .Select(source => source.Contribution)
                .Where(contribution => contribution.IsEditable
                    && (contribution.IsDisabled || contribution.IsPartiallyDisabled));
        }

        private List<SongSourceListItem> GetPendingSources()
        {
            return songItems
                .SelectMany(song => song.Sources)
                .Where(source => source.HasPendingChange)
                .ToList();
        }

        private bool HasManagerDisabledSongs()
        {
            return GetManagerDisabledContributions().Any();
        }

        private void PreviewSourceButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: SongSourceListItem source })
            {
                ShowPreview(source.Contribution);
                e.Handled = true;
            }
        }

        private void ShowPreview(SongContribution contribution)
        {
            previewPlayer.Stop();
            PreviewBorder.DataContext = new SongPreviewModel(contribution);
            PreviewPlaceholderTextBlock.Visibility = Visibility.Collapsed;
            PreviewScrollViewer.Visibility = Visibility.Visible;
            AudioTrackComboBox.SelectedIndex = AudioTrackComboBox.Items.Count > 0 ? 0 : -1;
            UpdateSelectedAudioTrack();
            UpdatePlaybackUi();
        }

        private void ClearPreview()
        {
            previewPlayer.Stop();
            PreviewBorder.DataContext = null;
            PreviewPlaceholderTextBlock.Visibility = Visibility.Visible;
            PreviewScrollViewer.Visibility = Visibility.Collapsed;
            AudioPathTextBlock.Text = string.Empty;
            PlaybackPositionSlider.Maximum = 0;
            PlaybackPositionSlider.Value = 0;
            PlaybackTimeTextBlock.Text = "00:00 / 00:00";
            PlayPauseButton.IsEnabled = false;
            StopPlaybackButton.IsEnabled = false;
        }

        private void AudioTrackComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selectedTrack = GetSelectedAudioTrack();
            try
            {
                if (selectedTrack == null)
                {
                    previewPlayer.Stop();
                }
                else if (!string.IsNullOrWhiteSpace(previewPlayer.CurrentFilePath)
                    && !previewPlayer.CurrentFilePath.Equals(selectedTrack.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    previewPlayer.SwitchTrackPreservingPosition(selectedTrack.FilePath);
                }
            }
            catch (Exception exception)
            {
                previewPlayer.Stop();
                MessageBox.Show(
                    Window.GetWindow(this),
                    exception.Message,
                    "Audio Preview Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }

            UpdateSelectedAudioTrack();
            UpdatePlaybackUi();
        }

        private void UpdateSelectedAudioTrack()
        {
            var selectedTrack = GetSelectedAudioTrack();
            AudioPathTextBlock.Text = selectedTrack?.RelativePath ?? "No unpacking-free audio file is available for this source.";
            PlayPauseButton.IsEnabled = selectedTrack != null;
        }

        private SongPreviewAudioTrack? GetSelectedAudioTrack()
        {
            return AudioTrackComboBox.SelectedItem as SongPreviewAudioTrack;
        }

        private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            var selectedTrack = GetSelectedAudioTrack();
            if (selectedTrack == null)
                return;

            try
            {
                previewPlayer.Toggle(selectedTrack.FilePath);
                UpdatePlaybackUi();
            }
            catch (Exception exception)
            {
                MessageBox.Show(
                    Window.GetWindow(this),
                    exception.Message,
                    "Audio Preview Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void StopPlaybackButton_Click(object sender, RoutedEventArgs e)
        {
            previewPlayer.Stop();
            UpdatePlaybackUi();
        }

        private void PlaybackPositionSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Slider slider || slider.Maximum <= slider.Minimum)
                return;

            isSeeking = true;
            slider.CaptureMouse();
            SetPlaybackSliderFromPointer(slider, e);
            e.Handled = true;
        }

        private void PlaybackPositionSlider_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!isSeeking || e.LeftButton != MouseButtonState.Pressed || sender is not Slider slider)
                return;

            SetPlaybackSliderFromPointer(slider, e);
            e.Handled = true;
        }

        private void PlaybackPositionSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!isSeeking)
                return;

            if (sender is Slider slider)
            {
                SetPlaybackSliderFromPointer(slider, e);
                isSeeking = false;
                slider.ReleaseMouseCapture();
            }
            else
            {
                isSeeking = false;
            }
            previewPlayer.Seek(TimeSpan.FromSeconds(PlaybackPositionSlider.Value));
            UpdatePlaybackUi();
            e.Handled = true;
        }

        private void PlaybackPositionSlider_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (!isSeeking)
                return;

            isSeeking = false;
            previewPlayer.Seek(TimeSpan.FromSeconds(PlaybackPositionSlider.Value));
            UpdatePlaybackUi();
        }

        private static void SetPlaybackSliderFromPointer(Slider slider, MouseEventArgs e)
        {
            if (slider.ActualWidth <= 0 || slider.Maximum <= slider.Minimum)
                return;

            var fraction = Math.Clamp(e.GetPosition(slider).X / slider.ActualWidth, 0d, 1d);
            slider.Value = slider.Minimum + ((slider.Maximum - slider.Minimum) * fraction);
        }

        private void PlaybackVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            previewPlayer.Volume = (float)(e.NewValue / 100d);
        }

        private void PlaybackTimer_Tick(object? sender, EventArgs e)
        {
            UpdatePlaybackUi();
        }

        private void PreviewPlayer_PlaybackStateChanged(object? sender, EventArgs e)
        {
            _ = Dispatcher.BeginInvoke(UpdatePlaybackUi);
        }

        private void PreviewPlayer_PlaybackFailed(object? sender, Exception exception)
        {
            _ = Dispatcher.BeginInvoke(() => MessageBox.Show(
                Window.GetWindow(this),
                exception.Message,
                "Audio Preview Failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error));
        }

        private void UpdatePlaybackUi()
        {
            var currentTime = previewPlayer.CurrentTime;
            var totalTime = previewPlayer.TotalTime;
            PlaybackPositionSlider.Maximum = Math.Max(0, totalTime.TotalSeconds);
            if (!isSeeking)
                PlaybackPositionSlider.Value = Math.Clamp(currentTime.TotalSeconds, 0, PlaybackPositionSlider.Maximum);

            PlaybackTimeTextBlock.Text = $"{FormatTime(currentTime)} / {FormatTime(totalTime)}";
            PlayPauseButton.Content = previewPlayer.PlaybackState == PlaybackState.Playing ? "Pause" : "Play";
            StopPlaybackButton.IsEnabled = !string.IsNullOrWhiteSpace(previewPlayer.CurrentFilePath);
        }

        private static string FormatTime(TimeSpan value)
        {
            return value.TotalHours >= 1
                ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}"
                : $"{value.Minutes:00}:{value.Seconds:00}";
        }
    }
}
