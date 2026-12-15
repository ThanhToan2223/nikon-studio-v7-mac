using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIPhotoManagerPro.Services;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AIPhotoManagerPro.Views
{
    public partial class PhotoRecoveryWindow : Window
    {
        private readonly string _initialFolder;
        private readonly ObservableCollection<RecoveredPhotoItem> _items = new();
        private CancellationTokenSource? _cts;

        public PhotoRecoveryWindow(string initialFolder = "")
        {
            _initialFolder = initialFolder;
            InitializeComponent();
            UiTheme.SetWindowIcon(this);

            GridRecovered.ItemsSource = _items;
            UpdateAdminBadge();
            RefreshDrives();

            KeyDown += (_, e) =>
            {
                if (e.Key is Key.Space or Key.C or Key.X && GridRecovered.SelectedItem is RecoveredPhotoItem it)
                {
                    it.IsSelected = !it.IsSelected;
                    e.Handled = true;
                }
            };

            Closed += (_, _) => _cts?.Cancel();
        }

        private void GridRecovered_DoubleTapped(object? sender, TappedEventArgs e)
        {
            if (GridRecovered.SelectedItem is RecoveredPhotoItem it)
                it.IsSelected = !it.IsSelected;
        }

        private void UpdateAdminBadge()
        {
            bool isAdmin = PhotoRecoveryService.IsAdministrator();
            if (isAdmin)
            {
                BadgeAdmin.Background = UiTheme.Brush("#183622");
                BadgeAdmin.BorderBrush = UiTheme.Success;
                LblAdminStatus.Text = "✔ Đang chạy quyền Admin";
                LblAdminStatus.Foreground = UiTheme.Brush("#86EFAC");
                BtnRunAsAdmin.IsVisible = false;
            }
            else
            {
                LblAdminStatus.Text = "Quyền thường (Đủ quét Thùng rác)";
            }
        }

        private void RefreshDrives()
        {
            var drives = PhotoRecoveryService.GetAvailableDrives();
            CmbDrives.ItemsSource = drives;
            if (drives.Count > 0)
            {
                int remIdx = drives.FindIndex(d => d.IsRemovable);
                CmbDrives.SelectedIndex = remIdx >= 0 ? remIdx : 0;
            }
        }

        private void BtnRefreshDrives_Click(object? sender, RoutedEventArgs e) => RefreshDrives();

        private async void BtnRunAsAdmin_Click(object? sender, RoutedEventArgs e)
        {
            bool ok = PhotoRecoveryService.RestartAsAdministrator();
            if (ok)
            {
                Environment.Exit(0);
            }
            else
            {
                await ModernDialog.ShowWarningAsync(
                    this,
                    "Không thể nâng quyền tự động",
                    PlatformHelper.IsMacOS
                        ? "Bạn có thể cấp quyền Full Disk Access cho Nikon Studio Tool V7 trong System Settings → Privacy & Security → Full Disk Access."
                        : "Vui lòng bấm chuột phải vào ứng dụng và chọn 'Run as administrator'.");
            }
        }

        private async void BtnStartScan_Click(object? sender, RoutedEventArgs e)
        {
            if (CmbDrives.SelectedItem is not DriveTargetInfo drive)
            {
                await ModernDialog.ShowWarningAsync(this, "Chưa chọn ổ đĩa", "Vui lòng chọn thẻ nhớ hoặc ổ đĩa cần quét.");
                return;
            }

            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            _items.Clear();
            ImgPreview.Source = null;
            BtnStartScan.IsEnabled = false;
            BtnStopScan.IsEnabled = true;
            PbScan.Value = 0;

            int mode = CmbScanMode.SelectedIndex;
            var progress = new Progress<RecoveryScanProgress>(p =>
            {
                PbScan.Value = p.Percent;
                LblScanStatus.Text = $"{p.StatusText} (Tìm thấy: {_items.Count} ảnh)";
            });

            Action<RecoveredPhotoItem> onItemFound = item =>
            {
                Dispatcher.UIThread.Post(() => _items.Add(item));
            };

            try
            {
                if (mode == 0)
                {
                    var found = await PhotoRecoveryService.ScanRecycleBinAsync(drive.RootPath, null, progress, ct);
                    foreach (var it in found) _items.Add(it);
                }
                else if (mode == 1)
                {
                    await PhotoRecoveryService.ScanNtfsMftAsync(drive, null, progress, onItemFound, ct);
                }
                else
                {
                    await PhotoRecoveryService.DeepScanDriveAsync(drive, true, true, true, 0, progress, onItemFound, ct);
                }

                PbScan.Value = 100;
                LblScanStatus.Text = $"Hoàn tất quét! Tìm thấy {_items.Count:N0} tệp ảnh có thể khôi phục.";
            }
            catch (OperationCanceledException)
            {
                LblScanStatus.Text = $"Đã dừng quét. Đã tìm thấy {_items.Count:N0} tệp ảnh.";
            }
            catch (UnauthorizedAccessException uex)
            {
                LblScanStatus.Text = uex.Message;
                await ModernDialog.ShowWarningAsync(this, "Cần quyền Quản trị (Admin)", uex.Message);
            }
            catch (Exception ex)
            {
                AppErrorLogService.LogException("PhotoRecovery.Scan", ex);
                LblScanStatus.Text = $"Lỗi quét: {ex.Message}";
                await ModernDialog.ShowErrorAsync(this, "Lỗi trong quá trình quét", ex.Message);
            }
            finally
            {
                BtnStartScan.IsEnabled = true;
                BtnStopScan.IsEnabled = false;
            }
        }

        private void BtnStopScan_Click(object? sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            BtnStopScan.IsEnabled = false;
        }

        private async void GridRecovered_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (GridRecovered.SelectedItem is not RecoveredPhotoItem item) return;
            LblPreviewInfo.Text = $"Tệp: {item.FileName}\nĐịnh dạng: {item.BrandLabel}\nDung lượng: {item.SizeText}\nNguồn: {item.SourceBadge}\nĐường dẫn cũ: {item.OriginalPath}";

            if (item.Thumbnail is Bitmap thumbBmp)
                ImgPreview.Source = thumbBmp;

            var full = await PhotoRecoveryService.LoadFullPreviewAsync(item);
            if (full is Bitmap fullBmp)
                ImgPreview.Source = fullBmp;
        }

        private void BtnSelectAll_Click(object? sender, RoutedEventArgs e)
        {
            foreach (var it in _items) it.IsSelected = true;
        }

        private void BtnUnselectAll_Click(object? sender, RoutedEventArgs e)
        {
            foreach (var it in _items) it.IsSelected = false;
        }

        private async void BtnRecoverSelected_Click(object? sender, RoutedEventArgs e)
        {
            var selected = _items.Where(i => i.IsSelected).ToList();
            if (selected.Count == 0)
            {
                await ModernDialog.ShowInfoAsync(this, "Chưa chọn ảnh", "Hãy tick chọn ít nhất 1 ảnh để khôi phục.");
                return;
            }

            string? destDir = await StoragePickerHelper.PickFolderAsync(this, "Chọn thư mục lưu ảnh khôi phục (KHÁC ổ đĩa nguồn)");
            if (string.IsNullOrWhiteSpace(destDir)) return;

            BtnRecoverSelected.IsEnabled = false;
            PbScan.Value = 0;

            var progress = new Progress<(int Done, int Total, string CurrentFile)>(p =>
            {
                PbScan.Value = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                LblScanStatus.Text = $"Đang khôi phục ({p.Done}/{p.Total}): {p.CurrentFile}";
            });

            try
            {
                int orgMode = Math.Clamp(CmbSaveOrg.SelectedIndex, 0, 2);
                var (ok, fail, errors) = await PhotoRecoveryService.SaveRecoveredItemsAsync(selected, destDir, progress, CancellationToken.None, orgMode);
                string msg = $"Đã khôi phục thành công {ok}/{selected.Count} tệp vào:\n{destDir}";
                if (fail > 0) msg += $"\n\nThất bại ({fail}):\n" + string.Join("\n", errors.Take(5));
                await ModernDialog.ShowInfoAsync(this, "Kết quả khôi phục ảnh", msg);
                PlatformHelper.OpenFolder(destDir);
            }
            catch (Exception ex)
            {
                await ModernDialog.ShowErrorAsync(this, "Lỗi khôi phục ảnh", ex.Message);
            }
            finally
            {
                BtnRecoverSelected.IsEnabled = true;
            }
        }

        private void BtnClose_Click(object? sender, RoutedEventArgs e) => Close();
    }
}
