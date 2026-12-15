using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AIPhotoManagerPro.Models;

namespace AIPhotoManagerPro.Services
{
    public static class LicenseService
    {
        public const string ServerBaseUrl = "https://rolieu.io.vn/sever_api";
        public const string ApiEndpointUrl = ServerBaseUrl + "/api/api_key.php";
        public const string UpdateEndpointUrl = ServerBaseUrl + "/api/app_api.php";
        public const string MaintenanceEndpointUrl = ServerBaseUrl + "/ket_noi/bao_tri.php";
        public const string NotificationEndpointUrl = ServerBaseUrl + "/ket_noi/check_tb.php";

        public static string GetCurrentAppVersion()
        {
            var v = Assembly.GetEntryAssembly()?.GetName().Version
                    ?? Assembly.GetExecutingAssembly().GetName().Version;
            if (v == null) return "7.0.0";
            return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }

        public static async Task<AppUpdateInfo?> CheckUpdateAsync(string? currentVersion = null)
        {
            string ver = string.IsNullOrWhiteSpace(currentVersion) ? GetCurrentAppVersion() : currentVersion.Trim();
            try
            {
                // NikonToolV7.Mac luôn kiểm tra kênh cập nhật riêng của macOS (kể cả khi chạy thử trên Windows)
                string platform = "macos";
                string arch = PlatformHelper.IsMacOS
                    ? (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64")
                    : "arm64";
                string url = $"{UpdateEndpointUrl}?action=check_update&version={Uri.EscapeDataString(ver)}&platform={platform}&arch={arch}&t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
                using var response = await _httpClient.GetAsync(url);
                string resData = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode ||
                    string.IsNullOrWhiteSpace(resData) ||
                    resData.TrimStart().StartsWith("<", StringComparison.Ordinal))
                {
                    return null;
                }

                using var doc = JsonDocument.Parse(resData);
                var root = doc.RootElement;

                string status = root.TryGetProperty("status", out var stProp) ? (stProp.GetString() ?? "").Trim() : "";
                if (!status.Equals("success", StringComparison.OrdinalIgnoreCase))
                    return null;

                string msg = root.TryGetProperty("message", out var msgProp) ? (msgProp.GetString() ?? "").Trim() : "";

                JsonElement dataElem = root.TryGetProperty("data", out var dProp) && dProp.ValueKind == JsonValueKind.Object
                    ? dProp
                    : root;

                bool hasUpdate = false;
                if (dataElem.TryGetProperty("has_update", out var huProp))
                {
                    if (huProp.ValueKind == JsonValueKind.True) hasUpdate = true;
                    else if (huProp.ValueKind == JsonValueKind.Number && huProp.TryGetInt32(out int huInt)) hasUpdate = huInt != 0;
                    else if (huProp.ValueKind == JsonValueKind.String)
                        hasUpdate = string.Equals(huProp.GetString(), "true", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(huProp.GetString(), "1", StringComparison.OrdinalIgnoreCase);
                }

                if (!hasUpdate) return null;

                string latestVer = dataElem.TryGetProperty("latest_version", out var lvProp) ? (lvProp.GetString() ?? "").Trim() : "";
                string curVer = dataElem.TryGetProperty("current_version", out var cvProp) ? (cvProp.GetString() ?? ver).Trim() : ver;
                string downloadUrl = dataElem.TryGetProperty("download_url", out var duProp) ? (duProp.GetString() ?? "").Trim() : "";
                string archPropName = arch == "arm64" ? "macos_arm64_url" : "macos_x64_url";
                if (dataElem.TryGetProperty(archPropName, out var archProp))
                {
                    string archUrl = (archProp.GetString() ?? "").Trim();
                    if (!string.IsNullOrWhiteSpace(archUrl))
                        downloadUrl = archUrl;
                }
                else if (dataElem.TryGetProperty("macos_download_url", out var macProp))
                {
                    string macUrl = (macProp.GetString() ?? "").Trim();
                    if (!string.IsNullOrWhiteSpace(macUrl))
                        downloadUrl = macUrl;
                }
                string changelog = dataElem.TryGetProperty("changelog", out var clProp) ? (clProp.GetString() ?? "").Trim() : "";
                string releaseDate = dataElem.TryGetProperty("release_date", out var rdProp) ? (rdProp.GetString() ?? "").Trim() : "";

                bool forceUpdate = false;
                if (dataElem.TryGetProperty("force_update", out var fuProp))
                {
                    if (fuProp.ValueKind == JsonValueKind.True) forceUpdate = true;
                    else if (fuProp.ValueKind == JsonValueKind.Number && fuProp.TryGetInt32(out int fuInt)) forceUpdate = fuInt != 0;
                    else if (fuProp.ValueKind == JsonValueKind.String)
                        forceUpdate = string.Equals(fuProp.GetString(), "true", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(fuProp.GetString(), "1", StringComparison.OrdinalIgnoreCase);
                }

                if (!string.IsNullOrWhiteSpace(downloadUrl) &&
                    !downloadUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !downloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    downloadUrl = "https://" + downloadUrl.TrimStart('/');
                }

                return new AppUpdateInfo
                {
                    HasUpdate = true,
                    CurrentVersion = curVer,
                    LatestVersion = latestVer,
                    DownloadUrl = downloadUrl,
                    Changelog = changelog,
                    ReleaseDate = releaseDate,
                    Message = string.IsNullOrWhiteSpace(msg) ? "Có bản cập nhật mới!" : msg,
                    ForceUpdate = forceUpdate
                };
            }
            catch
            {
                return null;
            }
        }

        private static string? _cachedHwid;
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(12)
        };

        static LicenseService()
        {
            string ua = PlatformHelper.IsMacOS
                ? "Mozilla/5.0 (Macintosh; Intel Mac OS X 14_0) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36"
                : "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(ua);
            _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
            _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
            _httpClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd("vi-VN,vi;q=0.9,en-US;q=0.8,en;q=0.7");
        }

        public static string GetProjectOrBaseDir()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string currentDir = Directory.GetCurrentDirectory();
            if (Directory.Exists(Path.Combine(baseDir, "hinh")))
                return baseDir;
            if (Directory.Exists(Path.Combine(currentDir, "hinh")))
                return currentDir;
            // Inside macOS .app bundle: Contents/MacOS/../Resources/hinh
            string resourcesDir = Path.GetFullPath(Path.Combine(baseDir, "..", "Resources"));
            if (Directory.Exists(Path.Combine(resourcesDir, "hinh")))
                return resourcesDir;
            return baseDir;
        }

        /// <summary>
        /// Writable state directory (~/Library/Application Support/NikonStudioTool on macOS,
        /// or base/local app data on Windows) so .app bundles in /Applications stay read-only safe.
        /// </summary>
        private static string GetWritableStateDir()
        {
            if (PlatformHelper.IsMacOS || PlatformHelper.IsLinux)
                return PlatformHelper.GetAppDataDirectory();
            return GetProjectOrBaseDir();
        }

        public static string GetKeyFilePath()
        {
            string appDataKey = Path.Combine(PlatformHelper.GetAppDataDirectory(), "license_key.txt");
            if (File.Exists(appDataKey)) return appDataKey;
            string rootKey = Path.Combine(GetWritableStateDir(), "license_key.txt");
            if (File.Exists(rootKey)) return rootKey;
            string baseKey = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "license_key.txt");
            if (File.Exists(baseKey)) return baseKey;
            return PlatformHelper.IsMacOS ? appDataKey : rootKey;
        }

        public static string GetWelcomeFlagPath()
        {
            string appDataFlag = Path.Combine(PlatformHelper.GetAppDataDirectory(), ".welcome_shown");
            if (File.Exists(appDataFlag)) return appDataFlag;
            string rootFlag = Path.Combine(GetWritableStateDir(), ".welcome_shown");
            if (File.Exists(rootFlag)) return rootFlag;
            return PlatformHelper.IsMacOS ? appDataFlag : rootFlag;
        }

        public static string GetDismissedNotificationPath()
        {
            string appDataPath = Path.Combine(PlatformHelper.GetAppDataDirectory(), ".dismissed_notif");
            if (File.Exists(appDataPath)) return appDataPath;
            string rootPath = Path.Combine(GetWritableStateDir(), ".dismissed_notif");
            if (File.Exists(rootPath)) return rootPath;
            return PlatformHelper.IsMacOS ? appDataPath : rootPath;
        }

        public static bool IsNotificationDismissed(string signature)
        {
            if (string.IsNullOrWhiteSpace(signature)) return false;
            try
            {
                string path = GetDismissedNotificationPath();
                if (!File.Exists(path)) return false;
                string saved = File.ReadAllText(path).Trim();
                return string.Equals(saved, signature, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        public static void MarkNotificationDismissed(string signature)
        {
            if (string.IsNullOrWhiteSpace(signature)) return;
            try
            {
                string path = GetDismissedNotificationPath();
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, signature);
            }
            catch { }
        }

        public static async Task<MaintenanceStatus> CheckMaintenanceAsync()
        {
            var normal = new MaintenanceStatus
            {
                IsMaintenance = false,
                Status = "active",
                Message = "Hệ thống đang hoạt động bình thường."
            };

            try
            {
                string url = $"{MaintenanceEndpointUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
                using var response = await _httpClient.GetAsync(url);
                string resData = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode ||
                    string.IsNullOrWhiteSpace(resData) ||
                    resData.TrimStart().StartsWith("<", StringComparison.Ordinal))
                {
                    return normal;
                }

                using var doc = JsonDocument.Parse(resData);
                var root = doc.RootElement;

                string status = root.TryGetProperty("status", out var stProp)
                    ? (stProp.GetString() ?? "active").Trim()
                    : "active";
                string message = root.TryGetProperty("message", out var msgProp)
                    ? (msgProp.GetString() ?? "").Trim()
                    : "";
                string endTime = root.TryGetProperty("end_time", out var endProp)
                    ? (endProp.GetString() ?? "").Trim()
                    : "";

                bool isMaint = status.Equals("maintenance", StringComparison.OrdinalIgnoreCase);
                return new MaintenanceStatus
                {
                    IsMaintenance = isMaint,
                    Status = status,
                    Message = string.IsNullOrWhiteSpace(message)
                        ? "Hệ thống đang bảo trì, vui lòng quay lại sau."
                        : message,
                    EndTime = endTime
                };
            }
            catch
            {
                return normal;
            }
        }

        public static async Task<ServerNotification?> CheckNotificationAsync()
        {
            try
            {
                string url = $"{NotificationEndpointUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
                using var response = await _httpClient.GetAsync(url);
                string resData = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode ||
                    string.IsNullOrWhiteSpace(resData) ||
                    resData.TrimStart().StartsWith("<", StringComparison.Ordinal))
                {
                    return null;
                }

                using var doc = JsonDocument.Parse(resData);
                var root = doc.RootElement;

                bool isEnabled = false;
                if (root.TryGetProperty("status", out var stProp))
                {
                    if (stProp.ValueKind == JsonValueKind.Number && stProp.TryGetInt32(out int stInt))
                        isEnabled = stInt == 1;
                    else if (stProp.ValueKind == JsonValueKind.String)
                        isEnabled = string.Equals(stProp.GetString(), "1", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(stProp.GetString(), "success", StringComparison.OrdinalIgnoreCase);
                    else if (stProp.ValueKind == JsonValueKind.True)
                        isEnabled = true;
                }

                if (!isEnabled) return null;

                if (!root.TryGetProperty("data", out var dataElem) || dataElem.ValueKind != JsonValueKind.Object)
                    return null;

                int id = 0;
                if (dataElem.TryGetProperty("id", out var idProp))
                {
                    if (idProp.ValueKind == JsonValueKind.Number) idProp.TryGetInt32(out id);
                    else if (idProp.ValueKind == JsonValueKind.String) int.TryParse(idProp.GetString(), out id);
                }

                string title = dataElem.TryGetProperty("title", out var tProp) ? (tProp.GetString() ?? "").Trim() : "";
                string content = dataElem.TryGetProperty("content", out var cProp) ? (cProp.GetString() ?? "").Trim() : "";
                string image = dataElem.TryGetProperty("image", out var iProp) ? (iProp.GetString() ?? "").Trim() : "";
                string btnText = dataElem.TryGetProperty("button_text", out var btProp) ? (btProp.GetString() ?? "").Trim() : "";
                string btnLink = dataElem.TryGetProperty("button_link", out var blProp) ? (blProp.GetString() ?? "").Trim() : "";
                string createdAt = dataElem.TryGetProperty("created_at", out var caProp) ? (caProp.GetString() ?? "").Trim() : "";

                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(content))
                    return null;

                if (!string.IsNullOrWhiteSpace(image) &&
                    !image.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !image.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    image = $"{ServerBaseUrl}/{image.TrimStart('/')}";
                }

                string rawSig = $"{id}|{title}|{content}|{image}|{btnText}|{btnLink}";
                string sig = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawSig)));

                return new ServerNotification
                {
                    Id = id,
                    Title = string.IsNullOrWhiteSpace(title) ? "Thông báo từ hệ thống" : title,
                    Content = content,
                    ImageUrl = image,
                    ButtonText = btnText,
                    ButtonLink = btnLink,
                    CreatedAt = createdAt,
                    Signature = sig
                };
            }
            catch
            {
                return null;
            }
        }

        public static string GetLogoPath(string fileName = "logo1.png")
        {
            string p1 = Path.Combine(GetProjectOrBaseDir(), "hinh", fileName);
            if (File.Exists(p1)) return p1;
            string p2 = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hinh", fileName);
            if (File.Exists(p2)) return p2;
            string p3 = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Resources", "hinh", fileName));
            if (File.Exists(p3)) return p3;
            return p1;
        }

        public static string GetHwid()
        {
            if (!string.IsNullOrEmpty(_cachedHwid))
                return _cachedHwid;

            // macOS Hardware UUID via ioreg IOPlatformUUID
            if (PlatformHelper.IsMacOS)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "/usr/sbin/ioreg",
                        Arguments = "-rd1 -c IOPlatformExpertDevice",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        string output = proc.StandardOutput.ReadToEnd();
                        proc.WaitForExit(3000);
                        var m = Regex.Match(output, "\"IOPlatformUUID\"\\s*=\\s*\"([^\"]+)\"");
                        if (m.Success)
                        {
                            string uuid = m.Groups[1].Value.Trim();
                            if (!string.IsNullOrEmpty(uuid) && uuid != "00000000-0000-0000-0000-000000000000")
                            {
                                _cachedHwid = uuid;
                                return _cachedHwid;
                            }
                        }
                    }
                }
                catch { }
            }

            // Windows Hardware UUID via wmic / PowerShell CIM
            if (PlatformHelper.IsWindows)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c wmic csproduct get uuid",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        string output = proc.StandardOutput.ReadToEnd();
                        proc.WaitForExit(3000);
                        var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        if (lines.Length > 1)
                        {
                            string uuid = lines[1].Trim();
                            if (!string.IsNullOrEmpty(uuid) && uuid != "00000000-0000-0000-0000-000000000000")
                            {
                                _cachedHwid = uuid;
                                return _cachedHwid;
                            }
                        }
                    }
                }
                catch { }

                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = "-NoProfile -Command \"(Get-CimInstance Win32_ComputerSystemProduct).UUID\"",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        string uuid = proc.StandardOutput.ReadToEnd().Trim();
                        proc.WaitForExit(3000);
                        if (!string.IsNullOrEmpty(uuid) && uuid != "00000000-0000-0000-0000-000000000000")
                        {
                            _cachedHwid = uuid;
                            return _cachedHwid;
                        }
                    }
                }
                catch { }
            }

            // Linux machine-id
            if (PlatformHelper.IsLinux)
            {
                try
                {
                    if (File.Exists("/etc/machine-id"))
                    {
                        string mid = File.ReadAllText("/etc/machine-id").Trim();
                        if (!string.IsNullOrEmpty(mid))
                        {
                            _cachedHwid = mid.ToUpperInvariant();
                            return _cachedHwid;
                        }
                    }
                }
                catch { }
            }

            // Fallback to MAC address SHA256
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    var mac = nic.GetPhysicalAddress().ToString();
                    if (!string.IsNullOrEmpty(mac) && mac.Length >= 12)
                    {
                        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(mac));
                        _cachedHwid = Convert.ToHexString(hash)[..32].ToUpperInvariant();
                        return _cachedHwid;
                    }
                }
            }
            catch { }

            _cachedHwid = "UNKNOWN_HWID";
            return _cachedHwid;
        }

        public static async Task<LicenseValidationResult> VerifyKeyOnlineAsync(string keyCode, string action = "verify")
        {
            string hwid = GetHwid();
            string osLabel = PlatformHelper.IsMacOS
                ? $"macOS ({Environment.MachineName})"
                : (PlatformHelper.IsLinux ? $"Linux ({Environment.MachineName})" : $"Windows PC ({Environment.MachineName})");

            var formContent = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("action", action),
                new KeyValuePair<string, string>("key", keyCode),
                new KeyValuePair<string, string>("hwid", hwid),
                new KeyValuePair<string, string>("model", osLabel),
                new KeyValuePair<string, string>("format", "json")
            });

            try
            {
                using var response = await _httpClient.PostAsync(ApiEndpointUrl, formContent);
                string resData = await response.Content.ReadAsStringAsync();

                // Chỉ coi là lỗi mạng/Cloudflare khi server trả về trang HTML, body rỗng, hoặc lỗi 5xx.
                // Với HTTP 400/403/404 có thân JSON hợp lệ từ api_key.php (ví dụ: hết lượt thiết bị, khóa key, sai key),
                // cần đọc JSON để hiển thị đúng thông báo tiếng Việt cho người dùng!
                string trimmedBody = resData.TrimStart();
                if (string.IsNullOrWhiteSpace(trimmedBody) ||
                    trimmedBody.StartsWith("<", StringComparison.Ordinal) ||
                    (int)response.StatusCode >= 500)
                {
                    return new LicenseValidationResult
                    {
                        Status = "CONN_ERROR",
                        Message = $"Máy chủ xác thực tạm thời phản hồi lỗi HTTP {(int)response.StatusCode}.",
                        LicenseKey = keyCode
                    };
                }

                try
                {
                    using var doc = JsonDocument.Parse(resData);
                    var root = doc.RootElement;

                    string rawStatus = root.TryGetProperty("status", out var sProp) ? (sProp.GetString() ?? "") : "";
                    string message = root.TryGetProperty("message", out var mProp) ? (mProp.GetString() ?? "") : "";

                    JsonElement dataElem = root.TryGetProperty("data", out var dProp) && dProp.ValueKind == JsonValueKind.Object
                        ? dProp
                        : root;

                    if (rawStatus.Equals("success", StringComparison.OrdinalIgnoreCase))
                    {
                        string user = "Khách hàng";
                        if (dataElem.TryGetProperty("customer_name", out var cnProp) && !string.IsNullOrWhiteSpace(cnProp.GetString()))
                            user = cnProp.GetString()!;
                        else if (root.TryGetProperty("user_name", out var unProp) && !string.IsNullOrWhiteSpace(unProp.GetString()))
                            user = unProp.GetString()!;

                        string expiry = "Vĩnh viễn";
                        if (dataElem.TryGetProperty("expires_at", out var exProp) && !string.IsNullOrWhiteSpace(exProp.GetString()))
                        {
                            string rawExp = exProp.GetString()!;
                            expiry = rawExp.Equals("Lifetime", StringComparison.OrdinalIgnoreCase) ? "Vĩnh viễn" : rawExp;
                        }
                        else if (root.TryGetProperty("expiry_date", out var edProp) && !string.IsNullOrWhiteSpace(edProp.GetString()))
                        {
                            expiry = edProp.GetString()!;
                        }

                        return new LicenseValidationResult
                        {
                            Status = "SUCCESS",
                            Message = string.IsNullOrWhiteSpace(message) ? "Xác thực License Key thành công!" : message,
                            ExpiryDate = expiry,
                            UserName = user,
                            LicenseKey = keyCode
                        };
                    }
                    else
                    {
                        string normalizedErrorCode = "INVALID_KEY";

                        if (dataElem.TryGetProperty("status", out var dsProp))
                        {
                            string ds = dsProp.GetString() ?? "";
                            if (ds.Equals("suspended", StringComparison.OrdinalIgnoreCase))
                                normalizedErrorCode = "KEY_LOCKED";
                            else if (ds.Equals("expired", StringComparison.OrdinalIgnoreCase))
                                normalizedErrorCode = "KEY_EXPIRED";
                        }

                        if (dataElem.TryGetProperty("expired", out var expBool) && expBool.ValueKind == JsonValueKind.True)
                            normalizedErrorCode = "KEY_EXPIRED";
                        else if (dataElem.TryGetProperty("max_devices", out _))
                            normalizedErrorCode = "LIMIT_REACHED";
                        else if (message.Contains("tạm khóa", StringComparison.OrdinalIgnoreCase) || message.Contains("khóa", StringComparison.OrdinalIgnoreCase))
                            normalizedErrorCode = "KEY_LOCKED";
                        else if (message.Contains("hết hạn", StringComparison.OrdinalIgnoreCase))
                            normalizedErrorCode = "KEY_EXPIRED";
                        else if (message.Contains("giới hạn", StringComparison.OrdinalIgnoreCase) || message.Contains("thiết bị", StringComparison.OrdinalIgnoreCase))
                            normalizedErrorCode = "LIMIT_REACHED";

                        return new LicenseValidationResult
                        {
                            Status = normalizedErrorCode,
                            Message = string.IsNullOrWhiteSpace(message) ? "Khóa bản quyền không hợp lệ." : message,
                            LicenseKey = keyCode
                        };
                    }
                }
                catch (JsonException)
                {
                    string resStrip = resData.Trim();
                    if (resStrip.StartsWith("SUCCESS", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = resStrip.Split('|');
                        string expiry = parts.Length > 1 ? parts[1] : "Vĩnh viễn";
                        if (expiry.Equals("Lifetime", StringComparison.OrdinalIgnoreCase)) expiry = "Vĩnh viễn";
                        string user = parts.Length > 2 ? parts[2] : "Khách hàng";
                        return new LicenseValidationResult
                        {
                            Status = "SUCCESS",
                            Message = "Xác thực thành công.",
                            ExpiryDate = expiry,
                            UserName = user,
                            LicenseKey = keyCode
                        };
                    }

                    if (!response.IsSuccessStatusCode &&
                        resStrip != "BANNED" && resStrip != "KEY_LOCKED" &&
                        resStrip != "KEY_EXPIRED" && resStrip != "LIMIT_REACHED" && resStrip != "INVALID_KEY")
                    {
                        return new LicenseValidationResult
                        {
                            Status = "CONN_ERROR",
                            Message = $"Máy chủ xác thực tạm thời phản hồi lỗi HTTP {(int)response.StatusCode}.",
                            LicenseKey = keyCode
                        };
                    }

                    string mappedCode = resStrip switch
                    {
                        "BANNED" or "KEY_LOCKED" => "KEY_LOCKED",
                        "KEY_EXPIRED" => "KEY_EXPIRED",
                        "LIMIT_REACHED" => "LIMIT_REACHED",
                        _ => "INVALID_KEY"
                    };

                    return new LicenseValidationResult
                    {
                        Status = mappedCode,
                        Message = $"Phản hồi từ máy chủ: {resStrip}",
                        LicenseKey = keyCode
                    };
                }
            }
            catch (Exception ex)
            {
                return new LicenseValidationResult
                {
                    Status = "CONN_ERROR",
                    Message = $"Lỗi kết nối máy chủ xác thực: {ex.Message}",
                    LicenseKey = keyCode
                };
            }
        }
    }
}
