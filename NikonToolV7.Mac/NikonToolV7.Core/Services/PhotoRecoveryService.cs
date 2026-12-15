using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace AIPhotoManagerPro.Services
{
    public enum RecoverySourceType
    {
        RecycleBin,
        NtfsMft,
        ExFatDir,
        Fat32Dir,
        RawSectorCarve
    }

    public class DataRunExtent
    {
        public long OffsetBytes { get; set; }
        public long LengthBytes { get; set; }
    }

    public class DriveTargetInfo
    {
        public string RootPath { get; set; } = "";       // e.g. "D:\"
        public string VolumePath { get; set; } = "";     // e.g. "\\.\D:"
        public string Label { get; set; } = "";
        public string VolumeName { get; set; } = "";
        public bool IsRemovable { get; set; }
        public long TotalSizeBytes { get; set; }
        public long FreeSizeBytes { get; set; }
        public string DriveFormat { get; set; } = "";
        public double UsedPercent => TotalSizeBytes > 0
            ? Math.Clamp((TotalSizeBytes - FreeSizeBytes) * 100.0 / TotalSizeBytes, 0, 100)
            : 0;
        public bool IsNtfs => string.Equals(DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        public bool IsExFat => string.Equals(DriveFormat, "exFAT", StringComparison.OrdinalIgnoreCase);
        public bool IsFat32 => string.Equals(DriveFormat, "FAT32", StringComparison.OrdinalIgnoreCase);
        public bool SupportsFastTableScan => IsNtfs || IsExFat || IsFat32;
        public override string ToString() => Label;
    }

    public class RecoveredPhotoItem : INotifyPropertyChanged
    {
        private bool _isSelected = true;
        private object? _thumbnail;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string FileName { get; set; } = "";
        public string OriginalPath { get; set; } = "";
        public string Extension { get; set; } = ".jpg";
        public string SourceDrive { get; set; } = "";
        public RecoverySourceType SourceType { get; set; }

        // For RecycleBin items
        public string DataFilePath { get; set; } = "";

        // For RawSectorCarve & NtfsMft items (strictly Read-Only coordinates)
        public string RawVolumePath { get; set; } = "";
        public long StartOffset { get; set; }
        public long ByteLength { get; set; }
        public List<DataRunExtent>? DataRuns { get; set; }
        public byte[]? ResidentBytes { get; set; }

        public DateTime? DeletedTime { get; set; }
        public string DimensionsText { get; set; } = "";
        public string ExifSummary { get; set; } = "";

        public object? Thumbnail
        {
            get => _thumbnail;
            set { _thumbnail = value; OnPropertyChanged(); }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsRaw => ImageService.IsRawExtension(Extension);
        public string ExtUpper => Extension.TrimStart('.').ToUpperInvariant();
        public string BrandLabel => ImageService.GetFormatBrandLabel(Extension);

        public string ExtBadgeBgHex => IsRaw ? "#CC3E2E10" : "#CC102D42";
        public string ExtBadgeFgHex => IsRaw ? "#F4C150" : "#4CC2FF";

        public string ShortSourceBadge => SourceType switch
        {
            RecoverySourceType.RecycleBin => "Thùng rác",
            RecoverySourceType.NtfsMft => "NTFS $MFT",
            RecoverySourceType.ExFatDir => "exFAT Thẻ",
            RecoverySourceType.Fat32Dir => "FAT32 Thẻ",
            _ => "Sector"
        };

        public string SourceBadge => SourceType switch
        {
            RecoverySourceType.RecycleBin => "Thùng rác ($Recycle.Bin)",
            RecoverySourceType.NtfsMft => "NTFS $MFT (Shift+Delete)",
            RecoverySourceType.ExFatDir => "Bảng tệp exFAT (Thẻ nhớ / USB)",
            RecoverySourceType.Fat32Dir => "Bảng tệp FAT32 (Thẻ nhớ / USB)",
            _ => "Quét Sector (Raw Carving)"
        };

        public string SizeText => FormatBytes(ByteLength);
        public string DeletedTimeText => DeletedTime.HasValue ? DeletedTime.Value.ToString("dd/MM/yyyy HH:mm") : "Không rõ";

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024L * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class RecoveryScanProgress
    {
        public long ScannedBytes { get; set; }
        public long TotalBytes { get; set; }
        public int FoundCount { get; set; }
        public string StatusText { get; set; } = "";
        public double Percent => TotalBytes > 0 ? Math.Min(100.0, ScannedBytes * 100.0 / TotalBytes) : 0;
    }

    /// <summary>
    /// Dịch vụ khôi phục ảnh đã xóa theo nguyên tắc CHỈ ĐỌC TUYỆT ĐỐI (Strict Read-Only):
    /// - Không ghi, không chỉnh sửa, không tạo tệp tạm trên ổ đĩa hoặc thư mục nguồn.
    /// - Hỗ trợ 3 cơ chế:
    ///   1. Quét $Recycle.Bin (kể cả ảnh nằm trong thư mục đã xóa).
    ///   2. Quét bảng NTFS $MFT (tìm cực nhanh file Shift+Delete trên toàn ổ hoặc theo thư mục gốc).
    ///   3. Quét chuyên sâu Sector (File Carving tốc độ cao trên 1 handle đọc duy nhất cho thẻ nhớ / ổ format).
    /// </summary>
    public static class PhotoRecoveryService
    {
        private static bool IsSupportedRecoveryExt(string? ext)
            => !string.IsNullOrWhiteSpace(ext) && (ImageService.IsStandardImageExtension(ext) || ImageService.IsRawExtension(ext));

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;

        /// <summary>
        /// Optional UI bitmap factory (e.g. Avalonia.Media.Imaging.Bitmap) registered at startup:
        /// (encodedImageBytes, decodeWidth) => UI Bitmap object.
        /// </summary>
        public static Func<byte[], int, object?>? BitmapFactory { get; set; }

        [DllImport("libc")]
        private static extern uint geteuid();

        public static bool IsAdministrator()
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using var identity = WindowsIdentity.GetCurrent();
                    var principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
                if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
                {
                    return geteuid() == 0;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        public static bool RestartAsAdministrator()
        {
            try
            {
                string? exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrEmpty(exePath)) return false;

                if (OperatingSystem.IsWindows())
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exePath,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    Process.Start(psi);
                    return true;
                }
                if (OperatingSystem.IsMacOS())
                {
                    string escaped = exePath.Replace("\\", "\\\\").Replace("\"", "\\\"");
                    string script = $"do shell script \"\\\"{escaped}\\\" >/dev/null 2>&1 &\" with administrator privileges";
                    Process.Start(new ProcessStartInfo("/usr/bin/osascript", $"-e '{script}'")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        public static List<DriveTargetInfo> GetAvailableDrives()
        {
            if (OperatingSystem.IsMacOS())
                return GetMacOsAvailableDrives();

            var list = new List<DriveTargetInfo>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;

                    string letter = d.Name.TrimEnd('\\');
                    bool isRemovable = d.DriveType == DriveType.Removable;
                    string volLabel = string.IsNullOrWhiteSpace(d.VolumeLabel)
                        ? (isRemovable ? "Thẻ nhớ / USB" : "Ổ đĩa nội bộ")
                        : d.VolumeLabel;
                    double freeGb = d.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                    double totalGb = d.TotalSize / (1024.0 * 1024 * 1024);

                    list.Add(new DriveTargetInfo
                    {
                        RootPath = d.Name,
                        VolumePath = OperatingSystem.IsWindows() ? $@"\\.\{letter}" : d.Name,
                        VolumeName = volLabel,
                        IsRemovable = isRemovable,
                        TotalSizeBytes = d.TotalSize,
                        FreeSizeBytes = d.AvailableFreeSpace,
                        DriveFormat = d.DriveFormat,
                        Label = $"{d.Name} [{d.DriveFormat}] {volLabel}  ({freeGb:F1}/{totalGb:F1} GB trống)"
                    });
                }
                catch { }
            }
            return list;
        }

        private static List<DriveTargetInfo> GetMacOsAvailableDrives()
        {
            var list = new List<DriveTargetInfo>();
            try
            {
                var mountPoints = new List<string>();
                if (Directory.Exists("/Volumes"))
                {
                    foreach (string vol in Directory.EnumerateDirectories("/Volumes"))
                        mountPoints.Add(vol);
                }
                if (mountPoints.Count == 0)
                    mountPoints.Add("/");

                foreach (string mp in mountPoints)
                {
                    try
                    {
                        var di = new DriveInfo(mp);
                        string devNode = "";
                        string fsType = di.IsReady ? di.DriveFormat : "";
                        bool isExternal = false;

                        try
                        {
                            var psi = new ProcessStartInfo("/usr/sbin/diskutil", $"info \"{mp}\"")
                            {
                                RedirectStandardOutput = true,
                                UseShellExecute = false,
                                CreateNoWindow = true
                            };
                            using var p = Process.Start(psi);
                            if (p != null)
                            {
                                string info = p.StandardOutput.ReadToEnd();
                                p.WaitForExit(3000);
                                var mDev = Regex.Match(info, @"Device Node:\s*(/dev/\S+)");
                                if (mDev.Success)
                                    devNode = mDev.Groups[1].Value.Replace("/dev/disk", "/dev/rdisk");
                                var mFs = Regex.Match(info, @"Type \(Bundle\):\s*(\S+)");
                                if (mFs.Success)
                                {
                                    string rawFs = mFs.Groups[1].Value.ToLowerInvariant();
                                    fsType = rawFs switch
                                    {
                                        "exfat" => "exFAT",
                                        "msdos" => "FAT32",
                                        "ntfs" => "NTFS",
                                        "apfs" => "APFS",
                                        "hfs" => "HFS+",
                                        _ => rawFs.ToUpperInvariant()
                                    };
                                }
                                if (Regex.IsMatch(info, @"Device Location:\s*External", RegexOptions.IgnoreCase) ||
                                    Regex.IsMatch(info, @"Removable Media:\s*(Removable|Yes)", RegexOptions.IgnoreCase))
                                {
                                    isExternal = true;
                                }
                            }
                        }
                        catch { }

                        long totalBytes = di.IsReady ? di.TotalSize : 0;
                        long freeBytes = di.IsReady ? di.AvailableFreeSpace : 0;
                        double freeGb = freeBytes / (1024.0 * 1024 * 1024);
                        double totalGb = totalBytes / (1024.0 * 1024 * 1024);
                        string volName = Path.GetFileName(mp.TrimEnd('/'));
                        if (string.IsNullOrWhiteSpace(volName)) volName = "Macintosh HD";

                        list.Add(new DriveTargetInfo
                        {
                            RootPath = mp,
                            VolumePath = string.IsNullOrEmpty(devNode) ? mp : devNode,
                            VolumeName = volName,
                            IsRemovable = isExternal,
                            TotalSizeBytes = totalBytes,
                            FreeSizeBytes = freeBytes,
                            DriveFormat = string.IsNullOrWhiteSpace(fsType) ? "APFS" : fsType,
                            Label = $"{volName} [{(string.IsNullOrWhiteSpace(fsType) ? "APFS" : fsType)}] {(isExternal ? "(Thẻ nhớ / USB)" : "(Ổ nội bộ)")}  ({freeGb:F1}/{totalGb:F1} GB trống)"
                        });
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        private static FileStream OpenVolumeReadOnly(string volumePath)
        {
            if (OperatingSystem.IsWindows())
            {
                var handle = CreateFile(
                    volumePath,
                    GENERIC_READ,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    FILE_FLAG_SEQUENTIAL_SCAN,
                    IntPtr.Zero);

                if (handle.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 5)
                        throw new UnauthorizedAccessException("Cần chạy ứng dụng với quyền Administrator để đọc trực tiếp dữ liệu ổ đĩa ở chế độ chỉ đọc.");
                    throw new IOException($"Không thể mở ổ đĩa {volumePath} ở chế độ chỉ đọc (Win32 Error: {err}).");
                }

                return new FileStream(handle, FileAccess.Read, 1024 * 1024, false);
            }

            try
            {
                return new FileStream(volumePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, FileOptions.SequentialScan);
            }
            catch (UnauthorizedAccessException)
            {
                throw new UnauthorizedAccessException(
                    "macOS yêu cầu quyền Quản trị (Admin / Full Disk Access) để đọc trực tiếp phân vùng thẻ nhớ ở chế độ chỉ đọc. Hãy bấm nút 'Chạy quyền Admin' hoặc cấp Full Disk Access trong System Settings > Privacy & Security.");
            }
        }

        // ==================== MODE 1: RECYCLE BIN (INCLUDING DELETED FOLDERS) ====================
        public static Task<List<RecoveredPhotoItem>> ScanRecycleBinAsync(
            string? driveRootFilter,
            string? folderPathFilter,
            IProgress<RecoveryScanProgress>? progress,
            CancellationToken ct)
        {
            return Task.Run(() =>
            {
                var results = new List<RecoveredPhotoItem>();

                // macOS Trash scanning (~/.Trash and /Volumes/*/.Trashes/*)
                if (OperatingSystem.IsMacOS())
                {
                    var trashDirs = new List<string>();
                    string homeTrash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");
                    if (Directory.Exists(homeTrash)) trashDirs.Add(homeTrash);
                    if (!string.IsNullOrWhiteSpace(driveRootFilter))
                    {
                        string volTrash = Path.Combine(driveRootFilter, ".Trashes");
                        if (Directory.Exists(volTrash)) trashDirs.Add(volTrash);
                    }
                    else if (Directory.Exists("/Volumes"))
                    {
                        try
                        {
                            foreach (string v in Directory.EnumerateDirectories("/Volumes"))
                            {
                                string vt = Path.Combine(v, ".Trashes");
                                if (Directory.Exists(vt)) trashDirs.Add(vt);
                            }
                        }
                        catch { }
                    }

                    foreach (string tDir in trashDirs)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new RecoveryScanProgress { StatusText = $"Đang quét Thùng rác macOS ({tDir})...", FoundCount = results.Count });
                        try
                        {
                            foreach (string file in Directory.EnumerateFiles(tDir, "*.*", SearchOption.AllDirectories))
                            {
                                ct.ThrowIfCancellationRequested();
                                string ext = Path.GetExtension(file);
                                if (!IsSupportedRecoveryExt(ext)) continue;
                                var fi = new FileInfo(file);
                                var thumb = TryBuildThumbnailFromFile(file, out string dimText);
                                results.Add(new RecoveredPhotoItem
                                {
                                    FileName = fi.Name,
                                    OriginalPath = file,
                                    Extension = ext.ToLowerInvariant(),
                                    SourceDrive = driveRootFilter ?? "/",
                                    SourceType = RecoverySourceType.RecycleBin,
                                    DataFilePath = file,
                                    ByteLength = fi.Length,
                                    DeletedTime = fi.LastWriteTime,
                                    DimensionsText = string.IsNullOrEmpty(dimText) ? ext.ToUpperInvariant() : dimText,
                                    ExifSummary = $"Thùng rác macOS ({Path.GetDirectoryName(file)})",
                                    Thumbnail = thumb
                                });
                            }
                        }
                        catch { }
                    }

                    return results;
                }

                var drives = string.IsNullOrWhiteSpace(driveRootFilter)
                    ? GetAvailableDrives().Select(d => d.RootPath).ToList()
                    : new List<string> { driveRootFilter };

                string normalizedFolderFilter = string.IsNullOrWhiteSpace(folderPathFilter)
                    ? ""
                    : folderPathFilter.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

                int totalChecked = 0;

                foreach (var root in drives)
                {
                    ct.ThrowIfCancellationRequested();
                    string recycleRoot = Path.Combine(root, "$Recycle.Bin");
                    if (!Directory.Exists(recycleRoot)) continue;

                    progress?.Report(new RecoveryScanProgress
                    {
                        StatusText = $"Đang quét chỉ đọc thùng rác trên ổ {root}...",
                        FoundCount = results.Count
                    });

                    IEnumerable<string> sidDirs;
                    try { sidDirs = Directory.EnumerateDirectories(recycleRoot); }
                    catch { continue; }

                    foreach (var sidDir in sidDirs)
                    {
                        ct.ThrowIfCancellationRequested();
                        IEnumerable<string> metaFiles;
                        try { metaFiles = Directory.EnumerateFiles(sidDir, "$I*"); }
                        catch { continue; }

                        foreach (var iFile in metaFiles)
                        {
                            ct.ThrowIfCancellationRequested();
                            totalChecked++;

                            try
                            {
                                string iName = Path.GetFileName(iFile);
                                if (iName.Length < 3) continue;
                                string rPath = Path.Combine(sidDir, "$R" + iName.Substring(2));

                                if (!TryParseRecycleMetadata(iFile, out string origPath, out long origSize, out DateTime? deletedAt))
                                    continue;

                                // Case A: Deleted item is a file
                                if (File.Exists(rPath))
                                {
                                    string ext = Path.GetExtension(origPath);
                                    if (string.IsNullOrEmpty(ext)) ext = Path.GetExtension(rPath);
                                    if (!IsSupportedRecoveryExt(ext)) continue;

                                    if (!string.IsNullOrEmpty(normalizedFolderFilter) &&
                                        !origPath.StartsWith(normalizedFolderFilter, StringComparison.OrdinalIgnoreCase))
                                    {
                                        continue;
                                    }

                                    long actualLen = new FileInfo(rPath).Length;
                                    var thumb = TryBuildThumbnailFromFile(rPath, out string dimText);

                                    results.Add(new RecoveredPhotoItem
                                    {
                                        FileName = Path.GetFileName(origPath),
                                        OriginalPath = origPath,
                                        Extension = ext.ToLowerInvariant(),
                                        SourceDrive = Path.GetPathRoot(root) ?? root,
                                        SourceType = RecoverySourceType.RecycleBin,
                                        DataFilePath = rPath,
                                        ByteLength = actualLen > 0 ? actualLen : origSize,
                                        DeletedTime = deletedAt,
                                        DimensionsText = string.IsNullOrEmpty(dimText) ? ext.ToUpperInvariant() : dimText,
                                        ExifSummary = $"Từ thùng rác ({Path.GetDirectoryName(origPath)})",
                                        Thumbnail = thumb,
                                        IsSelected = true
                                    });
                                }
                                // Case B: Deleted item is an entire FOLDER containing images!
                                else if (Directory.Exists(rPath))
                                {
                                    string rFolderBase = rPath.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                                    string origFolderBase = origPath.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

                                    IEnumerable<string> innerFiles;
                                    try { innerFiles = Directory.EnumerateFiles(rPath, "*.*", SearchOption.AllDirectories); }
                                    catch { continue; }

                                    foreach (var innerFile in innerFiles)
                                    {
                                        ct.ThrowIfCancellationRequested();
                                        string ext = Path.GetExtension(innerFile);
                                        if (!IsSupportedRecoveryExt(ext)) continue;

                                        string rel = innerFile.StartsWith(rFolderBase, StringComparison.OrdinalIgnoreCase)
                                            ? innerFile.Substring(rFolderBase.Length)
                                            : Path.GetFileName(innerFile);
                                        string reconstructedOrigPath = origFolderBase + rel;

                                        if (!string.IsNullOrEmpty(normalizedFolderFilter) &&
                                            !reconstructedOrigPath.StartsWith(normalizedFolderFilter, StringComparison.OrdinalIgnoreCase))
                                        {
                                            continue;
                                        }

                                        long actualLen = new FileInfo(innerFile).Length;
                                        var thumb = TryBuildThumbnailFromFile(innerFile, out string dimText);

                                        results.Add(new RecoveredPhotoItem
                                        {
                                            FileName = Path.GetFileName(innerFile),
                                            OriginalPath = reconstructedOrigPath,
                                            Extension = ext.ToLowerInvariant(),
                                            SourceDrive = Path.GetPathRoot(root) ?? root,
                                            SourceType = RecoverySourceType.RecycleBin,
                                            DataFilePath = innerFile,
                                            ByteLength = actualLen,
                                            DeletedTime = deletedAt,
                                            DimensionsText = string.IsNullOrEmpty(dimText) ? ext.ToUpperInvariant() : dimText,
                                            ExifSummary = $"Trong thư mục đã xóa ({origPath})",
                                            Thumbnail = thumb,
                                            IsSelected = true
                                        });
                                    }
                                }

                                if (results.Count > 0 && results.Count % 15 == 0)
                                {
                                    progress?.Report(new RecoveryScanProgress
                                    {
                                        StatusText = $"Đã tìm thấy {results.Count} ảnh trong $Recycle.Bin (chỉ đọc)...",
                                        FoundCount = results.Count
                                    });
                                }
                            }
                            catch { }
                        }
                    }
                }

                progress?.Report(new RecoveryScanProgress
                {
                    ScannedBytes = 100,
                    TotalBytes = 100,
                    FoundCount = results.Count,
                    StatusText = $"Hoàn tất quét thùng rác: tìm thấy {results.Count} ảnh (đã kiểm tra {totalChecked} mục)."
                });

                return results.OrderByDescending(x => x.DeletedTime ?? DateTime.MinValue).ToList();
            }, ct);
        }

        private static bool TryParseRecycleMetadata(string iFilePath, out string originalPath, out long fileSize, out DateTime? deletedTime)
        {
            originalPath = "";
            fileSize = 0;
            deletedTime = null;

            using var fs = new FileStream(iFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 28) return false;

            using var br = new BinaryReader(fs, Encoding.Unicode, leaveOpen: false);
            long version = br.ReadInt64();
            fileSize = br.ReadInt64();
            long rawFileTime = br.ReadInt64();

            try
            {
                if (rawFileTime > 0)
                    deletedTime = DateTime.FromFileTime(rawFileTime);
            }
            catch { }

            if (version == 1)
            {
                byte[] pathBytes = br.ReadBytes(520);
                string raw = Encoding.Unicode.GetString(pathBytes);
                int nullIdx = raw.IndexOf('\0');
                originalPath = nullIdx >= 0 ? raw.Substring(0, nullIdx) : raw;
                return !string.IsNullOrWhiteSpace(originalPath);
            }
            else if (version == 2)
            {
                int charCount = br.ReadInt32();
                if (charCount <= 0 || charCount > 32768) return false;
                byte[] pathBytes = br.ReadBytes(charCount * 2);
                string raw = Encoding.Unicode.GetString(pathBytes);
                int nullIdx = raw.IndexOf('\0');
                originalPath = nullIdx >= 0 ? raw.Substring(0, nullIdx) : raw;
                return !string.IsNullOrWhiteSpace(originalPath);
            }

            return false;
        }

        // ==================== MODE 2: NTFS $MFT DELETED FILE SCAN (SHIFT+DELETE, STRICT READ-ONLY) ====================
        private sealed class MftDirEntry
        {
            public long ParentRecord { get; set; }
            public string Name { get; set; } = "";
        }

        private sealed class MftDeletedCandidate
        {
            public long RecordIndex { get; set; }
            public long ParentRecord { get; set; }
            public string FileName { get; set; } = "";
            public string Extension { get; set; } = "";
            public long FileSize { get; set; }
            public DateTime? ModifiedTime { get; set; }
            public List<DataRunExtent>? DataRuns { get; set; }
            public byte[]? ResidentBytes { get; set; }
        }

        public static Task<List<RecoveredPhotoItem>> ScanNtfsMftAsync(
            DriveTargetInfo drive,
            string? folderPathFilter,
            IProgress<RecoveryScanProgress>? progress,
            Action<RecoveredPhotoItem>? onItemFound,
            CancellationToken ct)
        {
            return Task.Run(() =>
            {
                using var volStream = OpenVolumeReadOnly(drive.VolumePath);

                // 1. Read Boot Sector (4KB aligned for Windows raw volume compatibility)
                byte[] boot = new byte[512];
                if (ReadVolumeAligned(volStream, 0, boot, 0, 512) < 512)
                    throw new IOException("Không đọc được Boot Sector của ổ đĩa.");

                string oem = Encoding.ASCII.GetString(boot, 3, 8);
                if (oem.StartsWith("EXFAT", StringComparison.Ordinal))
                {
                    return ScanExFatDeletedEntries(volStream, boot, drive, folderPathFilter, progress, onItemFound, ct);
                }

                string fat32Sig = Encoding.ASCII.GetString(boot, 0x52, 8);
                if (fat32Sig.StartsWith("FAT32", StringComparison.Ordinal))
                {
                    return ScanFat32DeletedEntries(volStream, boot, drive, folderPathFilter, progress, onItemFound, ct);
                }

                if (!oem.StartsWith("NTFS", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Ổ đĩa {drive.RootPath} có định dạng {drive.DriveFormat} (chưa hỗ trợ bảng tệp nhanh). Hãy dùng chế độ 'Quét sâu Sector' để cứu dữ liệu.");

                var results = new List<RecoveredPhotoItem>();
                ushort bytesPerSector = BitConverter.ToUInt16(boot, 0x0B);
                byte sectorsPerCluster = boot[0x0D];
                if (bytesPerSector == 0 || sectorsPerCluster == 0)
                    throw new InvalidOperationException("Thông số sector/cluster NTFS không hợp lệ.");

                long clusterSize = (long)bytesPerSector * sectorsPerCluster;
                long mftStartLcn = BitConverter.ToInt64(boot, 0x30);
                sbyte rawRecSize = (sbyte)boot[0x40];
                int mftRecordSize = rawRecSize > 0
                    ? rawRecSize * (int)clusterSize
                    : 1 << (-rawRecSize);

                if (mftRecordSize < 512 || mftRecordSize > 65536) mftRecordSize = 1024;

                // 2. Read Record 0 ($MFT itself) to get all MFT extents (handles fragmented $MFT)
                byte[] mft0 = new byte[mftRecordSize];
                if (ReadVolumeAligned(volStream, mftStartLcn * clusterSize, mft0, 0, mftRecordSize) < mftRecordSize ||
                    !ApplyNtfsFixup(mft0, bytesPerSector))
                {
                    throw new IOException("Không thể đọc bảng quản lý tệp $MFT của ổ NTFS.");
                }

                var mftExtents = ParseMftRecord0DataRuns(mft0, clusterSize);
                if (mftExtents.Count == 0)
                    throw new IOException("Không tìm thấy Data Runs của bảng $MFT.");

                long totalMftBytes = mftExtents.Sum(e => e.LengthBytes);
                long totalRecords = totalMftBytes / mftRecordSize;

                progress?.Report(new RecoveryScanProgress
                {
                    ScannedBytes = 0,
                    TotalBytes = totalMftBytes,
                    StatusText = $"Đang đọc bảng NTFS $MFT ({totalMftBytes / (1024.0 * 1024.0):F1} MB / {totalRecords:N0} bản ghi)..."
                });

                var dirMap = new Dictionary<long, MftDirEntry>(16384);
                var candidates = new List<MftDeletedCandidate>(2048);

                // Read $MFT in 2 MB chunks aligned to mftRecordSize
                int batchRecords = Math.Max(256, (2 * 1024 * 1024) / mftRecordSize);
                byte[] batchBuf = new byte[batchRecords * mftRecordSize];
                long globalRecordIndex = 0;
                long scannedMftBytes = 0;
                var lastReport = DateTime.UtcNow;

                foreach (var extent in mftExtents)
                {
                    ct.ThrowIfCancellationRequested();
                    long extRemaining = extent.LengthBytes;
                    long extOffset = 0;

                    while (extRemaining > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        int toRead = (int)Math.Min(batchBuf.Length, extRemaining);
                        toRead = (toRead / mftRecordSize) * mftRecordSize;
                        if (toRead <= 0) break;

                        int got = ReadVolumeAligned(volStream, extent.OffsetBytes + extOffset, batchBuf, 0, toRead);
                        if (got <= 0) break;

                        int countInBatch = got / mftRecordSize;
                        for (int r = 0; r < countInBatch; r++)
                        {
                            int recPos = r * mftRecordSize;
                            // Signature "FILE"
                            if (batchBuf[recPos] == 0x46 && batchBuf[recPos + 1] == 0x49 &&
                                batchBuf[recPos + 2] == 0x4C && batchBuf[recPos + 3] == 0x45)
                            {
                                byte[] rec = new byte[mftRecordSize];
                                Buffer.BlockCopy(batchBuf, recPos, rec, 0, mftRecordSize);

                                if (ApplyNtfsFixup(rec, bytesPerSector))
                                {
                                    ParseMftRecord(rec, globalRecordIndex, clusterSize, dirMap, candidates);
                                }
                            }
                            globalRecordIndex++;
                        }

                        extOffset += got;
                        extRemaining -= got;
                        scannedMftBytes += got;

                        if ((DateTime.UtcNow - lastReport).TotalMilliseconds >= 200)
                        {
                            lastReport = DateTime.UtcNow;
                            progress?.Report(new RecoveryScanProgress
                            {
                                ScannedBytes = scannedMftBytes,
                                TotalBytes = totalMftBytes,
                                FoundCount = candidates.Count,
                                StatusText = $"Đang phân tích NTFS $MFT ({scannedMftBytes * 100 / Math.Max(1, totalMftBytes)}%) — Phát hiện {candidates.Count} ảnh đã xóa..."
                            });
                        }
                    }
                }

                // 3. Reconstruct original folder paths & filter + build lightweight thumbnails
                string normalizedFolderFilter = string.IsNullOrWhiteSpace(folderPathFilter)
                    ? ""
                    : folderPathFilter.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

                string driveRootClean = drive.RootPath.TrimEnd('\\', '/');
                int processed = 0;

                foreach (var c in candidates)
                {
                    ct.ThrowIfCancellationRequested();
                    processed++;

                    string fullPath = ReconstructMftPath(c.ParentRecord, c.FileName, driveRootClean, dirMap);
                    if (!string.IsNullOrEmpty(normalizedFolderFilter) &&
                        !fullPath.StartsWith(normalizedFolderFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // Verify we can read at least header bytes (skip completely overwritten clusters with all 0x00 or invalid header)
                    object? thumb = null;
                    string dimText = c.Extension.TrimStart('.').ToUpperInvariant();
                    try
                    {
                        bool isRaw = ImageService.IsRawExtension(c.Extension);
                        long previewCap = isRaw ? 12L * 1024 * 1024 : 4L * 1024 * 1024;
                        byte[] previewBytes = ReadMftBytes(volStream, c.DataRuns, c.ResidentBytes, c.FileSize, maxPreviewBytes: previewCap);
                        if (previewBytes.Length > 64)
                        {
                            // Check if file header actually matches image/RAW signature (not overwritten by another file!)
                            if (!HasPlausibleImageHeader(previewBytes, c.Extension))
                                continue;

                            if (isRaw)
                            {
                                byte[]? disp = ImageService.ExtractDisplayableImageBytesFromMemory(previewBytes, c.Extension);
                                if (disp != null && disp.Length > 0)
                                {
                                    thumb = TryBuildThumbnailFromBytes(disp, out string d, out _, out _);
                                    if (!string.IsNullOrEmpty(d)) dimText = $"{ImageService.GetFormatBrandLabel(c.Extension)} ({d})";
                                }
                                else
                                {
                                    thumb = TryExtractEmbeddedJpegThumb(previewBytes, out string d);
                                    if (!string.IsNullOrEmpty(d)) dimText = d;
                                }
                            }
                            else
                            {
                                byte[] thumbSrc = c.FileSize <= 10 * 1024 * 1024 && c.FileSize > previewBytes.Length
                                    ? ReadMftBytes(volStream, c.DataRuns, c.ResidentBytes, c.FileSize, maxPreviewBytes: 10 * 1024 * 1024)
                                    : previewBytes;
                                byte[]? disp = ImageService.ExtractDisplayableImageBytesFromMemory(thumbSrc, c.Extension) ?? thumbSrc;
                                thumb = TryBuildThumbnailFromBytes(disp, out string d, out _, out _);
                                if (!string.IsNullOrEmpty(d)) dimText = d;
                            }
                        }
                    }
                    catch { }

                    var item = new RecoveredPhotoItem
                    {
                        FileName = c.FileName,
                        OriginalPath = fullPath,
                        Extension = c.Extension,
                        SourceDrive = drive.RootPath,
                        SourceType = RecoverySourceType.NtfsMft,
                        RawVolumePath = drive.VolumePath,
                        StartOffset = c.DataRuns?.FirstOrDefault()?.OffsetBytes ?? 0,
                        ByteLength = c.FileSize,
                        DataRuns = c.DataRuns,
                        ResidentBytes = c.ResidentBytes,
                        DeletedTime = c.ModifiedTime,
                        DimensionsText = dimText,
                        ExifSummary = $"NTFS $MFT ({Path.GetDirectoryName(fullPath)})",
                        Thumbnail = thumb,
                        IsSelected = true
                    };

                    results.Add(item);
                    onItemFound?.Invoke(item);
                }

                progress?.Report(new RecoveryScanProgress
                {
                    ScannedBytes = totalMftBytes,
                    TotalBytes = totalMftBytes,
                    FoundCount = results.Count,
                    StatusText = $"Hoàn tất quét NTFS $MFT: tìm thấy {results.Count} ảnh đã xóa còn nguyên dữ liệu."
                });

                return results.OrderByDescending(x => x.DeletedTime ?? DateTime.MinValue).ToList();
            }, ct);
        }

        private static bool HasPlausibleImageHeader(byte[] buf, string ext)
        {
            if (buf.Length < 16) return false;
            string e = ext.ToLowerInvariant();
            return e switch
            {
                ".jpg" or ".jpeg" or ".jfif" or ".jpe" => buf[0] == 0xFF && buf[1] == 0xD8 && buf[2] == 0xFF,
                ".png" => buf[0] == 0x89 && buf[1] == 0x50 && buf[2] == 0x4E && buf[3] == 0x47,
                ".bmp" or ".dib" => buf[0] == 0x42 && buf[1] == 0x4D,
                ".gif" => buf[0] == (byte)'G' && buf[1] == (byte)'I' && buf[2] == (byte)'F' && buf[3] == (byte)'8',
                ".webp" => buf[0] == (byte)'R' && buf[1] == (byte)'I' && buf[2] == (byte)'F' && buf[3] == (byte)'F' &&
                           buf[8] == (byte)'W' && buf[9] == (byte)'E' && buf[10] == (byte)'B' && buf[11] == (byte)'P',
                ".cr3" or ".heic" or ".heif" or ".hif" or ".avif" =>
                    buf[4] == (byte)'f' && buf[5] == (byte)'t' && buf[6] == (byte)'y' && buf[7] == (byte)'p',
                ".raf" => Encoding.ASCII.GetString(buf, 0, 15) == "FUJIFILMCCD-RAW",
                ".orf" or ".ori" =>
                    (buf[0] == 0x49 && buf[1] == 0x49 && ((buf[2] == 0x52 && (buf[3] == 0x4F || buf[3] == 0x53)) || (buf[2] == 0x2A && buf[3] == 0x00))) ||
                    (buf[0] == 0x4D && buf[1] == 0x4D && ((buf[2] == 0x4F && buf[3] == 0x52) || (buf[2] == 0x00 && buf[3] == 0x2A))),
                ".rw2" or ".raw" =>
                    (buf[0] == 0x49 && buf[1] == 0x49 && (buf[2] == 0x55 || buf[2] == 0x2A) && buf[3] == 0x00) ||
                    (buf[0] == 0x4D && buf[1] == 0x4D && buf[2] == 0x00 && buf[3] == 0x2A),
                ".x3f" => buf[0] == (byte)'F' && buf[1] == (byte)'O' && buf[2] == (byte)'V' && buf[3] == (byte)'b',
                ".mrw" => buf[0] == 0x00 && buf[1] == (byte)'M' && buf[2] == (byte)'R' && buf[3] == (byte)'M',
                ".crw" => buf[0] == 0x49 && buf[1] == 0x49 && Encoding.ASCII.GetString(buf, 6, 8) == "HEAPCCDR",
                ".nef" or ".nrw" or ".cr2" or ".arw" or ".srf" or ".sr2" or ".pef" or ".ptx" or ".dng" or ".rwl" or
                ".3fr" or ".fff" or ".iiq" or ".mos" or ".srw" or ".gpr" or ".erf" or ".mef" or ".dcr" or ".kdc" or
                ".tif" or ".tiff" =>
                    (buf[0] == 0x49 && buf[1] == 0x49 && buf[2] == 0x2A && buf[3] == 0x00) ||
                    (buf[0] == 0x4D && buf[1] == 0x4D && buf[2] == 0x00 && buf[3] == 0x2A),
                _ => !buf.Take(16).All(b => b == 0)
            };
        }

        private static bool ApplyNtfsFixup(byte[] record, ushort bytesPerSector)
        {
            if (record.Length < 48) return false;
            ushort usaOffset = BitConverter.ToUInt16(record, 0x04);
            ushort usaCount = BitConverter.ToUInt16(record, 0x06);
            if (usaOffset + usaCount * 2 > record.Length || usaCount < 2) return false;

            ushort usn = BitConverter.ToUInt16(record, usaOffset);
            for (int i = 1; i < usaCount; i++)
            {
                int sectorEnd = i * bytesPerSector - 2;
                if (sectorEnd + 2 > record.Length) break;
                ushort check = BitConverter.ToUInt16(record, sectorEnd);
                if (check != usn) return false;

                record[sectorEnd] = record[usaOffset + i * 2];
                record[sectorEnd + 1] = record[usaOffset + i * 2 + 1];
            }
            return true;
        }

        private static List<DataRunExtent> ParseMftRecord0DataRuns(byte[] rec0, long clusterSize)
        {
            ushort attrOff = BitConverter.ToUInt16(rec0, 0x14);
            while (attrOff + 16 <= rec0.Length)
            {
                uint attrType = BitConverter.ToUInt32(rec0, attrOff);
                if (attrType == 0xFFFFFFFF || attrType == 0) break;
                uint attrLen = BitConverter.ToUInt32(rec0, attrOff + 4);
                if (attrLen < 16 || attrOff + attrLen > rec0.Length) break;

                byte nonResident = rec0[attrOff + 8];
                byte nameLen = rec0[attrOff + 9];
                if (attrType == 0x80 && nameLen == 0 && nonResident == 1)
                {
                    ushort runsOff = BitConverter.ToUInt16(rec0, attrOff + 0x20);
                    return DecodeDataRuns(rec0, attrOff + runsOff, attrOff + (int)attrLen, clusterSize);
                }
                attrOff += (ushort)attrLen;
            }
            return new List<DataRunExtent>();
        }

        private static void ParseMftRecord(
            byte[] rec,
            long recordIndex,
            long clusterSize,
            Dictionary<long, MftDirEntry> dirMap,
            List<MftDeletedCandidate> candidates)
        {
            ushort flags = BitConverter.ToUInt16(rec, 0x16);
            bool inUse = (flags & 0x01) != 0;
            bool isDir = (flags & 0x02) != 0;

            ushort attrOff = BitConverter.ToUInt16(rec, 0x14);
            string bestName = "";
            byte bestNs = 255;
            long parentRec = 5;
            DateTime? modTime = null;

            long dataSize = 0;
            List<DataRunExtent>? runs = null;
            byte[]? resident = null;

            while (attrOff + 16 <= rec.Length)
            {
                uint attrType = BitConverter.ToUInt32(rec, attrOff);
                if (attrType == 0xFFFFFFFF || attrType == 0) break;
                uint attrLen = BitConverter.ToUInt32(rec, attrOff + 4);
                if (attrLen < 16 || attrOff + attrLen > rec.Length) break;

                byte nonResident = rec[attrOff + 8];
                byte nameLen = rec[attrOff + 9];

                if (attrType == 0x10 && nonResident == 0) // $STANDARD_INFORMATION (accurate modification/deletion timestamp)
                {
                    ushort valLen = BitConverter.ToUInt16(rec, attrOff + 0x10);
                    ushort valOff = BitConverter.ToUInt16(rec, attrOff + 0x14);
                    int p = attrOff + valOff;
                    if (valLen >= 32 && p + 32 <= rec.Length)
                    {
                        long mftChg = BitConverter.ToInt64(rec, p + 0x10);
                        long lastMod = BitConverter.ToInt64(rec, p + 0x08);
                        long chosen = mftChg > 0 ? mftChg : lastMod;
                        try { if (chosen > 0) modTime = DateTime.FromFileTime(chosen); } catch { }
                    }
                }
                else if (attrType == 0x30 && nonResident == 0) // $FILE_NAME
                {
                    ushort valLen = BitConverter.ToUInt16(rec, attrOff + 0x10);
                    ushort valOff = BitConverter.ToUInt16(rec, attrOff + 0x14);
                    int p = attrOff + valOff;
                    if (valLen >= 68 && p + 68 <= rec.Length)
                    {
                        byte fnLen = rec[p + 0x40];
                        byte ns = rec[p + 0x41];
                        if (p + 0x42 + fnLen * 2 <= rec.Length)
                        {
                            // Prefer Win32 (1) or Win32&DOS (3) over DOS-only (2)
                            if (bestNs == 255 || (bestNs == 2 && ns != 2) || ns == 1 || ns == 3)
                            {
                                bestNs = ns;
                                parentRec = (long)(BitConverter.ToUInt64(rec, p) & 0x0000FFFFFFFFFFFFUL);
                                if (!modTime.HasValue)
                                {
                                    long rawFt = BitConverter.ToInt64(rec, p + 0x10);
                                    try { if (rawFt > 0) modTime = DateTime.FromFileTime(rawFt); } catch { }
                                }
                                bestName = Encoding.Unicode.GetString(rec, p + 0x42, fnLen * 2);
                            }
                        }
                    }
                }
                else if (!isDir && !inUse && attrType == 0x80 && nameLen == 0) // Unnamed $DATA of deleted file
                {
                    if (nonResident == 0)
                    {
                        uint resLen = BitConverter.ToUInt32(rec, attrOff + 0x10);
                        ushort resOff = BitConverter.ToUInt16(rec, attrOff + 0x14);
                        if (resLen > 0 && attrOff + resOff + resLen <= rec.Length)
                        {
                            dataSize = resLen;
                            resident = new byte[resLen];
                            Buffer.BlockCopy(rec, attrOff + resOff, resident, 0, (int)resLen);
                        }
                    }
                    else
                    {
                        if (attrOff + 0x38 <= rec.Length)
                        {
                            long allocSize = BitConverter.ToInt64(rec, attrOff + 0x28);
                            long realSize = BitConverter.ToInt64(rec, attrOff + 0x30);
                            ushort runsOff = BitConverter.ToUInt16(rec, attrOff + 0x20);
                            runs = DecodeDataRuns(rec, attrOff + runsOff, attrOff + (int)attrLen, clusterSize);
                            dataSize = realSize > 0 ? realSize : (allocSize > 0 ? allocSize : (runs?.Sum(x => x.LengthBytes) ?? 0));
                        }
                    }
                }

                attrOff += (ushort)attrLen;
            }

            if (string.IsNullOrEmpty(bestName)) return;

            if (isDir)
            {
                dirMap[recordIndex] = new MftDirEntry { ParentRecord = parentRec, Name = bestName };
                return;
            }

            // Only collect DELETED image / camera RAW files with valid size & data (up to 300 MB for medium-format RAWs)
            if (!inUse && dataSize >= 4096 && dataSize <= 300L * 1024 * 1024 &&
                ((runs != null && runs.Count > 0) || resident != null))
            {
                string ext = Path.GetExtension(bestName);
                if (IsSupportedRecoveryExt(ext))
                {
                    candidates.Add(new MftDeletedCandidate
                    {
                        RecordIndex = recordIndex,
                        ParentRecord = parentRec,
                        FileName = bestName,
                        Extension = ext.ToLowerInvariant(),
                        FileSize = dataSize,
                        ModifiedTime = modTime,
                        DataRuns = runs,
                        ResidentBytes = resident
                    });
                }
            }
        }

        private static List<DataRunExtent> DecodeDataRuns(byte[] buf, int start, int end, long clusterSize)
        {
            var list = new List<DataRunExtent>();
            int pos = start;
            long currentLcn = 0;

            while (pos < end)
            {
                byte header = buf[pos++];
                if (header == 0) break;

                int lenBytes = header & 0x0F;
                int offBytes = (header >> 4) & 0x0F;
                if (lenBytes == 0 || pos + lenBytes + offBytes > end) break;

                long clusterCount = 0;
                for (int i = 0; i < lenBytes; i++)
                    clusterCount |= ((long)buf[pos + i]) << (8 * i);
                pos += lenBytes;

                long lcnDelta = 0;
                if (offBytes > 0)
                {
                    for (int i = 0; i < offBytes; i++)
                        lcnDelta |= ((long)buf[pos + i]) << (8 * i);
                    // Sign-extend negative delta
                    if ((buf[pos + offBytes - 1] & 0x80) != 0)
                    {
                        for (int i = offBytes; i < 8; i++)
                            lcnDelta |= 0xFFL << (8 * i);
                    }
                    pos += offBytes;
                    currentLcn += lcnDelta;

                    if (currentLcn >= 0 && clusterCount > 0)
                    {
                        list.Add(new DataRunExtent
                        {
                            OffsetBytes = currentLcn * clusterSize,
                            LengthBytes = clusterCount * clusterSize
                        });
                    }
                }
            }

            return list;
        }

        private static string ReconstructMftPath(long parentRec, string fileName, string driveRootClean, Dictionary<long, MftDirEntry> dirMap)
        {
            var parts = new List<string> { fileName };
            long cur = parentRec;
            var visited = new HashSet<long>();

            for (int depth = 0; depth < 48; depth++)
            {
                if (cur == 5 || !visited.Add(cur)) break;
                if (!dirMap.TryGetValue(cur, out var dir)) break;
                if (!string.IsNullOrEmpty(dir.Name) && dir.Name != ".")
                    parts.Add(dir.Name);
                cur = dir.ParentRecord;
            }

            parts.Reverse();
            char sep = Path.DirectorySeparatorChar;
            return driveRootClean + sep + string.Join(sep, parts);
        }

        private static byte[] ReadMftBytes(FileStream volStream, List<DataRunExtent>? runs, byte[]? resident, long fileSize, long maxPreviewBytes = 0)
        {
            if (resident != null) return resident;
            if (runs == null || runs.Count == 0 || fileSize <= 0) return Array.Empty<byte>();

            long targetLen = maxPreviewBytes > 0 ? Math.Min(fileSize, maxPreviewBytes) : fileSize;
            if (targetLen > 300L * 1024 * 1024) targetLen = 300L * 1024 * 1024;
            byte[] outBuf = new byte[targetLen];
            long written = 0;

            foreach (var run in runs)
            {
                if (written >= targetLen) break;
                int toRead = (int)Math.Min(run.LengthBytes, targetLen - written);
                int got = ReadVolumeAligned(volStream, run.OffsetBytes, outBuf, (int)written, toRead);
                written += got;
                if (got < toRead) break;
            }

            if (written < outBuf.Length)
                Array.Resize(ref outBuf, (int)written);

            return outBuf;
        }

        // ==================== MODE 2B: EXFAT DELETED DIRECTORY SCAN (SDXC / CFEXPRESS / USB) ====================
        private static List<RecoveredPhotoItem> ScanExFatDeletedEntries(
            FileStream volStream,
            byte[] boot,
            DriveTargetInfo drive,
            string? folderPathFilter,
            IProgress<RecoveryScanProgress>? progress,
            Action<RecoveredPhotoItem>? onItemFound,
            CancellationToken ct)
        {
            var results = new List<RecoveredPhotoItem>();

            int bytesPerSectorShift = boot[0x6C];
            int sectorsPerClusterShift = boot[0x6D];
            if (bytesPerSectorShift < 9 || bytesPerSectorShift > 12 || sectorsPerClusterShift > 25)
                throw new InvalidOperationException("Thông số cấu trúc exFAT không hợp lệ.");

            long bytesPerSector = 1L << bytesPerSectorShift;
            long clusterSize = bytesPerSector << sectorsPerClusterShift;
            uint fatOffsetSec = BitConverter.ToUInt32(boot, 0x50);
            uint clusterHeapOffsetSec = BitConverter.ToUInt32(boot, 0x58);
            uint clusterCount = BitConverter.ToUInt32(boot, 0x5C);
            uint rootCluster = BitConverter.ToUInt32(boot, 0x60);

            long fatByteOffset = fatOffsetSec * bytesPerSector;
            long heapByteOffset = clusterHeapOffsetSec * bytesPerSector;
            long ClusterToByteOffset(uint cluster) => heapByteOffset + (long)(cluster - 2) * clusterSize;

            uint ReadNextExFatCluster(uint cluster)
            {
                if (cluster < 2 || cluster >= clusterCount + 2) return 0xFFFFFFFF;
                byte[] b = new byte[4];
                if (ReadVolumeAligned(volStream, fatByteOffset + (long)cluster * 4, b, 0, 4) < 4)
                    return 0xFFFFFFFF;
                return BitConverter.ToUInt32(b, 0);
            }

            string normalizedFolderFilter = string.IsNullOrWhiteSpace(folderPathFilter)
                ? ""
                : folderPathFilter.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string driveRootClean = drive.RootPath.TrimEnd('\\', '/');

            var visitedDirClusters = new HashSet<uint>();
            var dirQueue = new Queue<(uint StartCluster, string PathPrefix, bool ParentDeleted, bool NoFatChain, long DirSize)>();
            dirQueue.Enqueue((rootCluster, driveRootClean, false, false, 0));

            int dirsScanned = 0;
            progress?.Report(new RecoveryScanProgress
            {
                ScannedBytes = 5,
                TotalBytes = 100,
                StatusText = $"Đang đọc bảng thư mục exFAT trên {drive.RootPath}..."
            });

            while (dirQueue.Count > 0 && dirsScanned < 4096)
            {
                ct.ThrowIfCancellationRequested();
                var (startClus, dirPath, parentDeleted, noFatChain, dirLen) = dirQueue.Dequeue();
                if (startClus < 2 || startClus >= clusterCount + 2 || !visitedDirClusters.Add(startClus))
                    continue;

                dirsScanned++;

                // Read directory cluster chain (cap at 4 MB per directory)
                var dirClusters = new List<uint>();
                uint curClus = startClus;
                int maxDirClusters = (int)Math.Max(1, Math.Min(64, (4L * 1024 * 1024) / Math.Max(4096, clusterSize)));
                int expectedClusters = noFatChain && dirLen > 0
                    ? (int)Math.Min(maxDirClusters, (dirLen + clusterSize - 1) / clusterSize)
                    : maxDirClusters;

                for (int step = 0; step < expectedClusters; step++)
                {
                    if (curClus < 2 || curClus >= clusterCount + 2) break;
                    dirClusters.Add(curClus);
                    if (noFatChain || parentDeleted)
                    {
                        curClus++;
                        if (step >= 3 && !noFatChain) break;
                    }
                    else
                    {
                        uint next = ReadNextExFatCluster(curClus);
                        if (next >= 0xFFFFFFF8 || next < 2 || next >= clusterCount + 2) break;
                        curClus = next;
                    }
                }

                byte[] dirBuf = new byte[dirClusters.Count * clusterSize];
                for (int cIdx = 0; cIdx < dirClusters.Count; cIdx++)
                {
                    ReadVolumeAligned(volStream, ClusterToByteOffset(dirClusters[cIdx]), dirBuf, (int)(cIdx * clusterSize), (int)clusterSize);
                }

                int totalEntries = dirBuf.Length / 32;
                for (int e = 0; e < totalEntries; e++)
                {
                    int off = e * 32;
                    byte entryType = dirBuf[off];
                    if (entryType == 0x00) break; // End of directory

                    bool isLiveFile = entryType == 0x85;
                    bool isDeletedFile = entryType == 0x05;
                    if (!isLiveFile && !isDeletedFile) continue;

                    byte secCount = dirBuf[off + 1];
                    if (secCount < 2 || e + secCount >= totalEntries) continue;

                    ushort attrs = BitConverter.ToUInt16(dirBuf, off + 4);
                    bool isSubDir = (attrs & 0x10) != 0;
                    DateTime? modTime = DecodeDosDateTime(BitConverter.ToUInt32(dirBuf, off + 12));

                    int streamOff = (e + 1) * 32;
                    byte streamType = dirBuf[streamOff];
                    if (streamType is not (0xC0 or 0x40)) continue;

                    byte generalFlags = dirBuf[streamOff + 1];
                    bool entryNoFatChain = (generalFlags & 0x02) != 0;
                    byte nameLen = dirBuf[streamOff + 3];
                    uint firstCluster = BitConverter.ToUInt32(dirBuf, streamOff + 20);
                    long dataLen = BitConverter.ToInt64(dirBuf, streamOff + 24);

                    var nameSb = new StringBuilder(nameLen);
                    for (int s = 2; s <= secCount; s++)
                    {
                        int nOff = (e + s) * 32;
                        byte nType = dirBuf[nOff];
                        if (nType is not (0xC1 or 0x41)) break;
                        nameSb.Append(Encoding.Unicode.GetString(dirBuf, nOff + 2, 30));
                    }

                    string fileName = nameSb.ToString();
                    if (fileName.Length > nameLen) fileName = fileName.Substring(0, nameLen);
                    fileName = fileName.Trim('\0', ' ');
                    e += secCount;

                    if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or "..") continue;
                    string fullPath = dirPath + Path.DirectorySeparatorChar + fileName;

                    if (isSubDir)
                    {
                        if (firstCluster >= 2 && firstCluster < clusterCount + 2)
                            dirQueue.Enqueue((firstCluster, fullPath, isDeletedFile || parentDeleted, entryNoFatChain, dataLen));
                        continue;
                    }

                    // Collect DELETED files (or files inside a deleted directory!)
                    if (!isDeletedFile && !parentDeleted) continue;
                    if (firstCluster < 2 || firstCluster >= clusterCount + 2) continue;
                    if (dataLen < 4096 || dataLen > 300L * 1024 * 1024) continue;

                    string ext = Path.GetExtension(fileName);
                    if (!IsSupportedRecoveryExt(ext)) continue;

                    if (!string.IsNullOrEmpty(normalizedFolderFilter) &&
                        !fullPath.StartsWith(normalizedFolderFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    long startOffset = ClusterToByteOffset(firstCluster);
                    if (startOffset < 0 || startOffset + 512 > drive.TotalSizeBytes) continue;

                    // Verify plausible header & build thumbnail strictly in RAM
                    bool isRaw = ImageService.IsRawExtension(ext);
                    int previewCap = (int)Math.Min(dataLen, isRaw ? 12L * 1024 * 1024 : 6L * 1024 * 1024);
                    byte[] previewBuf = new byte[previewCap];
                    int got = ReadVolumeAligned(volStream, startOffset, previewBuf, 0, previewCap);
                    if (got < 64 || !HasPlausibleImageHeader(previewBuf, ext)) continue;

                    object? thumb = null;
                    string dimText = ImageService.GetFormatBrandLabel(ext);
                    try
                    {
                        byte[]? disp = ImageService.ExtractDisplayableImageBytesFromMemory(previewBuf, ext) ?? (isRaw ? null : previewBuf);
                        if (disp != null && disp.Length > 0)
                        {
                            thumb = TryBuildThumbnailFromBytes(disp, out string d, out _, out _);
                            if (!string.IsNullOrEmpty(d)) dimText = isRaw ? $"{ImageService.GetFormatBrandLabel(ext)} ({d})" : d;
                        }
                    }
                    catch { }

                    var item = new RecoveredPhotoItem
                    {
                        FileName = fileName,
                        OriginalPath = fullPath,
                        Extension = ext.ToLowerInvariant(),
                        SourceDrive = drive.RootPath,
                        SourceType = RecoverySourceType.ExFatDir,
                        RawVolumePath = drive.VolumePath,
                        StartOffset = startOffset,
                        ByteLength = dataLen,
                        DataRuns = new List<DataRunExtent> { new() { OffsetBytes = startOffset, LengthBytes = dataLen } },
                        DeletedTime = modTime,
                        DimensionsText = dimText,
                        ExifSummary = $"exFAT ({Path.GetDirectoryName(fullPath)})",
                        Thumbnail = thumb,
                        IsSelected = true
                    };

                    results.Add(item);
                    onItemFound?.Invoke(item);
                }

                if (dirsScanned % 5 == 0)
                {
                    progress?.Report(new RecoveryScanProgress
                    {
                        ScannedBytes = Math.Min(95, dirsScanned * 2),
                        TotalBytes = 100,
                        FoundCount = results.Count,
                        StatusText = $"Đang quét bảng exFAT ({dirsScanned} thư mục) — Phát hiện {results.Count} ảnh đã xóa..."
                    });
                }
            }

            progress?.Report(new RecoveryScanProgress
            {
                ScannedBytes = 100,
                TotalBytes = 100,
                FoundCount = results.Count,
                StatusText = $"Hoàn tất quét bảng exFAT: tìm thấy {results.Count} ảnh đã xóa kèm tên gốc."
            });

            return results.OrderByDescending(x => x.DeletedTime ?? DateTime.MinValue).ToList();
        }

        // ==================== MODE 2C: FAT32 DELETED DIRECTORY SCAN (SD / USB <= 32GB) ====================
        private static List<RecoveredPhotoItem> ScanFat32DeletedEntries(
            FileStream volStream,
            byte[] boot,
            DriveTargetInfo drive,
            string? folderPathFilter,
            IProgress<RecoveryScanProgress>? progress,
            Action<RecoveredPhotoItem>? onItemFound,
            CancellationToken ct)
        {
            var results = new List<RecoveredPhotoItem>();

            ushort bytesPerSector = BitConverter.ToUInt16(boot, 0x0B);
            byte sectorsPerCluster = boot[0x0D];
            ushort reservedSectors = BitConverter.ToUInt16(boot, 0x0E);
            byte numFats = boot[0x10];
            uint fatSize32 = BitConverter.ToUInt32(boot, 0x24);
            uint rootCluster = BitConverter.ToUInt32(boot, 0x2C);
            if (bytesPerSector == 0 || sectorsPerCluster == 0 || fatSize32 == 0)
                throw new InvalidOperationException("Thông số cấu trúc FAT32 không hợp lệ.");

            long clusterSize = (long)bytesPerSector * sectorsPerCluster;
            long fatByteOffset = (long)reservedSectors * bytesPerSector;
            long dataStartOffset = ((long)reservedSectors + (long)numFats * fatSize32) * bytesPerSector;
            long ClusterToByteOffset(uint cluster) => dataStartOffset + (long)(cluster - 2) * clusterSize;

            uint ReadNextFat32Cluster(uint cluster)
            {
                byte[] b = new byte[4];
                if (ReadVolumeAligned(volStream, fatByteOffset + (long)cluster * 4, b, 0, 4) < 4)
                    return 0x0FFFFFFF;
                return BitConverter.ToUInt32(b, 0) & 0x0FFFFFFF;
            }

            string normalizedFolderFilter = string.IsNullOrWhiteSpace(folderPathFilter)
                ? ""
                : folderPathFilter.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string driveRootClean = drive.RootPath.TrimEnd('\\', '/');

            var visited = new HashSet<uint>();
            var queue = new Queue<(uint StartCluster, string PathPrefix, bool ParentDeleted)>();
            queue.Enqueue((rootCluster, driveRootClean, false));

            int dirsScanned = 0;
            while (queue.Count > 0 && dirsScanned < 4096)
            {
                ct.ThrowIfCancellationRequested();
                var (startClus, dirPath, parentDeleted) = queue.Dequeue();
                if (startClus < 2 || !visited.Add(startClus)) continue;
                dirsScanned++;

                var dirClusters = new List<uint>();
                uint cur = startClus;
                for (int step = 0; step < 64; step++)
                {
                    if (cur < 2 || cur >= 0x0FFFFFF8) break;
                    dirClusters.Add(cur);
                    if (parentDeleted)
                    {
                        cur++;
                        if (step >= 3) break;
                    }
                    else
                    {
                        uint next = ReadNextFat32Cluster(cur);
                        if (next < 2 || next >= 0x0FFFFFF8) break;
                        cur = next;
                    }
                }

                byte[] dirBuf = new byte[dirClusters.Count * clusterSize];
                for (int i = 0; i < dirClusters.Count; i++)
                    ReadVolumeAligned(volStream, ClusterToByteOffset(dirClusters[i]), dirBuf, (int)(i * clusterSize), (int)clusterSize);

                var lfnParts = new List<string>();
                int entryCount = dirBuf.Length / 32;
                for (int e = 0; e < entryCount; e++)
                {
                    int off = e * 32;
                    byte first = dirBuf[off];
                    if (first == 0x00) break;

                    byte attr = dirBuf[off + 11];
                    if (attr == 0x0F) // Long File Name (LFN) entry
                    {
                        string part = DecodeFatLfnPart(dirBuf, off);
                        lfnParts.Insert(0, part);
                        continue;
                    }

                    bool isDeleted = first == 0xE5;
                    bool isVolumeLabel = (attr & 0x08) != 0;
                    bool isSubDir = (attr & 0x10) != 0;

                    string lfn = lfnParts.Count > 0 ? string.Concat(lfnParts).Trim('\0', ' ') : "";
                    lfnParts.Clear();

                    if (isVolumeLabel) continue;

                    string shortName = DecodeFatShortName(dirBuf, off, isDeleted);
                    string fileName = !string.IsNullOrWhiteSpace(lfn) ? lfn : shortName;
                    if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or "..") continue;

                    ushort hiClus = BitConverter.ToUInt16(dirBuf, off + 20);
                    ushort loClus = BitConverter.ToUInt16(dirBuf, off + 26);
                    uint firstCluster = ((uint)hiClus << 16) | loClus;
                    long fileSize = BitConverter.ToUInt32(dirBuf, off + 28);
                    ushort modTimeRaw = BitConverter.ToUInt16(dirBuf, off + 22);
                    ushort modDateRaw = BitConverter.ToUInt16(dirBuf, off + 24);
                    DateTime? modTime = DecodeDosDateTime(((uint)modDateRaw << 16) | modTimeRaw);

                    string fullPath = dirPath + Path.DirectorySeparatorChar + fileName;
                    if (isSubDir)
                    {
                        if (firstCluster >= 2)
                            queue.Enqueue((firstCluster, fullPath, isDeleted || parentDeleted));
                        continue;
                    }

                    if (!isDeleted && !parentDeleted) continue;
                    if (firstCluster < 2 || fileSize < 4096 || fileSize > 300L * 1024 * 1024) continue;

                    string ext = Path.GetExtension(fileName);
                    if (!IsSupportedRecoveryExt(ext)) continue;

                    if (!string.IsNullOrEmpty(normalizedFolderFilter) &&
                        !fullPath.StartsWith(normalizedFolderFilter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    long startOffset = ClusterToByteOffset(firstCluster);
                    if (startOffset < 0 || startOffset + 512 > drive.TotalSizeBytes) continue;

                    bool isRaw = ImageService.IsRawExtension(ext);
                    int previewCap = (int)Math.Min(fileSize, isRaw ? 12L * 1024 * 1024 : 6L * 1024 * 1024);
                    byte[] previewBuf = new byte[previewCap];
                    int got = ReadVolumeAligned(volStream, startOffset, previewBuf, 0, previewCap);
                    if (got < 64 || !HasPlausibleImageHeader(previewBuf, ext)) continue;

                    object? thumb = null;
                    string dimText = ImageService.GetFormatBrandLabel(ext);
                    try
                    {
                        byte[]? disp = ImageService.ExtractDisplayableImageBytesFromMemory(previewBuf, ext) ?? (isRaw ? null : previewBuf);
                        if (disp != null && disp.Length > 0)
                        {
                            thumb = TryBuildThumbnailFromBytes(disp, out string d, out _, out _);
                            if (!string.IsNullOrEmpty(d)) dimText = isRaw ? $"{ImageService.GetFormatBrandLabel(ext)} ({d})" : d;
                        }
                    }
                    catch { }

                    var item = new RecoveredPhotoItem
                    {
                        FileName = fileName,
                        OriginalPath = fullPath,
                        Extension = ext.ToLowerInvariant(),
                        SourceDrive = drive.RootPath,
                        SourceType = RecoverySourceType.Fat32Dir,
                        RawVolumePath = drive.VolumePath,
                        StartOffset = startOffset,
                        ByteLength = fileSize,
                        DataRuns = new List<DataRunExtent> { new() { OffsetBytes = startOffset, LengthBytes = fileSize } },
                        DeletedTime = modTime,
                        DimensionsText = dimText,
                        ExifSummary = $"FAT32 ({Path.GetDirectoryName(fullPath)})",
                        Thumbnail = thumb,
                        IsSelected = true
                    };

                    results.Add(item);
                    onItemFound?.Invoke(item);
                }
            }

            progress?.Report(new RecoveryScanProgress
            {
                ScannedBytes = 100,
                TotalBytes = 100,
                FoundCount = results.Count,
                StatusText = $"Hoàn tất quét bảng FAT32: tìm thấy {results.Count} ảnh đã xóa."
            });

            return results.OrderByDescending(x => x.DeletedTime ?? DateTime.MinValue).ToList();
        }

        private static string DecodeFatLfnPart(byte[] buf, int off)
        {
            var sb = new StringBuilder(13);
            int[] offsets = { 1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30 };
            foreach (int o in offsets)
            {
                ushort ch = BitConverter.ToUInt16(buf, off + o);
                if (ch == 0x0000 || ch == 0xFFFF) break;
                sb.Append((char)ch);
            }
            return sb.ToString();
        }

        private static string DecodeFatShortName(byte[] buf, int off, bool isDeleted)
        {
            byte[] nameBytes = new byte[8];
            Buffer.BlockCopy(buf, off, nameBytes, 0, 8);
            if (isDeleted) nameBytes[0] = (byte)'_';
            string name = Encoding.ASCII.GetString(nameBytes).TrimEnd(' ', '\0');
            string ext = Encoding.ASCII.GetString(buf, off + 8, 3).TrimEnd(' ', '\0');
            return string.IsNullOrEmpty(ext) ? name : $"{name}.{ext}";
        }

        private static DateTime? DecodeDosDateTime(uint dos)
        {
            try
            {
                int sec = (int)((dos & 0x1F) * 2);
                int min = (int)((dos >> 5) & 0x3F);
                int hour = (int)((dos >> 11) & 0x1F);
                int day = (int)((dos >> 16) & 0x1F);
                int month = (int)((dos >> 21) & 0x0F);
                int year = (int)(((dos >> 25) & 0x7F) + 1980);
                if (month is < 1 or > 12 || day is < 1 or > 31 || hour > 23 || min > 59 || sec > 59)
                    return null;
                return new DateTime(year, month, day, hour, min, sec);
            }
            catch
            {
                return null;
            }
        }

        // ==================== MODE 3: HIGH-SPEED RAW SECTOR CARVING (SINGLE HANDLE, IN-RAM CARVING) ====================
        public static Task<List<RecoveredPhotoItem>> DeepScanDriveAsync(
            DriveTargetInfo drive,
            bool scanJpg,
            bool scanPng,
            bool scanNefRaw,
            long maxScanBytes,
            IProgress<RecoveryScanProgress>? progress,
            Action<RecoveredPhotoItem>? onItemFound,
            CancellationToken ct)
        {
            return Task.Run(() =>
            {
                var results = new List<RecoveredPhotoItem>();
                long totalToScan = maxScanBytes > 0 && maxScanBytes < drive.TotalSizeBytes
                    ? maxScanBytes
                    : drive.TotalSizeBytes;

                // Single read-only stream + 16 MB sequential scan buffer
                const int bufferSize = 16 * 1024 * 1024;
                byte[] buffer = new byte[bufferSize];

                using var volStream = OpenVolumeReadOnly(drive.VolumePath);

                long currentOffset = 0;
                int recoveredIndex = 0;
                var scanStart = DateTime.UtcNow;
                var lastReportTime = DateTime.UtcNow;

                while (currentOffset < totalToScan)
                {
                    ct.ThrowIfCancellationRequested();

                    int toRead = (int)Math.Min(bufferSize, totalToScan - currentOffset);
                    int read = ReadVolumeAligned(volStream, currentOffset, buffer, 0, toRead);
                    if (read <= 0) break;

                    long nextOffsetAfterChunk = currentOffset + read;

                    for (int i = 0; i <= read - 16; i += 512)
                    {
                        if (ct.IsCancellationRequested) break;
                        long sectorAbsOffset = currentOffset + i;

                        // 1. JPEG signature: FF D8 FF (E0, E1, E2, DB, EE, ED, FE, C0, C4)
                        if (scanJpg && buffer[i] == 0xFF && buffer[i + 1] == 0xD8 && buffer[i + 2] == 0xFF &&
                            (buffer[i + 3] is 0xE0 or 0xE1 or 0xE2 or 0xDB or 0xEE or 0xED or 0xFE or 0xC0 or 0xC4))
                        {
                            if (TryCarveJpegFast(volStream, buffer, i, read, sectorAbsOffset, totalToScan, out byte[] carvedBytes))
                            {
                                var thumb = TryBuildThumbnailFromBytes(carvedBytes, out string dimText, out int w, out int h);
                                if (thumb != null && w >= 160 && h >= 160 && carvedBytes.Length >= 10 * 1024)
                                {
                                    recoveredIndex++;
                                    var item = new RecoveredPhotoItem
                                    {
                                        FileName = $"CUU_ANH_{recoveredIndex:D5}.jpg",
                                        OriginalPath = $"Sector 0x{sectorAbsOffset:X}",
                                        Extension = ".jpg",
                                        SourceDrive = drive.RootPath,
                                        SourceType = RecoverySourceType.RawSectorCarve,
                                        RawVolumePath = drive.VolumePath,
                                        StartOffset = sectorAbsOffset,
                                        ByteLength = carvedBytes.Length,
                                        DimensionsText = dimText,
                                        ExifSummary = $"JPEG Full ({dimText}) @ Offset 0x{sectorAbsOffset:X}",
                                        Thumbnail = thumb,
                                        IsSelected = true
                                    };
                                    results.Add(item);
                                    onItemFound?.Invoke(item);

                                    long skipBytes = ((carvedBytes.Length + 511L) / 512L) * 512L;
                                    if (i + skipBytes < read)
                                    {
                                        i += (int)skipBytes - 512;
                                    }
                                    else
                                    {
                                        nextOffsetAfterChunk = sectorAbsOffset + skipBytes;
                                        break;
                                    }
                                }
                            }
                        }
                        // 1B. HEIC / HEIF / HIF signature: .... ftyp (heic / mif1 / heix / msf1)
                        else if (scanJpg && buffer[i + 4] == (byte)'f' && buffer[i + 5] == (byte)'t' &&
                                 buffer[i + 6] == (byte)'y' && buffer[i + 7] == (byte)'p' &&
                                 IsHeicFtypBrand(buffer, i + 8))
                        {
                            if (TryCarveIsoBmffFile(volStream, sectorAbsOffset, totalToScan, 35L * 1024 * 1024, out long heicLen))
                            {
                                int probeLen = (int)Math.Min(heicLen, 16L * 1024 * 1024);
                                byte[] heicBuf = new byte[probeLen];
                                if (ReadVolumeAligned(volStream, sectorAbsOffset, heicBuf, 0, probeLen) >= 1024)
                                {
                                    byte[]? disp = ImageService.ExtractDisplayableImageBytesFromMemory(heicBuf, ".heic");
                                    var thumb = disp != null ? TryBuildThumbnailFromBytes(disp, out string dimText, out _, out _) : null;
                                    if (thumb != null || heicLen >= 32 * 1024)
                                    {
                                        recoveredIndex++;
                                        var item = new RecoveredPhotoItem
                                        {
                                            FileName = $"CUU_ANH_{recoveredIndex:D5}.heic",
                                            OriginalPath = $"Sector 0x{sectorAbsOffset:X}",
                                            Extension = ".heic",
                                            SourceDrive = drive.RootPath,
                                            SourceType = RecoverySourceType.RawSectorCarve,
                                            RawVolumePath = drive.VolumePath,
                                            StartOffset = sectorAbsOffset,
                                            ByteLength = heicLen,
                                            DimensionsText = "HEIC / HIF",
                                            ExifSummary = $"HEIC/HIF @ Offset 0x{sectorAbsOffset:X}",
                                            Thumbnail = thumb,
                                            IsSelected = true
                                        };
                                        results.Add(item);
                                        onItemFound?.Invoke(item);

                                        long skipBytes = ((heicLen + 511L) / 512L) * 512L;
                                        if (i + skipBytes < read) i += (int)skipBytes - 512;
                                        else { nextOffsetAfterChunk = sectorAbsOffset + skipBytes; break; }
                                    }
                                }
                            }
                        }
                        // 2. PNG signature: 89 50 4E 47 0D 0A 1A 0A
                        else if (scanPng && buffer[i] == 0x89 && buffer[i + 1] == 0x50 && buffer[i + 2] == 0x4E &&
                                 buffer[i + 3] == 0x47 && buffer[i + 4] == 0x0D && buffer[i + 5] == 0x0A &&
                                 buffer[i + 6] == 0x1A && buffer[i + 7] == 0x0A)
                        {
                            if (TryCarvePngFast(volStream, buffer, i, read, sectorAbsOffset, totalToScan, out byte[] carvedBytes))
                            {
                                var thumb = TryBuildThumbnailFromBytes(carvedBytes, out string dimText, out int w, out int h);
                                if (thumb != null && w >= 150 && h >= 150)
                                {
                                    recoveredIndex++;
                                    var item = new RecoveredPhotoItem
                                    {
                                        FileName = $"CUU_ANH_{recoveredIndex:D5}.png",
                                        OriginalPath = $"Sector 0x{sectorAbsOffset:X}",
                                        Extension = ".png",
                                        SourceDrive = drive.RootPath,
                                        SourceType = RecoverySourceType.RawSectorCarve,
                                        RawVolumePath = drive.VolumePath,
                                        StartOffset = sectorAbsOffset,
                                        ByteLength = carvedBytes.Length,
                                        DimensionsText = dimText,
                                        ExifSummary = $"PNG ({dimText}) @ Offset 0x{sectorAbsOffset:X}",
                                        Thumbnail = thumb,
                                        IsSelected = true
                                    };
                                    results.Add(item);
                                    onItemFound?.Invoke(item);

                                    long skipBytes = ((carvedBytes.Length + 511L) / 512L) * 512L;
                                    if (i + skipBytes < read)
                                    {
                                        i += (int)skipBytes - 512;
                                    }
                                    else
                                    {
                                        nextOffsetAfterChunk = sectorAbsOffset + skipBytes;
                                        break;
                                    }
                                }
                            }
                        }
                        // 2B. WebP RIFF signature: "RIFF" .... "WEBP"
                        else if (scanPng && buffer[i] == (byte)'R' && buffer[i + 1] == (byte)'I' &&
                                 buffer[i + 2] == (byte)'F' && buffer[i + 3] == (byte)'F' &&
                                 buffer[i + 8] == (byte)'W' && buffer[i + 9] == (byte)'E' &&
                                 buffer[i + 10] == (byte)'B' && buffer[i + 11] == (byte)'P')
                        {
                            uint riffPayload = BitConverter.ToUInt32(buffer, i + 4);
                            long webpLen = riffPayload + 8L;
                            if (webpLen >= 1024 && webpLen <= 25 * 1024 * 1024 && sectorAbsOffset + webpLen <= totalToScan)
                            {
                                byte[] webpBytes = new byte[webpLen];
                                int avail = Math.Min((int)webpLen, read - i);
                                Buffer.BlockCopy(buffer, i, webpBytes, 0, avail);
                                if (avail < webpLen)
                                {
                                    ReadVolumeAligned(volStream, sectorAbsOffset + avail, webpBytes, avail, (int)webpLen - avail);
                                }
                                byte[]? disp = ImageService.ExtractDisplayableImageBytesFromMemory(webpBytes, ".webp");
                                var thumb = disp != null ? TryBuildThumbnailFromBytes(disp, out string dimText, out int w, out int h) : null;
                                if (thumb != null)
                                {
                                    recoveredIndex++;
                                    var item = new RecoveredPhotoItem
                                    {
                                        FileName = $"CUU_ANH_{recoveredIndex:D5}.webp",
                                        OriginalPath = $"Sector 0x{sectorAbsOffset:X}",
                                        Extension = ".webp",
                                        SourceDrive = drive.RootPath,
                                        SourceType = RecoverySourceType.RawSectorCarve,
                                        RawVolumePath = drive.VolumePath,
                                        StartOffset = sectorAbsOffset,
                                        ByteLength = webpLen,
                                        DimensionsText = "WebP",
                                        ExifSummary = $"WebP @ Offset 0x{sectorAbsOffset:X}",
                                        Thumbnail = thumb,
                                        IsSelected = true
                                    };
                                    results.Add(item);
                                    onItemFound?.Invoke(item);

                                    long skipBytes = ((webpLen + 511L) / 512L) * 512L;
                                    if (i + skipBytes < read) i += (int)skipBytes - 512;
                                    else { nextOffsetAfterChunk = sectorAbsOffset + skipBytes; break; }
                                }
                            }
                        }
                        // 3. Multi-Brand Camera RAW Carving:
                        //    - Canon .CR3 ("ftypcrx ")
                        //    - Fujifilm .RAF ("FUJIFILMCCD-RAW")
                        //    - Olympus .ORF ("IIRO" / "IIRS")
                        //    - Panasonic .RW2 ("IIU\0")
                        //    - TIFF-based RAWs: Nikon .NEF, Canon .CR2, Sony .ARW, Pentax .PEF, Samsung .SRW, Hasselblad .3FR, PhaseOne .IIQ, Leica .RWL, Universal .DNG
                        else if (scanNefRaw && IsPotentialCameraRawSectorHeader(buffer, i))
                        {
                            if (TryCarveCameraRawFast(
                                    volStream, buffer, i, read, sectorAbsOffset, totalToScan,
                                    out long rawLen, out string rawExt, out string rawBrand, out object? rawThumb))
                            {
                                recoveredIndex++;
                                var item = new RecoveredPhotoItem
                                {
                                    FileName = $"CUU_RAW_{recoveredIndex:D5}{rawExt}",
                                    OriginalPath = $"Sector 0x{sectorAbsOffset:X}",
                                    Extension = rawExt,
                                    SourceDrive = drive.RootPath,
                                    SourceType = RecoverySourceType.RawSectorCarve,
                                    RawVolumePath = drive.VolumePath,
                                    StartOffset = sectorAbsOffset,
                                    ByteLength = rawLen,
                                    DimensionsText = rawBrand,
                                    ExifSummary = $"{rawBrand} @ Offset 0x{sectorAbsOffset:X}",
                                    Thumbnail = rawThumb,
                                    IsSelected = true
                                };
                                results.Add(item);
                                onItemFound?.Invoke(item);

                                long skipBytes = ((rawLen + 511L) / 512L) * 512L;
                                if (i + skipBytes < read)
                                {
                                    i += (int)skipBytes - 512;
                                }
                                else
                                {
                                    nextOffsetAfterChunk = sectorAbsOffset + skipBytes;
                                    break;
                                }
                            }
                        }
                    }

                    currentOffset = nextOffsetAfterChunk;

                    if ((DateTime.UtcNow - lastReportTime).TotalMilliseconds >= 250)
                    {
                        lastReportTime = DateTime.UtcNow;
                        double elapsedSec = Math.Max(0.1, (DateTime.UtcNow - scanStart).TotalSeconds);
                        double speedMbps = (currentOffset / (1024.0 * 1024.0)) / elapsedSec;
                        double scannedGb = currentOffset / (1024.0 * 1024 * 1024);
                        double totalGb = totalToScan / (1024.0 * 1024 * 1024);
                        progress?.Report(new RecoveryScanProgress
                        {
                            ScannedBytes = currentOffset,
                            TotalBytes = totalToScan,
                            FoundCount = results.Count,
                            StatusText = $"Đang quét chỉ đọc {scannedGb:F2} / {totalGb:F2} GB ({speedMbps:F0} MB/s) — Tìm thấy {results.Count} ảnh..."
                        });
                    }
                }

                progress?.Report(new RecoveryScanProgress
                {
                    ScannedBytes = totalToScan,
                    TotalBytes = totalToScan,
                    FoundCount = results.Count,
                    StatusText = $"Hoàn tất quét chuyên sâu: tìm thấy {results.Count} ảnh có thể khôi phục."
                });

                return results;
            }, ct);
        }

        private static bool IsHeicFtypBrand(byte[] b, int off)
        {
            if (off + 4 > b.Length) return false;
            string brand = Encoding.ASCII.GetString(b, off, 4);
            return brand is "heic" or "heix" or "mif1" or "msf1" or "hevc" or "hevx";
        }

        private static bool TryCarveIsoBmffFile(FileStream volStream, long absOffset, long maxVolumeOffset, long maxFileBytes, out long exactLength)
        {
            exactLength = 0;
            long pos = 0;
            bool sawMdat = false;
            byte[] hdr16 = new byte[16];
            long cap = Math.Min(maxFileBytes, maxVolumeOffset - absOffset);

            while (pos + 8 <= cap)
            {
                if (ReadVolumeAligned(volStream, absOffset + pos, hdr16, 0, 16) < 8) break;
                long sz = (uint)((hdr16[0] << 24) | (hdr16[1] << 16) | (hdr16[2] << 8) | hdr16[3]);
                string tp = Encoding.ASCII.GetString(hdr16, 4, 4);
                if (sz == 1)
                {
                    ulong hi = (uint)((hdr16[8] << 24) | (hdr16[9] << 16) | (hdr16[10] << 8) | hdr16[11]);
                    ulong lo = (uint)((hdr16[12] << 24) | (hdr16[13] << 16) | (hdr16[14] << 8) | hdr16[15]);
                    sz = (long)((hi << 32) | lo);
                }
                if (sz < 8 || pos + sz > cap) break;
                if (tp is not ("ftyp" or "meta" or "moov" or "uuid" or "free" or "mdat" or "wide" or "skip" or "pdin"))
                    break;

                if (tp == "mdat") sawMdat = true;
                pos += sz;
                if (sawMdat && pos >= 16384) break;
            }

            if (sawMdat && pos >= 16384)
            {
                exactLength = pos;
                return true;
            }
            return false;
        }

        private static bool TryCarveJpegFast(
            FileStream volStream,
            byte[] chunkBuf,
            int bufOffset,
            int bufValidLen,
            long absOffset,
            long maxVolumeOffset,
            out byte[] carvedBytes)
        {
            carvedBytes = Array.Empty<byte>();
            const int maxJpgSize = 35 * 1024 * 1024;
            int readCap = (int)Math.Min(maxJpgSize, maxVolumeOffset - absOffset);
            if (readCap < 2048) return false;

            int availInBuf = bufValidLen - bufOffset;

            // If JPEG starts near the end of chunkBuf, load a fresh 512 KB aligned window so headers aren't cut off!
            byte[] workBuf = chunkBuf;
            int workOff = bufOffset;
            int workAvail = availInBuf;
            if (availInBuf < Math.Min(readCap, 512 * 1024))
            {
                int hdrWin = Math.Min(readCap, 2 * 1024 * 1024);
                workBuf = new byte[hdrWin];
                workAvail = ReadVolumeAligned(volStream, absOffset, workBuf, 0, hdrWin);
                workOff = 0;
                if (workAvail < 2048) return false;
            }

            int pos = 2; // Skip FF D8
            bool foundSos = false;
            int walkLimit = Math.Min(workAvail, 1024 * 1024);

            while (pos + 4 < walkLimit)
            {
                if (workBuf[workOff + pos] != 0xFF) return false;
                while (pos < walkLimit && workBuf[workOff + pos] == 0xFF) pos++;
                if (pos >= walkLimit) break;

                byte marker = workBuf[workOff + pos++];
                if (marker == 0xD9) return false;
                if (marker == 0x00 || (marker >= 0xD0 && marker <= 0xD7)) continue;

                if (pos + 2 > walkLimit) break;
                int segLen = (workBuf[workOff + pos] << 8) | workBuf[workOff + pos + 1];
                if (segLen < 2) return false;

                if (marker == 0xDA) // Start Of Scan
                {
                    pos += segLen;
                    foundSos = true;
                    break;
                }
                pos += segLen;
            }

            if (!foundSos) return false;

            // Search for real EOI (FF D9) inside workBuf first
            int searchLimit = Math.Min(workAvail, readCap);
            for (int p = pos; p < searchLimit - 1; p++)
            {
                if (workBuf[workOff + p] == 0xFF)
                {
                    byte next = workBuf[workOff + p + 1];
                    if (next == 0xD9)
                    {
                        int finalLen = p + 2;
                        carvedBytes = new byte[finalLen];
                        Buffer.BlockCopy(workBuf, workOff, carvedBytes, 0, finalLen);
                        return true;
                    }
                    if (next == 0x00 || (next >= 0xD0 && next <= 0xD7)) p++;
                }
            }

            // If JPEG extends past workBuf, read remaining bytes via 4KB-aligned volume read
            if (workAvail < readCap)
            {
                byte[] fullBuf = new byte[readCap];
                Buffer.BlockCopy(workBuf, workOff, fullBuf, 0, workAvail);
                int totalRead = workAvail + ReadVolumeAligned(volStream, absOffset + workAvail, fullBuf, workAvail, readCap - workAvail);

                for (int p = Math.Max(pos, workAvail - 2); p < totalRead - 1; p++)
                {
                    if (fullBuf[p] == 0xFF)
                    {
                        byte next = fullBuf[p + 1];
                        if (next == 0xD9)
                        {
                            int finalLen = p + 2;
                            carvedBytes = new byte[finalLen];
                            Buffer.BlockCopy(fullBuf, 0, carvedBytes, 0, finalLen);
                            return true;
                        }
                        if (next == 0x00 || (next >= 0xD0 && next <= 0xD7)) p++;
                    }
                }
            }

            return false;
        }

        private static bool TryCarvePngFast(
            FileStream volStream,
            byte[] chunkBuf,
            int bufOffset,
            int bufValidLen,
            long absOffset,
            long maxVolumeOffset,
            out byte[] carvedBytes)
        {
            carvedBytes = Array.Empty<byte>();
            const int maxPngSize = 25 * 1024 * 1024;
            int readCap = (int)Math.Min(maxPngSize, maxVolumeOffset - absOffset);
            if (readCap < 256) return false;

            int availInBuf = bufValidLen - bufOffset;
            byte[] buf;
            int validLen;

            if (availInBuf >= Math.Min(readCap, 4 * 1024 * 1024))
            {
                buf = chunkBuf;
                validLen = availInBuf;
            }
            else
            {
                buf = new byte[readCap];
                Buffer.BlockCopy(chunkBuf, bufOffset, buf, 0, availInBuf);
                validLen = availInBuf + ReadVolumeAligned(volStream, absOffset + availInBuf, buf, availInBuf, readCap - availInBuf);
                bufOffset = 0;
            }

            int pos = 8;
            while (pos + 12 <= validLen)
            {
                int o = bufOffset + pos;
                uint chunkLen = (uint)((buf[o] << 24) | (buf[o + 1] << 16) | (buf[o + 2] << 8) | buf[o + 3]);
                if (chunkLen > 20 * 1024 * 1024) return false;

                string chunkType = Encoding.ASCII.GetString(buf, o + 4, 4);
                long nextPos = (long)pos + 12 + chunkLen;
                if (nextPos > validLen) return false;

                pos = (int)nextPos;
                if (chunkType == "IEND")
                {
                    carvedBytes = new byte[pos];
                    Buffer.BlockCopy(buf, bufOffset, carvedBytes, 0, pos);
                    return true;
                }
            }

            return false;
        }

        private static bool IsPotentialCameraRawSectorHeader(byte[] b, int i)
        {
            // 1. TIFF LE/BE RAWs (.NEF, .CR2, .ARW, .PEF, .SRW, .DNG, .3FR, .IIQ, .RWL) + Olympus (.ORF) + Panasonic (.RW2)
            if (b[i] == 0x49 && b[i + 1] == 0x49)
            {
                bool validMagic = (b[i + 2] == 0x2A && b[i + 3] == 0x00) ||
                                  (b[i + 2] == 0x52 && (b[i + 3] == 0x4F || b[i + 3] == 0x53)) ||
                                  (b[i + 2] == 0x55 && b[i + 3] == 0x00);
                if (!validMagic) return false;
                uint ifdOff = BitConverter.ToUInt32(b, i + 4);
                return ifdOff >= 8 && ifdOff <= 65536;
            }
            if (b[i] == 0x4D && b[i + 1] == 0x4D && b[i + 2] == 0x00 && b[i + 3] == 0x2A)
            {
                uint ifdOff = (uint)((b[i + 4] << 24) | (b[i + 5] << 16) | (b[i + 6] << 8) | b[i + 7]);
                return ifdOff >= 8 && ifdOff <= 65536;
            }

            // 2. Canon .CR3 ("ftypcrx ")
            if (b[i + 4] == (byte)'f' && b[i + 5] == (byte)'t' && b[i + 6] == (byte)'y' && b[i + 7] == (byte)'p' &&
                b[i + 8] == (byte)'c' && b[i + 9] == (byte)'r' && b[i + 10] == (byte)'x' && b[i + 11] == (byte)' ')
            {
                return true;
            }

            // 3. Fujifilm .RAF ("FUJIFILMCCD-RAW ")
            if (b[i] == (byte)'F' && b[i + 1] == (byte)'U' && b[i + 2] == (byte)'J' && b[i + 3] == (byte)'I' &&
                b[i + 4] == (byte)'F' && b[i + 5] == (byte)'I' && b[i + 6] == (byte)'L' && b[i + 7] == (byte)'M')
            {
                return true;
            }

            return false;
        }

        private static bool TryCarveCameraRawFast(
            FileStream volStream,
            byte[] chunkBuf,
            int bufOffset,
            int bufValidLen,
            long absOffset,
            long maxVolumeOffset,
            out long rawLength,
            out string rawExt,
            out string brandLabel,
            out object? previewThumb)
        {
            rawLength = 0;
            rawExt = ".raw";
            brandLabel = "Camera RAW";
            previewThumb = null;

            int avail = bufValidLen - bufOffset;
            if (avail < 512) return false;

            // Case A: Canon .CR3 (ISOBMFF box walking gives exact byte size!)
            if (chunkBuf[bufOffset + 4] == (byte)'f' && chunkBuf[bufOffset + 5] == (byte)'t' &&
                chunkBuf[bufOffset + 6] == (byte)'y' && chunkBuf[bufOffset + 7] == (byte)'p' &&
                chunkBuf[bufOffset + 8] == (byte)'c' && chunkBuf[bufOffset + 9] == (byte)'r' &&
                chunkBuf[bufOffset + 10] == (byte)'x')
            {
                long pos = 0;
                bool sawMoov = false;
                bool sawMdat = false;
                byte[] hdr16 = new byte[16];
                long maxCr3 = Math.Min(120L * 1024 * 1024, maxVolumeOffset - absOffset);

                while (pos + 8 <= maxCr3)
                {
                    if (ReadVolumeAligned(volStream, absOffset + pos, hdr16, 0, 16) < 8) break;
                    long sz = (uint)((hdr16[0] << 24) | (hdr16[1] << 16) | (hdr16[2] << 8) | hdr16[3]);
                    string tp = Encoding.ASCII.GetString(hdr16, 4, 4);
                    if (sz == 1)
                    {
                        ulong hi = (uint)((hdr16[8] << 24) | (hdr16[9] << 16) | (hdr16[10] << 8) | hdr16[11]);
                        ulong lo = (uint)((hdr16[12] << 24) | (hdr16[13] << 16) | (hdr16[14] << 8) | hdr16[15]);
                        sz = (long)((hi << 32) | lo);
                    }
                    if (sz < 8 || pos + sz > maxCr3) break;
                    if (tp is not ("ftyp" or "moov" or "uuid" or "free" or "mdat" or "wide" or "skip"))
                        break;

                    if (tp == "moov") sawMoov = true;
                    if (tp == "mdat") sawMdat = true;
                    pos += sz;
                    if (sawMoov && sawMdat) break;
                }

                if (!sawMoov || pos < 64 * 1024) return false;

                int probeLen = (int)Math.Min(pos, 10 * 1024 * 1024);
                byte[] probe = new byte[probeLen];
                int got = ReadVolumeAligned(volStream, absOffset, probe, 0, probeLen);
                byte[]? disp = ImageService.ExtractDisplayableImageBytesFromMemory(probe, ".cr3");
                previewThumb = disp != null
                    ? TryBuildThumbnailFromBytes(disp, out _, out _, out _)
                    : TryExtractEmbeddedJpegThumb(probe, out _, 0, got);
                if (previewThumb == null) return false;

                rawExt = ".cr3";
                brandLabel = "Canon RAW (.CR3)";
                rawLength = pos;
                return true;
            }

            // Case B: Fujifilm .RAF ("FUJIFILMCCD-RAW ")
            if (avail >= 128 && Encoding.ASCII.GetString(chunkBuf, bufOffset, 15) == "FUJIFILMCCD-RAW")
            {
                uint jpgOff = (uint)((chunkBuf[bufOffset + 0x54] << 24) | (chunkBuf[bufOffset + 0x55] << 16) |
                                     (chunkBuf[bufOffset + 0x56] << 8) | chunkBuf[bufOffset + 0x57]);
                uint jpgLen = (uint)((chunkBuf[bufOffset + 0x58] << 24) | (chunkBuf[bufOffset + 0x59] << 16) |
                                     (chunkBuf[bufOffset + 0x5A] << 8) | chunkBuf[bufOffset + 0x5B]);
                uint cfaOff = (uint)((chunkBuf[bufOffset + 0x64] << 24) | (chunkBuf[bufOffset + 0x65] << 16) |
                                     (chunkBuf[bufOffset + 0x66] << 8) | chunkBuf[bufOffset + 0x67]);
                uint cfaLen = (uint)((chunkBuf[bufOffset + 0x68] << 24) | (chunkBuf[bufOffset + 0x69] << 16) |
                                     (chunkBuf[bufOffset + 0x6A] << 8) | chunkBuf[bufOffset + 0x6B]);

                if (jpgOff < 92 || jpgLen < 2048 || jpgLen > 25 * 1024 * 1024 || absOffset + jpgOff + jpgLen > maxVolumeOffset)
                    return false;

                byte[] jpgBuf = new byte[jpgLen];
                if (ReadVolumeAligned(volStream, absOffset + jpgOff, jpgBuf, 0, (int)jpgLen) < 2048) return false;

                previewThumb = TryBuildThumbnailFromBytes(jpgBuf, out _, out _, out _);
                if (previewThumb == null) return false;

                long exactRafLen = Math.Max((long)jpgOff + jpgLen, (long)cfaOff + cfaLen);
                if (exactRafLen < 1024 * 1024 || exactRafLen > 160L * 1024 * 1024)
                    exactRafLen = 50L * 1024 * 1024;

                rawExt = ".raf";
                brandLabel = "Fujifilm RAW (.RAF)";
                rawLength = Math.Min(exactRafLen, maxVolumeOffset - absOffset);
                return true;
            }

            // Case C: TIFF-based Camera RAWs (.NEF, .CR2, .ARW, .ORF, .RW2, .PEF, .SRW, .3FR, .IIQ, .RWL, .DNG)
            int headerCheckLen = Math.Min(32768, (int)Math.Min(maxVolumeOffset - absOffset, 32768));
            byte[] hdrSample;
            int hdrSampleOff;
            if (avail >= headerCheckLen)
            {
                hdrSample = chunkBuf;
                hdrSampleOff = bufOffset;
            }
            else
            {
                hdrSample = new byte[headerCheckLen];
                if (ReadVolumeAligned(volStream, absOffset, hdrSample, 0, headerCheckLen) < 2048) return false;
                hdrSampleOff = 0;
            }

            byte b0 = hdrSample[hdrSampleOff];
            byte b2 = hdrSample[hdrSampleOff + 2];
            byte b3 = hdrSample[hdrSampleOff + 3];
            string headerAscii = Encoding.ASCII.GetString(hdrSample, hdrSampleOff, headerCheckLen);

            if (b0 == 0x49 && b2 == 0x52 && (b3 == 0x4F || b3 == 0x53))
            {
                rawExt = ".orf";
                brandLabel = "OM / Olympus RAW (.ORF)";
            }
            else if (b0 == 0x49 && b2 == 0x55 && b3 == 0x00)
            {
                rawExt = ".rw2";
                brandLabel = "Panasonic Lumix RAW (.RW2)";
            }
            else if (hdrSample[hdrSampleOff + 8] == (byte)'C' && hdrSample[hdrSampleOff + 9] == (byte)'R')
            {
                rawExt = ".cr2";
                brandLabel = "Canon RAW (.CR2)";
            }
            else if (headerAscii.Contains("NIKON", StringComparison.OrdinalIgnoreCase))
            {
                rawExt = ".nef";
                brandLabel = "Nikon RAW (.NEF)";
            }
            else if (headerAscii.Contains("SONY", StringComparison.OrdinalIgnoreCase))
            {
                rawExt = ".arw";
                brandLabel = "Sony Alpha RAW (.ARW)";
            }
            else if (headerAscii.Contains("Canon", StringComparison.OrdinalIgnoreCase))
            {
                rawExt = ".cr2";
                brandLabel = "Canon RAW (.CR2)";
            }
            else if (headerAscii.Contains("PENTAX", StringComparison.OrdinalIgnoreCase) ||
                     headerAscii.Contains("RICOH", StringComparison.OrdinalIgnoreCase))
            {
                rawExt = ".pef";
                brandLabel = "Pentax / Ricoh RAW (.PEF)";
            }
            else if (headerAscii.Contains("SAMSUNG", StringComparison.OrdinalIgnoreCase))
            {
                rawExt = ".srw";
                brandLabel = "Samsung RAW (.SRW)";
            }
            else if (headerAscii.Contains("Hasselblad", StringComparison.OrdinalIgnoreCase))
            {
                rawExt = ".3fr";
                brandLabel = "Hasselblad RAW (.3FR)";
            }
            else if (headerAscii.Contains("Phase One", StringComparison.OrdinalIgnoreCase) ||
                     headerAscii.Contains("Leaf", StringComparison.OrdinalIgnoreCase))
            {
                rawExt = ".iiq";
                brandLabel = "Phase One RAW (.IIQ)";
            }
            else if (headerAscii.Contains("LEICA", StringComparison.OrdinalIgnoreCase))
            {
                rawExt = ".rwl";
                brandLabel = "Leica RAW (.RWL)";
            }
            else if (headerAscii.Contains("Adobe DNG", StringComparison.OrdinalIgnoreCase) ||
                     headerAscii.Contains("DJI", StringComparison.OrdinalIgnoreCase) ||
                     headerAscii.Contains("GoPro", StringComparison.OrdinalIgnoreCase))
            {
                rawExt = ".dng";
                brandLabel = "Universal DNG RAW (.DNG)";
            }
            else
            {
                return false;
            }

            // Probe first 6 MB for embedded JPEG preview to confirm valid camera RAW
            int probeCap = (int)Math.Min(6 * 1024 * 1024, maxVolumeOffset - absOffset);
            byte[] probeRaw;
            int probeOffset;
            int probeLenActual;

            if (avail >= probeCap)
            {
                probeRaw = chunkBuf;
                probeOffset = bufOffset;
                probeLenActual = probeCap;
            }
            else
            {
                probeRaw = new byte[probeCap];
                Buffer.BlockCopy(chunkBuf, bufOffset, probeRaw, 0, avail);
                probeLenActual = avail + ReadVolumeAligned(volStream, absOffset + avail, probeRaw, avail, probeCap - avail);
                probeOffset = 0;
            }

            previewThumb = TryExtractEmbeddedJpegThumb(probeRaw, out _, probeOffset, probeLenActual);
            if (previewThumb == null) return false;

            // Compute exact TIFF RAW byte length from IFD/SubIFD StripOffsets + StripByteCounts (instead of hardcoded 45 MB!)
            long exactTiffLen = EstimateTiffRawByteLength(volStream, absOffset, maxVolumeOffset);
            rawLength = exactTiffLen > 0
                ? Math.Min(exactTiffLen, maxVolumeOffset - absOffset)
                : Math.Min(35L * 1024 * 1024, maxVolumeOffset - absOffset);
            return true;
        }

        private static long EstimateTiffRawByteLength(FileStream volStream, long absOffset, long maxVolumeOffset)
        {
            try
            {
                long maxAllowed = Math.Min(180L * 1024 * 1024, maxVolumeOffset - absOffset);
                byte[] hdr = new byte[8];
                if (ReadVolumeAligned(volStream, absOffset, hdr, 0, 8) < 8) return 0;

                bool le = hdr[0] == 0x49 && hdr[1] == 0x49;
                if (!le && !(hdr[0] == 0x4D && hdr[1] == 0x4D)) return 0;

                ushort Read16(byte[] b, int o) => le ? (ushort)(b[o] | (b[o + 1] << 8)) : (ushort)((b[o] << 8) | b[o + 1]);
                uint Read32(byte[] b, int o) => le
                    ? (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24))
                    : (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);

                uint ifd0 = Read32(hdr, 4);
                var visited = new HashSet<long>();
                var queue = new Queue<long>();
                queue.Enqueue(ifd0);

                long maxEnd = 0;

                while (queue.Count > 0 && visited.Count < 48)
                {
                    long relIfd = queue.Dequeue();
                    if (relIfd < 8 || relIfd + 2 > maxAllowed || !visited.Add(relIfd)) continue;

                    byte[] cntBuf = new byte[2];
                    if (ReadVolumeAligned(volStream, absOffset + relIfd, cntBuf, 0, 2) < 2) continue;
                    ushort count = Read16(cntBuf, 0);
                    if (count == 0 || count > 512 || relIfd + 2 + count * 12L > maxAllowed) continue;

                    int tableBytes = (int)Math.Min(count * 12L + 4, maxAllowed - (relIfd + 2));
                    byte[] table = new byte[tableBytes];
                    if (ReadVolumeAligned(volStream, absOffset + relIfd + 2, table, 0, tableBytes) < count * 12) continue;

                    maxEnd = Math.Max(maxEnd, relIfd + 2 + tableBytes);

                    uint[]? stripOffs = null;
                    uint[]? stripLens = null;
                    uint[]? tileOffs = null;
                    uint[]? tileLens = null;
                    long jpgOff = 0, jpgLen = 0;

                    uint[]? ReadUIntArr(int valPos, ushort type, uint numVals)
                    {
                        if (numVals == 0 || numVals > 2048) return null;
                        int unit = type switch { 3 => 2, 4 or 13 => 4, _ => 0 };
                        if (unit == 0) return null;
                        long tot = (long)numVals * unit;
                        byte[] raw;
                        int off;
                        if (tot <= 4) { raw = table; off = valPos; }
                        else
                        {
                            uint ptr = Read32(table, valPos);
                            if (ptr + tot > maxAllowed) return null;
                            raw = new byte[tot];
                            if (ReadVolumeAligned(volStream, absOffset + ptr, raw, 0, (int)tot) < tot) return null;
                            off = 0;
                        }
                        var arr = new uint[numVals];
                        for (int k = 0; k < numVals; k++)
                            arr[k] = unit == 2 ? Read16(raw, off + k * 2) : Read32(raw, off + k * 4);
                        return arr;
                    }

                    for (int i = 0; i < count; i++)
                    {
                        int p = i * 12;
                        ushort tag = Read16(table, p);
                        ushort type = Read16(table, p + 2);
                        uint numVals = Read32(table, p + 4);
                        int valPos = p + 8;

                        if (tag == 0x0111) stripOffs = ReadUIntArr(valPos, type, numVals);
                        else if (tag == 0x0117) stripLens = ReadUIntArr(valPos, type, numVals);
                        else if (tag == 0x0144) tileOffs = ReadUIntArr(valPos, type, numVals);
                        else if (tag == 0x0145) tileLens = ReadUIntArr(valPos, type, numVals);
                        else if (tag == 0x0201) jpgOff = Read32(table, valPos);
                        else if (tag == 0x0202) jpgLen = Read32(table, valPos);
                        else if (tag == 0x002E && numVals > 1024 && numVals < 40_000_000)
                        {
                            long end2e = (long)Read32(table, valPos) + numVals;
                            if (end2e <= maxAllowed) maxEnd = Math.Max(maxEnd, end2e);
                        }
                        else if (tag is 0x014A or 0x8769)
                        {
                            var subs = ReadUIntArr(valPos, type, numVals);
                            if (subs != null) foreach (uint s in subs) if (s >= 8) queue.Enqueue(s);
                        }
                    }

                    if (jpgOff > 0 && jpgLen > 0 && jpgOff + jpgLen <= maxAllowed)
                        maxEnd = Math.Max(maxEnd, jpgOff + jpgLen);

                    if (stripOffs != null && stripLens != null)
                    {
                        int n = Math.Min(stripOffs.Length, stripLens.Length);
                        for (int k = 0; k < n; k++)
                        {
                            long end = (long)stripOffs[k] + stripLens[k];
                            if (end <= maxAllowed) maxEnd = Math.Max(maxEnd, end);
                        }
                    }

                    if (tileOffs != null && tileLens != null)
                    {
                        int n = Math.Min(tileOffs.Length, tileLens.Length);
                        for (int k = 0; k < n; k++)
                        {
                            long end = (long)tileOffs[k] + tileLens[k];
                            if (end <= maxAllowed) maxEnd = Math.Max(maxEnd, end);
                        }
                    }

                    if (tableBytes >= count * 12 + 4)
                    {
                        uint nextIfd = Read32(table, count * 12);
                        if (nextIfd >= 8 && nextIfd < maxAllowed) queue.Enqueue(nextIfd);
                    }
                }

                if (maxEnd >= 256 * 1024 && maxEnd <= maxAllowed)
                {
                    // Align cleanly to 4 KB + small 32 KB trailer margin (for MakerNote/XMP footers)
                    long padded = ((maxEnd + 32768L + 4095L) / 4096L) * 4096L;
                    return Math.Min(padded, maxAllowed);
                }
            }
            catch { }
            return 0;
        }

        private static object? TryExtractEmbeddedJpegThumb(byte[] data, out string dimText, int startOffset = 0, int? maxLen = null)
        {
            dimText = "";
            int limit = maxLen.HasValue ? Math.Min(data.Length, startOffset + maxLen.Value) : data.Length;
            for (int j = startOffset + 512; j < Math.Min(limit - 4, startOffset + 6 * 1024 * 1024); j++)
            {
                if (data[j] == 0xFF && data[j + 1] == 0xD8 && data[j + 2] == 0xFF)
                {
                    for (int k = j + 1024; k < limit - 1; k++)
                    {
                        if (data[k] == 0xFF && data[k + 1] == 0xD9)
                        {
                            byte[] jpgSlice = new byte[k + 2 - j];
                            Buffer.BlockCopy(data, j, jpgSlice, 0, jpgSlice.Length);
                            var thumb = TryBuildThumbnailFromBytes(jpgSlice, out string d, out int w, out int h);
                            if (thumb != null && w >= 160 && h >= 120)
                            {
                                dimText = d;
                                return thumb;
                            }
                            break;
                        }
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Strict 4096-byte sector-aligned volume reader for Windows raw volume handles (\\.\X:).
        /// Prevents Win32 ERROR_INVALID_PARAMETER (87) on 512e/4Kn SSDs, HDDs, SD/CFexpress cards!
        /// </summary>
        private static int ReadVolumeAligned(FileStream volStream, long exactOffset, byte[] dest, int destOffset, int exactCount)
        {
            if (exactCount <= 0 || exactOffset < 0) return 0;

            const long Align = 4096L;
            const int MaxChunk = 1024 * 1024; // 1 MB (strict multiple of 4096)

            long alignedStart = (exactOffset / Align) * Align;
            int leadSkip = (int)(exactOffset - alignedStart);
            int totalCopied = 0;
            long curAlignedPos = alignedStart;
            byte[] scratch = new byte[Math.Min(MaxChunk, (int)(((leadSkip + (long)exactCount + Align - 1) / Align) * Align))];

            while (totalCopied < exactCount)
            {
                int remainingExact = exactCount - totalCopied;
                long rawNeed = (totalCopied == 0 ? leadSkip : 0) + (long)remainingExact;
                int alignedToRead = (int)Math.Min(scratch.Length, ((rawNeed + Align - 1) / Align) * Align);
                if (alignedToRead <= 0) break;

                volStream.Seek(curAlignedPos, SeekOrigin.Begin);
                int got = ReadExact(volStream, scratch, 0, alignedToRead);
                if (got <= 0) break;

                int srcSkip = totalCopied == 0 ? leadSkip : 0;
                if (got <= srcSkip) break;

                int canCopy = Math.Min(remainingExact, got - srcSkip);
                Buffer.BlockCopy(scratch, srcSkip, dest, destOffset + totalCopied, canCopy);
                totalCopied += canCopy;
                curAlignedPos += got;

                if (got < alignedToRead) break;
            }

            return totalCopied;
        }

        private static long CopyVolumeRangeToStream(FileStream volStream, long exactOffset, long exactLength, Stream output)
        {
            if (exactLength <= 0 || exactOffset < 0) return 0;

            const long Align = 4096L;
            const int ChunkSize = 1024 * 1024; // 1 MB aligned buffer
            byte[] scratch = new byte[ChunkSize];

            long alignedStart = (exactOffset / Align) * Align;
            int leadSkip = (int)(exactOffset - alignedStart);
            long totalWritten = 0;
            long curAlignedPos = alignedStart;

            while (totalWritten < exactLength)
            {
                long remaining = exactLength - totalWritten;
                int skip = totalWritten == 0 ? leadSkip : 0;
                long rawNeed = skip + remaining;
                int alignedToRead = (int)Math.Min(ChunkSize, ((rawNeed + Align - 1) / Align) * Align);
                if (alignedToRead <= 0) break;

                volStream.Seek(curAlignedPos, SeekOrigin.Begin);
                int got = ReadExact(volStream, scratch, 0, alignedToRead);
                if (got <= skip) break;

                int toWrite = (int)Math.Min(remaining, got - skip);
                output.Write(scratch, skip, toWrite);
                totalWritten += toWrite;
                curAlignedPos += got;

                if (got < alignedToRead) break;
            }

            return totalWritten;
        }

        private static int ReadExact(Stream s, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = s.Read(buffer, offset + total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }

        // ==================== ZERO-WRITE PREVIEW & SAFE RECOVERY ====================
        public static Task<object?> LoadFullPreviewAsync(RecoveredPhotoItem item)
        {
            return Task.Run(() =>
            {
                try
                {
                    // For large RAW files, cap preview read in RAM to 24 MB (plenty for all embedded previews)
                    long previewMax = item.IsRaw ? 24L * 1024 * 1024 : 35L * 1024 * 1024;
                    byte[] bytes = ReadRecoveredBytesReadOnly(item, previewMax);
                    if (bytes.Length == 0) return null;

                    if (ImageService.IsRawExtension(item.Extension))
                    {
                        byte[]? disp = ImageService.ExtractDisplayableImageBytesFromMemory(bytes, item.Extension);
                        if (disp != null && disp.Length > 0)
                        {
                            var decoded = DecodeBitmap(disp, 1800);
                            if (decoded != null) return decoded;
                        }
                        var embedded = TryExtractEmbeddedJpegThumb(bytes, out _);
                        return embedded ?? item.Thumbnail;
                    }

                    byte[]? stdDisp = ImageService.ExtractDisplayableImageBytesFromMemory(bytes, item.Extension) ?? bytes;
                    return DecodeBitmap(stdDisp, 1800);
                }
                catch
                {
                    return null;
                }
            });
        }

        public static byte[] ReadRecoveredBytesReadOnly(RecoveredPhotoItem item, long maxBytes = 0)
        {
            if (item.SourceType == RecoverySourceType.RecycleBin)
            {
                if (!File.Exists(item.DataFilePath)) return Array.Empty<byte>();
                if (maxBytes <= 0) return File.ReadAllBytes(item.DataFilePath);
                using var rfs = new FileStream(item.DataFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                int len = (int)Math.Min(rfs.Length, maxBytes);
                byte[] b = new byte[len];
                int got = ReadExact(rfs, b, 0, len);
                if (got < b.Length) Array.Resize(ref b, got);
                return b;
            }

            if (item.SourceType is RecoverySourceType.NtfsMft or RecoverySourceType.ExFatDir or RecoverySourceType.Fat32Dir)
            {
                if (item.ResidentBytes != null) return item.ResidentBytes;
                if (item.DataRuns == null || item.DataRuns.Count == 0) return Array.Empty<byte>();
                using var mftVol = OpenVolumeReadOnly(item.RawVolumePath);
                return ReadMftBytes(mftVol, item.DataRuns, item.ResidentBytes, item.ByteLength, maxBytes);
            }

            long targetLen = maxBytes > 0 ? Math.Min(item.ByteLength, maxBytes) : item.ByteLength;
            if (targetLen <= 0 || targetLen > 260L * 1024 * 1024)
                return Array.Empty<byte>();

            using var fs = OpenVolumeReadOnly(item.RawVolumePath);
            byte[] buf = new byte[targetLen];
            int read = ReadVolumeAligned(fs, item.StartOffset, buf, 0, buf.Length);
            if (read != buf.Length)
                Array.Resize(ref buf, read);
            return buf;
        }

        public static Task<(int Success, int Failed, List<string> Errors)> SaveRecoveredItemsAsync(
            IEnumerable<RecoveredPhotoItem> items,
            string destinationFolder,
            IProgress<(int Done, int Total, string CurrentFile)>? progress,
            CancellationToken ct,
            int folderOrganizationMode = 0,
            bool allowSameDriveOverride = false)
        {
            // folderOrganizationMode:
            // 0 = Save flat into destinationFolder
            // 1 = Group into RAW vs Anh_Chuan subfolders
            // 2 = Preserve original folder structure (when available from RecycleBin / $MFT / exFAT / FAT32)
            return Task.Run(() =>
            {
                Directory.CreateDirectory(destinationFolder);
                var list = items.ToList();
                int ok = 0;
                int fail = 0;
                var errors = new List<string>();

                string destRoot = (Path.GetPathRoot(destinationFolder) ?? "").TrimEnd('\\', '/').ToUpperInvariant();
                var openVolumes = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);

                FileStream GetOrOpenVolume(string volumePath)
                {
                    if (!openVolumes.TryGetValue(volumePath, out var stream))
                    {
                        stream = OpenVolumeReadOnly(volumePath);
                        openVolumes[volumePath] = stream;
                    }
                    return stream;
                }

                try
                {
                    for (int idx = 0; idx < list.Count; idx++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var item = list[idx];
                        progress?.Report((idx + 1, list.Count, item.FileName));

                        string? createdFilePath = null;
                        try
                        {
                            string srcRoot = item.SourceDrive.TrimEnd('\\', '/').ToUpperInvariant();
                            if (!allowSameDriveOverride &&
                                item.SourceType != RecoverySourceType.RecycleBin &&
                                !string.IsNullOrEmpty(srcRoot) && srcRoot == destRoot)
                            {
                                throw new InvalidOperationException(
                                    $"Từ chối ghi đè lên cùng ổ đĩa nguồn ({srcRoot}). Vui lòng chọn thư mục lưu ở ổ đĩa khác để bảo toàn dữ liệu.");
                            }

                            string targetSubFolder = destinationFolder;
                            if (folderOrganizationMode == 1)
                            {
                                targetSubFolder = Path.Combine(destinationFolder, item.IsRaw ? "RAW" : "Anh_Chuan");
                                Directory.CreateDirectory(targetSubFolder);
                            }
                            else if (folderOrganizationMode == 2 && item.SourceType != RecoverySourceType.RawSectorCarve)
                            {
                                string? origDir = Path.GetDirectoryName(item.OriginalPath);
                                string? origRoot = Path.GetPathRoot(item.OriginalPath);
                                if (!string.IsNullOrWhiteSpace(origDir) && !string.IsNullOrWhiteSpace(origRoot) &&
                                    origDir.Length > origRoot.Length)
                                {
                                    string relSub = origDir.Substring(origRoot.Length).TrimStart('\\', '/');
                                    foreach (char invalid in Path.GetInvalidPathChars())
                                        relSub = relSub.Replace(invalid, '_');
                                    if (!string.IsNullOrWhiteSpace(relSub))
                                    {
                                        string candidateDir = Path.Combine(destinationFolder, relSub);
                                        if (candidateDir.Length < 215)
                                        {
                                            targetSubFolder = candidateDir;
                                            Directory.CreateDirectory(targetSubFolder);
                                        }
                                    }
                                }
                            }

                            string safeFileName = SanitizeFileName(item.FileName, item.Extension);
                            string outPath = GetUniquePath(targetSubFolder, safeFileName);
                            createdFilePath = outPath;

                            long bytesWritten = 0;

                            if (item.SourceType == RecoverySourceType.RecycleBin)
                            {
                                if (!File.Exists(item.DataFilePath))
                                    throw new FileNotFoundException("Tệp trong Thùng rác không còn tồn tại.", item.DataFilePath);

                                using (var srcFs = new FileStream(item.DataFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024))
                                using (var dstFs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024))
                                {
                                    srcFs.CopyTo(dstFs);
                                    bytesWritten = dstFs.Length;
                                }
                            }
                            else if (item.SourceType is RecoverySourceType.NtfsMft or RecoverySourceType.ExFatDir or RecoverySourceType.Fat32Dir)
                            {
                                using (var dstFs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024))
                                {
                                    if (item.ResidentBytes != null)
                                    {
                                        dstFs.Write(item.ResidentBytes, 0, item.ResidentBytes.Length);
                                        bytesWritten = item.ResidentBytes.Length;
                                    }
                                    else if (item.DataRuns != null && item.DataRuns.Count > 0)
                                    {
                                        var vol = GetOrOpenVolume(item.RawVolumePath);
                                        long remaining = item.ByteLength;
                                        foreach (var run in item.DataRuns)
                                        {
                                            if (remaining <= 0) break;
                                            long take = Math.Min(run.LengthBytes, remaining);
                                            long copied = CopyVolumeRangeToStream(vol, run.OffsetBytes, take, dstFs);
                                            bytesWritten += copied;
                                            remaining -= copied;
                                            if (copied < take) break;
                                        }
                                    }
                                }
                            }
                            else
                            {
                                var vol = GetOrOpenVolume(item.RawVolumePath);
                                using (var dstFs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024))
                                {
                                    bytesWritten = CopyVolumeRangeToStream(vol, item.StartOffset, item.ByteLength, dstFs);
                                }
                            }

                            if (bytesWritten <= 0)
                            {
                                try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                                throw new IOException("Không đọc được dữ liệu từ ổ nguồn (0 byte).");
                            }

                            try
                            {
                                File.SetAttributes(outPath, FileAttributes.Normal);
                                if (item.DeletedTime.HasValue && item.DeletedTime.Value.Year >= 1980 && item.DeletedTime.Value.Year <= 2100)
                                    File.SetLastWriteTime(outPath, item.DeletedTime.Value);
                            }
                            catch { }

                            ok++;
                        }
                        catch (Exception ex)
                        {
                            if (!string.IsNullOrEmpty(createdFilePath))
                            {
                                try
                                {
                                    if (File.Exists(createdFilePath) && new FileInfo(createdFilePath).Length == 0)
                                        File.Delete(createdFilePath);
                                }
                                catch { }
                            }
                            fail++;
                            errors.Add($"{item.FileName}: {ex.Message}");
                        }
                    }
                }
                finally
                {
                    foreach (var s in openVolumes.Values)
                    {
                        try { s.Dispose(); } catch { }
                    }
                }

                return (ok, fail, errors);
            }, ct);
        }

        private static string SanitizeFileName(string rawName, string fallbackExt)
        {
            string name = string.IsNullOrWhiteSpace(rawName) ? $"CUU_ANH{fallbackExt}" : rawName.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            name = name.TrimEnd(' ', '.');
            if (string.IsNullOrWhiteSpace(Path.GetExtension(name)) && !string.IsNullOrWhiteSpace(fallbackExt))
                name += fallbackExt;
            if (name.Length > 140)
            {
                string ext = Path.GetExtension(name);
                name = name.Substring(0, 140 - ext.Length) + ext;
            }
            return name;
        }

        private static string GetUniquePath(string folder, string fileName)
        {
            string candidate = Path.Combine(folder, fileName);
            if (!File.Exists(candidate)) return candidate;

            string name = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            int counter = 1;
            while (File.Exists(candidate))
            {
                candidate = Path.Combine(folder, $"{name}_{counter}{ext}");
                counter++;
            }
            return candidate;
        }

        private static object? TryBuildThumbnailFromFile(string filePath, out string dimText)
        {
            dimText = "";
            try
            {
                var (bytes, w, h) = ImageService.LoadPreviewImageBytes(filePath, 240);
                if (bytes != null && bytes.Length > 0)
                {
                    if (w > 0 && h > 0) dimText = $"{w}×{h}";
                    return DecodeBitmap(bytes, 220);
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static object? TryBuildThumbnailFromBytes(byte[] bytes, out string dimText, out int width, out int height)
        {
            dimText = "";
            width = 0;
            height = 0;
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                var info = SixLabors.ImageSharp.Image.Identify(ms);
                if (info == null) return null;
                width = info.Width;
                height = info.Height;
                dimText = $"{width}×{height}";

                return DecodeBitmap(bytes, 220);
            }
            catch
            {
                return null;
            }
        }

        private static object? DecodeBitmap(byte[] bytes, int decodeWidth)
        {
            try
            {
                if (BitmapFactory != null)
                    return BitmapFactory(bytes, decodeWidth);

                using var ms = new MemoryStream(bytes, writable: false);
                using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
                if (decodeWidth > 0 && img.Width > decodeWidth)
                {
                    int targetH = Math.Max(1, (int)Math.Round(img.Height * (decodeWidth / (double)img.Width)));
                    img.Mutate(ctx => ctx.Resize(decodeWidth, targetH));
                }
                using var outMs = new MemoryStream();
                img.Save(outMs, new JpegEncoder { Quality = 82 });
                return outMs.ToArray();
            }
            catch
            {
                return null;
            }
        }
    }
}
