using System;
using System.IO;
using System.Runtime.InteropServices;
using AIPhotoManagerPro.Models;
using AIPhotoManagerPro.Services;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;

namespace AIPhotoManagerPro.Views
{
    public partial class LoginWindow : Window
    {
        public LicenseValidationResult? ValidatedResult { get; private set; }
        public bool? DialogResultValue { get; private set; }

        public LoginWindow()
        {
            InitializeComponent();
            UiTheme.SetWindowIcon(this);

            if (PlatformHelper.IsMacOS)
            {
                ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.PreferSystemChrome;
                MacTrafficLights.IsVisible = false;
                LblMacArchBadge.Text = RuntimeInformation.OSArchitecture == Architecture.Arm64
                    ? "Apple Silicon"
                    : "Intel Mac";
            }
            else
            {
                ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
                MacTrafficLights.IsVisible = true;
                LblMacArchBadge.Text = "macOS Edition";
            }

            ImgBrandLogo.Source = AvaloniaImageHelper.LoadBitmapFromFile(LicenseService.GetLogoPath("logo_circle.png"), 128)
                                  ?? AvaloniaImageHelper.LoadBitmapFromFile(LicenseService.GetLogoPath("logo1.png"), 128);
            TxtHwid.Text = LicenseService.GetHwid();

            TxtLicenseKey.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                    BtnVerify_Click(this, new RoutedEventArgs());
            };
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

        private async void BtnCopyHwid_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.Clipboard != null)
                {
                    await top.Clipboard.SetTextAsync(LicenseService.GetHwid());
                    LblVerifyStatus.Text = "Đã sao chép mã thiết bị phần cứng (HWID) vào Clipboard.";
                    LblVerifyStatus.Foreground = UiTheme.Brush("#4CC2FF");
                }
            }
            catch { }
        }

        private async void BtnPasteKey_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.Clipboard != null)
                {
                    string? txt = await top.Clipboard.GetTextAsync();
                    if (!string.IsNullOrWhiteSpace(txt))
                        TxtLicenseKey.Text = txt.Trim();
                }
            }
            catch { }
        }

        private void LblZaloSupport_Click(object? sender, PointerPressedEventArgs e)
            => PlatformHelper.OpenUrl("https://zalo.me/0788982439");

        private void LblFacebookSupport_Click(object? sender, PointerPressedEventArgs e)
            => PlatformHelper.OpenUrl("https://fb.com/10007638632869h");

        private async void BtnVerify_Click(object? sender, RoutedEventArgs e)
        {
            string key = TxtLicenseKey.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(key))
            {
                LblSystemStatus.Text = "Thiếu mã kích hoạt";
                LblVerifyStatus.Text = "Vui lòng nhập hoặc dán mã khóa bản quyền hợp lệ.";
                LblVerifyStatus.Foreground = UiTheme.Brush("#E06C75");
                return;
            }

            BtnVerify.IsEnabled = false;
            LblSystemStatus.Text = "Đang xác thực trực tuyến...";
            LblVerifyStatus.Text = "Đang kết nối máy chủ bản quyền Thanh Toan IT...";
            LblVerifyStatus.Foreground = UiTheme.GoldLight;

            try
            {
                var res = await LicenseService.VerifyKeyOnlineAsync(key, "activate");
                if (res.Status == "SUCCESS")
                {
                    res.LicenseKey = key;
                    try
                    {
                        string keyPath = LicenseService.GetKeyFilePath();
                        string? dir = Path.GetDirectoryName(keyPath);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllText(keyPath, key);
                    }
                    catch { }

                    ValidatedResult = res;
                    DialogResultValue = true;
                    Close();
                    return;
                }

                LblSystemStatus.Text = "Xác thực thất bại";
                LblVerifyStatus.Text = string.IsNullOrWhiteSpace(res.Message)
                    ? $"Mã khóa không hợp lệ ({res.Status})."
                    : res.Message;
                LblVerifyStatus.Foreground = UiTheme.Brush("#E06C75");
            }
            catch (Exception ex)
            {
                LblSystemStatus.Text = "Lỗi kết nối máy chủ";
                LblVerifyStatus.Text = ex.Message;
                LblVerifyStatus.Foreground = UiTheme.Brush("#E06C75");
            }
            finally
            {
                BtnVerify.IsEnabled = true;
            }
        }

        private void BtnExit_Click(object? sender, RoutedEventArgs e)
        {
            DialogResultValue = false;
            Close();
        }
    }
}
