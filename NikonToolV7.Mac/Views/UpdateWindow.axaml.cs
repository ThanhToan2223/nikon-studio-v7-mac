using System;
using System.Runtime.InteropServices;
using System.Threading;
using AIPhotoManagerPro.Models;
using AIPhotoManagerPro.Services;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;

namespace AIPhotoManagerPro.Views
{
    public partial class UpdateWindow : Window
    {
        private readonly AppUpdateInfo _update;
        private CancellationTokenSource? _cts;

        public UpdateWindow(AppUpdateInfo update)
        {
            _update = update;
            InitializeComponent();
            UiTheme.SetWindowIcon(this);

            if (PlatformHelper.IsMacOS)
            {
                ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.PreferSystemChrome;
                MacTrafficLights.IsVisible = false;
                LblArchChip.Text = RuntimeInformation.OSArchitecture == Architecture.Arm64
                    ? "Apple Silicon"
                    : "Intel Mac";
            }
            else
            {
                ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
                MacTrafficLights.IsVisible = true;
                LblArchChip.Text = "macOS Edition";
            }

            ImgAppLogo.Source = AvaloniaImageHelper.LoadBitmapFromFile(LicenseService.GetLogoPath("logo_circle.png"), 128)
                                ?? AvaloniaImageHelper.LoadBitmapFromFile(LicenseService.GetLogoPath("logo1.png"), 128);

            LblVersionSubtitle.Text = $"Nikon Studio Tool v{update.LatestVersion} đã sẵn sàng — bạn đang dùng v{update.CurrentVersion}.";
            LblVersionPill.Text = $"v{update.CurrentVersion}  →  v{update.LatestVersion}";
            LblReleaseDate.Text = string.IsNullOrWhiteSpace(update.ReleaseDate) ? "" : $"Phát hành: {update.ReleaseDate}";
            BadgeForceUpdate.IsVisible = update.ForceUpdate;

            TxtChangelog.Text = string.IsNullOrWhiteSpace(update.Changelog)
                ? "• Cải thiện hiệu năng xử lý ảnh RAW/JPG trên macOS.\n• Sửa các lỗi nhỏ và nâng cao độ ổn định hệ thống."
                : update.Changelog;

            if (update.ForceUpdate)
                BtnClose.Content = "Thoát ứng dụng";
        }

        private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        }

        private void BtnMinimize_Click(object? sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private async void BtnUpdate_Click(object? sender, RoutedEventArgs e)
        {
            BtnUpdate.IsEnabled = false;
            BtnOpenBrowser.IsEnabled = false;
            _cts = new CancellationTokenSource();

            var progress = new Progress<AutoUpdateProgress>(p =>
            {
                PbDownload.Value = p.Percent;
                LblProgress.Text = p.StatusText;
                LblPercent.Text = p.Percent > 0 ? $"{p.Percent:0}%" : "";
            });

            try
            {
                var res = await AutoUpdateService.DownloadAndApplyAsync(_update, progress, _cts.Token);
                if (res.Success)
                {
                    LblProgress.Text = res.Message;
                    LblPercent.Text = "100%";
                    PbDownload.Value = 100;
                    if (res.ShouldShutdownApp)
                    {
                        Close();
                        Environment.Exit(0);
                        return;
                    }
                }
                else
                {
                    await ModernDialog.ShowErrorAsync(this, "Không thể tự cập nhật", res.Message);
                }
            }
            catch (Exception ex)
            {
                await ModernDialog.ShowErrorAsync(this, "Lỗi tải bản cập nhật", ex.Message);
            }
            finally
            {
                BtnUpdate.IsEnabled = true;
                BtnOpenBrowser.IsEnabled = true;
            }
        }

        private void BtnOpenBrowser_Click(object? sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_update.DownloadUrl))
                AutoUpdateService.OpenUrlInBrowser(_update.DownloadUrl);
        }

        private void BtnClose_Click(object? sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            Close();
        }
    }
}
