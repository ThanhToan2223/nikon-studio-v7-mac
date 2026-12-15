using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AIPhotoManagerPro.Services
{
    public class AppErrorLogEntry
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public string Level { get; set; } = "ERROR"; // ERROR | FATAL | WARN
        public string Source { get; set; } = "App";
        public string Message { get; set; } = "";
        public string Details { get; set; } = "";

        public string TimeText => Timestamp.ToString("yyyy-MM-dd HH:mm:ss");
        public string SummaryLine => $"[{TimeText}] [{Level}] [{Source}] {Message}";
    }

    public static class AppErrorLogService
    {
        private const int MaxEntries = 500;
        private const string RecordSeparator = "===ERROR_ENTRY===";
        private static readonly object _sync = new();
        private static readonly List<AppErrorLogEntry> _entries = new();
        private static bool _initialized;

        public static string GetLogDirectory()
        {
            string dir = Path.Combine(PlatformHelper.GetAppDataDirectory(), "logs");
            try
            {
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
            }
            catch { }
            return dir;
        }

        public static string GetLogFilePath()
            => Path.Combine(GetLogDirectory(), "app_errors.log");

        private static void EnsureLoadedLocked()
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                string path = GetLogFilePath();
                if (!File.Exists(path)) return;

                string raw = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw)) return;

                var blocks = raw.Split(new[] { RecordSeparator }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string block in blocks)
                {
                    var lines = block.Trim().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) continue;

                    var parts = lines[0].Split('|', 4);
                    if (parts.Length < 4) continue;

                    DateTime.TryParseExact(parts[0].Trim(), "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var ts);
                    if (ts == default) ts = DateTime.Now;

                    string details = lines.Length > 1
                        ? string.Join(Environment.NewLine, lines.Skip(1)).Trim()
                        : "";

                    _entries.Add(new AppErrorLogEntry
                    {
                        Timestamp = ts,
                        Level = string.IsNullOrWhiteSpace(parts[1]) ? "ERROR" : parts[1].Trim(),
                        Source = string.IsNullOrWhiteSpace(parts[2]) ? "App" : parts[2].Trim(),
                        Message = parts[3].Trim(),
                        Details = details
                    });
                }

                if (_entries.Count > MaxEntries)
                    _entries.RemoveRange(0, _entries.Count - MaxEntries);
            }
            catch { }
        }

        public static void LogException(string source, Exception? ex, string? customMessage = null, string level = "ERROR")
        {
            if (ex == null && string.IsNullOrWhiteSpace(customMessage))
                return;

            string msg = !string.IsNullOrWhiteSpace(customMessage)
                ? customMessage.Trim()
                : (ex?.Message ?? "Lỗi không xác định");

            var sb = new StringBuilder();
            if (ex != null)
            {
                sb.AppendLine($"Loại lỗi: {ex.GetType().FullName}");
                sb.AppendLine($"Thông điệp: {ex.Message}");
                if (!string.IsNullOrWhiteSpace(ex.StackTrace))
                {
                    sb.AppendLine("StackTrace:");
                    sb.AppendLine(ex.StackTrace);
                }

                var inner = ex.InnerException;
                int depth = 1;
                while (inner != null && depth <= 5)
                {
                    sb.AppendLine($"--- InnerException #{depth} ({inner.GetType().FullName}) ---");
                    sb.AppendLine(inner.Message);
                    if (!string.IsNullOrWhiteSpace(inner.StackTrace))
                        sb.AppendLine(inner.StackTrace);
                    inner = inner.InnerException;
                    depth++;
                }
            }

            LogError(source, msg, sb.ToString().Trim(), level);
        }

        public static void LogError(string source, string message, string? details = null, string level = "ERROR")
        {
            if (string.IsNullOrWhiteSpace(message)) return;

            var entry = new AppErrorLogEntry
            {
                Timestamp = DateTime.Now,
                Level = string.IsNullOrWhiteSpace(level) ? "ERROR" : level.Trim().ToUpperInvariant(),
                Source = string.IsNullOrWhiteSpace(source) ? "App" : source.Trim(),
                Message = message.Replace('\r', ' ').Replace('\n', ' ').Trim(),
                Details = (details ?? "").Trim()
            };

            lock (_sync)
            {
                EnsureLoadedLocked();
                _entries.Add(entry);
                if (_entries.Count > MaxEntries)
                    _entries.RemoveRange(0, _entries.Count - MaxEntries);

                AppendEntryToDiskLocked(entry);
            }
        }

        private static void AppendEntryToDiskLocked(AppErrorLogEntry entry)
        {
            try
            {
                string path = GetLogFilePath();
                var sb = new StringBuilder();
                sb.AppendLine(RecordSeparator);
                sb.AppendLine($"{entry.TimeText}|{entry.Level}|{entry.Source.Replace('|', '/')}|{entry.Message.Replace('|', '/')}");
                if (!string.IsNullOrWhiteSpace(entry.Details))
                    sb.AppendLine(entry.Details);

                File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));

                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 2 * 1024 * 1024)
                {
                    RewriteDiskLocked();
                }
            }
            catch { }
        }

        private static void RewriteDiskLocked()
        {
            try
            {
                string path = GetLogFilePath();
                var sb = new StringBuilder();
                foreach (var entry in _entries)
                {
                    sb.AppendLine(RecordSeparator);
                    sb.AppendLine($"{entry.TimeText}|{entry.Level}|{entry.Source.Replace('|', '/')}|{entry.Message.Replace('|', '/')}");
                    if (!string.IsNullOrWhiteSpace(entry.Details))
                        sb.AppendLine(entry.Details);
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        public static List<AppErrorLogEntry> GetEntries()
        {
            lock (_sync)
            {
                EnsureLoadedLocked();
                return _entries.AsEnumerable().Reverse().ToList();
            }
        }

        public static int GetErrorCount()
        {
            lock (_sync)
            {
                EnsureLoadedLocked();
                return _entries.Count;
            }
        }

        public static void ClearLogs()
        {
            lock (_sync)
            {
                EnsureLoadedLocked();
                _entries.Clear();
                try
                {
                    string path = GetLogFilePath();
                    if (File.Exists(path))
                        File.WriteAllText(path, "", new UTF8Encoding(false));
                }
                catch { }
            }
        }

        public static string ExportFormattedReport()
        {
            var list = GetEntries();
            var sb = new StringBuilder();
            sb.AppendLine("============================================================");
            sb.AppendLine($"NIKON STUDIO TOOL v{LicenseService.GetCurrentAppVersion()} - NHẬT KÝ LỖI HỆ THỐNG");
            sb.AppendLine($"Thời gian xuất: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Hệ điều hành : {Environment.OSVersion}");
            sb.AppendLine($"Tổng số lỗi  : {list.Count}");
            sb.AppendLine("============================================================");
            sb.AppendLine();

            if (list.Count == 0)
            {
                sb.AppendLine("(Không ghi nhận lỗi nào trong quá trình sử dụng.)");
                return sb.ToString();
            }

            foreach (var e in list)
            {
                sb.AppendLine(e.SummaryLine);
                if (!string.IsNullOrWhiteSpace(e.Details))
                    sb.AppendLine(e.Details);
                sb.AppendLine(new string('-', 60));
            }
            return sb.ToString();
        }
    }
}
