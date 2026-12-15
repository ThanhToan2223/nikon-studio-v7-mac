using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIPhotoManagerPro.Models;
using AIPhotoManagerPro.Services;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AIPhotoManagerPro.Views
{
    public partial class ManualSortWindow : Window
    {
        private readonly string _folder;
        private List<ImagePairGroup> _allGroups = new();
        private List<ImagePairGroup> _visibleGroups = new();
        private CancellationTokenSource? _loadCts;

        public ManualSortWindow(string folder)
        {
            _folder = folder;
            InitializeComponent();
            UiTheme.SetWindowIcon(this);

            KeyDown += OnWindowKeyDown;
            Opened += (_, _) => LoadGroups();
            Closed += (_, _) =>
            {
                _loadCts?.Cancel();
                DisposeCurrentImage();
            };
        }

        private void DisposeCurrentImage()
        {
            if (ImgMain?.Source is Avalonia.Media.Imaging.Bitmap oldBmp)
            {
                ImgMain.Source = null;
                try { oldBmp.Dispose(); } catch { }
            }
        }

        private void LoadGroups()
        {
            var files = Directory.EnumerateFiles(_folder, "*.*", SearchOption.TopDirectoryOnly)
                .Where(ImageService.IsSupportedImage)
                .OrderBy(f => f, NaturalStringComparer.Instance)
                .ToList();

            var grouped = files.GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase);
            _allGroups = new List<ImagePairGroup>();

            foreach (var g in grouped)
            {
                var list = g.ToList();
                bool hasRaw = list.Any(f => ImageService.IsRawExtension(Path.GetExtension(f)));
                bool hasJpg = list.Any(f => !ImageService.IsRawExtension(Path.GetExtension(f)));
                var exts = list.Select(f => Path.GetExtension(f).TrimStart('.').ToUpperInvariant()).Distinct();

                _allGroups.Add(new ImagePairGroup
                {
                    BaseKey = g.Key.ToLowerInvariant(),
                    BaseName = g.Key,
                    Files = list,
                    HasRaw = hasRaw,
                    HasJpg = hasJpg,
                    FormatBadgeText = string.Join("+", exts)
                });
            }

            ApplyListFilter();
            UpdateCounts();
            if (_visibleGroups.Count > 0)
                LstGroups.SelectedIndex = 0;
        }

        private void ApplyListFilter()
        {
            if (CmbViewFilter == null || LstGroups == null)
                return;

            int idx = CmbViewFilter.SelectedIndex;
            string q = TxtFilter?.Text?.Trim() ?? "";

            IEnumerable<ImagePairGroup> query = idx switch
            {
                1 => _allGroups.Where(g => g.FlagState == 1),
                2 => _allGroups.Where(g => g.FlagState == -1),
                3 => _allGroups.Where(g => g.FlagState == 0),
                _ => _allGroups
            };

            if (!string.IsNullOrEmpty(q))
                query = query.Where(g => g.BaseName.Contains(q, StringComparison.OrdinalIgnoreCase)
                                         || g.FormatBadgeText.Contains(q, StringComparison.OrdinalIgnoreCase));

            _visibleGroups = query.ToList();
            LstGroups.ItemsSource = _visibleGroups;
        }

        private void UpdateCounts()
        {
            int picks = _allGroups.Count(g => g.FlagState == 1);
            int rejects = _allGroups.Count(g => g.FlagState == -1);
            LblCounts.Text = $"{_allGroups.Count:N0} nhóm (Chọn: {picks} | Loại: {rejects})";
            BtnExportPicked.Content = $"Copy Đã Chọn ({picks})";
            BtnDeleteRejected.Content = $"Xóa Đã Loại ({rejects})";
        }

        private string? GetPrimaryDisplayFile(ImagePairGroup g)
        {
            return g.Files.FirstOrDefault(f => !ImageService.IsRawExtension(Path.GetExtension(f)))
                   ?? g.Files.FirstOrDefault();
        }

        private async void LstGroups_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            FaceOverlayCanvas.Children.Clear();
            if (LstGroups.SelectedItem is not ImagePairGroup grp) return;

            UpdateFlagBadge(grp);
            string? path = GetPrimaryDisplayFile(grp);
            if (string.IsNullOrEmpty(path)) return;

            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;

            LblImageMeta.Text = $"Đang tải {grp.BaseName}...";
            try
            {
                var (bmp, w, h) = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    return AvaloniaImageHelper.LoadPreviewBitmap(path, 1600);
                }, ct);

                if (ct.IsCancellationRequested)
                {
                    try { bmp?.Dispose(); } catch { }
                    return;
                }
                DisposeCurrentImage();
                ImgMain.Source = bmp;
                LblImageMeta.Text = $"{grp.BaseName} [{grp.FormatBadgeText}]  •  {w}×{h} px  ({LstGroups.SelectedIndex + 1}/{_visibleGroups.Count})";
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private void UpdateFlagBadge(ImagePairGroup grp)
        {
            if (grp.FlagState == 1)
            {
                BadgeFlag.IsVisible = true;
                BadgeFlag.Background = UiTheme.Brush("#CC2EA043");
                LblFlagBadge.Text = "ĐÃ CHỌN [C]";
                LblBtnPick.Text = "Bỏ Chọn [C]";
                LblBtnReject.Text = "Loại [X]";
                LblStatusRight.Text = $"Đang chọn: {grp.BaseName} (nhấn C lần nữa để bỏ chọn)";
            }
            else if (grp.FlagState == -1)
            {
                BadgeFlag.IsVisible = true;
                BadgeFlag.Background = UiTheme.Brush("#CCC42B1C");
                LblFlagBadge.Text = "ĐÃ LOẠI [X]";
                LblBtnPick.Text = "Chọn [C]";
                LblBtnReject.Text = "Bỏ Loại [X]";
                LblStatusRight.Text = $"Đang loại: {grp.BaseName} (nhấn X lần nữa để bỏ loại)";
            }
            else
            {
                BadgeFlag.IsVisible = false;
                LblBtnPick.Text = "Chọn [C]";
                LblBtnReject.Text = "Loại [X]";
                LblStatusRight.Text = "";
            }
        }

        /// <summary>
        /// Toggle flag: pressing once sets the flag, pressing a second time on the same flag clears it back to 0.
        /// </summary>
        private void ToggleFlag(int targetFlag)
        {
            if (LstGroups.SelectedItem is not ImagePairGroup grp) return;

            bool wasAlreadySame = (targetFlag != 0 && grp.FlagState == targetFlag);
            grp.FlagState = wasAlreadySame ? 0 : targetFlag;

            UpdateFlagBadge(grp);
            UpdateCounts();

            // If a flag filter (Picked / Rejected / Unflagged) is active, refresh the filtered list cleanly
            if (CmbViewFilter != null && CmbViewFilter.SelectedIndex > 0)
            {
                int prevIdx = LstGroups.SelectedIndex;
                ApplyListFilter();
                if (_visibleGroups.Count > 0)
                {
                    LstGroups.SelectedIndex = Math.Clamp(prevIdx, 0, _visibleGroups.Count - 1);
                }
                else
                {
                    DisposeCurrentImage();
                    BadgeFlag.IsVisible = false;
                    LblImageMeta.Text = "Không còn ảnh nào trong bộ lọc này.";
                }
                return;
            }

            // Only auto-advance if enabled AND user just flagged (never auto-advance when unflagging!)
            if (!wasAlreadySame && targetFlag != 0 && CbAutoAdvance.IsChecked == true && LstGroups.SelectedIndex < _visibleGroups.Count - 1)
                LstGroups.SelectedIndex++;
        }

        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (TxtFilter.IsFocused) return;

            switch (e.Key)
            {
                case Key.Left or Key.Up:
                    BtnPrev_Click(null, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.Right or Key.Down:
                    BtnNext_Click(null, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.C or Key.P:
                    ToggleFlag(1);
                    e.Handled = true;
                    break;
                case Key.X:
                    ToggleFlag(-1);
                    e.Handled = true;
                    break;
                case Key.Z or Key.U:
                    ToggleFlag(0);
                    e.Handled = true;
                    break;
                case Key.Delete:
                    BtnDeleteCurrent_Click(null, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.F:
                    BtnExif_Click(null, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.Escape:
                    Close();
                    break;
            }
        }

        private void CmbViewFilter_Changed(object? sender, SelectionChangedEventArgs e)
        {
            if (LstGroups == null) return;
            ApplyListFilter();
            if (_visibleGroups.Count > 0) LstGroups.SelectedIndex = 0;
        }

        private void TxtFilter_TextChanged(object? sender, TextChangedEventArgs e)
        {
            if (LstGroups == null) return;
            ApplyListFilter();
            if (_visibleGroups.Count > 0) LstGroups.SelectedIndex = 0;
        }

        private void BtnPrev_Click(object? sender, RoutedEventArgs e)
        {
            if (LstGroups.SelectedIndex > 0) LstGroups.SelectedIndex--;
        }

        private void BtnNext_Click(object? sender, RoutedEventArgs e)
        {
            if (LstGroups.SelectedIndex < _visibleGroups.Count - 1) LstGroups.SelectedIndex++;
        }

        private void BtnPick_Click(object? sender, RoutedEventArgs e) => ToggleFlag(1);
        private void BtnReject_Click(object? sender, RoutedEventArgs e) => ToggleFlag(-1);
        private void BtnUnflag_Click(object? sender, RoutedEventArgs e) => ToggleFlag(0);

        private async void BtnRotateLeft_Click(object? sender, RoutedEventArgs e) => await RotateCurrentAsync(270);
        private async void BtnRotateRight_Click(object? sender, RoutedEventArgs e) => await RotateCurrentAsync(90);

        private async Task RotateCurrentAsync(int angle)
        {
            if (LstGroups.SelectedItem is not ImagePairGroup grp) return;
            string? stdFile = grp.Files.FirstOrDefault(f => !ImageService.IsRawExtension(Path.GetExtension(f)));
            if (string.IsNullOrEmpty(stdFile))
            {
                await ModernDialog.ShowInfoAsync(this, "Không thể xoay RAW trực tiếp", "Nhóm này chỉ có file RAW gốc (không ghi đè file RAW).");
                return;
            }
            try
            {
                await Task.Run(() => ImageService.RotateImageOnDisk(stdFile, angle));
                var (bmp, w, h) = await Task.Run(() => AvaloniaImageHelper.LoadPreviewBitmap(stdFile, 1600));
                if (!ReferenceEquals(LstGroups.SelectedItem, grp))
                {
                    try { bmp?.Dispose(); } catch { }
                    return;
                }
                DisposeCurrentImage();
                ImgMain.Source = bmp;
                LblImageMeta.Text = $"{grp.BaseName} [{grp.FormatBadgeText}]  •  {w}×{h} px  ({LstGroups.SelectedIndex + 1}/{_visibleGroups.Count})";
            }
            catch (Exception ex)
            {
                await ModernDialog.ShowErrorAsync(this, "Lỗi xoay ảnh", ex.Message);
            }
        }

        private async void BtnExif_Click(object? sender, RoutedEventArgs e)
        {
            if (LstGroups.SelectedItem is ImagePairGroup grp)
            {
                string? p = GetPrimaryDisplayFile(grp);
                if (!string.IsNullOrEmpty(p))
                    await ModernDialog.ShowExifDetailAsync(this, p);
            }
        }

        private async void BtnQuickAi_Click(object? sender, RoutedEventArgs e)
        {
            if (LstGroups.SelectedItem is not ImagePairGroup grp) return;
            string? p = GetPrimaryDisplayFile(grp);
            if (string.IsNullOrEmpty(p)) return;

            LblImageMeta.Text = "Đang phân tích khuôn mặt & độ nét...";
            var res = await Task.Run(() => FaceQualityService.AnalyzeImage(p));
            // Guard against user switching photo while AI was running
            if (!ReferenceEquals(LstGroups.SelectedItem, grp)) return;
            FaceOverlayRenderer.Render(FaceOverlayCanvas, ImgMain, res);
            LblImageMeta.Text = $"{grp.BaseName}  •  Mặt: {res.FaceCount}  |  Nhắm mắt: {res.ClosedEyesCount}  |  Nét: {res.SharpnessScore:F1}  |  Sáng: {res.MeanBrightness:F0}";
        }

        private async void BtnExportPicked_Click(object? sender, RoutedEventArgs e)
        {
            var picked = _allGroups.Where(g => g.FlagState == 1).ToList();
            if (picked.Count == 0)
            {
                await ModernDialog.ShowInfoAsync(this, "Chưa có ảnh đã chọn", "Nhấn phím C hoặc nút 'Chọn [C]' để đánh dấu các ảnh cần giữ lại.");
                return;
            }

            string destDir = Path.Combine(_folder, "_ANH_DA_CHON");
            Directory.CreateDirectory(destDir);
            int copiedFiles = 0;
            await Task.Run(() =>
            {
                foreach (var g in picked)
                {
                    foreach (var f in g.Files)
                    {
                        try { File.Copy(f, Path.Combine(destDir, Path.GetFileName(f)), overwrite: true); copiedFiles++; } catch { }
                    }
                }
            });

            await ModernDialog.ShowInfoAsync(this, "Hoàn tất sao chép", $"Đã sao chép {copiedFiles} tệp ({picked.Count} cặp đã chọn) vào:\n{destDir}");
            PlatformHelper.OpenFolder(destDir);
        }

        private async void BtnDeleteRejected_Click(object? sender, RoutedEventArgs e)
        {
            var rejected = _allGroups.Where(g => g.FlagState == -1).ToList();
            if (rejected.Count == 0)
            {
                await ModernDialog.ShowInfoAsync(this, "Chưa có ảnh đã loại", "Nhấn phím X hoặc nút 'Loại [X]' để đánh dấu các ảnh cần xóa.");
                return;
            }

            bool yes = await ModernDialog.AskYesNoAsync(
                this,
                "Xóa các cặp ảnh đã loại",
                $"Xóa an toàn {rejected.Count} cặp ảnh đã gắn cờ Loại [X] (gồm cả RAW + JPG)?",
                isDanger: true);
            if (!yes) return;

            var delPaths = rejected.SelectMany(g => g.Files).ToList();
            var (deleted, modeLabel) = SafeDeleteService.DeleteFilesSafely(delPaths, $"Xóa {rejected.Count} cặp ảnh loại thủ công");
            foreach (var g in rejected) _allGroups.Remove(g);
            ApplyListFilter();
            UpdateCounts();
            if (_visibleGroups.Count > 0)
            {
                LstGroups.SelectedIndex = 0;
            }
            else
            {
                DisposeCurrentImage();
                BadgeFlag.IsVisible = false;
                LblImageMeta.Text = "";
            }
            await ModernDialog.ShowInfoAsync(this, "Đã xóa an toàn", $"Đã chuyển {deleted} tệp vào {modeLabel}.");
        }

        private async void BtnDeleteCurrent_Click(object? sender, RoutedEventArgs e)
        {
            if (LstGroups.SelectedItem is not ImagePairGroup grp) return;
            int prevIdx = LstGroups.SelectedIndex;

            bool yes = await ModernDialog.AskYesNoAsync(
                this,
                "Xóa cặp ảnh hiện tại",
                $"Xóa an toàn cặp '{grp.BaseName}' ({grp.FormatBadgeText})?",
                isDanger: true);
            if (!yes) return;

            SafeDeleteService.DeleteFilesSafely(grp.Files, $"Xóa cặp {grp.BaseName}");
            _allGroups.Remove(grp);
            ApplyListFilter();
            UpdateCounts();
            if (_visibleGroups.Count > 0)
                LstGroups.SelectedIndex = Math.Clamp(prevIdx, 0, _visibleGroups.Count - 1);
            else
            {
                DisposeCurrentImage();
                BadgeFlag.IsVisible = false;
                LblImageMeta.Text = "";
            }
        }
    }
}
