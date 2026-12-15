using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIPhotoManagerPro.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace AIPhotoManagerPro.Services
{
    public class NaturalStringComparer : IComparer<string>
    {
        public static readonly NaturalStringComparer Instance = new();
        private static readonly Regex NumberRegex = new(@"(\d+)", RegexOptions.Compiled);

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var partsX = NumberRegex.Split(x);
            var partsY = NumberRegex.Split(y);
            int len = Math.Min(partsX.Length, partsY.Length);

            for (int i = 0; i < len; i++)
            {
                string px = partsX[i];
                string py = partsY[i];
                if (px == py) continue;

                bool isNumX = BigInteger.TryParse(px, out var numX);
                bool isNumY = BigInteger.TryParse(py, out var numY);

                if (isNumX && isNumY)
                {
                    int cmp = numX.CompareTo(numY);
                    if (cmp != 0) return cmp;
                }
                else
                {
                    int cmp = string.Compare(px, py, StringComparison.OrdinalIgnoreCase);
                    if (cmp != 0) return cmp;
                }
            }

            return partsX.Length.CompareTo(partsY.Length);
        }
    }

    internal class PersistedFormatSettings
    {
        public List<string>? StandardExtensions { get; set; }
        public List<string>? RawExtensions { get; set; }
        public string? ScanMode { get; set; }
        public int? SafeDeleteMode { get; set; }
    }

    public static class ImageService
    {
        // Canon CR3 metadata UUID: 85c0b687-820f-11e0-8111-f4ce462b6a48
        private static readonly byte[] CanonCr3MetaUuid =
        {
            0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0,
            0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48
        };

        // Canon CR3 full-size preview UUID: eaf42b5e-1c98-4b88-b9fb-b7dc406e4d16
        private static readonly byte[] CanonCr3PreviewUuid =
        {
            0xEA, 0xF4, 0x2B, 0x5E, 0x1C, 0x98, 0x4B, 0x88,
            0xB9, 0xFB, 0xB7, 0xDC, 0x40, 0x6E, 0x4D, 0x16
        };

        public static readonly string[] DefaultStandardExtensionList =
        {
            ".jpg", ".jpeg", ".jfif", ".jpe",
            ".png", ".webp", ".bmp", ".dib", ".gif",
            ".heic", ".heif", ".hif", ".avif",
            ".tif", ".tiff", ".jxr", ".wdp", ".tga"
        };

        public static readonly string[] DefaultRawExtensionList =
        {
            // Nikon
            ".nef", ".nrw",
            // Canon
            ".cr3", ".cr2", ".crw",
            // Sony Alpha / Cyber-shot
            ".arw", ".srf", ".sr2",
            // Fujifilm X / GFX
            ".raf",
            // Panasonic Lumix
            ".rw2", ".raw",
            // Olympus / OM System
            ".orf", ".ori",
            // Pentax / Ricoh
            ".pef", ".ptx",
            // Adobe / Universal / DJI / Apple ProRAW / Samsung Expert RAW
            ".dng",
            // Leica
            ".rwl", ".dcs",
            // Hasselblad
            ".3fr", ".fff",
            // Phase One / Leaf / Mamiya
            ".iiq", ".mos", ".mef", ".cap", ".eip",
            // Sigma Foveon / fp
            ".x3f",
            // Samsung NX
            ".srw",
            // Minolta / Konica Minolta
            ".mrw", ".mdc",
            // Kodak
            ".dcr", ".kdc", ".drf", ".kc2",
            // Epson / GoPro / Casio / Cinema
            ".erf", ".gpr", ".bay", ".ari"
        };

        private static readonly HashSet<string> NativeGdiAndImageSharpExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".jfif", ".jpe", ".png", ".bmp", ".dib", ".gif"
        };

        public static HashSet<string> StandardExtensions { get; set; } =
            new(DefaultStandardExtensionList, StringComparer.OrdinalIgnoreCase);

        public static HashSet<string> RawExtensions { get; set; } =
            new(DefaultRawExtensionList, StringComparer.OrdinalIgnoreCase);

        static ImageService()
        {
            LoadPersistedSettings(out _);
        }

        public static HashSet<string> AllImageExtensions
        {
            get
            {
                var set = new HashSet<string>(StandardExtensions, StringComparer.OrdinalIgnoreCase);
                set.UnionWith(RawExtensions);
                return set;
            }
        }

        private static string NormalizeExt(string? ext)
        {
            if (string.IsNullOrWhiteSpace(ext)) return "";
            string trimmed = ext.Trim();
            return trimmed.StartsWith('.') ? trimmed.ToLowerInvariant() : "." + trimmed.ToLowerInvariant();
        }

        public static bool IsRawExtension(string? ext)
        {
            string norm = NormalizeExt(ext);
            return !string.IsNullOrEmpty(norm) && RawExtensions.Contains(norm);
        }

        public static bool IsStandardImageExtension(string? ext)
        {
            string norm = NormalizeExt(ext);
            return !string.IsNullOrEmpty(norm) && StandardExtensions.Contains(norm);
        }

        public static bool IsSupportedImage(string filePath)
        {
            string ext = Path.GetExtension(filePath);
            return !string.IsNullOrEmpty(ext) && AllImageExtensions.Contains(ext);
        }

        public static bool IsJpegExtension(string? ext)
        {
            string norm = NormalizeExt(ext);
            return norm is ".jpg" or ".jpeg" or ".jfif" or ".jpe";
        }

        public static void ResetDefaultExtensions()
        {
            StandardExtensions = new HashSet<string>(DefaultStandardExtensionList, StringComparer.OrdinalIgnoreCase);
            RawExtensions = new HashSet<string>(DefaultRawExtensionList, StringComparer.OrdinalIgnoreCase);
        }

        private static string GetSettingsFilePath()
        {
            string dir = PlatformHelper.GetAppDataDirectory();
            return Path.Combine(dir, "format_settings.json");
        }

        public static void LoadPersistedSettings(out string? savedScanMode)
        {
            savedScanMode = null;
            try
            {
                string path = GetSettingsFilePath();
                if (!File.Exists(path)) return;

                var cfg = JsonSerializer.Deserialize<PersistedFormatSettings>(File.ReadAllText(path, Encoding.UTF8));
                if (cfg == null) return;

                if (cfg.StandardExtensions is { Count: > 0 })
                {
                    var std = new HashSet<string>(DefaultStandardExtensionList, StringComparer.OrdinalIgnoreCase);
                    foreach (var s in cfg.StandardExtensions)
                    {
                        string n = NormalizeExt(s);
                        if (!string.IsNullOrEmpty(n)) std.Add(n);
                    }
                    StandardExtensions = std;
                }

                if (cfg.RawExtensions is { Count: > 0 })
                {
                    var raw = new HashSet<string>(cfg.RawExtensions.Select(NormalizeExt).Where(x => !string.IsNullOrEmpty(x)),
                        StringComparer.OrdinalIgnoreCase);
                    // Ensure core camera RAW formats are present if upgrading from an older config
                    foreach (var def in DefaultRawExtensionList)
                        raw.Add(def);
                    RawExtensions = raw;
                }

                if (!string.IsNullOrWhiteSpace(cfg.ScanMode))
                    savedScanMode = cfg.ScanMode;

                if (cfg.SafeDeleteMode.HasValue && Enum.IsDefined(typeof(SafeDeleteMode), cfg.SafeDeleteMode.Value))
                    SafeDeleteService.CurrentMode = (SafeDeleteMode)cfg.SafeDeleteMode.Value;
            }
            catch { }
        }

        public static void SavePersistedSettings(string? scanMode = null)
        {
            try
            {
                var cfg = new PersistedFormatSettings
                {
                    StandardExtensions = StandardExtensions.OrderBy(x => x).ToList(),
                    RawExtensions = RawExtensions.OrderBy(x => x).ToList(),
                    ScanMode = scanMode,
                    SafeDeleteMode = (int)SafeDeleteService.CurrentMode
                };
                string json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(GetSettingsFilePath(), json, Encoding.UTF8);
            }
            catch { }
        }

        public static string GetFormatBrandLabel(string? ext)
        {
            return NormalizeExt(ext) switch
            {
                ".nef" or ".nrw" => "Nikon RAW",
                ".cr3" or ".cr2" or ".crw" => "Canon RAW",
                ".arw" or ".srf" or ".sr2" => "Sony Alpha RAW",
                ".raf" => "Fujifilm RAW",
                ".rw2" or ".raw" => "Panasonic Lumix RAW",
                ".orf" or ".ori" => "OM / Olympus RAW",
                ".pef" or ".ptx" => "Pentax / Ricoh RAW",
                ".dng" => "Universal DNG RAW",
                ".rwl" or ".dcs" => "Leica RAW",
                ".3fr" or ".fff" => "Hasselblad RAW",
                ".iiq" or ".mos" or ".cap" or ".eip" => "Phase One / Leaf RAW",
                ".mef" => "Mamiya RAW",
                ".x3f" => "Sigma RAW",
                ".srw" => "Samsung RAW",
                ".mrw" or ".mdc" => "Minolta RAW",
                ".dcr" or ".kdc" or ".drf" or ".kc2" => "Kodak RAW",
                ".erf" => "Epson RAW",
                ".gpr" => "GoPro RAW",
                ".bay" => "Casio RAW",
                ".ari" => "ARRI Cinema RAW",
                ".heic" or ".heif" or ".hif" => "Ảnh HEIF/HEIC (10-bit)",
                ".avif" => "Ảnh AVIF",
                ".webp" => "Ảnh WebP",
                ".tif" or ".tiff" => "Ảnh Studio TIFF",
                _ => IsRawExtension(ext) ? "Ảnh RAW" : "Ảnh chuẩn"
            };
        }

        public static List<string> FindLinkedRawFiles(string directoryPath, string baseName)
        {
            var matches = new List<string>();
            if (string.IsNullOrWhiteSpace(directoryPath) || string.IsNullOrWhiteSpace(baseName) || !Directory.Exists(directoryPath))
                return matches;

            try
            {
                foreach (string f in Directory.EnumerateFiles(directoryPath))
                {
                    string ext = Path.GetExtension(f);
                    if (IsRawExtension(ext) &&
                        string.Equals(Path.GetFileNameWithoutExtension(f), baseName, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(f);
                    }
                }
            }
            catch { }

            return matches;
        }

        public static string BuildOpenFileDialogFilter()
        {
            string allPatterns = string.Join(";", AllImageExtensions.OrderBy(x => x).Select(x => "*" + x));
            string stdPatterns = string.Join(";", StandardExtensions.OrderBy(x => x).Select(x => "*" + x));
            string rawPatterns = string.Join(";", RawExtensions.OrderBy(x => x).Select(x => "*" + x));
            return $"Tất cả tệp ảnh & RAW hỗ trợ|{allPatterns}|Ảnh chuẩn (JPG, PNG, HEIC, WebP, TIFF...)|{stdPatterns}|Tệp RAW Máy ảnh (Nikon, Canon, Sony, Fuji, Lumix, DNG...)|{rawPatterns}|Tất cả tệp (*.*)|*.*";
        }

        // ==================== UNIVERSAL IMAGE & MULTI-BRAND RAW PREVIEW EXTRACTOR ====================
        public static byte[]? ExtractDisplayableImageBytes(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            string ext = NormalizeExt(Path.GetExtension(filePath));

            try
            {
                // 1. Fast path for native GDI+ & ImageSharp formats (.jpg, .jpeg, .png, .bmp, .gif)
                if (NativeGdiAndImageSharpExts.Contains(ext))
                {
                    byte[] rawData = File.ReadAllBytes(filePath);
                    // Verify header isn't actually a disguised RAW or HEIC
                    if (rawData.Length >= 8)
                        return rawData;
                    return null;
                }

                // 2. Camera RAW formats across all manufacturers
                if (IsRawExtension(ext))
                {
                    byte[]? rawPreview = ExtractRawPreviewBytesFromFile(filePath, ext, out ushort outerOrient);
                    if (rawPreview != null && rawPreview.Length > 0)
                    {
                        return NormalizeOuterOrientationIfNeeded(rawPreview, outerOrient);
                    }

                    // Fallback: Native OS image transcoder (macOS sips / CoreImage)
                    byte[]? osRaw = TryTranscodeViaNativeOsToJpeg(filePath);
                    if (osRaw != null) return osRaw;

                    // Fallback: ImageSharp (for DNG/TIFF-like uncompressed files)
                    return TryTranscodeViaImageSharpToJpeg(filePath);
                }

                // 3. Modern standard formats (.webp, .tif, .tiff, .tga, .heic, .heif, .hif, .avif, .jxr, .wdp)
                if (ext is ".webp" or ".tif" or ".tiff" or ".tga")
                {
                    byte[]? sharpBytes = TryTranscodeViaImageSharpToJpeg(filePath, preservePngIfAlpha: ext == ".webp");
                    if (sharpBytes != null) return sharpBytes;
                }

                // Native macOS CoreImage (sips) handles .heic, .heif, .hif, .avif, .tif, .tiff, .webp natively
                byte[]? osBytes = TryTranscodeViaNativeOsToJpeg(filePath);
                if (osBytes != null) return osBytes;

                // Secondary fallback: ImageSharp or embedded JPEG inside HEIC/HIF/AVIF container
                byte[]? fallbackSharp = TryTranscodeViaImageSharpToJpeg(filePath);
                if (fallbackSharp != null) return fallbackSharp;

                byte[] fileBytes = File.ReadAllBytes(filePath);
                return FindBestEmbeddedJpeg(fileBytes);
            }
            catch
            {
                return null;
            }
        }

        public static byte[]? ExtractDisplayableImageBytesFromMemory(byte[] data, string? extHint = null)
        {
            if (data == null || data.Length < 16) return null;
            string ext = NormalizeExt(extHint);

            try
            {
                if (!IsRawExtension(ext) && NativeGdiAndImageSharpExts.Contains(ext))
                    return data;

                using var ms = new MemoryStream(data, writable: false);
                if (IsRawExtension(ext))
                {
                    byte[]? extracted = ExtractRawPreviewBytesFromStream(ms, ext, out ushort outerOrient);
                    if (extracted != null && extracted.Length > 0)
                        return NormalizeOuterOrientationIfNeeded(extracted, outerOrient);
                }

                byte[]? embedded = FindBestEmbeddedJpeg(data);
                if (embedded != null && embedded.Length > 0)
                    return embedded;

                // Fallback: ImageSharp from memory stream
                ms.Position = 0;
                using var sharpImg = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
                sharpImg.Mutate(ctx => ctx.AutoOrient());
                using var outMs = new MemoryStream();
                sharpImg.Save(outMs, new JpegEncoder { Quality = 93 });
                return outMs.ToArray();
            }
            catch { }

            return null;
        }

        private static byte[]? ExtractRawPreviewBytesFromFile(string filePath, string ext, out ushort outerOrientation)
        {
            outerOrientation = 1;
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);
                return ExtractRawPreviewBytesFromStream(fs, ext, out outerOrientation);
            }
            catch
            {
                return null;
            }
        }

        private static byte[]? ExtractRawPreviewBytesFromStream(Stream fs, string ext, out ushort outerOrientation)
        {
            outerOrientation = 1;
            long fileLen = fs.Length;
            if (fileLen < 32) return null;

            byte[] hdr = new byte[(int)Math.Min(64, fileLen)];
            fs.Position = 0;
            int hdrRead = ReadExactStream(fs, hdr, 0, hdr.Length);
            if (hdrRead < 16) return null;

            // 1. Fujifilm .RAF ("FUJIFILMCCD-RAW ")
            if (IsAsciiPrefix(hdr, 0, "FUJIFILMCCD-RAW"))
            {
                byte[]? rafJpg = TryExtractFujifilmRafPreview(fs, fileLen);
                if (rafJpg != null) return rafJpg;
            }

            // 2. Canon .CR3 & ISO Base Media File Format ("ftypcrx ", "ftypheic", "ftypmif1", etc.)
            if (hdrRead >= 12 && hdr[4] == (byte)'f' && hdr[5] == (byte)'t' && hdr[6] == (byte)'y' && hdr[7] == (byte)'p')
            {
                byte[]? cr3Jpg = TryExtractCanonCr3OrIsoBmffPreview(fs, fileLen, out outerOrientation);
                if (cr3Jpg != null) return cr3Jpg;
            }

            // 3. Sigma .X3F ("FOVb")
            if (hdr[0] == (byte)'F' && hdr[1] == (byte)'O' && hdr[2] == (byte)'V' && hdr[3] == (byte)'b')
            {
                byte[]? x3fJpg = TryExtractSigmaX3fPreview(fs, fileLen);
                if (x3fJpg != null) return x3fJpg;
            }

            // 4. Minolta .MRW (\0MRM)
            if (hdr[0] == 0x00 && hdr[1] == (byte)'M' && hdr[2] == (byte)'R' && hdr[3] == (byte)'M')
            {
                byte[]? mrwJpg = TryExtractMinoltaMrwPreview(fs, fileLen, out outerOrientation);
                if (mrwJpg != null) return mrwJpg;
            }

            // 5. TIFF-based RAWs (.NEF, .NRW, .CR2, .ARW, .SRF, .SR2, .ORF, .ORI, .RW2, .RAW, .PEF, .DNG, .RWL, .3FR, .FFF, .IIQ, .SRW, .GPR, .ERF, .MEF, .DCR, .KDC)
            if ((hdr[0] == 0x49 && hdr[1] == 0x49) || (hdr[0] == 0x4D && hdr[1] == 0x4D))
            {
                bool le = hdr[0] == 0x49;
                ushort magic = ReadU16(hdr, 2, le);
                // Standard TIFF (42), Olympus ORF (0x4F52 / 0x5352), Panasonic RW2 (0x0055)
                if (magic is 42 or 0x4F52 or 0x5352 or 0x0055)
                {
                    byte[]? tiffJpg = TryExtractTiffRawBestPreview(fs, 0, fileLen, out outerOrientation, out long bestPixels);
                    if (tiffJpg != null && bestPixels >= 300_000) // >= ~640x480
                        return tiffJpg;

                    // Some RAWs (e.g. Olympus .ORF, Sony .ARW, Pentax .PEF, Canon .CRW) keep a larger JPEG inside MakerNote;
                    // scan up to 32 MB stream window and compare against tiffJpg
                    byte[]? scanned = ScanStreamForBestEmbeddedJpeg(fs, 32 * 1024 * 1024, out long scannedPixels);
                    if (scanned != null && scannedPixels > bestPixels)
                        return scanned;
                    if (tiffJpg != null)
                        return tiffJpg;
                }
            }

            // 6. Universal fallback stream scan (covers Canon .CRW CIFF, Kodak, Casio .BAY, or non-standard headers)
            return ScanStreamForBestEmbeddedJpeg(fs, 48 * 1024 * 1024, out _);
        }

        private static byte[]? TryExtractFujifilmRafPreview(Stream fs, long fileLen)
        {
            if (fileLen < 128) return null;
            byte[] rafHdr = new byte[128];
            fs.Position = 0;
            if (ReadExactStream(fs, rafHdr, 0, 128) < 128) return null;

            uint jpgOffset = ReadU32(rafHdr, 0x54, le: false);
            uint jpgLen = ReadU32(rafHdr, 0x58, le: false);
            if (jpgOffset >= 92 && jpgLen > 1024 && (long)jpgOffset + jpgLen <= fileLen)
            {
                byte[] jpg = new byte[jpgLen];
                fs.Position = jpgOffset;
                int got = ReadExactStream(fs, jpg, 0, (int)jpgLen);
                if (got >= 1024 && jpg[0] == 0xFF && jpg[1] == 0xD8 && TryGetImageDimensions(jpg, out _, out _))
                    return jpg;
            }
            return null;
        }

        private static byte[]? TryExtractCanonCr3OrIsoBmffPreview(Stream fs, long fileLen, out ushort outerOrientation)
        {
            outerOrientation = 1;
            byte[]? bestJpeg = null;
            long bestPixels = 0;

            long pos = 0;
            byte[] boxHdr = new byte[32];

            while (pos + 8 <= fileLen)
            {
                fs.Position = pos;
                int r = ReadExactStream(fs, boxHdr, 0, (int)Math.Min(32, fileLen - pos));
                if (r < 8) break;

                long boxSize = ReadU32(boxHdr, 0, le: false);
                string boxType = Encoding.ASCII.GetString(boxHdr, 4, 4);
                int hdrLen = 8;

                if (boxSize == 1)
                {
                    if (r < 16) break;
                    boxSize = (long)ReadU64BE(boxHdr, 8);
                    hdrLen = 16;
                }
                else if (boxSize == 0)
                {
                    boxSize = fileLen - pos;
                }

                if (boxSize < hdrLen || pos + boxSize > fileLen) break;

                long payloadStart = pos + hdrLen;
                long payloadLen = boxSize - hdrLen;

                if (boxType == "moov" && payloadLen > 16 && payloadLen <= 16 * 1024 * 1024)
                {
                    byte[] moovBuf = new byte[payloadLen];
                    fs.Position = payloadStart;
                    if (ReadExactStream(fs, moovBuf, 0, (int)payloadLen) == payloadLen)
                    {
                        ParseCanonCr3MoovForOrientationAndThumb(moovBuf, out ushort cmtOrient, out byte[]? thmbJpg);
                        if (cmtOrient > 1) outerOrientation = cmtOrient;
                        if (thmbJpg != null && TryGetImageDimensions(thmbJpg, out int tw, out int th))
                        {
                            long px = (long)tw * th;
                            if (px > bestPixels)
                            {
                                bestPixels = px;
                                bestJpeg = thmbJpg;
                            }
                        }
                    }
                }
                else if (boxType == "uuid" && payloadLen > 32 && payloadLen <= 32 * 1024 * 1024)
                {
                    byte[] uuidBytes = new byte[16];
                    fs.Position = payloadStart;
                    if (ReadExactStream(fs, uuidBytes, 0, 16) == 16 && uuidBytes.SequenceEqual(CanonCr3PreviewUuid))
                    {
                        // Canon PRVW uuid box holds the full-resolution embedded JPEG!
                        int readLen = (int)payloadLen;
                        byte[] uuidBuf = new byte[readLen];
                        fs.Position = payloadStart;
                        if (ReadExactStream(fs, uuidBuf, 0, readLen) == readLen)
                        {
                            byte[]? prvwJpg = FindBestEmbeddedJpeg(uuidBuf);
                            if (prvwJpg != null && TryGetImageDimensions(prvwJpg, out int pw, out int ph))
                            {
                                long px = (long)pw * ph;
                                if (px > bestPixels)
                                {
                                    bestPixels = px;
                                    bestJpeg = prvwJpg;
                                }
                            }
                        }
                    }
                }
                else if (boxType == "mdat" && bestPixels < 500_000 && payloadLen > 1024)
                {
                    // Some CR3 / HIF files place a full-size JPEG track at the start of mdat
                    int probeLen = (int)Math.Min(payloadLen, 12 * 1024 * 1024);
                    byte[] probe = new byte[16];
                    fs.Position = payloadStart;
                    if (ReadExactStream(fs, probe, 0, 16) == 16 && probe[0] == 0xFF && probe[1] == 0xD8 && probe[2] == 0xFF)
                    {
                        byte[] mdatHead = new byte[probeLen];
                        fs.Position = payloadStart;
                        int got = ReadExactStream(fs, mdatHead, 0, probeLen);
                        if (got > 1024 && TryExtractStructuredJpeg(mdatHead, 0, out int endPos, out int mw, out int mh))
                        {
                            byte[] cand = new byte[endPos];
                            Buffer.BlockCopy(mdatHead, 0, cand, 0, endPos);
                            if (TryGetImageDimensions(cand, out int dw, out int dh) && (long)dw * dh > bestPixels)
                            {
                                bestPixels = (long)dw * dh;
                                bestJpeg = cand;
                            }
                        }
                    }
                }

                pos += boxSize;
            }

            return bestJpeg;
        }

        private static void ParseCanonCr3MoovForOrientationAndThumb(byte[] moov, out ushort orientation, out byte[]? thumbJpg)
        {
            orientation = 1;
            thumbJpg = null;

            int pos = 0;
            while (pos + 8 <= moov.Length)
            {
                long sz = ReadU32(moov, pos, le: false);
                string tp = Encoding.ASCII.GetString(moov, pos + 4, 4);
                int hl = 8;
                if (sz == 1 && pos + 16 <= moov.Length)
                {
                    sz = (long)ReadU64BE(moov, pos + 8);
                    hl = 16;
                }
                if (sz < hl || pos + sz > moov.Length) break;

                if (tp == "uuid" && sz >= hl + 16)
                {
                    bool isCanonMeta = true;
                    for (int k = 0; k < 16; k++)
                    {
                        if (moov[pos + hl + k] != CanonCr3MetaUuid[k]) { isCanonMeta = false; break; }
                    }

                    if (isCanonMeta)
                    {
                        int subPos = pos + hl + 16;
                        int subEnd = pos + (int)sz;
                        while (subPos + 8 <= subEnd)
                        {
                            uint subSz = ReadU32(moov, subPos, le: false);
                            string subTp = Encoding.ASCII.GetString(moov, subPos + 4, 4);
                            if (subSz < 8 || subPos + subSz > subEnd) break;

                            int dataStart = subPos + 8;
                            int dataLen = (int)subSz - 8;

                            if (subTp == "CMT1" && dataLen >= 16)
                            {
                                var dummy = new ImageExifInfo();
                                ParseTiffBufferInMemory(moov, dataStart, dataLen, dummy, out ushort orient);
                                if (orient > 1) orientation = orient;
                            }
                            else if (subTp == "THMB" && dataLen > 24 && thumbJpg == null)
                            {
                                var slice = new byte[dataLen];
                                Buffer.BlockCopy(moov, dataStart, slice, 0, dataLen);
                                thumbJpg = FindBestEmbeddedJpeg(slice);
                            }

                            subPos += (int)subSz;
                        }
                    }
                }

                pos += (int)sz;
            }
        }

        private static byte[]? TryExtractSigmaX3fPreview(Stream fs, long fileLen)
        {
            if (fileLen < 64) return null;
            byte[] tail = new byte[4];
            fs.Position = fileLen - 4;
            if (ReadExactStream(fs, tail, 0, 4) < 4) return null;

            uint dirOff = ReadU32(tail, 0, le: true);
            if (dirOff < 40 || dirOff + 12 > fileLen) return null;

            byte[] dirHdr = new byte[12];
            fs.Position = dirOff;
            if (ReadExactStream(fs, dirHdr, 0, 12) < 12) return null;
            if (!IsAsciiPrefix(dirHdr, 0, "SECd")) return null;

            uint entryCount = ReadU32(dirHdr, 8, le: true);
            if (entryCount == 0 || entryCount > 256 || dirOff + 12 + entryCount * 12L > fileLen)
                return null;

            byte[] entries = new byte[entryCount * 12];
            if (ReadExactStream(fs, entries, 0, entries.Length) < entries.Length) return null;

            byte[]? bestJpg = null;
            long bestPixels = 0;

            for (int i = 0; i < entryCount; i++)
            {
                int p = i * 12;
                uint secOff = ReadU32(entries, p, le: true);
                uint secLen = ReadU32(entries, p + 4, le: true);
                string tag = Encoding.ASCII.GetString(entries, p + 8, 4);

                if (tag is not ("IMA2" or "IMAG") || secLen < 32 || secLen > 32 * 1024 * 1024 || (long)secOff + secLen > fileLen)
                    continue;

                byte[] secHdr = new byte[28];
                fs.Position = secOff;
                if (ReadExactStream(fs, secHdr, 0, 28) < 28 || !IsAsciiPrefix(secHdr, 0, "SECi"))
                    continue;

                uint imgFormat = ReadU32(secHdr, 12, le: true);
                uint cols = ReadU32(secHdr, 16, le: true);
                uint rows = ReadU32(secHdr, 20, le: true);

                if (imgFormat == 18 && secLen > 28) // 18 = JPEG preview in Sigma X3F
                {
                    int jpgLen = (int)secLen - 28;
                    byte[] jpg = new byte[jpgLen];
                    fs.Position = secOff + 28;
                    if (ReadExactStream(fs, jpg, 0, jpgLen) == jpgLen && jpg[0] == 0xFF && jpg[1] == 0xD8)
                    {
                        long px = cols > 0 && rows > 0 ? (long)cols * rows : jpgLen;
                        if (px > bestPixels && TryGetImageDimensions(jpg, out int dw, out int dh))
                        {
                            bestPixels = (long)dw * dh;
                            bestJpg = jpg;
                        }
                    }
                }
            }

            return bestJpg;
        }

        private static byte[]? TryExtractMinoltaMrwPreview(Stream fs, long fileLen, out ushort outerOrientation)
        {
            outerOrientation = 1;
            byte[] hdr = new byte[8];
            fs.Position = 0;
            if (ReadExactStream(fs, hdr, 0, 8) < 8) return null;

            uint blocksLen = ReadU32(hdr, 4, le: false);
            long endHeader = Math.Min(fileLen, 8L + blocksLen);
            long pos = 8;

            while (pos + 8 <= endHeader)
            {
                fs.Position = pos;
                if (ReadExactStream(fs, hdr, 0, 8) < 8) break;
                string blkName = Encoding.ASCII.GetString(hdr, 1, 3);
                uint blkLen = ReadU32(hdr, 4, le: false);
                if (pos + 8 + blkLen > endHeader) break;

                if (blkName == "TTW" && blkLen > 16 && blkLen <= 16 * 1024 * 1024)
                {
                    byte[] ttw = new byte[blkLen];
                    if (ReadExactStream(fs, ttw, 0, (int)blkLen) == blkLen)
                    {
                        var dummy = new ImageExifInfo();
                        ParseTiffBufferInMemory(ttw, 0, ttw.Length, dummy, out outerOrientation);
                        byte[]? jpg = FindBestEmbeddedJpeg(ttw);
                        if (jpg != null) return jpg;
                    }
                }

                pos += 8 + blkLen;
            }

            return ScanStreamForBestEmbeddedJpeg(fs, 16 * 1024 * 1024, out _);
        }

        private static byte[]? TryExtractTiffRawBestPreview(
            Stream fs,
            long tiffBase,
            long fileLen,
            out ushort outerOrientation,
            out long bestPixels)
        {
            outerOrientation = 1;
            bestPixels = 0;
            byte[]? bestJpg = null;

            byte[] hdr = new byte[8];
            fs.Position = tiffBase;
            if (ReadExactStream(fs, hdr, 0, 8) < 8) return null;

            bool le = hdr[0] == 0x49 && hdr[1] == 0x49;
            if (!le && !(hdr[0] == 0x4D && hdr[1] == 0x4D)) return null;

            uint ifd0 = ReadU32(hdr, 4, le);
            var visited = new HashSet<long>();
            var ifdQueue = new Queue<(long Offset, bool IsRootIfd)>();
            ifdQueue.Enqueue((ifd0, true));

            var candidateSlices = new List<(long Offset, int Length)>();

            while (ifdQueue.Count > 0 && visited.Count < 64)
            {
                var (relIfdOff, isRoot) = ifdQueue.Dequeue();
                long absIfdOff = tiffBase + relIfdOff;
                if (relIfdOff == 0 || absIfdOff + 2 > fileLen || !visited.Add(absIfdOff))
                    continue;

                byte[] cntBuf = new byte[2];
                fs.Position = absIfdOff;
                if (ReadExactStream(fs, cntBuf, 0, 2) < 2) continue;
                ushort entryCount = ReadU16(cntBuf, 0, le);
                if (entryCount == 0 || entryCount > 512 || absIfdOff + 2 + entryCount * 12L > fileLen)
                    continue;

                int tableBytes = entryCount * 12 + 4;
                int actualTableBytes = (int)Math.Min(tableBytes, fileLen - (absIfdOff + 2));
                byte[] entries = new byte[actualTableBytes];
                if (ReadExactStream(fs, entries, 0, actualTableBytes) < entryCount * 12)
                    continue;

                long jpegInterchangeOff = 0;
                int jpegInterchangeLen = 0;
                uint[]? stripOffsets = null;
                uint[]? stripByteCounts = null;
                ushort compression = 0;

                for (int i = 0; i < entryCount; i++)
                {
                    int p = i * 12;
                    ushort tag = ReadU16(entries, p, le);
                    ushort type = ReadU16(entries, p + 2, le);
                    uint count = ReadU32(entries, p + 4, le);
                    int valPos = p + 8;

                    int unit = TiffUnitSize(type);
                    if (unit == 0) continue;
                    long totalBytes = (long)count * unit;

                    if (isRoot && tag == 0x0112 && count >= 1) // Orientation
                    {
                        ushort o = type == 3 ? ReadU16(entries, valPos, le) : (ushort)ReadU32(entries, valPos, le);
                        if (o is >= 1 and <= 8) outerOrientation = o;
                    }
                    else if (tag == 0x0103 && count >= 1) // Compression
                    {
                        compression = type == 3 ? ReadU16(entries, valPos, le) : (ushort)ReadU32(entries, valPos, le);
                    }
                    else if (tag == 0x002E && totalBytes > 1024 && totalBytes <= 35 * 1024 * 1024) // Panasonic RW2 JpgFromRaw!
                    {
                        uint relOff = ReadU32(entries, valPos, le);
                        if (tiffBase + relOff + totalBytes <= fileLen)
                            candidateSlices.Add((tiffBase + relOff, (int)totalBytes));
                    }
                    else if (tag == 0x0201 && count >= 1) // JPEGInterchangeFormat
                    {
                        jpegInterchangeOff = ReadU32(entries, valPos, le);
                    }
                    else if (tag == 0x0202 && count >= 1) // JPEGInterchangeFormatLength
                    {
                        jpegInterchangeLen = (int)ReadU32(entries, valPos, le);
                    }
                    else if (tag == 0x0111) // StripOffsets
                    {
                        stripOffsets = ReadTiffUIntArray(fs, tiffBase, fileLen, entries, valPos, type, count, le);
                    }
                    else if (tag == 0x0117) // StripByteCounts
                    {
                        stripByteCounts = ReadTiffUIntArray(fs, tiffBase, fileLen, entries, valPos, type, count, le);
                    }
                    else if (tag is 0x014A or 0x8769) // SubIFDs or ExifIFD
                    {
                        uint[]? subOffs = ReadTiffUIntArray(fs, tiffBase, fileLen, entries, valPos, type, count, le);
                        if (subOffs != null)
                        {
                            foreach (uint so in subOffs)
                            {
                                if (so > 0) ifdQueue.Enqueue((so, false));
                            }
                        }
                    }
                }

                if (jpegInterchangeOff > 0 && jpegInterchangeLen > 512 &&
                    jpegInterchangeLen <= 40 * 1024 * 1024 &&
                    tiffBase + jpegInterchangeOff + jpegInterchangeLen <= fileLen)
                {
                    candidateSlices.Add((tiffBase + jpegInterchangeOff, jpegInterchangeLen));
                }

                if (stripOffsets != null && stripByteCounts != null &&
                    stripOffsets.Length == 1 && stripByteCounts.Length == 1 &&
                    stripByteCounts[0] > 1024 && stripByteCounts[0] <= 40 * 1024 * 1024 &&
                    (compression is 6 or 7 or 0 || isRoot))
                {
                    long absStrip = tiffBase + stripOffsets[0];
                    if (absStrip + stripByteCounts[0] <= fileLen)
                        candidateSlices.Add((absStrip, (int)stripByteCounts[0]));
                }

                // Follow NextIFD pointer
                if (actualTableBytes >= entryCount * 12 + 4)
                {
                    uint nextIfd = ReadU32(entries, entryCount * 12, le);
                    if (nextIfd > 0 && tiffBase + nextIfd < fileLen)
                        ifdQueue.Enqueue((nextIfd, false));
                }
            }

            // Evaluate candidate slices (pick largest resolution valid JPEG)
            byte[] sig = new byte[4];
            foreach (var (sliceOff, sliceLen) in candidateSlices.Distinct())
            {
                if (sliceOff < 0 || sliceLen < 512 || sliceOff + sliceLen > fileLen) continue;
                fs.Position = sliceOff;
                if (ReadExactStream(fs, sig, 0, 4) < 4) continue;
                if (sig[0] != 0xFF || sig[1] != 0xD8 || sig[2] != 0xFF) continue;

                byte[] buf = new byte[sliceLen];
                fs.Position = sliceOff;
                int got = ReadExactStream(fs, buf, 0, sliceLen);
                if (got < 512) continue;

                if (TryGetImageDimensions(buf, out int w, out int h))
                {
                    long px = (long)w * h;
                    if (px > bestPixels || (px == bestPixels && bestJpg != null && got > bestJpg.Length))
                    {
                        bestPixels = px;
                        bestJpg = buf;
                    }
                }
            }

            return bestJpg;
        }

        private static uint[]? ReadTiffUIntArray(
            Stream fs, long tiffBase, long fileLen,
            byte[] entryBuf, int valPos, ushort type, uint count, bool le)
        {
            if (count == 0 || count > 64) return null;
            int unit = TiffUnitSize(type);
            if (unit is not (2 or 4)) return null;

            long totalBytes = (long)count * unit;
            byte[] raw;
            int offset;

            if (totalBytes <= 4)
            {
                raw = entryBuf;
                offset = valPos;
            }
            else
            {
                uint ptr = ReadU32(entryBuf, valPos, le);
                if (tiffBase + ptr + totalBytes > fileLen) return null;
                raw = new byte[totalBytes];
                long savedPos = fs.Position;
                fs.Position = tiffBase + ptr;
                int got = ReadExactStream(fs, raw, 0, (int)totalBytes);
                fs.Position = savedPos;
                if (got < totalBytes) return null;
                offset = 0;
            }

            var res = new uint[count];
            for (int i = 0; i < count; i++)
            {
                res[i] = unit == 2
                    ? ReadU16(raw, offset + i * 2, le)
                    : ReadU32(raw, offset + i * 4, le);
            }
            return res;
        }

        private static byte[]? ScanStreamForBestEmbeddedJpeg(Stream fs, int maxBytesToScan, out long bestPixels)
        {
            bestPixels = 0;
            int readLen = (int)Math.Min(fs.Length, maxBytesToScan);
            if (readLen < 256) return null;

            byte[] buf = new byte[readLen];
            fs.Position = 0;
            int actual = ReadExactStream(fs, buf, 0, readLen);
            if (actual < 256) return null;
            if (actual < buf.Length) Array.Resize(ref buf, actual);

            byte[]? best = FindBestEmbeddedJpeg(buf);
            if (best != null && TryGetImageDimensions(best, out int w, out int h))
                bestPixels = (long)w * h;
            return best;
        }

        private static byte[] NormalizeOuterOrientationIfNeeded(byte[] jpegBytes, ushort outerOrientation)
        {
            if (outerOrientation is <= 1 or > 8) return jpegBytes;

            // Fast check if the embedded JPEG already carries its own EXIF orientation > 1
            ushort innerOrient = PeekJpegExifOrientation(jpegBytes);
            if (innerOrient > 1) return jpegBytes;

            try
            {
                using var ms = new MemoryStream(jpegBytes, writable: false);
                using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
                ApplyOrientationTransform(img, outerOrientation);
                img.Metadata.ExifProfile = null;

                using var outMs = new MemoryStream();
                img.Save(outMs, new JpegEncoder { Quality = 95 });
                return outMs.ToArray();
            }
            catch
            {
                return jpegBytes;
            }
        }

        private static void ApplyOrientationTransform(Image<Rgba32> img, int orientation)
        {
            img.Mutate(ctx =>
            {
                switch (orientation)
                {
                    case 2: ctx.Flip(FlipMode.Horizontal); break;
                    case 3: ctx.Rotate(RotateMode.Rotate180); break;
                    case 4: ctx.Flip(FlipMode.Vertical); break;
                    case 5: ctx.Rotate(RotateMode.Rotate90).Flip(FlipMode.Horizontal); break;
                    case 6: ctx.Rotate(RotateMode.Rotate90); break;
                    case 7: ctx.Rotate(RotateMode.Rotate270).Flip(FlipMode.Horizontal); break;
                    case 8: ctx.Rotate(RotateMode.Rotate270); break;
                }
            });
        }

        private static ushort PeekJpegExifOrientation(byte[] jpeg)
        {
            if (jpeg.Length < 32 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return 0;
            int pos = 2;
            while (pos + 4 < Math.Min(jpeg.Length, 65536))
            {
                if (jpeg[pos] != 0xFF) break;
                while (pos < jpeg.Length && jpeg[pos] == 0xFF) pos++;
                if (pos >= jpeg.Length) break;
                byte marker = jpeg[pos++];
                if (marker == 0xDA || marker == 0xD9) break;
                if (pos + 2 > jpeg.Length) break;
                int segLen = (jpeg[pos] << 8) | jpeg[pos + 1];
                if (segLen < 2 || pos + segLen > jpeg.Length) break;

                if (marker == 0xE1 && segLen >= 16 && IsAsciiPrefix(jpeg, pos + 2, "Exif\0\0"))
                {
                    int tiffStart = pos + 8;
                    int tiffLen = segLen - 8;
                    var dummy = new ImageExifInfo();
                    ParseTiffBufferInMemory(jpeg, tiffStart, tiffLen, dummy, out ushort orient);
                    return orient;
                }
                pos += segLen;
            }
            return 0;
        }

        private static byte[]? TryTranscodeViaNativeOsToJpeg(string filePath, int quality = 95)
        {
            if (PlatformHelper.IsMacOS)
            {
                string tmpFile = Path.Combine(Path.GetTempPath(), $"nikon_sips_{Guid.NewGuid():N}.jpg");
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "/usr/bin/sips",
                        Arguments = $"-s format jpeg -s formatOptions {Math.Clamp(quality, 50, 100)} \"{filePath}\" --out \"{tmpFile}\"",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        proc.WaitForExit(15000);
                        if (proc.ExitCode == 0 && File.Exists(tmpFile))
                        {
                            byte[] bytes = File.ReadAllBytes(tmpFile);
                            if (bytes.Length > 64)
                                return bytes;
                        }
                    }
                }
                catch { }
                finally
                {
                    try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
                }
            }
            return null;
        }

        private static byte[]? TryTranscodeViaImageSharpToJpeg(string filePath, bool preservePngIfAlpha = false)
        {
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sharpImg = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(fs);
                SixLabors.ImageSharp.Processing.ProcessingExtensions.Mutate(
                    sharpImg,
                    ctx => SixLabors.ImageSharp.Processing.AutoOrientExtensions.AutoOrient(ctx));

                using var outMs = new MemoryStream();
                if (preservePngIfAlpha)
                {
                    sharpImg.Save(outMs, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
                }
                else
                {
                    sharpImg.Save(outMs, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 95 });
                }
                return outMs.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static byte[]? FindBestEmbeddedJpeg(byte[] data)
        {
            byte[]? bestJpeg = null;
            long bestPixels = 0;

            for (int i = 0; i < data.Length - 16; i++)
            {
                if (data[i] != 0xFF || data[i + 1] != 0xD8 || data[i + 2] != 0xFF)
                    continue;

                byte fourth = data[i + 3];
                if (fourth is not (0xE0 or 0xE1 or 0xE2 or 0xDB or 0xEE or 0xC0 or 0xC4 or 0xFE))
                    continue;

                if (TryExtractStructuredJpeg(data, i, out int endPos, out int imgW, out int imgH))
                {
                    int segLen = endPos - i;
                    long pixels = (long)imgW * imgH;

                    if (pixels > bestPixels || (pixels == bestPixels && bestJpeg != null && segLen > bestJpeg.Length))
                    {
                        var candidate = new byte[segLen];
                        Buffer.BlockCopy(data, i, candidate, 0, segLen);
                        if (TryGetImageDimensions(candidate, out int decW, out int decH))
                        {
                            long decPixels = (long)decW * decH;
                            if (decPixels > bestPixels || (decPixels == bestPixels && bestJpeg != null && segLen > bestJpeg.Length))
                            {
                                bestPixels = decPixels;
                                bestJpeg = candidate;
                            }
                        }
                    }

                    i = endPos - 1;
                }
            }

            return bestJpeg;
        }

        private static bool TryExtractStructuredJpeg(byte[] data, int start, out int endPos, out int width, out int height)
        {
            endPos = 0;
            width = 0;
            height = 0;

            int pos = start + 2;
            bool foundSos = false;
            int limit = data.Length;

            while (pos + 4 < limit)
            {
                if (data[pos] != 0xFF) return false;
                while (pos < limit && data[pos] == 0xFF) pos++;
                if (pos >= limit) return false;

                byte marker = data[pos++];
                if (marker == 0xD9) return false; // EOI before SOS
                if (marker == 0x00 || (marker >= 0xD0 && marker <= 0xD7)) continue;

                if (pos + 2 > limit) return false;
                int segLen = (data[pos] << 8) | data[pos + 1];
                if (segLen < 2 || pos + segLen > limit) return false;

                // Capture SOF0 / SOF1 / SOF2 dimensions
                if ((marker == 0xC0 || marker == 0xC1 || marker == 0xC2) && segLen >= 7)
                {
                    height = (data[pos + 3] << 8) | data[pos + 4];
                    width = (data[pos + 5] << 8) | data[pos + 6];
                }

                if (marker == 0xDA) // Start Of Scan (SOS)
                {
                    pos += segLen;
                    foundSos = true;
                    break;
                }

                pos += segLen;
            }

            if (!foundSos || width < 64 || height < 64) return false;

            // Locate real EOI (FF D9) after SOS, skipping stuffed FF 00 & RST markers
            for (int p = pos; p < limit - 1; p++)
            {
                if (data[p] == 0xFF)
                {
                    byte next = data[p + 1];
                    if (next == 0xD9)
                    {
                        endPos = p + 2;
                        return true;
                    }
                    if (next == 0x00 || (next >= 0xD0 && next <= 0xD7))
                    {
                        p++;
                    }
                }
            }

            return false;
        }

        private static bool TryGetImageDimensions(byte[] bytes, out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                var info = SixLabors.ImageSharp.Image.Identify(ms);
                if (info == null) return false;
                width = info.Width;
                height = info.Height;
                return width > 32 && height > 32;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Optional SkiaSharp-based watermark renderer hooked by the Avalonia desktop app
        /// for crisp cross-platform font rendering without commercial drawing licenses.
        /// Parameters: (sourceImageBytes, inputFilePath, options, previewOverrideMaxDim) => encodedJpegBytes.
        /// </summary>
        public static Func<byte[], string, WatermarkOptions, int, byte[]?>? ExternalWatermarkRenderer { get; set; }

        public static (byte[]? ImageBytes, int OrigWidth, int OrigHeight) LoadPreviewImageBytes(string filePath, int maxDimension = 1620)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return (null, 0, 0);

            try
            {
                byte[]? bytes = ExtractDisplayableImageBytes(filePath);
                if (bytes == null || bytes.Length == 0)
                    return (null, 0, 0);

                using var ms = new MemoryStream(bytes, writable: false);
                using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
                img.Mutate(ctx => ctx.AutoOrient());

                int origW = img.Width;
                int origH = img.Height;

                if (maxDimension > 0 && (origW > maxDimension || origH > maxDimension))
                {
                    double scale = (double)maxDimension / Math.Max(origW, origH);
                    int targetW = Math.Max(1, (int)Math.Round(origW * scale));
                    int targetH = Math.Max(1, (int)Math.Round(origH * scale));
                    img.Mutate(ctx => ctx.Resize(targetW, targetH));
                }

                using var outMs = new MemoryStream();
                img.Save(outMs, new JpegEncoder { Quality = 88 });
                return (outMs.ToArray(), origW, origH);
            }
            catch
            {
                return (null, 0, 0);
            }
        }

        public static byte[]? RenderResizedJpegBytes(string filePath, int maxDim, long quality = 86L)
        {
            try
            {
                byte[]? raw = ExtractDisplayableImageBytes(filePath);
                if (raw == null || raw.Length == 0) return null;

                using var ms = new MemoryStream(raw, writable: false);
                using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
                img.Mutate(ctx => ctx.AutoOrient());

                if (maxDim > 0 && (img.Width > maxDim || img.Height > maxDim))
                {
                    double scale = (double)maxDim / Math.Max(img.Width, img.Height);
                    int w = Math.Max(1, (int)Math.Round(img.Width * scale));
                    int h = Math.Max(1, (int)Math.Round(img.Height * scale));
                    img.Mutate(ctx => ctx.Resize(w, h));
                }

                using var outMs = new MemoryStream();
                img.Save(outMs, new JpegEncoder { Quality = (int)Math.Clamp(quality, 30L, 100L) });
                return outMs.ToArray();
            }
            catch
            {
                return null;
            }
        }

        public static void RotateImageOnDisk(string filePath, int angle)
        {
            string ext = NormalizeExt(Path.GetExtension(filePath));
            var rotMode = angle == 90 ? RotateMode.Rotate90 : RotateMode.Rotate270;

            if (ext is ".webp" or ".tif" or ".tiff" or ".tga" or ".jpg" or ".jpeg" or ".png" or ".bmp" or ".dib")
            {
                using var sharpImg = SixLabors.ImageSharp.Image.Load<Rgba32>(filePath);
                sharpImg.Mutate(ctx =>
                {
                    ctx.AutoOrient();
                    ctx.Rotate(rotMode);
                });
                sharpImg.Metadata.ExifProfile = null;

                if (ext == ".png")
                    sharpImg.Save(filePath, new PngEncoder());
                else if (ext is ".bmp" or ".dib")
                    sharpImg.Save(filePath, new BmpEncoder());
                else if (ext is ".jpg" or ".jpeg")
                    sharpImg.Save(filePath, new JpegEncoder { Quality = 95 });
                else
                    sharpImg.Save(filePath);
                return;
            }

            byte[]? data = ExtractDisplayableImageBytes(filePath);
            if (data == null || data.Length == 0)
                throw new InvalidOperationException("Không thể giải mã định dạng ảnh này để xoay trực tiếp.");

            using var ms = new MemoryStream(data, writable: false);
            using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
            img.Mutate(ctx =>
            {
                ctx.AutoOrient();
                ctx.Rotate(rotMode);
            });
            img.Metadata.ExifProfile = null;
            img.Save(filePath, new JpegEncoder { Quality = 95 });
        }

        public static bool ExtractEmbeddedJpegToFile(string rawFilePath, string outputJpgPath, long quality = 95L)
        {
            byte[]? jpegBytes = ExtractDisplayableImageBytes(rawFilePath);
            if (jpegBytes == null || jpegBytes.Length == 0)
                return false;

            using var ms = new MemoryStream(jpegBytes, writable: false);
            using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
            img.Mutate(ctx => ctx.AutoOrient());
            img.Metadata.ExifProfile = null;
            img.Save(outputJpgPath, new JpegEncoder { Quality = (int)Math.Clamp(quality, 30L, 100L) });
            return true;
        }

        public static byte[]? RenderWatermarkedJpegBytes(string inputFilePath, WatermarkOptions opt, int previewOverrideMaxDim = 0)
        {
            byte[]? bytes = ExtractDisplayableImageBytes(inputFilePath);
            if (bytes == null || bytes.Length == 0)
                return null;

            // Prefer SkiaSharp watermark renderer registered by the desktop app (supports full typography + logos + tiled diagonal text)
            if (ExternalWatermarkRenderer != null)
            {
                try
                {
                    byte[]? skiaResult = ExternalWatermarkRenderer(bytes, inputFilePath, opt, previewOverrideMaxDim);
                    if (skiaResult != null && skiaResult.Length > 0)
                        return skiaResult;
                }
                catch { }
            }

            // Headless ImageSharp fallback (resizes + overlays logo if present)
            using var ms = new MemoryStream(bytes, writable: false);
            using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
            img.Mutate(ctx => ctx.AutoOrient());

            int effectiveMaxDim = previewOverrideMaxDim > 0 ? previewOverrideMaxDim : opt.MaxDimension;
            if (effectiveMaxDim > 0 && (img.Width > effectiveMaxDim || img.Height > effectiveMaxDim))
            {
                double scale = (double)effectiveMaxDim / Math.Max(img.Width, img.Height);
                int outW = Math.Max(1, (int)Math.Round(img.Width * scale));
                int outH = Math.Max(1, (int)Math.Round(img.Height * scale));
                img.Mutate(ctx => ctx.Resize(outW, outH));
            }

            if (!string.IsNullOrWhiteSpace(opt.LogoImagePath) && File.Exists(opt.LogoImagePath))
            {
                try
                {
                    using var logo = SixLabors.ImageSharp.Image.Load<Rgba32>(opt.LogoImagePath);
                    float sizeScale = Math.Clamp(opt.ScalePercent / 100f, 0.4f, 2.2f);
                    float opacity = Math.Clamp(opt.OpacityPercent / 100f, 0.05f, 1.0f);
                    int logoTargetW = Math.Max(48, (int)(img.Width * 0.14 * sizeScale));
                    int logoTargetH = Math.Max(24, (int)(logo.Height * ((double)logoTargetW / Math.Max(1, logo.Width))));
                    int pad = Math.Max(16, (int)(Math.Min(img.Width, img.Height) * 0.03));
                    logo.Mutate(ctx => ctx.Resize(logoTargetW, logoTargetH));

                    int lx = opt.PositionMode switch
                    {
                        1 => pad,
                        2 or 3 => (img.Width - logoTargetW) / 2,
                        _ => img.Width - logoTargetW - pad
                    };
                    int ly = opt.PositionMode switch
                    {
                        2 or 3 => (img.Height - logoTargetH) / 2,
                        _ => img.Height - logoTargetH - pad
                    };
                    img.Mutate(ctx => ctx.DrawImage(logo, new Point(lx, ly), opacity));
                }
                catch { }
            }

            using var outMs = new MemoryStream();
            img.Save(outMs, new JpegEncoder { Quality = (int)Math.Clamp(opt.JpegQuality, 30L, 100L) });
            return outMs.ToArray();
        }

        public static bool ExportProofingImageWithWatermark(string inputFilePath, string outputJpgPath, WatermarkOptions opt)
        {
            byte[]? jpgBytes = RenderWatermarkedJpegBytes(inputFilePath, opt);
            if (jpgBytes == null || jpgBytes.Length == 0) return false;
            File.WriteAllBytes(outputJpgPath, jpgBytes);
            return true;
        }

        public static ulong? CalculateDHash(string filePath, string scanMode = "deep")
        {
            try
            {
                if (scanMode == "fast")
                {
                    using var stream = File.OpenRead(filePath);
                    byte[] md5 = MD5.HashData(stream);
                    return BitConverter.ToUInt64(md5, 0);
                }

                byte[]? imgBytes = ExtractDisplayableImageBytes(filePath);
                if (imgBytes == null || imgBytes.Length == 0)
                    return null;

                using var ms = new MemoryStream(imgBytes, writable: false);
                using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
                img.Mutate(ctx =>
                {
                    ctx.AutoOrient();
                    ctx.Resize(9, 8);
                });

                ulong hash = 0;
                for (int row = 0; row < 8; row++)
                {
                    for (int col = 0; col < 8; col++)
                    {
                        Rgba32 cLeft = img[col, row];
                        Rgba32 cRight = img[col + 1, row];

                        int lumLeft = (cLeft.R * 299 + cLeft.G * 587 + cLeft.B * 114) / 1000;
                        int lumRight = (cRight.R * 299 + cRight.G * 587 + cRight.B * 114) / 1000;

                        hash <<= 1;
                        if (lumLeft > lumRight)
                            hash |= 1UL;
                    }
                }

                return hash;
            }
            catch
            {
                return null;
            }
        }

        public static int CalculateHammingDistance(ulong h1, ulong h2)
            => BitOperations.PopCount(h1 ^ h2);

        public static int CalculateMatchPercentage(ulong h1, ulong h2)
        {
            int dist = CalculateHammingDistance(h1, h2);
            return (int)Math.Round((64.0 - dist) / 64.0 * 100.0);
        }

        public static List<List<string>> FindDuplicateGroups(Dictionary<string, ulong> hashes, int thresholdPct)
        {
            int thresholdDist = (int)((100.0 - thresholdPct) / 100.0 * 64.0);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var groups = new List<List<string>>();
            var filePaths = hashes.Keys.ToList();

            for (int i = 0; i < filePaths.Count; i++)
            {
                string path1 = filePaths[i];
                if (visited.Contains(path1)) continue;

                ulong hash1 = hashes[path1];
                var group = new List<string> { path1 };

                for (int j = i + 1; j < filePaths.Count; j++)
                {
                    string path2 = filePaths[j];
                    if (visited.Contains(path2)) continue;

                    ulong hash2 = hashes[path2];
                    int dist = CalculateHammingDistance(hash1, hash2);
                    if (dist <= thresholdDist)
                    {
                        group.Add(path2);
                        visited.Add(path2);
                    }
                }

                if (group.Count > 1)
                {
                    visited.Add(path1);
                    groups.Add(group);
                }
            }

            return groups;
        }

        // ==================== COMPREHENSIVE MULTI-BRAND EXIF & METADATA EXTRACTOR ====================
        public static ImageExifInfo ExtractExifMetadata(string filePath)
        {
            var info = new FileInfo(filePath);
            string normExt = NormalizeExt(info.Extension);

            var result = new ImageExifInfo
            {
                FileName = info.Name,
                FilePath = filePath,
                Extension = info.Extension.TrimStart('.').ToUpperInvariant(),
                FileSizeBytes = info.Exists ? info.Length : 0,
                CreationTime = info.Exists ? info.CreationTime : DateTime.Now,
                LastModified = info.Exists ? info.LastWriteTime : DateTime.Now
            };

            try
            {
                // 1. Direct Binary Container Metadata Parser (handles Canon CR3, Fujifilm RAF, Nikon NEF, Sony ARW,
                //    Olympus ORF, Panasonic RW2, Pentax PEF, DNG, Hasselblad 3FR, PhaseOne IIQ, Minolta MRW, HEIC/HIF, TIFF, WebP)
                if (info.Exists)
                {
                    ParseBinaryContainerExif(filePath, normExt, result);
                }

                // 2. Parse embedded JPEG APP1 EXIF & ImageSharp header dimensions/DPI/BitDepth cross-platform
                byte[]? bytes = ExtractDisplayableImageBytes(filePath);
                if (bytes != null && bytes.Length > 0)
                {
                    ParseJpegApp1Exif(bytes, result);

                    using var ms = new MemoryStream(bytes, writable: false);
                    var imgInfo = SixLabors.ImageSharp.Image.Identify(ms);
                    if (imgInfo != null)
                    {
                        ushort rawOrient = PeekJpegExifOrientation(bytes);
                        bool swapDims = rawOrient is 5 or 6 or 7 or 8;

                        if (result.Width <= 0 || result.Height <= 0)
                        {
                            result.Width = swapDims ? imgInfo.Height : imgInfo.Width;
                            result.Height = swapDims ? imgInfo.Width : imgInfo.Height;
                        }
                        if (result.DpiX <= 0 && imgInfo.Metadata.HorizontalResolution > 0)
                            result.DpiX = imgInfo.Metadata.HorizontalResolution;
                        if (result.DpiY <= 0 && imgInfo.Metadata.VerticalResolution > 0)
                            result.DpiY = imgInfo.Metadata.VerticalResolution;
                        if (result.BitDepth <= 0 && imgInfo.PixelType.BitsPerPixel > 0)
                            result.BitDepth = imgInfo.PixelType.BitsPerPixel;
                    }
                }
            }
            catch
            {
                // Safe fallback if stream cannot be decoded
            }

            return result;
        }

        // ==================== MULTI-BRAND BINARY CONTAINER EXIF PARSER ====================
        private static void ParseBinaryContainerExif(string filePath, string normExt, ImageExifInfo target)
        {
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);
                long fileLen = fs.Length;
                if (fileLen < 16) return;

                byte[] hdr = new byte[(int)Math.Min(64, fileLen)];
                int r = ReadExactStream(fs, hdr, 0, hdr.Length);
                if (r < 16) return;

                // 1. Canon .CR3 & HEIC/HEIF/HIF/AVIF (ISOBMFF container)
                if (hdr[4] == (byte)'f' && hdr[5] == (byte)'t' && hdr[6] == (byte)'y' && hdr[7] == (byte)'p')
                {
                    ParseIsoBmffExif(fs, fileLen, target);
                    return;
                }

                // 2. Fujifilm .RAF ("FUJIFILMCCD-RAW ")
                if (IsAsciiPrefix(hdr, 0, "FUJIFILMCCD-RAW"))
                {
                    if (string.IsNullOrWhiteSpace(target.CameraMake))
                        target.CameraMake = "FUJIFILM";
                    byte[]? rafJpg = TryExtractFujifilmRafPreview(fs, fileLen);
                    if (rafJpg != null)
                        ParseJpegApp1Exif(rafJpg, target);
                    return;
                }

                // 3. Minolta .MRW (\0MRM)
                if (hdr[0] == 0x00 && hdr[1] == (byte)'M' && hdr[2] == (byte)'R' && hdr[3] == (byte)'M')
                {
                    ParseMinoltaMrwExif(fs, fileLen, target);
                    return;
                }

                // 4. Sigma .X3F ("FOVb")
                if (hdr[0] == (byte)'F' && hdr[1] == (byte)'O' && hdr[2] == (byte)'V' && hdr[3] == (byte)'b')
                {
                    target.CameraMake = "SIGMA";
                    if (r >= 36)
                    {
                        uint cols = ReadU32(hdr, 28, le: true);
                        uint rows = ReadU32(hdr, 32, le: true);
                        if (cols > 64 && cols < 30000 && rows > 64 && rows < 30000)
                        {
                            target.Width = (int)cols;
                            target.Height = (int)rows;
                        }
                    }
                    return;
                }

                // 5. TIFF-based RAWs (.NEF, .CR2, .ARW, .ORF, .RW2, .PEF, .DNG, .RWL, .3FR, .IIQ, .SRW, .GPR, .TIF, .TIFF...)
                if ((hdr[0] == 0x49 && hdr[1] == 0x49) || (hdr[0] == 0x4D && hdr[1] == 0x4D))
                {
                    bool le = hdr[0] == 0x49;
                    ushort magic = ReadU16(hdr, 2, le);
                    if (magic is 42 or 0x4F52 or 0x5352 or 0x0055)
                    {
                        ParseTiffStreamExif(fs, 0, fileLen, target);

                        // Panasonic .RW2 stores full EXIF inside the embedded JpgFromRaw (tag 0x002E) as well!
                        if (magic == 0x0055)
                        {
                            byte[]? rw2Jpg = TryExtractTiffRawBestPreview(fs, 0, fileLen, out _, out _);
                            if (rw2Jpg != null)
                                ParseJpegApp1Exif(rw2Jpg, target);
                        }
                        return;
                    }
                }

                // 6. WebP RIFF container ("RIFF....WEBP")
                if (IsAsciiPrefix(hdr, 0, "RIFF") && IsAsciiPrefix(hdr, 8, "WEBP"))
                {
                    ParseWebpExif(fs, fileLen, target);
                }
            }
            catch { }
        }

        private static void ParseIsoBmffExif(Stream fs, long fileLen, ImageExifInfo target)
        {
            long pos = 0;
            byte[] boxHdr = new byte[16];
            ushort outerOrient = 1;

            while (pos + 8 <= fileLen)
            {
                fs.Position = pos;
                int r = ReadExactStream(fs, boxHdr, 0, (int)Math.Min(16, fileLen - pos));
                if (r < 8) break;

                long boxSize = ReadU32(boxHdr, 0, le: false);
                string boxType = Encoding.ASCII.GetString(boxHdr, 4, 4);
                int hl = 8;
                if (boxSize == 1 && r >= 16)
                {
                    boxSize = (long)ReadU64BE(boxHdr, 8);
                    hl = 16;
                }
                else if (boxSize == 0)
                {
                    boxSize = fileLen - pos;
                }
                if (boxSize < hl || pos + boxSize > fileLen) break;

                long payloadStart = pos + hl;
                long payloadLen = boxSize - hl;

                // Canon CR3 stores CMT1 (IFD0) & CMT2 (ExifIFD) inside moov -> uuid
                if (boxType == "moov" && payloadLen > 16 && payloadLen <= 16 * 1024 * 1024)
                {
                    byte[] moov = new byte[payloadLen];
                    fs.Position = payloadStart;
                    if (ReadExactStream(fs, moov, 0, (int)payloadLen) == payloadLen)
                    {
                        ParseCanonCr3MoovExif(moov, target, out outerOrient);
                    }
                }
                // HEIC / HEIF / HIF / AVIF store Exif\0\0 + TIFF inside meta / mdat (first 1 MB)
                else if (boxType is "meta" or "mdat" && string.IsNullOrWhiteSpace(target.CameraModel))
                {
                    int scanLen = (int)Math.Min(payloadLen, 1024 * 1024);
                    if (scanLen > 32)
                    {
                        byte[] buf = new byte[scanLen];
                        fs.Position = payloadStart;
                        int got = ReadExactStream(fs, buf, 0, scanLen);
                        for (int i = 0; i < got - 16; i++)
                        {
                            if (buf[i] == (byte)'E' && buf[i + 1] == (byte)'x' && buf[i + 2] == (byte)'i' && buf[i + 3] == (byte)'f' &&
                                buf[i + 4] == 0 && buf[i + 5] == 0 &&
                                ((buf[i + 6] == 0x49 && buf[i + 7] == 0x49) || (buf[i + 6] == 0x4D && buf[i + 7] == 0x4D)))
                            {
                                ParseTiffBufferInMemory(buf, i + 6, got - (i + 6), target, out ushort heicOrient);
                                if (heicOrient > 1) outerOrient = heicOrient;
                                break;
                            }
                        }
                    }
                }

                pos += boxSize;
            }

            if (outerOrient is 5 or 6 or 7 or 8 && target.Width > target.Height && target.Height > 0)
            {
                (target.Width, target.Height) = (target.Height, target.Width);
            }
        }

        private static void ParseCanonCr3MoovExif(byte[] moov, ImageExifInfo target, out ushort outerOrient)
        {
            outerOrient = 1;
            int pos = 0;
            while (pos + 8 <= moov.Length)
            {
                long sz = ReadU32(moov, pos, le: false);
                string tp = Encoding.ASCII.GetString(moov, pos + 4, 4);
                int hl = 8;
                if (sz == 1 && pos + 16 <= moov.Length)
                {
                    sz = (long)ReadU64BE(moov, pos + 8);
                    hl = 16;
                }
                if (sz < hl || pos + sz > moov.Length) break;

                if (tp == "uuid" && sz >= hl + 16)
                {
                    bool isCanonMeta = true;
                    for (int k = 0; k < 16; k++)
                    {
                        if (moov[pos + hl + k] != CanonCr3MetaUuid[k]) { isCanonMeta = false; break; }
                    }

                    if (isCanonMeta)
                    {
                        int subPos = pos + hl + 16;
                        int subEnd = pos + (int)sz;
                        while (subPos + 8 <= subEnd)
                        {
                            uint subSz = ReadU32(moov, subPos, le: false);
                            string subTp = Encoding.ASCII.GetString(moov, subPos + 4, 4);
                            if (subSz < 8 || subPos + subSz > subEnd) break;

                            int dataStart = subPos + 8;
                            int dataLen = (int)subSz - 8;

                            if ((subTp == "CMT1" || subTp == "CMT2") && dataLen >= 16)
                            {
                                ParseTiffBufferInMemory(moov, dataStart, dataLen, target, out ushort o);
                                if (subTp == "CMT1" && o > 1) outerOrient = o;
                            }

                            subPos += (int)subSz;
                        }
                    }
                }
                else if (tp == "trak" && target.Width <= 0)
                {
                    // Scan inside trak for CRAW sample description dimensions
                    int end = pos + (int)sz;
                    for (int i = pos + hl; i < end - 36; i++)
                    {
                        if (moov[i] == (byte)'C' && moov[i + 1] == (byte)'R' && moov[i + 2] == (byte)'A' && moov[i + 3] == (byte)'W')
                        {
                            ushort w = ReadU16(moov, i + 28, le: false);
                            ushort h = ReadU16(moov, i + 30, le: false);
                            if (w > 500 && h > 500)
                            {
                                target.Width = w;
                                target.Height = h;
                                break;
                            }
                        }
                    }
                }

                pos += (int)sz;
            }
        }

        private static void ParseMinoltaMrwExif(Stream fs, long fileLen, ImageExifInfo target)
        {
            byte[] hdr = new byte[8];
            fs.Position = 0;
            if (ReadExactStream(fs, hdr, 0, 8) < 8) return;
            uint blocksLen = ReadU32(hdr, 4, le: false);
            long endHeader = Math.Min(fileLen, 8L + blocksLen);
            long pos = 8;

            while (pos + 8 <= endHeader)
            {
                fs.Position = pos;
                if (ReadExactStream(fs, hdr, 0, 8) < 8) break;
                string blkName = Encoding.ASCII.GetString(hdr, 1, 3);
                uint blkLen = ReadU32(hdr, 4, le: false);
                if (pos + 8 + blkLen > endHeader) break;

                if (blkName == "PRD" && blkLen >= 16)
                {
                    byte[] prd = new byte[16];
                    if (ReadExactStream(fs, prd, 0, 16) == 16)
                    {
                        ushort h = ReadU16(prd, 8, le: false);
                        ushort w = ReadU16(prd, 10, le: false);
                        if (w > target.Width) target.Width = w;
                        if (h > target.Height) target.Height = h;
                    }
                }
                else if (blkName == "TTW" && blkLen > 16 && blkLen <= 8 * 1024 * 1024)
                {
                    byte[] ttw = new byte[blkLen];
                    if (ReadExactStream(fs, ttw, 0, (int)blkLen) == blkLen)
                    {
                        ParseTiffBufferInMemory(ttw, 0, ttw.Length, target, out _);
                    }
                }

                pos += 8 + blkLen;
            }
        }

        private static void ParseWebpExif(Stream fs, long fileLen, ImageExifInfo target)
        {
            long pos = 12;
            byte[] chunkHdr = new byte[8];
            while (pos + 8 <= fileLen)
            {
                fs.Position = pos;
                if (ReadExactStream(fs, chunkHdr, 0, 8) < 8) break;
                string fourCc = Encoding.ASCII.GetString(chunkHdr, 0, 4);
                uint chunkLen = ReadU32(chunkHdr, 4, le: true);
                if (pos + 8 + chunkLen > fileLen) break;

                if (fourCc == "EXIF" && chunkLen >= 16 && chunkLen <= 2 * 1024 * 1024)
                {
                    byte[] exif = new byte[chunkLen];
                    if (ReadExactStream(fs, exif, 0, (int)chunkLen) == chunkLen)
                    {
                        int start = IsAsciiPrefix(exif, 0, "Exif\0\0") ? 6 : 0;
                        if (exif.Length - start >= 16)
                            ParseTiffBufferInMemory(exif, start, exif.Length - start, target, out _);
                    }
                    break;
                }

                pos += 8 + chunkLen + (chunkLen & 1);
            }
        }

        private static void ParseJpegApp1Exif(byte[] jpeg, ImageExifInfo target)
        {
            if (jpeg.Length < 32 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return;
            int pos = 2;
            while (pos + 4 < Math.Min(jpeg.Length, 256 * 1024))
            {
                if (jpeg[pos] != 0xFF) break;
                while (pos < jpeg.Length && jpeg[pos] == 0xFF) pos++;
                if (pos >= jpeg.Length) break;
                byte marker = jpeg[pos++];
                if (marker == 0xDA || marker == 0xD9) break;
                if (pos + 2 > jpeg.Length) break;
                int segLen = (jpeg[pos] << 8) | jpeg[pos + 1];
                if (segLen < 2 || pos + segLen > jpeg.Length) break;

                if (marker == 0xE1 && segLen >= 16 && IsAsciiPrefix(jpeg, pos + 2, "Exif\0\0"))
                {
                    ParseTiffBufferInMemory(jpeg, pos + 8, segLen - 8, target, out _);
                    return;
                }
                pos += segLen;
            }
        }

        private static void ParseTiffBufferInMemory(byte[] buf, int tiffOffset, int maxLen, ImageExifInfo target, out ushort orientation)
        {
            orientation = 1;
            if (tiffOffset < 0 || maxLen < 16 || tiffOffset + maxLen > buf.Length) return;
            using var ms = new MemoryStream(buf, tiffOffset, maxLen, writable: false);
            orientation = ParseTiffStreamExif(ms, 0, maxLen, target);
        }

        private static ushort ParseTiffStreamExif(Stream fs, long tiffBase, long fileLen, ImageExifInfo target)
        {
            ushort rootOrientation = 1;
            byte[] hdr = new byte[8];
            fs.Position = tiffBase;
            if (ReadExactStream(fs, hdr, 0, 8) < 8) return rootOrientation;

            bool le;
            if (hdr[0] == 0x49 && hdr[1] == 0x49) le = true;
            else if (hdr[0] == 0x4D && hdr[1] == 0x4D) le = false;
            else return rootOrientation;

            ushort magic = ReadU16(hdr, 2, le);
            if (magic is not (42 or 0x4F52 or 0x5352 or 0x0055)) return rootOrientation;

            uint ifd0 = ReadU32(hdr, 4, le);
            var visited = new HashSet<long>();
            var queue = new Queue<(long Offset, bool IsRoot)>();
            queue.Enqueue((ifd0, true));

            string lensMakeTemp = "";
            string lensSpecTemp = "";

            while (queue.Count > 0 && visited.Count < 48)
            {
                var (relOff, isRoot) = queue.Dequeue();
                long absOff = tiffBase + relOff;
                if (relOff == 0 || absOff + 2 > fileLen || !visited.Add(absOff))
                    continue;

                byte[] cntBuf = new byte[2];
                fs.Position = absOff;
                if (ReadExactStream(fs, cntBuf, 0, 2) < 2) continue;
                ushort count = ReadU16(cntBuf, 0, le);
                if (count == 0 || count > 512 || absOff + 2 + count * 12L > fileLen)
                    continue;

                int tableLen = (int)Math.Min(count * 12L + 4, fileLen - (absOff + 2));
                byte[] entries = new byte[tableLen];
                if (ReadExactStream(fs, entries, 0, tableLen) < count * 12) continue;

                for (int i = 0; i < count; i++)
                {
                    int pos = i * 12;
                    ushort tag = ReadU16(entries, pos, le);
                    ushort type = ReadU16(entries, pos + 2, le);
                    uint numValues = ReadU32(entries, pos + 4, le);
                    int valPos = pos + 8;

                    int unitSize = TiffUnitSize(type);
                    if (unitSize == 0 || numValues == 0) continue;
                    long totalBytes = (long)numValues * unitSize;

                    // SubIFDs (0x014A) & ExifIFD (0x8769)
                    if (tag is 0x8769 or 0x014A)
                    {
                        uint[]? subOffs = ReadTiffUIntArray(fs, tiffBase, fileLen, entries, valPos, type, numValues, le);
                        if (subOffs != null)
                        {
                            foreach (uint so in subOffs)
                            {
                                if (so > 0) queue.Enqueue((so, false));
                            }
                        }
                        continue;
                    }

                    // Read value bytes on demand (cap at 512 bytes for metadata tags)
                    if (totalBytes > 512) continue;
                    byte[] valBytes;
                    int dPos;
                    if (totalBytes <= 4)
                    {
                        valBytes = entries;
                        dPos = valPos;
                    }
                    else
                    {
                        uint relData = ReadU32(entries, valPos, le);
                        if (tiffBase + relData + totalBytes > fileLen) continue;
                        valBytes = new byte[totalBytes];
                        fs.Position = tiffBase + relData;
                        if (ReadExactStream(fs, valBytes, 0, (int)totalBytes) < totalBytes) continue;
                        dPos = 0;
                    }

                    switch (tag)
                    {
                        case 0x0112: // Orientation
                            if (isRoot && totalBytes >= 2)
                            {
                                ushort o = ReadU16(valBytes, dPos, le);
                                if (o is >= 1 and <= 8) rootOrientation = o;
                            }
                            break;
                        case 0x0100: // ImageWidth
                        case 0xA002: // ExifImageWidth
                        case 0x0002: // Panasonic SensorWidth
                            if (tag != 0x0002 || magic == 0x0055)
                            {
                                int w = unitSize == 2 ? ReadU16(valBytes, dPos, le) : (int)ReadU32(valBytes, dPos, le);
                                if (w > target.Width && w < 50000) target.Width = w;
                            }
                            break;
                        case 0x0101: // ImageLength
                        case 0xA003: // ExifImageHeight
                        case 0x0003: // Panasonic SensorHeight
                            if (tag != 0x0003 || magic == 0x0055)
                            {
                                int h = unitSize == 2 ? ReadU16(valBytes, dPos, le) : (int)ReadU32(valBytes, dPos, le);
                                if (h > target.Height && h < 50000) target.Height = h;
                            }
                            break;
                        case 0xC620: // DNG DefaultCropSize (exact final RAW pixel dimensions!)
                            if (numValues == 2 && totalBytes >= 4)
                            {
                                int cw = unitSize == 2 ? ReadU16(valBytes, dPos, le)
                                       : (unitSize == 4 ? (int)ReadU32(valBytes, dPos, le)
                                       : (int)Math.Round(ReadURationalDouble(valBytes, dPos, le)));
                                int ch = unitSize == 2 ? ReadU16(valBytes, dPos + 2, le)
                                       : (unitSize == 4 ? (int)ReadU32(valBytes, dPos + 4, le)
                                       : (int)Math.Round(ReadURationalDouble(valBytes, dPos + 8, le)));
                                if (cw > 200 && ch > 200 && cw < 50000 && ch < 50000)
                                {
                                    target.Width = cw;
                                    target.Height = ch;
                                }
                            }
                            break;
                        case 0x0102: // BitsPerSample
                            if (totalBytes >= 2)
                            {
                                ushort bps = ReadU16(valBytes, dPos, le);
                                if (bps is >= 8 and <= 32 && bps > target.BitDepth)
                                    target.BitDepth = bps;
                            }
                            break;
                        case 0x010F: // Make
                            if (string.IsNullOrWhiteSpace(target.CameraMake))
                                target.CameraMake = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0x0110: // Model
                            if (string.IsNullOrWhiteSpace(target.CameraModel))
                                target.CameraModel = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0xC614: // DNG UniqueCameraModel fallback
                            if (string.IsNullOrWhiteSpace(target.CameraModel))
                                target.CameraModel = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0x0131: // Software
                            if (string.IsNullOrWhiteSpace(target.Software))
                                target.Software = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0x013B: // Artist
                            if (string.IsNullOrWhiteSpace(target.Artist))
                                target.Artist = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0x8298: // Copyright
                            if (string.IsNullOrWhiteSpace(target.Copyright))
                                target.Copyright = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0xA431: // BodySerialNumber
                            if (string.IsNullOrWhiteSpace(target.BodySerialNumber))
                                target.BodySerialNumber = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0xA433: // LensMake
                            if (string.IsNullOrWhiteSpace(lensMakeTemp))
                                lensMakeTemp = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0xA434: // LensModel
                            if (string.IsNullOrWhiteSpace(target.LensModel))
                                target.LensModel = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0xA432: // LensSpecification
                        case 0xC630: // DNG LensInfo
                            if (totalBytes >= 32 && string.IsNullOrWhiteSpace(lensSpecTemp))
                                lensSpecTemp = FormatTiffLensSpec(valBytes, dPos, le);
                            break;
                        case 0x9003: // DateTimeOriginal
                        case 0x9004: // DateTimeDigitized
                        case 0x0132: // DateTime
                            if (!target.DateTaken.HasValue || tag == 0x9003)
                            {
                                string ds = ReadAscii(valBytes, dPos, (int)totalBytes);
                                if (TryParseExifDate(ds, out var dt)) target.DateTaken = dt;
                            }
                            break;
                        case 0x9291: // SubSecTimeOriginal
                            if (string.IsNullOrWhiteSpace(target.SubSecTime))
                                target.SubSecTime = ReadAscii(valBytes, dPos, (int)totalBytes);
                            break;
                        case 0x829A: // ExposureTime
                            if (totalBytes >= 8 && string.IsNullOrWhiteSpace(target.ShutterSpeedText))
                            {
                                uint num = ReadU32(valBytes, dPos, le);
                                uint den = ReadU32(valBytes, dPos + 4, le);
                                if (num > 0 && den > 0) target.ShutterSpeedText = FormatShutterSpeed(num, den);
                            }
                            break;
                        case 0x829D: // FNumber
                            if (totalBytes >= 8 && string.IsNullOrWhiteSpace(target.ApertureText))
                            {
                                uint num = ReadU32(valBytes, dPos, le);
                                uint den = ReadU32(valBytes, dPos + 4, le);
                                if (num > 0 && den > 0) target.ApertureText = $"f/{(double)num / den:0.#}";
                            }
                            break;
                        case 0x8827: // ISOSpeedRatings
                        case 0x8833: // StandardOutputSensitivity
                        case 0x8832: // RecommendedExposureIndex (Canon CR3 / Sony ARW!)
                        case 0x0017: // Panasonic RW2 ISO
                            if ((tag != 0x0017 || magic == 0x0055) && string.IsNullOrWhiteSpace(target.IsoText))
                            {
                                uint iso = unitSize == 2 ? ReadU16(valBytes, dPos, le) : ReadU32(valBytes, dPos, le);
                                if (iso is > 0 and < 10_000_000) target.IsoText = $"ISO {iso:N0}";
                            }
                            break;
                        case 0x920A: // FocalLength
                            if (totalBytes >= 8 && string.IsNullOrWhiteSpace(target.FocalLengthText))
                            {
                                uint num = ReadU32(valBytes, dPos, le);
                                uint den = ReadU32(valBytes, dPos + 4, le);
                                if (num > 0 && den > 0) target.FocalLengthText = $"{(double)num / den:0.#} mm";
                            }
                            break;
                        case 0xA405: // FocalLengthIn35mmFilm
                            if (totalBytes >= 2 && string.IsNullOrWhiteSpace(target.FocalLength35mmText))
                            {
                                ushort fl35 = ReadU16(valBytes, dPos, le);
                                if (fl35 > 0) target.FocalLength35mmText = $"{fl35} mm";
                            }
                            break;
                        case 0x9204: // ExposureBiasValue (SRational)
                            if (totalBytes >= 8 && string.IsNullOrWhiteSpace(target.ExposureBiasText))
                            {
                                int num = (int)ReadU32(valBytes, dPos, le);
                                int den = (int)ReadU32(valBytes, dPos + 4, le);
                                if (den != 0)
                                {
                                    double ev = (double)num / den;
                                    string sign = ev > 0.01 ? "+" : "";
                                    target.ExposureBiasText = $"{sign}{ev:0.0} EV";
                                }
                            }
                            break;
                        case 0x8822: // ExposureProgram
                            if (totalBytes >= 2 && string.IsNullOrWhiteSpace(target.ExposureProgramText))
                                target.ExposureProgramText = FormatExposureProgram(ReadU16(valBytes, dPos, le));
                            break;
                        case 0xA402: // ExposureMode
                            if (totalBytes >= 2 && string.IsNullOrWhiteSpace(target.ExposureModeText))
                            {
                                target.ExposureModeText = ReadU16(valBytes, dPos, le) switch
                                {
                                    0 => "Phơi sáng tự động (Auto)",
                                    1 => "Phơi sáng thủ công (Manual)",
                                    2 => "Chụp bù trừ tự động (Auto Bracket)",
                                    _ => ""
                                };
                            }
                            break;
                        case 0x9207: // MeteringMode
                            if (totalBytes >= 2 && string.IsNullOrWhiteSpace(target.MeteringModeText))
                                target.MeteringModeText = FormatMeteringMode(ReadU16(valBytes, dPos, le));
                            break;
                        case 0xA403: // WhiteBalance
                            if (totalBytes >= 2 && string.IsNullOrWhiteSpace(target.WhiteBalanceText))
                                target.WhiteBalanceText = ReadU16(valBytes, dPos, le) == 1 ? "Thủ công (Manual WB)" : "Tự động (Auto WB)";
                            break;
                        case 0x9208: // LightSource
                            if (totalBytes >= 2 && string.IsNullOrWhiteSpace(target.LightSourceText))
                                target.LightSourceText = FormatLightSource(ReadU16(valBytes, dPos, le));
                            break;
                        case 0x9209: // Flash
                            if (totalBytes >= 2 && string.IsNullOrWhiteSpace(target.FlashText))
                                target.FlashText = FormatFlash(ReadU16(valBytes, dPos, le));
                            break;
                        case 0xA001: // ColorSpace
                            if (totalBytes >= 2 && string.IsNullOrWhiteSpace(target.ColorSpace))
                            {
                                target.ColorSpace = ReadU16(valBytes, dPos, le) switch
                                {
                                    1 => "sRGB",
                                    2 => "Adobe RGB",
                                    65535 => "Uncalibrated / Adobe RGB",
                                    _ => ""
                                };
                            }
                            break;
                    }
                }

                // Follow NextIFD
                if (tableLen >= count * 12 + 4)
                {
                    uint nextIfd = ReadU32(entries, count * 12, le);
                    if (nextIfd > 0 && tiffBase + nextIfd < fileLen)
                        queue.Enqueue((nextIfd, false));
                }
            }

            if (!string.IsNullOrWhiteSpace(target.LensModel) && !string.IsNullOrWhiteSpace(lensMakeTemp) &&
                !target.LensModel.StartsWith(lensMakeTemp, StringComparison.OrdinalIgnoreCase))
            {
                target.LensModel = $"{lensMakeTemp} {target.LensModel}".Trim();
            }
            else if (string.IsNullOrWhiteSpace(target.LensModel) && !string.IsNullOrWhiteSpace(lensSpecTemp))
            {
                target.LensModel = string.IsNullOrWhiteSpace(lensMakeTemp) ? lensSpecTemp : $"{lensMakeTemp} {lensSpecTemp}".Trim();
            }

            if (rootOrientation is 5 or 6 or 7 or 8 && target.Width > target.Height && target.Height > 0)
            {
                (target.Width, target.Height) = (target.Height, target.Width);
            }

            return rootOrientation;
        }

        private static int TiffUnitSize(ushort type) => type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 11 or 13 => 4,
            5 or 10 or 12 => 8,
            _ => 0
        };

        private static double ReadURationalDouble(byte[] b, int offset, bool le)
        {
            uint n = ReadU32(b, offset, le);
            uint d = ReadU32(b, offset + 4, le);
            return d > 0 ? (double)n / d : 0;
        }

        private static string FormatTiffLensSpec(byte[] b, int pos, bool le)
        {
            double minFl = ReadURationalDouble(b, pos, le);
            double maxFl = ReadURationalDouble(b, pos + 8, le);
            double minF = ReadURationalDouble(b, pos + 16, le);
            double maxF = ReadURationalDouble(b, pos + 24, le);
            if (minFl <= 0) return "";
            string flPart = maxFl > minFl ? $"{minFl:0.#}-{maxFl:0.#}mm" : $"{minFl:0.#}mm";
            string fPart = minF > 0 ? (maxF > minF ? $" f/{minF:0.#}-{maxF:0.#}" : $" f/{minF:0.#}") : "";
            return flPart + fPart;
        }

        private static bool IsAsciiPrefix(byte[] buf, int offset, string ascii)
        {
            if (offset < 0 || offset + ascii.Length > buf.Length) return false;
            for (int i = 0; i < ascii.Length; i++)
            {
                if (buf[offset + i] != (byte)ascii[i]) return false;
            }
            return true;
        }

        private static int ReadExactStream(Stream s, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = s.Read(buf, offset + total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }

        private static ushort ReadU16(byte[] b, int offset, bool le)
            => le ? (ushort)(b[offset] | (b[offset + 1] << 8))
                  : (ushort)((b[offset] << 8) | b[offset + 1]);

        private static uint ReadU32(byte[] b, int offset, bool le)
            => le ? (uint)(b[offset] | (b[offset + 1] << 8) | (b[offset + 2] << 16) | (b[offset + 3] << 24))
                  : (uint)((b[offset] << 24) | (b[offset + 1] << 16) | (b[offset + 2] << 8) | b[offset + 3]);

        private static ulong ReadU64BE(byte[] b, int offset)
            => ((ulong)ReadU32(b, offset, le: false) << 32) | ReadU32(b, offset + 4, le: false);

        private static string ReadAscii(byte[] b, int offset, int len)
            => Encoding.UTF8.GetString(b, offset, len).Trim('\0', ' ', '\t', '\r', '\n');

        // ==================== FORMATTERS ====================

        private static string FormatShutterSpeed(uint num, uint den)
        {
            double val = (double)num / den;
            if (val <= 0) return "";
            if (val >= 1.0)
                return $"{val:0.#} giây";
            double inv = Math.Round(1.0 / val);
            return $"1/{inv:0} giây";
        }

        private static string FormatExposureProgram(ushort code) => code switch
        {
            1 => "Thủ công (Manual - M)",
            2 => "Tự động chương trình (Program - P)",
            3 => "Ưu tiên khẩu độ (Aperture - A/Av)",
            4 => "Ưu tiên tốc độ (Shutter - S/Tv)",
            5 => "Chương trình sáng tạo (Creative)",
            6 => "Chương trình hành động (Action)",
            7 => "Chân dung (Portrait)",
            8 => "Phong cảnh (Landscape)",
            _ => "Tự động / Chuẩn"
        };

        private static string FormatMeteringMode(ushort code) => code switch
        {
            1 => "Trung bình toàn vùng (Average)",
            2 => "Ưu tiên trung tâm (Center-weighted)",
            3 => "Đo sáng điểm (Spot)",
            4 => "Đa điểm (Multi-Spot)",
            5 => "Đa vùng / Ma trận (Matrix)",
            6 => "Đo sáng cục bộ (Partial)",
            _ => "Mặc định"
        };

        private static string FormatLightSource(ushort code) => code switch
        {
            1 => "Ánh sáng ban ngày (Daylight)",
            2 => "Đèn huỳnh quang (Fluorescent)",
            3 => "Đèn dây tóc (Tungsten / Incandescent)",
            4 => "Đèn Flash",
            9 => "Trời nắng đẹp (Fine Weather)",
            10 => "Trời nhiều mây (Cloudy)",
            11 => "Bóng râm (Shade)",
            _ => ""
        };

        private static string FormatFlash(ushort code)
        {
            bool fired = (code & 0x01) != 0;
            return fired ? "Có đánh đèn Flash (Fired)" : "Không đánh đèn (Off)";
        }

        private static bool TryParseExifDate(string raw, out DateTime dt)
        {
            dt = default;
            string cleaned = raw.Trim();
            string[] formats =
            {
                "yyyy:MM:dd HH:mm:ss",
                "yyyy:MM:dd HH:mm",
                "yyyy-MM-dd HH:mm:ss",
                "yyyy-MM-dd"
            };
            return DateTime.TryParseExact(cleaned, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out dt);
        }
    }
}
