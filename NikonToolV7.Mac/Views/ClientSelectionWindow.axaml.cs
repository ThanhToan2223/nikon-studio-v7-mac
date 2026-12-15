using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIPhotoManagerPro.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AIPhotoManagerPro.Views
{
    public class ClientPickDisplayRow
    {
        public int Index { get; set; }
        public string FileName { get; set; } = "";
        public string BaseName { get; set; } = "";
        public string RawStatus { get; set; } = "";
        public string Note { get; set; } = "";
    }

    public partial class ClientSelectionWindow : Window
    {
        private readonly string _folder;
        private readonly ClientSelectionServerService _lanServer = new();
        private CancellationTokenSource? _uploadCts;
        private List<WebProofingAlbumSession> _sessions = new();
        private List<ClientPickDisplayRow> _currentPicks = new();
        private string _lastClientName = "Khach_Hang";

        public ClientSelectionWindow(string folder)
        {
            _folder = folder;
            InitializeComponent();
            UiTheme.SetWindowIcon(this);

            LblFolderInfo.Text = $"Thư mục: {_folder}";
            TxtAlbumTitle.Text = Path.GetFileName(_folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            _lanServer.OnClientSubmitted += sub =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _lastClientName = sub.ClientName;
                    PopulatePicksTable(_folder, sub.ClientName, sub.SubmittedAt.ToString("HH:mm:ss"), sub.Picks);
                });
            };

            Opened += (_, _) => RefreshSessions();
            Closed += (_, _) =>
            {
                _uploadCts?.Cancel();
                _lanServer.Dispose();
            };
        }

        private void RefreshSessions(string? selectAlbumId = null)
        {
            _sessions = WebProofingClientService.LoadAllWebSessions();
            CboActiveLinks.ItemsSource = null;
            CboActiveLinks.ItemsSource = _sessions;

            if (_sessions.Count > 0)
            {
                int idx = !string.IsNullOrEmpty(selectAlbumId)
                    ? _sessions.FindIndex(s => s.AlbumId == selectAlbumId)
                    : 0;
                CboActiveLinks.SelectedIndex = idx >= 0 ? idx : 0;
            }
            else
            {
                UpdateSelectedLinkUi(null);
            }
        }

        private void UpdateSelectedLinkUi(WebProofingAlbumSession? s)
        {
            bool has = s != null;
            BtnDeleteLink.IsEnabled = has;
            BtnCopyShare.IsEnabled = has && !string.IsNullOrWhiteSpace(s!.ShareUrl);
            BtnOpenShare.IsEnabled = has && !string.IsNullOrWhiteSpace(s!.DisplayUrl);
            BtnSyncFromWeb.IsEnabled = has;
            BtnCopyShort.IsEnabled = has && !string.IsNullOrWhiteSpace(s!.ShortUrl);

            TxtShareUrl.Text = has ? s!.ShareUrl : "Chưa có link...";
            TxtShortUrl.Text = has && !string.IsNullOrWhiteSpace(s!.ShortUrl) ? s.ShortUrl : "Chưa rút gọn...";
        }

        private void CboActiveLinks_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (CboActiveLinks == null) return;
            UpdateSelectedLinkUi(CboActiveLinks.SelectedItem as WebProofingAlbumSession);
        }

        private void BtnRefreshLinks_Click(object? sender, RoutedEventArgs e) => RefreshSessions();

        private async void BtnUploadWeb_Click(object? sender, RoutedEventArgs e)
        {
            _uploadCts?.Cancel();
            _uploadCts = new CancellationTokenSource();
            BtnUploadWeb.IsEnabled = false;
            BtnCancelUpload.IsVisible = true;
            UploadProgressBar.Value = 0;

            int maxDim = CboPreviewSize.SelectedIndex switch
            {
                0 => 1000,
                2 => 1800,
                _ => 1400
            };
            int expiryHours = CboExpiry.SelectedIndex switch
            {
                0 => 24,
                1 => 48,
                2 => 72,
                3 => 120,
                _ => 168
            };

            var progress = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                UploadProgressBar.Value = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                LblServerStatus.Text = $"Đang xử lý & tải lên ({p.Done}/{p.Total}): {p.FileName}";
            });

            try
            {
                var session = await WebProofingClientService.CreateAndUploadAlbumAsync(
                    WebProofingClientService.GetSavedWebBaseUrl(),
                    WebProofingClientService.GetSavedDriveScriptUrl(),
                    _folder,
                    TxtAlbumTitle.Text?.Trim() ?? "Album Studio",
                    TxtWatermark.Text?.Trim() ?? "",
                    maxDim,
                    expiryHours,
                    CbAutoShorten.IsChecked == true,
                    progress,
                    _uploadCts.Token);

                RefreshSessions(session.AlbumId);
                UploadProgressBar.Value = 100;
                LblServerStatus.Text = $"Hoàn tất! Link gửi khách: {session.DisplayUrl}";
                await ModernDialog.ShowInfoAsync(this, "Đã tạo Link Web thành công", $"Album '{session.AlbumTitle}' đã sẵn sàng!\n\nLink gửi khách:\n{session.DisplayUrl}");
            }
            catch (OperationCanceledException)
            {
                LblServerStatus.Text = "Đã hủy tải ảnh lên Website.";
            }
            catch (Exception ex)
            {
                AppErrorLogService.LogException("ClientSelection.UploadWeb", ex);
                LblServerStatus.Text = $"Lỗi: {ex.Message}";
                await ModernDialog.ShowErrorAsync(this, "Lỗi tạo Link Web", ex.Message);
            }
            finally
            {
                BtnUploadWeb.IsEnabled = true;
                BtnCancelUpload.IsVisible = false;
            }
        }

        private void BtnCancelUpload_Click(object? sender, RoutedEventArgs e) => _uploadCts?.Cancel();

        private async void BtnCopyShare_Click(object? sender, RoutedEventArgs e)
        {
            if (CboActiveLinks.SelectedItem is not WebProofingAlbumSession s) return;
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard != null)
            {
                await top.Clipboard.SetTextAsync(s.ShareUrl);
                LblServerStatus.Text = "Đã sao chép Link Web vào Clipboard.";
            }
        }

        private void BtnOpenShare_Click(object? sender, RoutedEventArgs e)
        {
            if (CboActiveLinks.SelectedItem is WebProofingAlbumSession s && !string.IsNullOrWhiteSpace(s.DisplayUrl))
                PlatformHelper.OpenUrl(s.DisplayUrl);
        }

        private async void BtnCopyShort_Click(object? sender, RoutedEventArgs e)
        {
            if (CboActiveLinks.SelectedItem is not WebProofingAlbumSession s || string.IsNullOrWhiteSpace(s.ShortUrl)) return;
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard != null)
            {
                await top.Clipboard.SetTextAsync(s.ShortUrl);
                LblServerStatus.Text = "Đã sao chép Link rút gọn vào Clipboard.";
            }
        }

        private async void BtnDeleteLink_Click(object? sender, RoutedEventArgs e)
        {
            if (CboActiveLinks.SelectedItem is not WebProofingAlbumSession s) return;
            bool yes = await ModernDialog.AskYesNoAsync(this, "Xóa Link Album", $"Xóa vĩnh viễn Album '{s.AlbumTitle}' khỏi Website?", isDanger: true);
            if (!yes) return;
            await WebProofingClientService.DeleteAlbumOnWebAsync(s);
            RefreshSessions();
            LblServerStatus.Text = $"Đã xóa Album '{s.AlbumTitle}'.";
        }

        private void BtnLanMode_Click(object? sender, RoutedEventArgs e)
        {
            if (_lanServer.IsRunning)
            {
                _lanServer.Stop();
                BtnLanMode.Content = "Bật Link WiFi nội bộ (LAN)";
                TxtLanUrl.IsVisible = false;
                BtnCopyLan.IsVisible = false;
                LblServerStatus.Text = "Đã tắt Server WiFi nội bộ.";
                return;
            }

            try
            {
                _lanServer.Start(_folder, TxtAlbumTitle.Text?.Trim() ?? "Chọn Ảnh Studio", TxtWatermark.Text?.Trim() ?? "", 1400);
                TxtLanUrl.Text = _lanServer.LanUrl;
                TxtLanUrl.IsVisible = true;
                BtnCopyLan.IsVisible = true;
                BtnLanMode.Content = "Tắt Server WiFi nội bộ (Đang chạy)";
                LblServerStatus.Text = $"Server LAN đang chạy tại: {_lanServer.LanUrl}";
            }
            catch (Exception ex)
            {
                _ = ModernDialog.ShowErrorAsync(this, "Không thể bật Server LAN", ex.Message);
            }
        }

        private async void BtnCopyLan_Click(object? sender, RoutedEventArgs e)
        {
            if (!_lanServer.IsRunning) return;
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard != null)
            {
                await top.Clipboard.SetTextAsync(_lanServer.LanUrl);
                LblServerStatus.Text = "Đã sao chép Link LAN vào Clipboard.";
            }
        }

        private async void BtnSyncFromWeb_Click(object? sender, RoutedEventArgs e)
        {
            if (CboActiveLinks.SelectedItem is not WebProofingAlbumSession s) return;
            BtnSyncFromWeb.IsEnabled = false;
            LblServerStatus.Text = "Đang đồng bộ danh sách khách chọn từ Website...";

            try
            {
                var (hasPicks, clientName, submittedAt, picks) = await WebProofingClientService.FetchClientPicksAsync(s);
                if (!hasPicks || picks.Count == 0)
                {
                    LblServerStatus.Text = "Khách hàng chưa gửi danh sách chọn cho Album này.";
                    await ModernDialog.ShowInfoAsync(this, "Chưa có dữ liệu chọn", "Khách hàng chưa bấm gửi danh sách ảnh chọn trên Web.");
                    return;
                }

                _lastClientName = clientName;
                string srcDir = Directory.Exists(s.SourceFolder) ? s.SourceFolder : _folder;
                PopulatePicksTable(srcDir, clientName, submittedAt, picks);
                LblServerStatus.Text = $"Đã nhận {picks.Count} ảnh từ khách '{clientName}' ({submittedAt}).";
            }
            catch (Exception ex)
            {
                await ModernDialog.ShowErrorAsync(this, "Lỗi đồng bộ từ Web", ex.Message);
            }
            finally
            {
                BtnSyncFromWeb.IsEnabled = true;
            }
        }

        private async void BtnPasteList_Click(object? sender, RoutedEventArgs e)
        {
            var top = TopLevel.GetTopLevel(this);
            string? clip = top?.Clipboard != null ? await top.Clipboard.GetTextAsync() : null;
            if (string.IsNullOrWhiteSpace(clip))
            {
                await ModernDialog.ShowInfoAsync(this, "Clipboard trống", "Hãy sao chép danh sách tên/mã ảnh từ Zalo trước rồi nhấn nút này.");
                return;
            }

            var tokens = clip
                .Split(new[] { ',', ';', '\t', '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim())
                .Where(t => t.Length >= 2)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var matched = new List<ClientPickedPhoto>();
            var allFiles = Directory.EnumerateFiles(_folder, "*.*", SearchOption.TopDirectoryOnly)
                .Where(ImageService.IsSupportedImage)
                .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var tok in tokens)
            {
                string cleanTok = Path.GetFileNameWithoutExtension(tok);
                var hit = allFiles.FirstOrDefault(g =>
                    g.Key.Equals(cleanTok, StringComparison.OrdinalIgnoreCase) ||
                    g.Key.EndsWith(cleanTok, StringComparison.OrdinalIgnoreCase));
                if (hit != null && !matched.Any(m => Path.GetFileNameWithoutExtension(m.FileName).Equals(hit.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    string display = hit.FirstOrDefault(f => !ImageService.IsRawExtension(Path.GetExtension(f))) ?? hit.First();
                    matched.Add(new ClientPickedPhoto { FileName = Path.GetFileName(display), Note = "Từ danh sách Zalo" });
                }
            }

            if (matched.Count == 0)
            {
                await ModernDialog.ShowInfoAsync(this, "Không khớp tệp nào", "Không tìm thấy ảnh nào khớp với mã trong Clipboard.");
                return;
            }

            _lastClientName = "Zalo";
            PopulatePicksTable(_folder, "Danh sách Zalo", DateTime.Now.ToString("HH:mm"), matched);
        }

        private void PopulatePicksTable(string srcDir, string clientName, string timeStr, List<ClientPickedPhoto> picks)
        {
            var rows = new List<ClientPickDisplayRow>(picks.Count);
            int idx = 1;
            foreach (var p in picks)
            {
                string baseName = Path.GetFileNameWithoutExtension(p.FileName);
                var linkedRaws = Directory.Exists(srcDir) ? ImageService.FindLinkedRawFiles(srcDir, baseName) : new List<string>();
                rows.Add(new ClientPickDisplayRow
                {
                    Index = idx++,
                    FileName = p.FileName,
                    BaseName = baseName,
                    RawStatus = linkedRaws.Count > 0 ? $"Có RAW ({Path.GetExtension(linkedRaws[0]).TrimStart('.').ToUpperInvariant()})" : "Chỉ ảnh chuẩn",
                    Note = p.Note
                });
            }

            _currentPicks = rows;
            GridClientPicks.ItemsSource = null;
            GridClientPicks.ItemsSource = _currentPicks;
            LblPicksHeader.Text = $"DANH SÁCH ẢNH KHÁCH ĐÃ CHỌN ({rows.Count}) — {clientName} ({timeStr})";

            bool hasRows = rows.Count > 0;
            BtnCopyJpg.IsEnabled = hasRows;
            BtnCopyPairs.IsEnabled = hasRows;
            BtnExportTxt.IsEnabled = hasRows;
        }

        private string GetEffectiveSourceFolder()
        {
            if (CboActiveLinks.SelectedItem is WebProofingAlbumSession s && Directory.Exists(s.SourceFolder))
                return s.SourceFolder;
            return _folder;
        }

        private async void BtnCopyJpg_Click(object? sender, RoutedEventArgs e) => await CopyPickedFilesAsync(includeRaw: false);
        private async void BtnCopyPairs_Click(object? sender, RoutedEventArgs e) => await CopyPickedFilesAsync(includeRaw: true);

        private async Task CopyPickedFilesAsync(bool includeRaw)
        {
            if (_currentPicks.Count == 0) return;

            string? destDir = await StoragePickerHelper.PickFolderAsync(this, includeRaw ? "Chọn thư mục lưu cặp RAW + JPG khách chọn" : "Chọn thư mục lưu ảnh JPG khách chọn");
            if (string.IsNullOrWhiteSpace(destDir)) return;

            string srcDir = GetEffectiveSourceFolder();
            var baseSet = _currentPicks.Select(p => p.BaseName).ToHashSet(StringComparer.OrdinalIgnoreCase);

            int copied = await Task.Run(() =>
            {
                int count = 0;
                foreach (string f in Directory.EnumerateFiles(srcDir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    if (!ImageService.IsSupportedImage(f)) continue;
                    string bn = Path.GetFileNameWithoutExtension(f);
                    if (!baseSet.Contains(bn)) continue;
                    if (!includeRaw && ImageService.IsRawExtension(Path.GetExtension(f))) continue;

                    try { File.Copy(f, Path.Combine(destDir, Path.GetFileName(f)), overwrite: true); count++; } catch { }
                }
                return count;
            });

            await ModernDialog.ShowInfoAsync(this, "Hoàn tất sao chép", $"Đã sao chép {copied} tệp vào:\n{destDir}");
            PlatformHelper.OpenFolder(destDir);
        }

        private async void BtnExportTxt_Click(object? sender, RoutedEventArgs e)
        {
            if (_currentPicks.Count == 0) return;
            string? path = await StoragePickerHelper.SaveTextFileAsync(this, "Xuất danh sách ảnh khách chọn", $"KhachChon_{_lastClientName}_{DateTime.Now:yyyyMMdd}.txt");
            if (string.IsNullOrWhiteSpace(path)) return;

            var lines = _currentPicks.Select(p => string.IsNullOrWhiteSpace(p.Note)
                ? $"{p.Index:D3}\t{p.FileName}\t{p.RawStatus}"
                : $"{p.Index:D3}\t{p.FileName}\t{p.RawStatus}\tGhi chú: {p.Note}");
            File.WriteAllLines(path, lines, Encoding.UTF8);
            await ModernDialog.ShowInfoAsync(this, "Đã xuất danh sách", $"Đã lưu danh sách {_currentPicks.Count} ảnh tại:\n{path}");
        }

        private void BtnClose_Click(object? sender, RoutedEventArgs e) => Close();
    }
}
