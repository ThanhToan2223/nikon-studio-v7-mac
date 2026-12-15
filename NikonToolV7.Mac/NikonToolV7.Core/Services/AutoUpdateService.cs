using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIPhotoManagerPro.Models;

namespace AIPhotoManagerPro.Services
{
    public class AutoUpdateProgress
    {
        public double Percent { get; set; }
        public long DownloadedBytes { get; set; }
        public long TotalBytes { get; set; }
        public string StatusText { get; set; } = "";
    }

    public class AutoUpdateApplyResult
    {
        public bool Success { get; set; }
        public bool ShouldShutdownApp { get; set; }
        public bool OpenedInBrowserFallback { get; set; }
        public string Message { get; set; } = "";
    }

    public static class AutoUpdateService
    {
        private static readonly HttpClient _downloadClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(20)
        };

        static AutoUpdateService()
        {
            _downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd(
                PlatformHelper.IsMacOS
                    ? "Mozilla/5.0 (Macintosh; Intel Mac OS X 14_0) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36"
                    : "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
            _downloadClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            return $"{bytes / (1024.0 * 1024.0):F2} MB";
        }

        public static async Task<AutoUpdateApplyResult> DownloadAndApplyAsync(
            AppUpdateInfo update,
            IProgress<AutoUpdateProgress>? progress,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(update.DownloadUrl))
            {
                return new AutoUpdateApplyResult
                {
                    Success = false,
                    Message = "Máy chủ chưa cấu hình đường dẫn tải bản cập nhật (download_url)."
                };
            }

            string url = update.DownloadUrl.Trim();
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url.TrimStart('/');
            }

            progress?.Report(new AutoUpdateProgress
            {
                Percent = 0,
                StatusText = "Đang kết nối máy chủ tải bản cập nhật..."
            });

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await _downloadClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            if (!response.IsSuccessStatusCode)
            {
                return new AutoUpdateApplyResult
                {
                    Success = false,
                    Message = $"Máy chủ trả về lỗi HTTP {(int)response.StatusCode} khi tải tệp cập nhật."
                };
            }

            string contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
            {
                OpenUrlInBrowser(url);
                return new AutoUpdateApplyResult
                {
                    Success = true,
                    OpenedInBrowserFallback = true,
                    ShouldShutdownApp = false,
                    Message = "Đường dẫn là trang web tải về — đã mở trong trình duyệt."
                };
            }

            string tempRoot = Path.Combine(Path.GetTempPath(), "NikonStudioUpdate");
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch { }
            Directory.CreateDirectory(tempRoot);

            string? dispFile = response.Content.Headers.ContentDisposition?.FileNameStar
                               ?? response.Content.Headers.ContentDisposition?.FileName;
            dispFile = dispFile?.Trim('"', ' ');

            string urlPath = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url;
            string rawExt = Path.GetExtension(!string.IsNullOrWhiteSpace(dispFile) ? dispFile : urlPath).ToLowerInvariant();
            if (rawExt != ".zip" && rawExt != ".exe" && rawExt != ".dmg" && rawExt != ".pkg")
                rawExt = ".bin";

            string safeVer = string.IsNullOrWhiteSpace(update.LatestVersion)
                ? "latest"
                : string.Concat(update.LatestVersion.Where(c => char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-'));

            string downloadedFile = Path.Combine(tempRoot, $"NikonStudio_Update_{safeVer}{rawExt}");
            long totalBytes = response.Content.Headers.ContentLength ?? -1L;

            await using (var netStream = await response.Content.ReadAsStreamAsync(ct))
            await using (var fs = new FileStream(downloadedFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;
                var sw = Stopwatch.StartNew();
                long lastReportMs = 0;

                while ((bytesRead = await netStream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                {
                    await fs.WriteAsync(buffer, 0, bytesRead, ct);
                    totalRead += bytesRead;

                    if (sw.ElapsedMilliseconds - lastReportMs >= 80 || (totalBytes > 0 && totalRead >= totalBytes))
                    {
                        lastReportMs = sw.ElapsedMilliseconds;
                        double pct = totalBytes > 0 ? Math.Min(90.0, (totalRead * 90.0) / totalBytes) : 25.0;
                        string sizeText = totalBytes > 0
                            ? $"{FormatBytes(totalRead)} / {FormatBytes(totalBytes)}"
                            : FormatBytes(totalRead);

                        progress?.Report(new AutoUpdateProgress
                        {
                            Percent = pct,
                            DownloadedBytes = totalRead,
                            TotalBytes = totalBytes,
                            StatusText = $"Đang tải bản cập nhật v{update.LatestVersion}... ({sizeText})"
                        });
                    }
                }
            }

            string detectedKind = DetectFileKind(downloadedFile, rawExt);
            if (detectedKind == "html")
            {
                OpenUrlInBrowser(url);
                return new AutoUpdateApplyResult
                {
                    Success = true,
                    OpenedInBrowserFallback = true,
                    ShouldShutdownApp = false,
                    Message = "Đường dẫn trả về trang web — đã mở trong trình duyệt."
                };
            }

            // macOS .dmg / .pkg installer handling
            if (PlatformHelper.IsMacOS && (detectedKind == "dmg" || detectedKind == "pkg"))
            {
                progress?.Report(new AutoUpdateProgress
                {
                    Percent = 98,
                    StatusText = "Đang mở bộ cài đặt macOS..."
                });
                PlatformHelper.OpenFileWithDefaultApp(downloadedFile);
                return new AutoUpdateApplyResult
                {
                    Success = true,
                    ShouldShutdownApp = true,
                    Message = "Đã tải và mở bộ cài đặt macOS. Vui lòng kéo ứng dụng mới vào thư mục Applications."
                };
            }

            string currentExePath = Environment.ProcessPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AIPhotoManagerPro");
            string appDir = Path.GetDirectoryName(currentExePath) ?? AppDomain.CurrentDomain.BaseDirectory;
            appDir = appDir.TrimEnd('\\', '/');

            if (detectedKind == "zip")
            {
                string zipPath = downloadedFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    ? downloadedFile
                    : Path.ChangeExtension(downloadedFile, ".zip");
                if (!string.Equals(zipPath, downloadedFile, StringComparison.OrdinalIgnoreCase))
                    File.Move(downloadedFile, zipPath, overwrite: true);

                progress?.Report(new AutoUpdateProgress
                {
                    Percent = 93,
                    StatusText = "Đang giải nén gói cập nhật..."
                });

                string extractDir = Path.Combine(tempRoot, "extracted");
                await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true), ct);

                progress?.Report(new AutoUpdateProgress
                {
                    Percent = 98,
                    StatusText = "Đang áp dụng cập nhật và khởi động lại ứng dụng..."
                });

                if (PlatformHelper.IsMacOS)
                {
                    LaunchMacOsZipSwapScript(extractDir, currentExePath, tempRoot, Environment.ProcessId);
                }
                else
                {
                    string sourceRoot = FindPayloadRoot(extractDir);
                    LaunchWindowsZipSwapScript(sourceRoot, appDir, currentExePath, tempRoot, Environment.ProcessId);
                }

                return new AutoUpdateApplyResult
                {
                    Success = true,
                    ShouldShutdownApp = true,
                    Message = "Đã tải xong gói cập nhật. Ứng dụng sẽ tự khởi động lại sang phiên bản mới."
                };
            }

            if (PlatformHelper.IsWindows && detectedKind == "exe")
            {
                string exePath = downloadedFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? downloadedFile
                    : Path.ChangeExtension(downloadedFile, ".exe");
                if (!string.Equals(exePath, downloadedFile, StringComparison.OrdinalIgnoreCase))
                    File.Move(downloadedFile, exePath, overwrite: true);

                progress?.Report(new AutoUpdateProgress
                {
                    Percent = 98,
                    StatusText = "Đang khởi chạy trình cài đặt tự động..."
                });

                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"/silent \"{appDir}\"",
                    UseShellExecute = true
                });

                return new AutoUpdateApplyResult
                {
                    Success = true,
                    ShouldShutdownApp = true,
                    Message = "Đang cài đặt bản cập nhật mới và khởi động lại ứng dụng."
                };
            }

            // Fallback: open URL in browser if mismatched OS package (e.g. .exe on macOS)
            OpenUrlInBrowser(url);
            return new AutoUpdateApplyResult
            {
                Success = true,
                OpenedInBrowserFallback = true,
                ShouldShutdownApp = false,
                Message = "Đã mở liên kết tải bản cập nhật trong trình duyệt."
            };
        }

        public static void OpenUrlInBrowser(string url) => PlatformHelper.OpenUrl(url);

        private static string DetectFileKind(string filePath, string fallbackExt)
        {
            if (fallbackExt == ".dmg") return "dmg";
            if (fallbackExt == ".pkg") return "pkg";
            try
            {
                byte[] header = new byte[16];
                using var fs = File.OpenRead(filePath);
                int read = fs.Read(header, 0, header.Length);
                if (read >= 2)
                {
                    if (header[0] == 0x50 && header[1] == 0x4B) return "zip"; // PK
                    if (header[0] == 0x4D && header[1] == 0x5A) return "exe"; // MZ
                }
                string headStr = Encoding.UTF8.GetString(header, 0, read).TrimStart();
                if (headStr.StartsWith("<", StringComparison.Ordinal))
                    return "html";
            }
            catch { }

            if (fallbackExt == ".zip") return "zip";
            if (fallbackExt == ".exe") return "exe";
            return "unknown";
        }

        private static string FindPayloadRoot(string extractDir)
        {
            if (File.Exists(Path.Combine(extractDir, "AIPhotoManagerPro.exe")) ||
                File.Exists(Path.Combine(extractDir, "AIPhotoManagerPro")))
                return extractDir;

            try
            {
                string? exeMatch = Directory.EnumerateFiles(extractDir, "AIPhotoManagerPro*", SearchOption.AllDirectories)
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(exeMatch))
                {
                    string? parent = Path.GetDirectoryName(exeMatch);
                    if (!string.IsNullOrEmpty(parent))
                        return parent;
                }
            }
            catch { }

            return extractDir;
        }

        private static void LaunchMacOsZipSwapScript(string extractDir, string currentExePath, string tempRoot, int currentPid)
        {
            string? newAppBundle = Directory.EnumerateDirectories(extractDir, "*.app", SearchOption.AllDirectories).FirstOrDefault();
            string? targetAppBundle = null;

            // Detect current .app bundle (e.g. /Applications/Nikon Studio Tool V7.app/Contents/MacOS/AIPhotoManagerPro)
            int appIdx = currentExePath.IndexOf(".app/", StringComparison.OrdinalIgnoreCase);
            if (appIdx > 0)
                targetAppBundle = currentExePath[..(appIdx + 4)];

            string shPath = Path.Combine(tempRoot, "apply_update.sh");
            string script;
            if (!string.IsNullOrEmpty(newAppBundle) && !string.IsNullOrEmpty(targetAppBundle))
            {
                script =
                    "#!/bin/bash\n" +
                    $"while kill -0 {currentPid} 2>/dev/null; do sleep 0.5; done\n" +
                    "sleep 1\n" +
                    $"rm -rf \"{targetAppBundle}\"\n" +
                    $"cp -R \"{newAppBundle}\" \"{targetAppBundle}\"\n" +
                    $"xattr -cr \"{targetAppBundle}\" 2>/dev/null || true\n" +
                    $"open \"{targetAppBundle}\"\n" +
                    $"rm -rf \"{tempRoot}\" &\n";
            }
            else
            {
                string sourceRoot = FindPayloadRoot(extractDir);
                string targetDir = Path.GetDirectoryName(currentExePath) ?? AppDomain.CurrentDomain.BaseDirectory;
                script =
                    "#!/bin/bash\n" +
                    $"while kill -0 {currentPid} 2>/dev/null; do sleep 0.5; done\n" +
                    "sleep 1\n" +
                    $"cp -Rf \"{sourceRoot}/.\" \"{targetDir}/\"\n" +
                    $"chmod +x \"{currentExePath}\" 2>/dev/null || true\n" +
                    $"\"{currentExePath}\" &\n" +
                    $"rm -rf \"{tempRoot}\" &\n";
            }

            File.WriteAllText(shPath, script, new UTF8Encoding(false));
            Process.Start(new ProcessStartInfo("/bin/bash", $"\"{shPath}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }

        private static void LaunchWindowsZipSwapScript(string sourceRoot, string targetDir, string exePath, string tempRoot, int currentPid)
        {
            string batPath = Path.Combine(tempRoot, "apply_update.bat");
            string exeName = Path.GetFileName(exePath);

            string sourceTrimmed = sourceRoot.TrimEnd('\\', '/');
            string targetTrimmed = targetDir.TrimEnd('\\', '/');
            string script =
                "@echo off\r\n" +
                "chcp 65001 >nul\r\n" +
                "set \"PID=" + currentPid + "\"\r\n" +
                "set /a COUNT=0\r\n" +
                ":WAIT_LOOP\r\n" +
                "tasklist /FI \"PID eq %PID%\" 2>nul | find /I \"%PID%\" >nul\r\n" +
                "if %ERRORLEVEL%==0 (\r\n" +
                "    set /a COUNT+=1\r\n" +
                "    if %COUNT% LSS 40 (\r\n" +
                "        timeout /t 1 /nobreak >nul\r\n" +
                "        goto WAIT_LOOP\r\n" +
                "    )\r\n" +
                "    taskkill /F /PID %PID% >nul 2>&1\r\n" +
                ")\r\n" +
                "timeout /t 1 /nobreak >nul\r\n" +
                $"xcopy /E /Y /I /Q \"{sourceTrimmed}\\*\" \"{targetTrimmed}\\\" >nul 2>&1\r\n" +
                $"start \"\" \"{Path.Combine(targetTrimmed, exeName)}\"\r\n" +
                $"start \"\" /b cmd /c \"timeout /t 3 /nobreak >nul & rmdir /S /Q \\\"{tempRoot}\\\" >nul 2>&1\"\r\n";

            File.WriteAllText(batPath, script, new UTF8Encoding(false));

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{batPath}\"\"",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            });
        }
    }
}
