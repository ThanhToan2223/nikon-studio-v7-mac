using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIPhotoManagerPro.Models;
using AIPhotoManagerPro.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AIPhotoManagerPro.Views
{
    public partial class DuplicateFinderWindow : Window
    {
        private readonly string _folder;
        private readonly string _scanMode;
        private List<DuplicateGroupViewModel> _groups = new();
        private CancellationTokenSource? _cts;

        public DuplicateFinderWindow(string folder, string scanMode = "deep")
        {
            _folder = folder;
            _scanMode = scanMode;
            InitializeComponent();
            UiTheme.SetWindowIcon(this);
            Closed += (_, _) => _cts?.Cancel();
        }

        private void SldThreshold_Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property.Name == nameof(Slider.Value) && LblThreshold != null && SldThreshold != null)
                LblThreshold.Text = $"{(int)Math.Round(SldThreshold.Value)}%";
        }

        private void UpdateMarkedCounter()
        {
            if (BtnDeleteMarked == null) return;
            int count = _groups.SelectMany(g => g.Items).Count(i => i.IsMarkedForDeletion);
            BtnDeleteMarked.Content = $"Xóa Đã Chọn ({count})";
        }

        /// <summary>
        /// 1st click selects for deletion, 2nd click deselects cleanly.
        /// </summary>
        private void Card_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is CheckBox) return;
            if (sender is Border { DataContext: DuplicateItemViewModel vm })
            {
                vm.IsMarkedForDeletion = !vm.IsMarkedForDeletion;
                UpdateMarkedCounter();
                e.Handled = true;
            }
        }

        private void ItemCheck_Changed(object? sender, RoutedEventArgs e) => UpdateMarkedCounter();

        private async void BtnScan_Click(object? sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            BtnScan.IsEnabled = false;
            _groups.Clear();
            LstGroups.ItemsSource = null;
            ItemsDuplicates.ItemsSource = null;

            int threshold = (int)Math.Round(SldThreshold.Value);
            var files = Directory.EnumerateFiles(_folder, "*.*", SearchOption.TopDirectoryOnly)
                .Where(ImageService.IsSupportedImage)
                .OrderBy(f => f, NaturalStringComparer.Instance)
                .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.FirstOrDefault(f => !ImageService.IsRawExtension(Path.GetExtension(f))) ?? g.First())
                .ToList();

            if (files.Count < 2)
            {
                LblStatus.Text = "Cần ít nhất 2 ảnh để tìm trùng lặp.";
                BtnScan.IsEnabled = true;
                return;
            }

            try
            {
                var hashes = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
                await Task.Run(() =>
                {
                    int done = 0;
                    foreach (string f in files)
                    {
                        if (ct.IsCancellationRequested) break;
                        ulong? h = ImageService.CalculateDHash(f, _scanMode);
                        if (h.HasValue) hashes[f] = h.Value;
                        done++;
                        int cur = done;
                        Dispatcher.UIThread.Post(() =>
                        {
                            PbScan.Value = (cur * 85.0) / files.Count;
                            LblStatus.Text = $"Đang phân tích ({cur}/{files.Count}): {Path.GetFileName(f)}";
                        });
                    }
                }, ct);

                var rawGroups = ImageService.FindDuplicateGroups(hashes, threshold);
                var vms = new List<DuplicateGroupViewModel>();
                for (int i = 0; i < rawGroups.Count; i++)
                {
                    var paths = rawGroups[i];
                    int minPct = 100;
                    if (paths.Count >= 2 && hashes.ContainsKey(paths[0]))
                    {
                        foreach (var p in paths.Skip(1))
                        {
                            if (hashes.ContainsKey(p))
                                minPct = Math.Min(minPct, ImageService.CalculateMatchPercentage(hashes[paths[0]], hashes[p]));
                        }
                    }

                    var items = paths.Select(p =>
                    {
                        var fi = new FileInfo(p);
                        return new DuplicateItemViewModel
                        {
                            FilePath = p,
                            FileName = fi.Name,
                            SizeBytes = fi.Length,
                            SizeMb = fi.Length / (1024.0 * 1024.0)
                        };
                    }).OrderByDescending(x => x.SizeBytes).ToList();

                    if (items.Count > 0)
                    {
                        items[0].IsRecommendedOriginal = true;
                        items[0].IsMarkedForDeletion = false;
                        for (int k = 1; k < items.Count; k++)
                            items[k].IsMarkedForDeletion = true;
                    }

                    vms.Add(new DuplicateGroupViewModel
                    {
                        GroupIndex = i,
                        MatchPercentage = minPct,
                        Items = items
                    });
                }

                _groups = vms;
                LstGroups.ItemsSource = _groups;
                PbScan.Value = 100;
                UpdateMarkedCounter();
                LblStatus.Text = _groups.Count > 0
                    ? $"Phát hiện {_groups.Count} nhóm trùng lặp ({_groups.Sum(g => g.Items.Count)} ảnh)."
                    : "Không phát hiện ảnh trùng lặp ở ngưỡng hiện tại.";

                if (_groups.Count > 0)
                    LstGroups.SelectedIndex = 0;
            }
            catch (OperationCanceledException) { }
            finally
            {
                BtnScan.IsEnabled = true;
            }
        }

        private async void LstGroups_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (LstGroups.SelectedItem is not DuplicateGroupViewModel grp) return;
            ItemsDuplicates.ItemsSource = grp.Items;

            foreach (var item in grp.Items)
            {
                if (item.Thumbnail != null) continue;
                var (bmp, w, h) = await Task.Run(() => AvaloniaImageHelper.LoadPreviewBitmap(item.FilePath, 380));
                item.Width = w;
                item.Height = h;
                item.Thumbnail = bmp;
            }
        }

        private async void BtnDeleteMarked_Click(object? sender, RoutedEventArgs e)
        {
            var marked = _groups.SelectMany(g => g.Items).Where(i => i.IsMarkedForDeletion).ToList();
            if (marked.Count == 0)
            {
                await ModernDialog.ShowInfoAsync(this, "Chưa chọn ảnh xóa", "Không có ảnh nào đang được đánh dấu xóa.");
                return;
            }

            bool yes = await ModernDialog.AskYesNoAsync(
                this,
                "Xóa an toàn ảnh trùng lặp",
                $"Xóa an toàn {marked.Count} ảnh trùng lặp đã đánh dấu?",
                isDanger: true);
            if (!yes) return;

            var paths = new List<string>();
            bool withRaw = CbDeleteLinkedRaw.IsChecked == true;
            foreach (var m in marked)
            {
                paths.Add(m.FilePath);
                if (withRaw)
                    paths.AddRange(ImageService.FindLinkedRawFiles(_folder, Path.GetFileNameWithoutExtension(m.FilePath)));
            }

            var (deleted, mode) = SafeDeleteService.DeleteFilesSafely(paths, $"Xóa {marked.Count} ảnh trùng lặp");
            await ModernDialog.ShowInfoAsync(this, "Hoàn tất", $"Đã chuyển {deleted} tệp vào {mode}.");
            Close();
        }

        private void BtnClose_Click(object? sender, RoutedEventArgs e) => Close();
    }
}
