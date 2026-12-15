using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AIPhotoManagerPro.Models;
using AIPhotoManagerPro.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AIPhotoManagerPro.Views
{
    public partial class ExifOrganizerWindow : Window
    {
        private readonly string _folder;
        private List<ImageExifInfo> _items = new();

        public ExifOrganizerWindow(string folder)
        {
            _folder = folder;
            InitializeComponent();
            UiTheme.SetWindowIcon(this);
            Opened += async (_, _) => await ScanAsync();
        }

        private async Task ScanAsync()
        {
            BtnScanExif.IsEnabled = false;
            BtnExecute.IsEnabled = false;
            PbProgress.Value = 0;

            var files = Directory.EnumerateFiles(_folder, "*.*", SearchOption.TopDirectoryOnly)
                .Where(ImageService.IsSupportedImage)
                .OrderBy(f => f, NaturalStringComparer.Instance)
                .ToList();

            LblStatus.Text = $"Đang đọc EXIF cho {files.Count} ảnh...";
            var list = new List<ImageExifInfo>(files.Count);

            await Task.Run(() =>
            {
                int done = 0;
                foreach (var f in files)
                {
                    var info = ImageService.ExtractExifMetadata(f);
                    list.Add(info);
                    done++;
                    int cur = done;
                    if (cur % 10 == 0 || cur == files.Count)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            PbProgress.Value = files.Count > 0 ? cur * 100.0 / files.Count : 100;
                            LblStatus.Text = $"Đã đọc EXIF {cur}/{files.Count} ảnh";
                        });
                    }
                }
            });

            _items = list;
            UpdateTargetFolders();
            BtnScanExif.IsEnabled = true;
            BtnExecute.IsEnabled = _items.Count > 0;
        }

        private void UpdateTargetFolders()
        {
            if (CmbRule == null || GridExif == null) return;
            int rule = CmbRule.SelectedIndex;
            foreach (var it in _items)
            {
                string safeCam = SanitizeFolder(it.EffectiveCamera);
                string dateStr = it.EffectiveDate.ToString("yyyy-MM-dd");
                string ymStr = it.EffectiveDate.ToString("yyyy-MM");
                string dayStr = it.EffectiveDate.ToString("dd");

                it.TargetFolder = rule switch
                {
                    1 => Path.Combine(ymStr, dayStr),
                    2 => safeCam,
                    3 => Path.Combine(dateStr, safeCam),
                    4 => ImageService.IsRawExtension("." + it.Extension) ? "RAW" : "JPG_CHUAN",
                    _ => dateStr
                };
            }
            GridExif.ItemsSource = null;
            GridExif.ItemsSource = _items;
        }

        private static string SanitizeFolder(string name)
        {
            string s = string.IsNullOrWhiteSpace(name) ? "Unknown_Camera" : name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                s = s.Replace(c, '_');
            return s;
        }

        private void CmbRule_Changed(object? sender, SelectionChangedEventArgs e)
        {
            if (_items.Count > 0) UpdateTargetFolders();
        }

        private async void BtnScanExif_Click(object? sender, RoutedEventArgs e) => await ScanAsync();

        private async void BtnExecute_Click(object? sender, RoutedEventArgs e)
        {
            if (_items.Count == 0) return;
            bool isCopy = CbCopyMode.IsChecked == true;
            bool yes = await ModernDialog.AskYesNoAsync(
                this,
                "Xác nhận phân loại ảnh",
                $"Bạn muốn {(isCopy ? "sao chép" : "di chuyển")} {_items.Count} ảnh vào các thư mục con theo cấu trúc dự kiến?");
            if (!yes) return;

            BtnExecute.IsEnabled = false;
            string outRoot = isCopy ? Path.Combine(_folder, "_PHAN_LOAI_EXIF") : _folder;
            int ok = 0;

            await Task.Run(() =>
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    var it = _items[i];
                    try
                    {
                        string destDir = Path.Combine(outRoot, it.TargetFolder);
                        Directory.CreateDirectory(destDir);
                        string dst = Path.Combine(destDir, it.FileName);
                        if (isCopy) File.Copy(it.FilePath, dst, overwrite: true);
                        else File.Move(it.FilePath, dst, overwrite: true);
                        ok++;
                    }
                    catch { }
                    int cur = i + 1;
                    if (cur % 10 == 0 || cur == _items.Count)
                        Dispatcher.UIThread.Post(() => PbProgress.Value = cur * 100.0 / _items.Count);
                }
            });

            await ModernDialog.ShowInfoAsync(this, "Hoàn tất phân loại EXIF", $"Đã {(isCopy ? "sao chép" : "di chuyển")} {ok}/{_items.Count} ảnh vào:\n{outRoot}");
            Close();
        }

        private void BtnClose_Click(object? sender, RoutedEventArgs e) => Close();
    }
}
