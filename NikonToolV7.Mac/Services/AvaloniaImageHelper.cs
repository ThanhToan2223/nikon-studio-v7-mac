using System;
using System.IO;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace AIPhotoManagerPro.Services
{
    public static class AvaloniaImageHelper
    {
        private static bool _registered;

        public static void RegisterCrossPlatformRenderers()
        {
            if (_registered) return;
            _registered = true;

            ImageService.ExternalWatermarkRenderer = RenderWatermarkedJpegSkia;
            PhotoRecoveryService.BitmapFactory = (bytes, decodeWidth) => BytesToBitmap(bytes, decodeWidth);
        }

        public static Bitmap? BytesToBitmap(byte[]? bytes, int? decodeWidth = null)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                if (decodeWidth.HasValue && decodeWidth.Value > 0)
                    return Bitmap.DecodeToWidth(ms, decodeWidth.Value, BitmapInterpolationMode.MediumQuality);
                return new Bitmap(ms);
            }
            catch
            {
                return null;
            }
        }

        public static Bitmap? LoadBitmapFromFile(string? filePath, int? decodeWidth = null)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (decodeWidth.HasValue && decodeWidth.Value > 0)
                    return Bitmap.DecodeToWidth(fs, decodeWidth.Value, BitmapInterpolationMode.HighQuality);
                return new Bitmap(fs);
            }
            catch
            {
                return null;
            }
        }

        public static (Bitmap? Bitmap, int OrigWidth, int OrigHeight) LoadPreviewBitmap(string filePath, int maxDimension = 1620)
        {
            var (bytes, origW, origH) = ImageService.LoadPreviewImageBytes(filePath, maxDimension);
            if (bytes == null || bytes.Length == 0)
                return (null, 0, 0);
            return (BytesToBitmap(bytes), origW, origH);
        }

        public static Bitmap? RenderWatermarkedPreviewSource(string inputFilePath, WatermarkOptions opt)
        {
            byte[]? jpgBytes = ImageService.RenderWatermarkedJpegBytes(inputFilePath, opt, previewOverrideMaxDim: 960);
            return BytesToBitmap(jpgBytes);
        }

        /// <summary>
        /// High-quality cross-platform SkiaSharp watermark engine (identical visual output to V7 Windows).
        /// Works natively on macOS (Apple Silicon & Intel), Windows, and Linux.
        /// </summary>
        public static byte[]? RenderWatermarkedJpegSkia(byte[] sourceBytes, string inputFilePath, WatermarkOptions opt, int previewOverrideMaxDim = 0)
        {
            try
            {
                // Auto-orient via ImageSharp first so EXIF orientation is always respected accurately
                using var inMs = new MemoryStream(sourceBytes, writable: false);
                using var codec = SKCodec.Create(inMs);
                if (codec == null) return null;

                var info = codec.Info;
                using var rawBmp = new SKBitmap(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                if (codec.GetPixels(rawBmp.Info, rawBmp.GetPixels()) != SKCodecResult.Success)
                    return null;

                using var oriented = ApplySkiaOrigin(rawBmp, codec.EncodedOrigin);
                int srcW = oriented.Width;
                int srcH = oriented.Height;
                int outW = srcW;
                int outH = srcH;

                int effectiveMaxDim = previewOverrideMaxDim > 0 ? previewOverrideMaxDim : opt.MaxDimension;
                if (effectiveMaxDim > 0 && (srcW > effectiveMaxDim || srcH > effectiveMaxDim))
                {
                    double scale = (double)effectiveMaxDim / Math.Max(srcW, srcH);
                    outW = Math.Max(1, (int)Math.Round(srcW * scale));
                    outH = Math.Max(1, (int)Math.Round(srcH * scale));
                }

                var surfaceInfo = new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var surface = SKSurface.Create(surfaceInfo);
                var canvas = surface.Canvas;

                using (var imgPaint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High })
                {
                    canvas.DrawBitmap(oriented, new SKRect(0, 0, outW, outH), imgPaint);
                }

                byte alpha = (byte)Math.Clamp((int)Math.Round(opt.OpacityPercent / 100.0 * 255), 15, 255);
                float sizeScale = Math.Clamp(opt.ScalePercent / 100f, 0.4f, 2.2f);
                float minSide = Math.Min(outW, outH);

                SKColor baseColor = opt.TextColorMode switch
                {
                    1 => new SKColor(245, 180, 40, alpha),   // Studio Gold
                    2 => new SKColor(20, 20, 20, alpha),     // Dark Charcoal
                    3 => new SKColor(210, 215, 222, alpha),  // Silver
                    _ => new SKColor(255, 255, 255, alpha)   // White
                };
                SKColor shadowColor = opt.TextColorMode == 2
                    ? new SKColor(255, 255, 255, (byte)Math.Min(200, (int)alpha))
                    : new SKColor(0, 0, 0, (byte)Math.Min(210, (int)alpha));

                // 1. Optional Logo Watermark
                if (!string.IsNullOrWhiteSpace(opt.LogoImagePath) && File.Exists(opt.LogoImagePath))
                {
                    try
                    {
                        using var logoBmp = SKBitmap.Decode(opt.LogoImagePath);
                        if (logoBmp != null && logoBmp.Width > 0 && logoBmp.Height > 0)
                        {
                            int logoTargetW = Math.Max(48, (int)(outW * 0.14 * sizeScale));
                            int logoTargetH = Math.Max(24, (int)(logoBmp.Height * ((double)logoTargetW / logoBmp.Width)));
                            int pad = Math.Max(16, (int)(minSide * 0.03));

                            using var logoPaint = new SKPaint
                            {
                                IsAntialias = true,
                                FilterQuality = SKFilterQuality.High,
                                Color = new SKColor(255, 255, 255, alpha)
                            };

                            if (opt.PositionMode == 4)
                            {
                                int gridW = Math.Max(40, (int)(logoTargetW * 0.72));
                                int gridH = Math.Max(20, (int)(logoTargetH * 0.72));
                                int stepX = Math.Max(gridW + 60, outW / 3);
                                int stepY = Math.Max(gridH + 60, outH / 3);
                                for (int y = stepY / 2 - gridH / 2; y < outH; y += stepY)
                                {
                                    for (int x = stepX / 2 - gridW / 2; x < outW; x += stepX)
                                    {
                                        canvas.DrawBitmap(logoBmp, new SKRect(x, y, x + gridW, y + gridH), logoPaint);
                                    }
                                }
                            }
                            else
                            {
                                int lx = opt.PositionMode switch
                                {
                                    1 => pad,
                                    2 or 3 => (outW - logoTargetW) / 2,
                                    _ => outW - logoTargetW - pad
                                };
                                int ly = opt.PositionMode switch
                                {
                                    2 or 3 => (outH - logoTargetH) / 2,
                                    _ => outH - logoTargetH - pad
                                };
                                canvas.DrawBitmap(logoBmp, new SKRect(lx, ly, lx + logoTargetW, ly + logoTargetH), logoPaint);
                            }
                        }
                    }
                    catch { }
                }

                // 2. Optional Text Watermark
                if (!string.IsNullOrWhiteSpace(opt.WatermarkText))
                {
                    float baseFactor = opt.PositionMode switch
                    {
                        3 => 0.045f,
                        4 => 0.026f,
                        _ => 0.028f
                    };
                    float fontSize = Math.Max(12f, minSide * baseFactor * sizeScale);
                    using var typeface = SKTypeface.FromFamilyName(
                        PlatformHelper.IsMacOS ? "Helvetica Neue" : "Segoe UI",
                        SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
                        ?? SKTypeface.Default;

                    using var shadowPaint = new SKPaint
                    {
                        Typeface = typeface,
                        TextSize = fontSize,
                        Color = shadowColor,
                        IsAntialias = true
                    };
                    using var textPaint = new SKPaint
                    {
                        Typeface = typeface,
                        TextSize = fontSize,
                        Color = baseColor,
                        IsAntialias = true
                    };

                    var bounds = new SKRect();
                    textPaint.MeasureText(opt.WatermarkText, ref bounds);
                    float textW = Math.Max(10f, textPaint.MeasureText(opt.WatermarkText));
                    float textH = Math.Max(fontSize, bounds.Height);

                    if (opt.PositionMode == 4)
                    {
                        float stepX = Math.Max(textW * 1.45f, outW * 0.34f);
                        float stepY = Math.Max(textH * 3.8f, outH * 0.28f);

                        canvas.Save();
                        canvas.Translate(outW / 2f, outH / 2f);
                        canvas.RotateDegrees(-26f);

                        float diag = (float)Math.Sqrt(outW * outW + outH * outH);
                        for (float y = -diag / 2f; y <= diag / 2f; y += stepY)
                        {
                            bool stagger = ((int)Math.Round(y / stepY) % 2) != 0;
                            float offsetX = stagger ? stepX * 0.5f : 0f;
                            for (float x = -diag / 2f + offsetX; x <= diag / 2f; x += stepX)
                            {
                                canvas.DrawText(opt.WatermarkText, x - textW / 2f + 1.5f, y + textH / 2f + 1.5f, shadowPaint);
                                canvas.DrawText(opt.WatermarkText, x - textW / 2f, y + textH / 2f, textPaint);
                            }
                        }
                        canvas.Restore();
                    }
                    else if (opt.PositionMode == 3)
                    {
                        canvas.Save();
                        canvas.Translate(outW / 2f, outH / 2f);
                        canvas.RotateDegrees(-26f);
                        canvas.DrawText(opt.WatermarkText, -textW / 2f + 2f, textH / 2f + 2f, shadowPaint);
                        canvas.DrawText(opt.WatermarkText, -textW / 2f, textH / 2f, textPaint);
                        canvas.Restore();
                    }
                    else
                    {
                        float pad = Math.Max(14f, minSide * 0.025f);
                        float tx = opt.PositionMode switch
                        {
                            1 => pad,
                            2 => (outW - textW) / 2f,
                            _ => outW - textW - pad
                        };
                        float ty = opt.PositionMode switch
                        {
                            2 => (outH + textH) / 2f,
                            _ => outH - pad
                        };
                        canvas.DrawText(opt.WatermarkText, tx + 1.5f, ty + 1.5f, shadowPaint);
                        canvas.DrawText(opt.WatermarkText, tx, ty, textPaint);
                    }
                }

                // 3. Optional Filename / Photo Code Badge
                if (opt.StampFileName)
                {
                    string codeName = Path.GetFileNameWithoutExtension(inputFilePath);
                    float codeFontSize = Math.Max(11f, minSide * 0.022f);
                    using var monoFace = SKTypeface.FromFamilyName(
                        PlatformHelper.IsMacOS ? "Menlo" : "Consolas",
                        SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
                        ?? SKTypeface.Default;

                    using var codePaint = new SKPaint
                    {
                        Typeface = monoFace,
                        TextSize = codeFontSize,
                        Color = new SKColor(245, 240, 240, 245),
                        IsAntialias = true
                    };
                    using var pillBg = new SKPaint
                    {
                        Color = new SKColor(16, 18, 22, 175),
                        Style = SKPaintStyle.Fill,
                        IsAntialias = true
                    };

                    float codeW = codePaint.MeasureText(codeName);
                    float pad = Math.Max(12f, minSide * 0.02f);
                    float boxW = codeW + 16f;
                    float boxH = codeFontSize + 10f;

                    float bx = opt.PositionMode == 1 ? (outW - boxW - pad) : pad;
                    float by = outH - boxH - pad;

                    canvas.DrawRoundRect(new SKRect(bx, by, bx + boxW, by + boxH), 4f, 4f, pillBg);
                    canvas.DrawText(codeName, bx + 8f, by + boxH - 6f, codePaint);
                }

                using var snap = surface.Snapshot();
                using var data = snap.Encode(SKEncodedImageFormat.Jpeg, (int)Math.Clamp(opt.JpegQuality, 30L, 100L));
                return data.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static SKBitmap ApplySkiaOrigin(SKBitmap bitmap, SKEncodedOrigin origin)
        {
            if (origin == SKEncodedOrigin.TopLeft || origin == SKEncodedOrigin.Default)
                return bitmap.Copy();

            bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            int w = swap ? bitmap.Height : bitmap.Width;
            int h = swap ? bitmap.Width : bitmap.Height;

            var rotated = new SKBitmap(w, h, bitmap.ColorType, bitmap.AlphaType);
            using var canvas = new SKCanvas(rotated);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:
                    canvas.Scale(-1, 1, w / 2f, h / 2f);
                    break;
                case SKEncodedOrigin.BottomRight:
                    canvas.RotateDegrees(180, w / 2f, h / 2f);
                    break;
                case SKEncodedOrigin.BottomLeft:
                    canvas.Scale(1, -1, w / 2f, h / 2f);
                    break;
                case SKEncodedOrigin.RightTop:
                    canvas.Translate(w, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.LeftBottom:
                    canvas.Translate(0, h);
                    canvas.RotateDegrees(270);
                    break;
                case SKEncodedOrigin.LeftTop:
                    canvas.Translate(w, 0);
                    canvas.RotateDegrees(90);
                    canvas.Scale(1, -1, 0, bitmap.Height / 2f);
                    break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Translate(0, h);
                    canvas.RotateDegrees(270);
                    canvas.Scale(1, -1, 0, bitmap.Height / 2f);
                    break;
            }
            canvas.DrawBitmap(bitmap, 0, 0);
            return rotated;
        }
    }
}
