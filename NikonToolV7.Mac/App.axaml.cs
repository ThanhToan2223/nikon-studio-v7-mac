using System;
using System.IO;
using System.Threading.Tasks;
using AIPhotoManagerPro.Models;
using AIPhotoManagerPro.Services;
using AIPhotoManagerPro.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace AIPhotoManagerPro
{
    public partial class App : Application
    {
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            TaskScheduler.UnobservedTaskException += (_, exArgs) =>
            {
                AppErrorLogService.LogException("Background Task", exArgs.Exception);
                exArgs.SetObserved();
            };

            AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
            {
                AppErrorLogService.LogException(
                    "AppDomain Fatal",
                    exArgs.ExceptionObject as Exception,
                    exArgs.ExceptionObject?.ToString(),
                    "FATAL");
            };

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Dispatcher.UIThread.Post(async () => await RunStartupFlowAsync(desktop));
            }

            base.OnFrameworkInitializationCompleted();
        }

        private async Task RunStartupFlowAsync(IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                // 1. Check App Update
                if (await CheckAndPromptAppUpdateAsync())
                {
                    desktop.Shutdown();
                    return;
                }

                // 2. Check Server Maintenance
                var maintStatus = await LicenseService.CheckMaintenanceAsync();
                if (maintStatus.IsMaintenance)
                {
                    bool recovered = await ModernDialog.ShowMaintenanceDialogAsync(null, maintStatus);
                    if (!recovered)
                    {
                        desktop.Shutdown();
                        return;
                    }
                }

                // 3. Optional BYPASS_LOGIN=1 env var
                if (Environment.GetEnvironmentVariable("BYPASS_LOGIN") == "1")
                {
                    var defaultAuth = new LicenseValidationResult
                    {
                        Status = "SUCCESS",
                        UserName = "Khách hàng Pro",
                        ExpiryDate = "Vĩnh viễn",
                        LicenseKey = Environment.GetEnvironmentVariable("FINAL_KEY") ?? "PRO-ACTIVATED"
                    };
                    LaunchMainWindow(desktop, defaultAuth);
                    return;
                }

                // 4. Stored License Key verification
                string keyFilePath = LicenseService.GetKeyFilePath();
                if (File.Exists(keyFilePath))
                {
                    try
                    {
                        string storedKey = File.ReadAllText(keyFilePath).Trim();
                        if (!string.IsNullOrEmpty(storedKey))
                        {
                            var splash = new SplashWindow();
                            splash.Show();

                            var res = await LicenseService.VerifyKeyOnlineAsync(storedKey);
                            splash.Close();

                            if (res.Status == "SUCCESS")
                            {
                                res.LicenseKey = storedKey;
                                LaunchMainWindow(desktop, res);
                                return;
                            }
                            else if (res.Status == "CONN_ERROR")
                            {
                                var offlineAuth = new LicenseValidationResult
                                {
                                    Status = "SUCCESS",
                                    ExpiryDate = "Ngoại tuyến (Offline)",
                                    UserName = "Khách hàng",
                                    LicenseKey = storedKey
                                };
                                LaunchMainWindow(desktop, offlineAuth);
                                return;
                            }
                            else if (res.Status is "KEY_LOCKED" or "KEY_EXPIRED" or "INVALID_KEY" or "LIMIT_REACHED")
                            {
                                try { File.Delete(keyFilePath); } catch { }
                            }
                        }
                    }
                    catch { }
                }

                // 5. Welcome dialog if first time
                await CheckAndShowWelcomeAsync(null);

                // 6. Login / Activation Window
                var loginWin = new LoginWindow();
                desktop.MainWindow = loginWin;
                bool? ok = await ShowStandaloneDialogAsync(loginWin);

                if (ok == true && loginWin.ValidatedResult != null)
                {
                    LaunchMainWindow(desktop, loginWin.ValidatedResult);
                }
                else
                {
                    desktop.Shutdown();
                }
            }
            catch (Exception ex)
            {
                AppErrorLogService.LogException("StartupFlow", ex);
                await ModernDialog.ShowErrorAsync(null, "Lỗi khởi động", ex.Message);
                desktop.Shutdown();
            }
        }

        private static Task<bool?> ShowStandaloneDialogAsync(Window win)
        {
            var tcs = new TaskCompletionSource<bool?>();
            win.Closed += (_, _) =>
            {
                bool? result = win is LoginWindow lw ? lw.DialogResultValue : null;
                tcs.TrySetResult(result);
            };
            win.Show();
            return tcs.Task;
        }

        private static async Task<bool> CheckAndPromptAppUpdateAsync()
        {
            try
            {
                var update = await LicenseService.CheckUpdateAsync();
                if (update == null || !update.HasUpdate)
                    return false;

                var tcs = new TaskCompletionSource<bool>();
                var win = new UpdateWindow(update);
                win.Closed += (_, _) => tcs.TrySetResult(true);
                win.Show();
                await tcs.Task;
                return update.ForceUpdate;
            }
            catch
            {
                return false;
            }
        }

        public static async Task CheckAndShowWelcomeAsync(Window? owner)
        {
            string flagPath = LicenseService.GetWelcomeFlagPath();
            if (!File.Exists(flagPath))
            {
                try
                {
                    var welcome = new WelcomeWindow();
                    if (owner != null && owner.IsVisible)
                        await welcome.ShowDialog(owner);
                    else
                    {
                        var tcs = new TaskCompletionSource<bool>();
                        welcome.Closed += (_, _) => tcs.TrySetResult(true);
                        welcome.Show();
                        await tcs.Task;
                    }
                    string? dir = Path.GetDirectoryName(flagPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(flagPath, "WELCOME_SHOWN");
                }
                catch { }
            }
        }

        private void LaunchMainWindow(IClassicDesktopStyleApplicationLifetime desktop, LicenseValidationResult authData)
        {
            var mainWin = new MainWindow(authData);
            desktop.MainWindow = mainWin;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWin.Show();
            _ = CheckAndShowWelcomeAsync(mainWin);
            _ = mainWin.CheckServerNotificationAsync(forceShow: false);
        }
    }
}
