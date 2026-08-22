using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

#nullable enable

namespace DivaModManager.Features.Song
{
    public partial class SongTab : UserControl
    {
        private readonly SongCatalogService catalogService = new();
        private CancellationTokenSource? scanCancellation;
        private SongCatalogResult? catalog;
        private ICollectionView? songView;
        private IReadOnlyList<SongListItem> songItems = Array.Empty<SongListItem>();
        private bool isScanning;

        public SongTab()
        {
            InitializeComponent();
            if (DesignerProperties.GetIsInDesignMode(this))
                return;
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

                ApplyCatalog(result);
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
            ConflictOnlyCheckBox.IsChecked = false;
            ConflictOnlyCheckBox.IsEnabled = false;
            WarningBorder.Visibility = Visibility.Collapsed;
            StatusTextBlock.Text = "Open Songs to scan active Mods.";
            SetScanning(false);
        }

        private void ApplyCatalog(SongCatalogResult result)
        {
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

            ShowWarnings(result.Warnings);
            UpdateStatus();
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
            StatusTextBlock.Text = $"{visibleCount:N0} / {songItems.Count:N0} songs  ·  "
                + $"{catalog.ActiveMods.Count:N0} active Mods  ·  "
                + $"{catalog.FilteredMetadataContributionCount:N0} metadata/patch records filtered  ·  "
                + $"{conflictCount:N0} conflicts";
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
            LoadingTextBlock.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
            RefreshButton.IsEnabled = !scanning;
            SearchTextBox.IsEnabled = !scanning;
            ConflictOnlyCheckBox.IsEnabled = !scanning && songItems.Any(song => song.HasConflict);
            SongGrid.IsEnabled = !scanning;
            if (scanning)
                StatusTextBlock.Text = "Reading effective DML configuration and song resources...";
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
    }
}
