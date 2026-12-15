using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIPhotoManagerPro.Models;
using AIPhotoManagerPro.Services;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AIPhotoManagerPro.Views
{
    public partial class MainWindow : Window
    {
        private readonly LicenseValidationResult _authData;
        private string _currentFolder = "";
        private string _scanMode = "deep";
        private List<PhotoFileEntry> _allEntries = new();
        private ImageExifInfo? _currentExif;
        private CancellationTokenSource? _previewCts;

        public MainWindow(LicenseValidationResult authData)
        {
            _authData = authData;
            InitializeComponent();
            UiTheme.SetWindowIcon(this);

            ImageService.LoadPersistedSettings(out string? savedScan);
            if (!string.IsNullOrWhiteSpace(savedScan))
                _scanMode = savedScan;

            LblExplorerText.Text = PlatformHelper.IsMacOS ? "Finder" : "Explorer";

            // Populate compact License Info card exactly like Windows V7
            LblUserName.Text = string.IsNullOrWhiteSpace(_authData.UserName) ? "Khách hàng" : _authData.UserName;
            string key = _authData.LicenseKey ?? "";
            LblKeyShort.Text = key.Length > 12 ? $"{key[..4]}...{key[^4..]}" : (string.IsNullOrEmpty(key) ? "N/A" : key);
            string hwid = LicenseService.GetHwid();
            LblDeviceId.Text = hwid.Length > 10 ? hwid[..10] + "..." : hwid;
            LblExpiry.Text = string.IsNullOrWhiteSpace(_authData.ExpiryDate) ? "Vĩnh viễn" : _authData.ExpiryDate;

            UpdateScanModeLabel();
            AddHandler(DragDrop.DropEvent, OnWindowDrop);
            UpdateUndoButton();
            AppendLog("Hệ thống Nikon Studio v7.0 đã sẵn sàng. Chọn hoặc kéo thả thư mục ảnh để bắt đầu.");
        }

        private void AppendLog(string message)
        {
            Dispatcher.UIThread.Post(() =>
            {
                string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
                TxtConsole.Text = string.IsNullOrEmpty(TxtConsole.Text)
                    ? line
                    : TxtConsole.Text + Environment.NewLine + line;
                TxtConsole.CaretIndex = TxtConsole.Text.Length;
            });
        }

        private void UpdateScanModeLabel()
        {
            LblStatusBarScanMode.Text = string.Equals(_scanMode, "fast", StringComparison.OrdinalIgnoreCase)
                ? "Chế độ quét: MD5 Siêu tốc"
                : "Chế độ quét: Perceptual dHash 64-bit";
        }

        private async void OnWindowDrop(object? sender, DragEventArgs e)
        {
            try
            {
                var files = e.Data.GetFiles();
                if (files == null) return;
                foreach (var item in files)
                {
                    string? localPath = item.TryGetLocalPath();
                    if (string.IsNullOrWhiteSpace(localPath)) continue;
                    if (Directory.Exists(localPath))
                    {
                        await LoadFolderAsync(localPath);
                        return;
                    }
                    if (File.Exists(localPath))
                    {
                        string? dir = Path.GetDirectoryName(localPath);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            await LoadFolderAsync(dir);
                            return;
                        }
                    }
                }
            }
            catch { }
        }

        public async Task CheckServerNotificationAsync(bool forceShow)
        {
            try
            {
                var notif = await LicenseService.CheckNotificationAsync();
                if (notif == null)
                {
                    if (forceShow)
                        await ModernDialog.ShowInfoAsync(this, "Thông báo hệ thống", "Hiện không có thông báo mới từ máy chủ.");
                    return;
                }

                if (!forceShow && LicenseService.IsNotificationDismissed(notif.Signature))
                    return;

                await Dispatcher.UIThread.InvokeAsync(async () =>
                    await ModernDialog.ShowServerNotificationAsync(this, notif));
            }
            catch { }
        }

        private async Task LoadFolderAsync(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return;

            _currentFolder = folderPath;
            TxtFolderPath.Text = folderPath;
            SetBusy(true, $"Đang quét thư mục {folderPath}...");

            try
            {
                var (entries, stats) = await Task.Run(() => ScanFolder(folderPath));
                _allEntries = entries;

                LblStatJpg.Text = stats.JpgText;
                LblStatRaw.Text = stats.RawText;
                LblStatOther.Text = stats.PngAndOtherText;
                LblStatPairs.Text = stats.PairText;
                LblStatSize.Text = stats.SizeText;

                EmptyWorkspaceOverlay.IsVisible = entries.Count == 0;
                DotConnectionStatus.Fill = UiTheme.Success;

                ApplyFilter();
                SetBusy(false, $"Đã kết nối: {Path.GetFileName(folderPath)} ({entries.Count:N0} tệp • {stats.SizeText})");
                AppendLog($"Đã nạp thư mục '{folderPath}': {stats.TotalFiles:N0} tệp ({stats.JpgCount} JPG, {stats.RawCount} RAW, {stats.PairCount} cặp đồng bộ, {stats.SizeText}).");
            }
            catch (Exception ex)
            {
                AppErrorLogService.LogException("MainWindow.LoadFolder", ex);
                SetBusy(false, $"Lỗi quét thư mục: {ex.Message}");
                AppendLog($"[LỖI] Không thể đọc thư mục: {ex.Message}");
                await ModernDialog.ShowErrorAsync(this, "Lỗi đọc thư mục", ex.Message);
            }
        }

        private static (List<PhotoFileEntry> Entries, FolderStats Stats) ScanFolder(string folder)
        {
            var allFiles = Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
                .Where(ImageService.IsSupportedImage)
                .OrderBy(f => f, NaturalStringComparer.Instance)
                .ToList();

            var groupFlags = new Dictionary<string, (bool HasStd, bool HasRaw)>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in allFiles)
            {
                string baseName = Path.GetFileNameWithoutExtension(f);
                bool isRaw = ImageService.IsRawExtension(Path.GetExtension(f));
                groupFlags.TryGetValue(baseName, out var cur);
                groupFlags[baseName] = (cur.HasStd || !isRaw, cur.HasRaw || isRaw);
            }

            var stats = new FolderStats();
            var entries = new List<PhotoFileEntry>(allFiles.Count);
            int idx = 1;

            foreach (string f in allFiles)
            {
                try
                {
                    var fi = new FileInfo(f);
                    string ext = fi.Extension.ToLowerInvariant();
                    bool isRaw = ImageService.IsRawExtension(ext);
                    string baseName = Path.GetFileNameWithoutExtension(fi.Name);
                    var flags = groupFlags[baseName];
                    bool hasPair = flags.HasStd && flags.HasRaw;

                    stats.TotalBytes += fi.Length;
                    if (isRaw) stats.RawCount++;
                    else if (ext is ".jpg" or ".jpeg") stats.JpgCount++;
                    else if (ext == ".png") stats.PngCount++;
                    else stats.OtherCount++;

                    entries.Add(new PhotoFileEntry
                    {
                        Index = idx++,
                        FileName = fi.Name,
                        FullPath = f,
                        BaseName = baseName,
                        Extension = ext.TrimStart('.').ToUpperInvariant(),
                        Category = ImageService.GetFormatBrandLabel(ext),
                        PairStatus = hasPair ? "Đồng bộ cặp" : (isRaw ? "RAW đơn lẻ" : "Ảnh đơn lẻ"),
                        IsRaw = isRaw,
                        HasPair = hasPair,
                        SizeBytes = fi.Length,
                        ModifiedTime = fi.LastWriteTime
                    });
                }
                catch { }
            }

            stats.PairCount = groupFlags.Values.Count(v => v.HasStd && v.HasRaw);
            return (entries, stats);
        }

        private void ApplyFilter()
        {
            if (TxtSearch == null || CmbFilter == null || GridPhotos == null)
                return;

            string query = TxtSearch.Text?.Trim() ?? "";
            int filterIdx = CmbFilter.SelectedIndex;

            IEnumerable<PhotoFileEntry> q = _allEntries;
            if (!string.IsNullOrEmpty(query))
                q = q.Where(x => x.FileName.Contains(query, StringComparison.OrdinalIgnoreCase));

            q = filterIdx switch
            {
                1 => q.Where(x => x.IsRaw),
                2 => q.Where(x => !x.IsRaw),
                3 => q.Where(x => x.HasPair),
                4 => q.Where(x => !x.HasPair),
                _ => q
            };

            var list = q.ToList();
            GridPhotos.ItemsSource = list;
            if (LblStatusBarCount != null)
                LblStatusBarCount.Text = $"{list.Count:N0} tệp hiển thị";
        }

        private void SetBusy(bool busy, string message)
        {
            PbMain.IsVisible = busy;
            LblConnectionStatus.Text = message;
        }

        private void UpdateUndoButton()
        {
            int count = SafeDeleteService.UndoCount;
            BtnUndoDelete.IsEnabled = count > 0;
            LblToolbarUndo.Text = count > 0 ? $"Hoàn tác ({count})" : "Hoàn tác";
        }

        private async Task<bool> EnsureFolderSelectedAsync()
        {
            if (!string.IsNullOrWhiteSpace(_currentFolder) && Directory.Exists(_currentFolder))
                return true;

            string? picked = await StoragePickerHelper.PickFolderAsync(this, "Chọn thư mục ảnh để làm việc");
            if (string.IsNullOrWhiteSpace(picked)) return false;
            await LoadFolderAsync(picked);
            return true;
        }

        private List<PhotoFileEntry> GetSelectedPhotos()
        {
            var list = new List<PhotoFileEntry>();
            if (GridPhotos.SelectedItems != null)
            {
                foreach (var obj in GridPhotos.SelectedItems)
                {
                    if (obj is PhotoFileEntry entry)
                        list.Add(entry);
                }
            }
            return list;
        }

        // ==================== TOOLBAR & FOLDER ACTIONS ====================
        private async void BtnPickFolder_Click(object? sender, RoutedEventArgs e)
        {
            string? folder = await StoragePickerHelper.PickFolderAsync(this, "Chọn thư mục chứa ảnh RAW / JPG");
            if (!string.IsNullOrWhiteSpace(folder))
                await LoadFolderAsync(folder);
        }

        private async void BtnRefresh_Click(object? sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_currentFolder))
                await LoadFolderAsync(_currentFolder);
        }

        private void BtnOpenFolder_Click(object? sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_currentFolder) && Directory.Exists(_currentFolder))
                PlatformHelper.OpenFolder(_currentFolder);
        }

        private void TxtSearch_TextChanged(object? sender, TextChangedEventArgs e) => ApplyFilter();
        private void CmbFilter_SelectionChanged(object? sender, SelectionChangedEventArgs e) => ApplyFilter();

        private async void GridPhotos_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (GridPhotos.SelectedItem is not PhotoFileEntry entry)
            {
                ImgPreview.Source = null;
                LblPreviewPlaceholder.IsVisible = true;
                return;
            }

            _previewCts?.Cancel();
            _previewCts = new CancellationTokenSource();
            var ct = _previewCts.Token;

            LblInspectorQuickBadge.Text = entry.Extension;
            LblPropName.Text = entry.FileName;
            LblPropFormat.Text = entry.Category;
            LblPropPair.Text = entry.PairStatus;
            LblPropPath.Text = entry.FullPath;

            try
            {
                var (bmp, w, h, exif) = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    var (b, origW, origH) = AvaloniaImageHelper.LoadPreviewBitmap(entry.FullPath, 800);
                    ct.ThrowIfCancellationRequested();
                    var ex = ImageService.ExtractExifMetadata(entry.FullPath);
                    return (b, origW, origH, ex);
                }, ct);

                if (ct.IsCancellationRequested) return;
                _currentExif = exif;

                ImgPreview.Source = bmp;
                LblPreviewPlaceholder.IsVisible = bmp == null;

                // Exposure strip
                LblBadgeFocal.Text = string.IsNullOrWhiteSpace(exif.FocalLengthText) ? "-" : exif.FocalLengthText.Replace(" mm", "mm");
                LblBadgeAperture.Text = string.IsNullOrWhiteSpace(exif.ApertureText) ? "-" : exif.ApertureText;
                LblBadgeShutter.Text = string.IsNullOrWhiteSpace(exif.ShutterSpeedText) ? "-" : exif.ShutterSpeedText.Replace(" giây", "s");
                LblBadgeIso.Text = string.IsNullOrWhiteSpace(exif.IsoText) ? "-" : exif.IsoText.Replace("ISO ", "");

                // Section 1
                LblPropDimensions.Text = exif.Width > 0 ? exif.DimensionsText : (w > 0 ? $"{w} x {h} px" : "-");
                LblPropAspect.Text = exif.AspectRatioAndOrientationText;
                LblPropColorSpace.Text = exif.ColorAndDpiText;
                LblPropSize.Text = exif.DetailedSizeText;

                // Section 2
                LblPropMake.Text = string.IsNullOrWhiteSpace(exif.CameraMake) ? "-" : exif.CameraMake;
                LblPropModel.Text = string.IsNullOrWhiteSpace(exif.CameraModel) ? "-" : exif.CameraModel;
                LblPropLens.Text = string.IsNullOrWhiteSpace(exif.LensModel) ? "-" : exif.LensModel;
                LblPropSoftware.Text = string.IsNullOrWhiteSpace(exif.Software) ? "-" : exif.Software;
                string sa = string.Join(" / ", new[] { exif.BodySerialNumber, exif.Artist }.Where(x => !string.IsNullOrWhiteSpace(x)));
                LblPropSerialArtist.Text = string.IsNullOrWhiteSpace(sa) ? "-" : sa;

                // Section 3
                LblPropFocal.Text = exif.FullFocalLengthText;
                LblPropAperture.Text = string.IsNullOrWhiteSpace(exif.ApertureText) ? "-" : exif.ApertureText;
                LblPropShutter.Text = string.IsNullOrWhiteSpace(exif.ShutterSpeedText) ? "-" : exif.ShutterSpeedText;
                LblPropIso.Text = string.IsNullOrWhiteSpace(exif.IsoText) ? "-" : exif.IsoText;
                LblPropEv.Text = string.IsNullOrWhiteSpace(exif.ExposureBiasText) ? "-" : exif.ExposureBiasText;
                LblPropExpProgram.Text = string.IsNullOrWhiteSpace(exif.ExposureProgramText) ? "-" : exif.ExposureProgramText;
                LblPropMetering.Text = string.IsNullOrWhiteSpace(exif.MeteringModeText) ? "-" : exif.MeteringModeText;
                LblPropWb.Text = string.IsNullOrWhiteSpace(exif.WhiteBalanceText) ? "-" : exif.WhiteBalanceText;
                LblPropFlash.Text = string.IsNullOrWhiteSpace(exif.FlashText) ? "-" : exif.FlashText;

                // Section 4
                LblPropDateTaken.Text = exif.DateText;
                LblPropCreated.Text = exif.CreationTime.ToString("yyyy-MM-dd HH:mm:ss");
                LblPropModified.Text = exif.LastModified.ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private void InspectorPreview_PointerReleased(object? sender, PointerReleasedEventArgs e)
            => BtnViewSelected_Click(sender, new RoutedEventArgs());

        private void GridPhotos_DoubleTapped(object? sender, TappedEventArgs e)
            => BtnViewSelected_Click(sender, new RoutedEventArgs());

        private void BtnViewSelected_Click(object? sender, RoutedEventArgs e)
        {
            if (GridPhotos.SelectedItem is PhotoFileEntry entry && File.Exists(entry.FullPath))
            {
                var viewer = new ImageViewerWindow(entry.FullPath);
                viewer.Show(this);
            }
        }

        private async void BtnExifSelected_Click(object? sender, RoutedEventArgs e)
        {
            if (GridPhotos.SelectedItem is PhotoFileEntry entry && File.Exists(entry.FullPath))
                await ModernDialog.ShowExifDetailAsync(this, entry.FullPath);
        }

        private async void BtnCopyExif_Click(object? sender, RoutedEventArgs e)
        {
            if (_currentExif == null) return;
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard == null) return;

            var sb = new StringBuilder();
            sb.AppendLine($"File: {_currentExif.FileName} ({_currentExif.DimensionsText})");
            sb.AppendLine($"Camera: {_currentExif.EffectiveCamera} | Lens: {_currentExif.LensModel}");
            sb.AppendLine($"Exposure: {_currentExif.FocalLengthText} | {_currentExif.ApertureText} | {_currentExif.ShutterSpeedText} | {_currentExif.IsoText}");
            sb.AppendLine($"Date: {_currentExif.DateText}");
            await top.Clipboard.SetTextAsync(sb.ToString());
            AppendLog($"Đã sao chép thông số EXIF của '{_currentExif.FileName}' vào Clipboard.");
        }

        private async void BtnCopyConsole_Click(object? sender, RoutedEventArgs e)
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard != null && !string.IsNullOrEmpty(TxtConsole.Text))
                await top.Clipboard.SetTextAsync(TxtConsole.Text);
        }

        private void BtnClearConsole_Click(object? sender, RoutedEventArgs e) => TxtConsole.Text = "";

        private async void BtnRotateLeft_Click(object? sender, RoutedEventArgs e) => await RotateSelectedAsync(270);
        private async void BtnRotateRight_Click(object? sender, RoutedEventArgs e) => await RotateSelectedAsync(90);

        private async Task RotateSelectedAsync(int angle)
        {
            var selected = GetSelectedPhotos();
            if (selected.Count == 0) return;

            SetBusy(true, $"Đang xoay {selected.Count} ảnh...");
            int ok = 0;
            await Task.Run(() =>
            {
                foreach (var item in selected)
                {
                    if (item.IsRaw) continue;
                    try { ImageService.RotateImageOnDisk(item.FullPath, angle); ok++; } catch { }
                }
            });
            SetBusy(false, $"Đã xoay {ok}/{selected.Count} ảnh chuẩn.");
            AppendLog($"Đã xoay {ok}/{selected.Count} ảnh góc {angle}°.");
            if (ok > 0) await LoadFolderAsync(_currentFolder);
        }

        private async void BtnDeleteSelected_Click(object? sender, RoutedEventArgs e)
        {
            var selected = GetSelectedPhotos();
            if (selected.Count == 0) return;

            bool yes = await ModernDialog.AskYesNoAsync(
                this,
                "Xác nhận xóa tệp ảnh",
                $"Bạn muốn xóa {selected.Count} tệp đã chọn theo chế độ an toàn hiện tại?",
                isDanger: true);
            if (!yes) return;

            var (deleted, label) = SafeDeleteService.DeleteFilesSafely(selected.Select(x => x.FullPath), $"Xóa {selected.Count} ảnh từ bảng chính");
            UpdateUndoButton();
            AppendLog($"Đã xóa {deleted} tệp vào {label}.");
            await LoadFolderAsync(_currentFolder);
        }

        private async void BtnUndoDelete_Click(object? sender, RoutedEventArgs e)
        {
            var (restored, desc) = SafeDeleteService.UndoLastDelete();
            UpdateUndoButton();
            if (restored > 0)
            {
                AppendLog($"Đã hoàn tác khôi phục {restored} tệp ({desc}).");
                await ModernDialog.ShowInfoAsync(this, "Đã hoàn tác", $"Đã khôi phục {restored} tệp từ thao tác: {desc}");
                if (!string.IsNullOrWhiteSpace(_currentFolder))
                    await LoadFolderAsync(_currentFolder);
            }
        }

        // ==================== STUDIO MODULES ====================
        private async void BtnManualSort_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var win = new ManualSortWindow(_currentFolder);
            await win.ShowDialog(this);
            UpdateUndoButton();
            await LoadFolderAsync(_currentFolder);
        }

        private async void BtnSmartAiFilter_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var win = new SmartQualityFilterWindow(_currentFolder);
            await win.ShowDialog(this);
            UpdateUndoButton();
            await LoadFolderAsync(_currentFolder);
        }

        private async void BtnDuplicateFinder_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var win = new DuplicateFinderWindow(_currentFolder, _scanMode);
            await win.ShowDialog(this);
            UpdateUndoButton();
            await LoadFolderAsync(_currentFolder);
        }

        private async void BtnExifOrganizer_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var win = new ExifOrganizerWindow(_currentFolder);
            await win.ShowDialog(this);
            await LoadFolderAsync(_currentFolder);
        }

        private async void BtnWatermarkExport_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var win = new WatermarkExportWindow(_currentFolder);
            await win.ShowDialog(this);
        }

        private async void BtnClientSelection_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var win = new ClientSelectionWindow(_currentFolder);
            await win.ShowDialog(this);
        }

        private async void BtnPhotoRecovery_Click(object? sender, RoutedEventArgs e)
        {
            var win = new PhotoRecoveryWindow(_currentFolder);
            await win.ShowDialog(this);
        }

        // ==================== BATCH OPERATIONS ====================
        private async void BtnBatchRename_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var dlg = new BatchRenameDialog();
            await dlg.ShowDialog(this);
            if (!dlg.Confirmed) return;

            SetBusy(true, "Đang đổi tên hàng loạt theo cặp RAW + JPG...");
            int renamedGroups = await Task.Run(() =>
            {
                var groups = _allEntries
                    .GroupBy(x => (Path.GetDirectoryName(x.FullPath) ?? "") + "|" + x.BaseName, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new
                    {
                        Dir = Path.GetDirectoryName(g.First().FullPath) ?? _currentFolder,
                        BaseName = g.First().BaseName,
                        Time = g.Min(x => x.ModifiedTime),
                        MaxSize = g.Max(x => x.SizeBytes),
                        Files = g.ToList()
                    }).ToList();

                groups = dlg.SortMode switch
                {
                    2 => groups.OrderBy(g => g.Time).ToList(),
                    3 => groups.OrderByDescending(g => g.MaxSize).ToList(),
                    _ => groups.OrderBy(g => g.BaseName, NaturalStringComparer.Instance).ToList()
                };

                var tempMoves = new List<(string TempPath, string FinalPath)>();
                int num = 1;
                foreach (var g in groups)
                {
                    string newBase = $"{dlg.Prefix}{num:D4}";
                    foreach (var f in g.Files)
                    {
                        string ext = Path.GetExtension(f.FullPath);
                        string tmp = Path.Combine(g.Dir, $"__tmp_{Guid.NewGuid():N}{ext}");
                        string finalPath = Path.Combine(g.Dir, newBase + ext);
                        try
                        {
                            File.Move(f.FullPath, tmp);
                            tempMoves.Add((tmp, finalPath));
                        }
                        catch { }
                    }
                    num++;
                }

                foreach (var (tmp, finalPath) in tempMoves)
                {
                    try { File.Move(tmp, finalPath, overwrite: true); } catch { }
                }
                return groups.Count;
            });

            SetBusy(false, $"Đã đổi tên xong {renamedGroups:N0} nhóm ảnh.");
            AppendLog($"Đổi tên hàng loạt hoàn tất: {renamedGroups:N0} nhóm theo tiền tố '{dlg.Prefix}'.");
            await ModernDialog.ShowInfoAsync(this, "Hoàn tất đổi tên", $"Đã đổi tên thành công {renamedGroups:N0} nhóm ảnh theo tiền tố '{dlg.Prefix}'.");
            await LoadFolderAsync(_currentFolder);
        }

        private async void BtnMoveRaw_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var dlg = new MoveRawDialog();
            await dlg.ShowDialog(this);
            if (!dlg.Confirmed) return;

            SetBusy(true, "Đang tách / gom ảnh...");
            var (count, destDir) = await Task.Run(() =>
            {
                string targetSub = dlg.SelectedMode switch
                {
                    1 => Path.Combine(_currentFolder, "_ANH_RAW"),
                    2 => Path.Combine(_currentFolder, "_ANH_KHACH_CHON"),
                    _ => Path.Combine(_currentFolder, "_ANH_JPG")
                };
                Directory.CreateDirectory(targetSub);

                List<PhotoFileEntry> targets;
                if (dlg.SelectedMode == 1) targets = _allEntries.Where(x => x.IsRaw).ToList();
                else if (dlg.SelectedMode == 3) targets = _allEntries.Where(x => !x.IsRaw).ToList();
                else
                {
                    var tokens = dlg.InputText
                        .Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(t => Path.GetFileNameWithoutExtension(t.Trim()))
                        .Where(t => !string.IsNullOrWhiteSpace(t))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    targets = _allEntries.Where(x =>
                        tokens.Contains(x.BaseName) ||
                        tokens.Any(t => x.BaseName.EndsWith(t, StringComparison.OrdinalIgnoreCase))).ToList();
                }

                int moved = 0;
                foreach (var item in targets)
                {
                    try
                    {
                        string dst = Path.Combine(targetSub, item.FileName);
                        if (dlg.CopyInsteadOfMove) File.Copy(item.FullPath, dst, overwrite: true);
                        else File.Move(item.FullPath, dst, overwrite: true);
                        moved++;
                    }
                    catch { }
                }
                return (moved, targetSub);
            });

            SetBusy(false, $"Đã xử lý {count:N0} tệp ảnh.");
            AppendLog($"Đã {(dlg.CopyInsteadOfMove ? "sao chép" : "di chuyển")} {count:N0} tệp vào '{destDir}'.");
            await ModernDialog.ShowInfoAsync(this, "Hoàn tất tách ảnh", $"Đã {(dlg.CopyInsteadOfMove ? "sao chép" : "di chuyển")} {count:N0} tệp vào:\n{destDir}");
            await LoadFolderAsync(_currentFolder);
        }

        private async void BtnOrphanCleaner_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var orphans = _allEntries.Where(x => x.IsRaw && !x.HasPair).Select(x => x.FullPath).ToList();
            if (orphans.Count == 0)
            {
                await ModernDialog.ShowInfoAsync(this, "Thư mục sạch", "Không tìm thấy tệp RAW lẻ nào trong thư mục hiện tại.");
                return;
            }

            var dlg = new OrphanCleanerDialog(orphans);
            await dlg.ShowDialog(this);
            if (!dlg.Confirmed) return;

            if (dlg.MoveToSubfolderInsteadOfDelete)
            {
                string dest = Path.Combine(_currentFolder, "_RAW_MO_COI");
                Directory.CreateDirectory(dest);
                int moved = 0;
                foreach (var f in dlg.SelectedOrphanFiles)
                {
                    try { File.Move(f, Path.Combine(dest, Path.GetFileName(f)), overwrite: true); moved++; } catch { }
                }
                AppendLog($"Đã chuyển {moved} tệp RAW lẻ vào '{dest}'.");
                await ModernDialog.ShowInfoAsync(this, "Đã dọn RAW lẻ", $"Đã chuyển {moved} tệp RAW lẻ vào:\n{dest}");
            }
            else
            {
                var (deleted, modeLabel) = SafeDeleteService.DeleteFilesSafely(dlg.SelectedOrphanFiles, "Dọn ảnh RAW lẻ");
                UpdateUndoButton();
                AppendLog($"Đã xóa {deleted} tệp RAW lẻ vào {modeLabel}.");
                await ModernDialog.ShowInfoAsync(this, "Đã dọn RAW lẻ", $"Đã chuyển {deleted} tệp vào {modeLabel}.");
            }
            await LoadFolderAsync(_currentFolder);
        }

        private async void BtnRawToJpg_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            var rawFiles = _allEntries.Where(x => x.IsRaw).ToList();
            if (rawFiles.Count == 0)
            {
                await ModernDialog.ShowInfoAsync(this, "Không có tệp RAW", "Thư mục hiện tại không có tệp ảnh RAW nào để trích xuất.");
                return;
            }

            var dlg = new RawToJpgDialog(rawFiles.Count);
            await dlg.ShowDialog(this);
            if (!dlg.Confirmed) return;

            SetBusy(true, $"Đang trích xuất JPG từ {rawFiles.Count} tệp RAW...");
            string outDir = dlg.ExportToSubfolder ? Path.Combine(_currentFolder, "_XUAT_JPG_TU_RAW") : _currentFolder;
            Directory.CreateDirectory(outDir);

            int ok = await Task.Run(() =>
            {
                int done = 0;
                foreach (var r in rawFiles)
                {
                    string outJpg = Path.Combine(outDir, r.BaseName + ".jpg");
                    if (ImageService.ExtractEmbeddedJpegToFile(r.FullPath, outJpg, 95L))
                        done++;
                }
                return done;
            });

            SetBusy(false, $"Đã xuất {ok}/{rawFiles.Count} ảnh JPG.");
            AppendLog($"Xuất RAW → JPG hoàn tất: {ok}/{rawFiles.Count} tệp tại '{outDir}'.");
            await ModernDialog.ShowInfoAsync(this, "Hoàn tất xuất JPG", $"Đã trích xuất thành công {ok}/{rawFiles.Count} ảnh JPG tại:\n{outDir}");
            await LoadFolderAsync(_currentFolder);
        }

        private async void BtnExportFileList_Click(object? sender, RoutedEventArgs e)
        {
            if (!await EnsureFolderSelectedAsync()) return;
            string? savePath = await StoragePickerHelper.SaveTextFileAsync(this, "Xuất danh sách ảnh", $"DanhSachAnh_{DateTime.Now:yyyyMMdd_HHmm}.txt");
            if (string.IsNullOrWhiteSpace(savePath)) return;

            var lines = _allEntries.Select(x => $"{x.Index:D4}\t{x.FileName}\t{x.Category}\t{x.PairStatus}\t{x.SizeText}\t{x.ModifiedText}");
            File.WriteAllLines(savePath, lines, Encoding.UTF8);
            AppendLog($"Đã xuất danh sách {_allEntries.Count} tệp ảnh ra '{savePath}'.");
            await ModernDialog.ShowInfoAsync(this, "Đã xuất danh sách", $"Đã lưu danh sách {_allEntries.Count:N0} tệp ảnh tại:\n{savePath}");
        }

        private async void BtnSettings_Click(object? sender, RoutedEventArgs e)
        {
            var dlg = new SettingsDialog(_scanMode);
            await dlg.ShowDialog(this);
            if (dlg.Saved)
            {
                _scanMode = dlg.SelectedScanMode;
                UpdateScanModeLabel();
                AppendLog("Đã lưu cấu hình định dạng và hệ thống.");
                if (!string.IsNullOrWhiteSpace(_currentFolder))
                    await LoadFolderAsync(_currentFolder);
            }
        }

        private async void BtnSupport_Click(object? sender, RoutedEventArgs e)
        {
            var dlg = new SupportContactDialog(LblUserName.Text ?? _authData.UserName ?? "Khách hàng", _authData.LicenseKey ?? "");
            await dlg.ShowDialog(this);
        }

        private async void BtnLogout_Click(object? sender, RoutedEventArgs e)
        {
            bool yes = await ModernDialog.AskYesNoAsync(this, "Đăng xuất khóa bản quyền", "Xóa khóa bản quyền đã lưu trên thiết bị này và đóng ứng dụng để nhập Key mới?");
            if (!yes) return;
            try
            {
                string p = LicenseService.GetKeyFilePath();
                if (File.Exists(p)) File.Delete(p);
            }
            catch { }
            Close();
        }

        // ==================== macOS NATIVE MENU BAR HANDLERS ====================
        private void NativeMenu_PickFolder_Click(object? sender, EventArgs e) => BtnPickFolder_Click(this, new RoutedEventArgs());
        private void NativeMenu_OpenFinder_Click(object? sender, EventArgs e) => BtnOpenFolder_Click(this, new RoutedEventArgs());
        private void NativeMenu_Refresh_Click(object? sender, EventArgs e) => BtnRefresh_Click(this, new RoutedEventArgs());
        private void NativeMenu_ManualSort_Click(object? sender, EventArgs e) => BtnManualSort_Click(this, new RoutedEventArgs());
        private void NativeMenu_Duplicate_Click(object? sender, EventArgs e) => BtnDuplicateFinder_Click(this, new RoutedEventArgs());
        private void NativeMenu_SmartAi_Click(object? sender, EventArgs e) => BtnSmartAiFilter_Click(this, new RoutedEventArgs());
        private void NativeMenu_ClientWeb_Click(object? sender, EventArgs e) => BtnClientSelection_Click(this, new RoutedEventArgs());
        private void NativeMenu_Settings_Click(object? sender, EventArgs e) => BtnSettings_Click(this, new RoutedEventArgs());
        private void NativeMenu_Support_Click(object? sender, EventArgs e) => BtnSupport_Click(this, new RoutedEventArgs());
    }
}
