using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AIPhotoManagerPro.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AIPhotoManagerPro.Views
{
    public partial class WatermarkExportWindow : Window
    {
        private readonly string _folder;
        private List<string> _sampleFiles = new();
        private int _sampleIndex;
        private bool _isReady;

        public WatermarkExportWindow(string folder)
        {
            _folder = folder;
            InitializeComponent();
            UiTheme.SetWindowIcon(this);
            Opened += async (_, _) =>
            {
                _sampleFiles = Directory.EnumerateFiles(_folder, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(ImageService.IsSupportedImage)
                    .OrderBy(f => f, NaturalStringComparer.Instance)
                    .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.FirstOrDefault(f => !ImageService.IsRawExtension(Path.GetExtension(f))) ?? g.First())
                    .ToList();
                _isReady = true;
                await UpdatePreviewAsync();
            };
        }

        private WatermarkOptions BuildOptions()
        {
            int maxDim = CmbMaxDim.SelectedIndex switch
            {
                0 => 0,
                2 => 1600,
                3 => 1200,
                _ => 1920
            };

            return new WatermarkOptions
            {
                WatermarkText = TxtWatermark.Text ?? "",
                LogoImagePath = string.IsNullOrWhiteSpace(TxtLogoPath.Text) ? null : TxtLogoPath.Text,
                PositionMode = Math.Clamp(CmbPosition.SelectedIndex, 0, 4),
                TextColorMode = Math.Clamp(CmbColor.SelectedIndex, 0, 3),
                OpacityPercent = (int)Math.Round(SldOpacity.Value),
                ScalePercent = (int)Math.Round(SldScale.Value),
                StampFileName = CbStampName.IsChecked == true,
                IncludeRawWithoutJpg = CbIncludeRaw.IsChecked == true,
                MaxDimension = maxDim,
                JpegQuality = 88L
            };
        }

        private async Task UpdatePreviewAsync()
        {
            if (!_isReady || _sampleFiles.Count == 0) return;
            _sampleIndex = Math.Clamp(_sampleIndex, 0, _sampleFiles.Count - 1);
            string sample = _sampleFiles[_sampleIndex];
            LblSampleName.Text = $"Ảnh mẫu ({_sampleIndex + 1}/{_sampleFiles.Count}): {Path.GetFileName(sample)}";

            var opt = BuildOptions();
            var bmp = await Task.Run(() => AvaloniaImageHelper.RenderWatermarkedPreviewSource(sample, opt));
            ImgPreview.Source = bmp;
        }

        private async void OptionChanged(object? sender, RoutedEventArgs e)
        {
            if (_isReady) await UpdatePreviewAsync();
        }

        private void SliderChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property.Name != nameof(Slider.Value)) return;
            if (LblOpacity != null && SldOpacity != null) LblOpacity.Text = $"{(int)Math.Round(SldOpacity.Value)}%";
            if (LblScale != null && SldScale != null) LblScale.Text = $"{(int)Math.Round(SldScale.Value)}%";
        }

        private async void BtnRefreshPreview_Click(object? sender, RoutedEventArgs e) => await UpdatePreviewAsync();

        private async void BtnPickLogo_Click(object? sender, RoutedEventArgs e)
        {
            string? path = await StoragePickerHelper.PickImageFileAsync(this, "Chọn file Logo PNG trong suốt");
            if (!string.IsNullOrWhiteSpace(path))
            {
                TxtLogoPath.Text = path;
                await UpdatePreviewAsync();
            }
        }

        private async void BtnClearLogo_Click(object? sender, RoutedEventArgs e)
        {
            TxtLogoPath.Text = "";
            await UpdatePreviewAsync();
        }

        private async void BtnPrevSample_Click(object? sender, RoutedEventArgs e)
        {
            if (_sampleIndex > 0) { _sampleIndex--; await UpdatePreviewAsync(); }
        }

        private async void BtnNextSample_Click(object? sender, RoutedEventArgs e)
        {
            if (_sampleIndex < _sampleFiles.Count - 1) { _sampleIndex++; await UpdatePreviewAsync(); }
        }

        private async void BtnExportAll_Click(object? sender, RoutedEventArgs e)
        {
            if (_sampleFiles.Count == 0) return;
            var opt = BuildOptions();
            string outDir = Path.Combine(_folder, "_ANH_DONG_DAU_WATERMARK");
            Directory.CreateDirectory(outDir);

            var targets = opt.IncludeRawWithoutJpg
                ? _sampleFiles
                : _sampleFiles.Where(f => !ImageService.IsRawExtension(Path.GetExtension(f))).ToList();

            BtnExportAll.IsEnabled = false;
            PbExport.Value = 0;
            int ok = 0;

            await Task.Run(() =>
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    string src = targets[i];
                    string outPath = Path.Combine(outDir, Path.GetFileNameWithoutExtension(src) + ".jpg");
                    if (ImageService.ExportProofingImageWithWatermark(src, outPath, opt))
                        ok++;

                    int cur = i + 1;
                    Dispatcher.UIThread.Post(() =>
                    {
                        PbExport.Value = cur * 100.0 / targets.Count;
                        LblExportStatus.Text = $"Đang xuất {cur}/{targets.Count}: {Path.GetFileName(src)}";
                    });
                }
            });

            BtnExportAll.IsEnabled = true;
            LblExportStatus.Text = $"Hoàn tất! Đã xuất {ok}/{targets.Count} ảnh tại {outDir}";
            await ModernDialog.ShowInfoAsync(this, "Xuất Watermark thành công", $"Đã xuất {ok}/{targets.Count} ảnh đóng dấu tại:\n{outDir}");
            PlatformHelper.OpenFolder(outDir);
        }

        private void BtnClose_Click(object? sender, RoutedEventArgs e) => Close();
    }
}
