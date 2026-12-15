using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AIPhotoManagerPro.Services;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AIPhotoManagerPro.Views
{
    public class AiPhotoQualityRow : INotifyPropertyChanged
    {
        private bool _isSelected;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        public string FilePath { get; set; } = "";
        public string FileName { get; set; } = "";
        public string BaseName { get; set; } = "";
        public FaceQualityAnalysisResult Result { get; set; } = new();

        public bool IsGood => Result.Analyzed && !Result.HasBlinking && !Result.HasHeadTurnOrGazeAway && !Result.IsBlurry && !Result.HasExposureIssue && (Result.FaceCount == 0 || Result.LookingAtCameraCount == Result.FaceCount);
        public string Verdict
        {
            get
            {
                if (!Result.Analyzed) return "Không đọc được";
                var issues = new List<string>();
                if (Result.HasBlinking) issues.Add("Nhắm mắt");
                if (Result.HasHeadTurnOrGazeAway) issues.Add("Quay mặt/Lệch");
                if (Result.IsBlurry) issues.Add("Mờ nét");
                if (Result.IsOverexposed) issues.Add("Cháy sáng");
                if (Result.IsUnderexposed) issues.Add("Quá tối");
                if (issues.Count > 0) return string.Join(", ", issues);
                return Result.FaceCount > 0 ? "Đạt (Nhìn ống kính)" : "Đạt";
            }
        }
        public string FaceCountText => $"{Result.FaceCount}";
        public string SharpnessText => $"{Result.SharpnessScore:F1}";
        public string BrightnessText => $"{Result.MeanBrightness:F0}";

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public partial class SmartQualityFilterWindow : Window
    {
        private readonly string _folder;
        private readonly List<AiPhotoQualityRow> _rows = new();
        private List<AiPhotoQualityRow> _filtered = new();
        private CancellationTokenSource? _cts;
        private CancellationTokenSource? _previewCts;

        public SmartQualityFilterWindow(string folder)
        {
            _folder = folder;
            InitializeComponent();
            UiTheme.SetWindowIcon(this);
            KeyDown += OnWindowKeyDown;
            Closed += (_, _) =>
            {
                _cts?.Cancel();
                _previewCts?.Cancel();
                DisposePreviewImage();
            };
        }

        private void DisposePreviewImage()
        {
            if (ImgPreview?.Source is Avalonia.Media.Imaging.Bitmap oldBmp)
            {
                ImgPreview.Source = null;
                try { oldBmp.Dispose(); } catch { }
            }
        }

        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key is Key.Space or Key.C or Key.X && GridAiResults.SelectedItem is AiPhotoQualityRow row)
            {
                row.IsSelected = !row.IsSelected;
                UpdateSelectedCounter();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Close();
            }
        }

        private void GridAiResults_DoubleTapped(object? sender, TappedEventArgs e)
        {
            if (e.Source is CheckBox) return;
            if (GridAiResults.SelectedItem is AiPhotoQualityRow row)
            {
                row.IsSelected = !row.IsSelected;
                UpdateSelectedCounter();
            }
        }

        private void UpdateSelectedCounter()
        {
            if (BtnDeleteSelected == null) return;
            int count = _rows.Count(r => r.IsSelected);
            BtnDeleteSelected.Content = $"Xóa Đã Chọn ({count})";
        }

        private async void BtnStartScan_Click(object? sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            _rows.Clear();
            GridAiResults.ItemsSource = null;
            BtnStartScan.IsEnabled = false;
            BtnStopScan.IsEnabled = true;

            var allFiles = Directory.EnumerateFiles(_folder, "*.*", SearchOption.TopDirectoryOnly)
                .Where(ImageService.IsSupportedImage)
                .OrderBy(f => f, NaturalStringComparer.Instance)
                .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.FirstOrDefault(f => !ImageService.IsRawExtension(Path.GetExtension(f))) ?? g.First())
                .ToList();

            int total = allFiles.Count;
            if (total == 0)
            {
                LblScanStatus.Text = "Không tìm thấy ảnh nào trong thư mục.";
                BtnStartScan.IsEnabled = true;
                BtnStopScan.IsEnabled = false;
                return;
            }

            PbScan.Value = 0;
            LblScanStatus.Text = $"Đang phân tích {total} ảnh...";

            try
            {
                int done = 0;
                await Task.Run(() =>
                {
                    foreach (string file in allFiles)
                    {
                        if (ct.IsCancellationRequested) break;
                        var analysis = FaceQualityService.AnalyzeImage(file);
                        var row = new AiPhotoQualityRow
                        {
                            FilePath = file,
                            FileName = Path.GetFileName(file),
                            BaseName = Path.GetFileNameWithoutExtension(file),
                            Result = analysis
                        };
                        row.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(UpdateSelectedCounter);

                        done++;
                        int curDone = done;
                        Dispatcher.UIThread.Post(() =>
                        {
                            _rows.Add(row);
                            PbScan.Value = (curDone * 100.0) / total;
                            LblScanStatus.Text = $"Đang phân tích ({curDone}/{total}): {row.FileName} — {row.Verdict}";
                            if (curDone % 5 == 0 || curDone == total)
                            {
                                ApplyFilter();
                                UpdateSummary();
                            }
                        });
                    }
                }, ct);
            }
            catch (OperationCanceledException) { }
            finally
            {
                ApplyFilter();
                UpdateSummary();
                UpdateSelectedCounter();
                BtnStartScan.IsEnabled = true;
                BtnStopScan.IsEnabled = false;
                LblScanStatus.Text = $"Hoàn tất phân tích {_rows.Count}/{total} ảnh.";
            }
        }

        private void BtnStopScan_Click(object? sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            BtnStopScan.IsEnabled = false;
        }

        private void UpdateSummary()
        {
            int good = _rows.Count(r => r.IsGood);
            int blink = _rows.Count(r => r.Result.HasBlinking);
            int blur = _rows.Count(r => r.Result.IsBlurry);
            LblSummary.Text = $"Tổng: {_rows.Count} | Đạt: {good} | Nhắm mắt: {blink} | Mờ: {blur}";
        }

        private void ApplyFilter()
        {
            if (CmbCategory == null || GridAiResults == null)
                return;

            int idx = CmbCategory.SelectedIndex;
            _filtered = idx switch
            {
                1 => _rows.Where(r => r.IsGood).ToList(),
                2 => _rows.Where(r => r.Result.HasBlinking).ToList(),
                3 => _rows.Where(r => r.Result.HasHeadTurnOrGazeAway).ToList(),
                4 => _rows.Where(r => r.Result.IsBlurry).ToList(),
                5 => _rows.Where(r => r.Result.HasExposureIssue).ToList(),
                6 => _rows.Where(r => r.Result.Analyzed && r.Result.FaceCount == 0).ToList(),
                _ => _rows.ToList()
            };
            GridAiResults.ItemsSource = _filtered;
        }

        private void CmbCategory_Changed(object? sender, SelectionChangedEventArgs e) => ApplyFilter();

        private void BtnSelectFiltered_Click(object? sender, RoutedEventArgs e)
        {
            foreach (var r in _filtered) r.IsSelected = true;
            UpdateSelectedCounter();
        }

        private void BtnUnselectAll_Click(object? sender, RoutedEventArgs e)
        {
            foreach (var r in _rows) r.IsSelected = false;
            UpdateSelectedCounter();
        }

        private async void GridAiResults_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            FaceOverlayCanvas.Children.Clear();
            if (GridAiResults.SelectedItem is not AiPhotoQualityRow row) return;

            _previewCts?.Cancel();
            _previewCts = new CancellationTokenSource();
            var ct = _previewCts.Token;

            try
            {
                var (bmp, _, _) = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    return AvaloniaImageHelper.LoadPreviewBitmap(row.FilePath, 1400);
                }, ct);

                if (ct.IsCancellationRequested || !ReferenceEquals(GridAiResults.SelectedItem, row))
                {
                    try { bmp?.Dispose(); } catch { }
                    return;
                }

                DisposePreviewImage();
                ImgPreview.Source = bmp;

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!ct.IsCancellationRequested && ReferenceEquals(GridAiResults.SelectedItem, row))
                        FaceOverlayRenderer.Render(FaceOverlayCanvas, ImgPreview, row.Result);
                }, DispatcherPriority.Render);

                string faceNotes = row.Result.Faces.Count > 0
                    ? string.Join("  |  ", row.Result.Faces.Select(f => f.StatusLabel))
                    : "Không phát hiện khuôn mặt.";
                LblDetail.Text = $"{row.FileName}  •  {row.Verdict}\nĐộ nét: {row.Result.SharpnessScore:F1}  •  Độ sáng TB: {row.Result.MeanBrightness:F0}  •  Cháy sáng: {row.Result.HighlightClipPercent:F1}%\n{faceNotes}";
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private List<string> ExpandWithLinkedRaw(IEnumerable<AiPhotoQualityRow> rows)
        {
            var list = new List<string>();
            bool includeRaw = CbIncludeLinkedRaw.IsChecked == true;
            foreach (var r in rows)
            {
                list.Add(r.FilePath);
                if (includeRaw)
                    list.AddRange(ImageService.FindLinkedRawFiles(_folder, r.BaseName));
            }
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private async void BtnExportGood_Click(object? sender, RoutedEventArgs e)
        {
            var targets = _rows.Where(r => r.IsSelected).ToList();
            if (targets.Count == 0) targets = _rows.Where(r => r.IsGood).ToList();
            if (targets.Count == 0)
            {
                await ModernDialog.ShowInfoAsync(this, "Chưa có ảnh đạt", "Hãy chạy quét ảnh trước.");
                return;
            }

            string outDir = Path.Combine(_folder, "_ANH_AI_CHON");
            Directory.CreateDirectory(outDir);
            var files = ExpandWithLinkedRaw(targets);
            int copied = 0;
            await Task.Run(() =>
            {
                foreach (var f in files)
                {
                    try { File.Copy(f, Path.Combine(outDir, Path.GetFileName(f)), overwrite: true); copied++; } catch { }
                }
            });

            await ModernDialog.ShowInfoAsync(this, "Hoàn tất sao chép", $"Đã sao chép {copied} tệp vào:\n{outDir}");
            PlatformHelper.OpenFolder(outDir);
        }

        private async void BtnDeleteFiltered_Click(object? sender, RoutedEventArgs e)
        {
            var targets = _rows.Where(r => r.IsSelected).ToList();
            if (targets.Count == 0)
            {
                await ModernDialog.ShowInfoAsync(this, "Chưa chọn ảnh", "Hãy tick chọn ảnh (hoặc nhấn 'Chọn nhóm lọc') trước khi xóa.");
                return;
            }

            bool yes = await ModernDialog.AskYesNoAsync(
                this,
                "Xóa an toàn ảnh đã chọn",
                $"Xóa an toàn {targets.Count} ảnh đã chọn (kèm RAW nếu đang bật)?",
                isDanger: true);
            if (!yes) return;

            var paths = ExpandWithLinkedRaw(targets);
            var (deleted, mode) = SafeDeleteService.DeleteFilesSafely(paths, $"Xóa {targets.Count} ảnh từ Lọc Nét & Mặt");
            foreach (var item in targets) _rows.Remove(item);
            ApplyFilter();
            UpdateSummary();
            UpdateSelectedCounter();
            if (_filtered.Count == 0)
            {
                DisposePreviewImage();
                FaceOverlayCanvas.Children.Clear();
            }
            await ModernDialog.ShowInfoAsync(this, "Đã xóa an toàn", $"Đã chuyển {deleted} tệp vào {mode}.");
        }

        private void BtnClose_Click(object? sender, RoutedEventArgs e) => Close();
    }
}
