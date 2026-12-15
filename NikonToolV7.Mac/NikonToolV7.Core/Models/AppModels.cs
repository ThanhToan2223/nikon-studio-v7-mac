using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AIPhotoManagerPro.Models
{
    public class LicenseValidationResult
    {
        public string Status { get; set; } = "";
        public string Message { get; set; } = "";
        public string ExpiryDate { get; set; } = "Vĩnh viễn";
        public string UserName { get; set; } = "Khách hàng";
        public string LicenseKey { get; set; } = "";
    }

    public class MaintenanceStatus
    {
        public bool IsMaintenance { get; set; }
        public string Status { get; set; } = "active";
        public string Message { get; set; } = "Hệ thống đang hoạt động bình thường.";
        public string EndTime { get; set; } = "";
    }

    public class ServerNotification
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Content { get; set; } = "";
        public string ImageUrl { get; set; } = "";
        public string ButtonText { get; set; } = "";
        public string ButtonLink { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string Signature { get; set; } = "";
    }

    public class AppUpdateInfo
    {
        public bool HasUpdate { get; set; }
        public string CurrentVersion { get; set; } = "";
        public string LatestVersion { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public string Changelog { get; set; } = "";
        public string ReleaseDate { get; set; } = "";
        public string Message { get; set; } = "";
        public bool ForceUpdate { get; set; }
    }

    public class FolderStats
    {
        public int JpgCount { get; set; }
        public int PngCount { get; set; }
        public int RawCount { get; set; }
        public int OtherCount { get; set; }
        public int PairCount { get; set; }
        public long TotalBytes { get; set; }

        public int TotalFiles => JpgCount + PngCount + RawCount + OtherCount;
        public string JpgText => $"{JpgCount:N0}";
        public string PngText => $"{PngCount:N0}";
        public string OtherText => $"{OtherCount:N0}";
        public string PngAndOtherText => $"{(PngCount + OtherCount):N0}";
        public string RawText => $"{RawCount:N0}";
        public string PairText => $"{PairCount:N0}";
        public string SizeText => TotalBytes >= 1024L * 1024 * 1024
            ? $"{TotalBytes / (1024.0 * 1024 * 1024):F2} GB"
            : $"{TotalBytes / (1024.0 * 1024.0):F2} MB";
    }

    public class PhotoFileEntry
    {
        public int Index { get; set; }
        public string FileName { get; set; } = "";
        public string FullPath { get; set; } = "";
        public string BaseName { get; set; } = "";
        public string Extension { get; set; } = "";
        public string Category { get; set; } = "";
        public string PairStatus { get; set; } = "";
        public bool IsRaw { get; set; }
        public bool HasPair { get; set; }
        public long SizeBytes { get; set; }
        public string SizeText => SizeBytes >= 1024 * 1024
            ? $"{SizeBytes / (1024.0 * 1024.0):F2} MB"
            : $"{SizeBytes / 1024.0:F1} KB";
        public DateTime ModifiedTime { get; set; }
        public string ModifiedText => ModifiedTime.ToString("yyyy-MM-dd HH:mm");
    }

    public class ImagePairGroup : INotifyPropertyChanged
    {
        private int _flagState; // 0 = Unflagged, 1 = Pick (P), -1 = Reject (X)

        public string BaseKey { get; set; } = "";
        public string BaseName { get; set; } = "";
        public List<string> Files { get; set; } = new();
        public bool HasJpg { get; set; }
        public bool HasRaw { get; set; }
        public bool IsPair => HasJpg && HasRaw;
        public string FormatBadgeText { get; set; } = "";

        public int FlagState
        {
            get => _flagState;
            set
            {
                if (_flagState != value)
                {
                    _flagState = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(FlagPrefix));
                    OnPropertyChanged(nameof(DisplayLabel));
                }
            }
        }

        public string FlagPrefix => _flagState switch
        {
            1 => "[CHỌN - C] ",
            -1 => "[LOẠI - X] ",
            _ => ""
        };

        public string DisplayLabel => $"{FlagPrefix}{BaseName}   [{FormatBadgeText}]";

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class ImageExifInfo
    {
        public string FileName { get; set; } = "";
        public string FilePath { get; set; } = "";
        public string Extension { get; set; } = "";
        public long FileSizeBytes { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double DpiX { get; set; }
        public double DpiY { get; set; }
        public int BitDepth { get; set; }
        public string ColorSpace { get; set; } = "";
        public string OrientationText { get; set; } = "";

        public string CameraMake { get; set; } = "";
        public string CameraModel { get; set; } = "";
        public string LensModel { get; set; } = "";
        public string BodySerialNumber { get; set; } = "";
        public string Software { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Copyright { get; set; } = "";

        public string ApertureText { get; set; } = "";
        public string ShutterSpeedText { get; set; } = "";
        public string IsoText { get; set; } = "";
        public string FocalLengthText { get; set; } = "";
        public string FocalLength35mmText { get; set; } = "";
        public string ExposureBiasText { get; set; } = "";
        public string ExposureProgramText { get; set; } = "";
        public string ExposureModeText { get; set; } = "";
        public string MeteringModeText { get; set; } = "";
        public string WhiteBalanceText { get; set; } = "";
        public string LightSourceText { get; set; } = "";
        public string FlashText { get; set; } = "";

        public DateTime? DateTaken { get; set; }
        public string SubSecTime { get; set; } = "";
        public DateTime CreationTime { get; set; }
        public DateTime LastModified { get; set; }

        public DateTime EffectiveDate => DateTaken ?? LastModified;
        public string EffectiveCamera => !string.IsNullOrWhiteSpace(CameraModel)
            ? CameraModel.Trim()
            : (!string.IsNullOrWhiteSpace(CameraMake) ? CameraMake.Trim() : "Unknown_Camera");

        public double Megapixels => (Width > 0 && Height > 0) ? (Width * (double)Height) / 1_000_000.0 : 0;

        public string DimensionsText => (Width > 0 && Height > 0)
            ? $"{Width} x {Height} px ({Megapixels:F2} MP)"
            : "RAW / EXIF";

        public string AspectRatioAndOrientationText
        {
            get
            {
                if (Width <= 0 || Height <= 0) return "-";
                int gcd = Gcd(Width, Height);
                int rw = Width / gcd;
                int rh = Height / gcd;
                double ratio = (double)Math.Max(Width, Height) / Math.Min(Width, Height);
                string ratioStr;
                if (Math.Abs(ratio - 1.5) < 0.03) ratioStr = Width >= Height ? "3:2" : "2:3";
                else if (Math.Abs(ratio - 1.333) < 0.03) ratioStr = Width >= Height ? "4:3" : "3:4";
                else if (Math.Abs(ratio - 1.777) < 0.03) ratioStr = Width >= Height ? "16:9" : "9:16";
                else if (Math.Abs(ratio - 1.0) < 0.02) ratioStr = "1:1";
                else ratioStr = $"{rw}:{rh}";

                string orient = Width > Height ? "Khung ngang (Landscape)" : (Height > Width ? "Khung dọc (Portrait)" : "Khung vuông");
                return $"{ratioStr} • {orient}";
            }
        }

        public string DetailedSizeText => FileSizeBytes >= 1024 * 1024
            ? $"{FileSizeBytes / (1024.0 * 1024.0):F2} MB ({FileSizeBytes:N0} bytes)"
            : $"{FileSizeBytes / 1024.0:F2} KB ({FileSizeBytes:N0} bytes)";

        public string ColorAndDpiText
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(ColorSpace)) parts.Add(ColorSpace);
                if (BitDepth > 0) parts.Add($"{BitDepth}-bit");
                if (DpiX > 0) parts.Add($"{Math.Round(DpiX)} DPI");
                return parts.Count > 0 ? string.Join(" • ", parts) : "sRGB • 24-bit";
            }
        }

        public string FullFocalLengthText
        {
            get
            {
                if (string.IsNullOrWhiteSpace(FocalLengthText)) return "Không ghi nhận";
                if (!string.IsNullOrWhiteSpace(FocalLength35mmText) && FocalLength35mmText != FocalLengthText)
                    return $"{FocalLengthText} (35mm: {FocalLength35mmText})";
                return FocalLengthText;
            }
        }

        public string DateText => DateTaken.HasValue
            ? DateTaken.Value.ToString("yyyy-MM-dd HH:mm:ss") + (string.IsNullOrEmpty(SubSecTime) ? "" : $".{SubSecTime}")
            : $"{LastModified:yyyy-MM-dd HH:mm} (Ngày tệp)";

        public string TargetFolder { get; set; } = "";

        private static int Gcd(int a, int b)
        {
            while (b != 0)
            {
                int t = b;
                b = a % b;
                a = t;
            }
            return Math.Max(1, a);
        }
    }

    public class DuplicateItemViewModel : INotifyPropertyChanged
    {
        private bool _isMarkedForDeletion;
        private object? _thumbnail;
        private byte[]? _thumbnailBytes;
        private Services.FaceQualityAnalysisResult? _faceAnalysis;
        private bool _isRecommendedOriginal;

        public string FilePath { get; set; } = "";
        public string FileName { get; set; } = "";
        public double SizeMb { get; set; }
        public long SizeBytes { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string DimensionsText => (Width > 0 && Height > 0) ? $"{Width} x {Height}" : "RAW Preview";
        public double QualityScore { get; set; }
        public bool HasLinkedRaw { get; set; }
        public string LinkedRawName { get; set; } = "";

        public bool IsRecommendedOriginal
        {
            get => _isRecommendedOriginal;
            set
            {
                if (_isRecommendedOriginal != value)
                {
                    _isRecommendedOriginal = value;
                    OnPropertyChanged();
                }
            }
        }

        public Services.FaceQualityAnalysisResult? FaceAnalysis
        {
            get => _faceAnalysis;
            set
            {
                _faceAnalysis = value;
                OnPropertyChanged();
            }
        }

        public bool IsMarkedForDeletion
        {
            get => _isMarkedForDeletion;
            set
            {
                if (_isMarkedForDeletion != value)
                {
                    _isMarkedForDeletion = value;
                    OnPropertyChanged();
                }
            }
        }

        public byte[]? ThumbnailBytes
        {
            get => _thumbnailBytes;
            set
            {
                _thumbnailBytes = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// UI-layer image object (Avalonia.Media.Imaging.Bitmap).
        /// </summary>
        public object? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class DuplicateGroupViewModel : INotifyPropertyChanged
    {
        private bool _isSelected;

        public int GroupIndex { get; set; }
        public string Title => $"Nhóm #{GroupIndex + 1}";
        public int MatchPercentage { get; set; }
        public string MatchBadgeText => $"{MatchPercentage}%";
        public List<DuplicateItemViewModel> Items { get; set; } = new();
        public string Subtitle => $"{Items.Count} tệp trùng lặp";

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

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
