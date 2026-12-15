using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FaceAiSharp;
using FaceAiSharp.Extensions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace AIPhotoManagerPro.Services
{
    public class DetectedFaceDetail
    {
        public int Index { get; set; }
        public float BoxX { get; set; }
        public float BoxY { get; set; }
        public float BoxW { get; set; }
        public float BoxH { get; set; }
        public bool HasFullFeatures { get; set; }
        public bool? LeftEyeOpen { get; set; }
        public bool? RightEyeOpen { get; set; }
        public bool IsBlinking => LeftEyeOpen == false || RightEyeOpen == false;

        // Head Pose & Eye Gaze (Looking at Camera Lens)
        public float HeadYawRatio { get; set; }
        public float HeadPitchRatio { get; set; }
        public bool IsHeadTurned { get; set; }
        public bool IsGazeAverted { get; set; }
        public string HeadPoseLabel { get; set; } = "Nhìn thẳng";
        public string GazeLabel { get; set; } = "Nhìn ống kính";

        public bool IsLookingAtCamera => HasFullFeatures && !IsBlinking && !IsHeadTurned && !IsGazeAverted;
        public bool IsGoodFace => IsLookingAtCamera;
        public float[]? Embedding { get; set; }

        public string StatusLabel
        {
            get
            {
                if (!HasFullFeatures) return $"Mặt #{Index}: Thiếu mắt/mũi/miệng";
                if (IsBlinking) return $"Mặt #{Index}: Nhắm mắt";
                if (IsHeadTurned) return $"Mặt #{Index}: {HeadPoseLabel}";
                if (IsGazeAverted) return $"Mặt #{Index}: {GazeLabel}";
                if (LeftEyeOpen == null && RightEyeOpen == null) return $"Mặt #{Index}: Mặt nhỏ (Hướng thẳng)";
                return $"Mặt #{Index}: Nhìn ống kính";
            }
        }
    }

    public class FaceQualityAnalysisResult
    {
        public bool Analyzed { get; set; }
        public string ErrorMessage { get; set; } = "";
        public int AnalyzedWidth { get; set; }
        public int AnalyzedHeight { get; set; }

        // Face & Eye Metrics
        public int FaceCount { get; set; }
        public int FullFeatureFaces { get; set; }
        public int OpenEyesCount { get; set; }
        public int ClosedEyesCount { get; set; }
        public int TurnedOrAvertedFacesCount { get; set; }
        public int LookingAtCameraCount { get; set; }
        public List<DetectedFaceDetail> Faces { get; set; } = new();

        // Sharpness & Exposure Histogram Metrics
        public double SharpnessScore { get; set; }
        public double MeanBrightness { get; set; }         // 0..255
        public double HighlightClipPercent { get; set; }   // % pixels >= 250
        public double ShadowClipPercent { get; set; }      // % pixels <= 12

        public bool IsBlurry => Analyzed && SharpnessScore < 16.0;
        public bool IsOverexposed => Analyzed && (HighlightClipPercent >= 18.0 || MeanBrightness >= 225.0);
        public bool IsUnderexposed => Analyzed && (ShadowClipPercent >= 58.0 || MeanBrightness <= 35.0);
        public bool HasExposureIssue => IsOverexposed || IsUnderexposed;

        public bool HasBlinking => ClosedEyesCount > 0;
        public bool HasIncompleteFeatures => FaceCount > 0 && FullFeatureFaces < FaceCount;
        public bool HasHeadTurnOrGazeAway => TurnedOrAvertedFacesCount > 0;
        public bool IsAllGoodFaces => FaceCount > 0 && FullFeatureFaces == FaceCount && ClosedEyesCount == 0 && TurnedOrAvertedFacesCount == 0;

        public string SharpnessLabel => SharpnessScore switch
        {
            < 16.0 => $"Mờ / Trượt nét ({SharpnessScore:F0})",
            < 28.0 => $"Trung bình ({SharpnessScore:F0})",
            _ => $"Sắc nét ({SharpnessScore:F0})"
        };

        public string ExposureLabel
        {
            get
            {
                if (IsOverexposed) return $"Cháy sáng ({HighlightClipPercent:F0}% trắng)";
                if (IsUnderexposed) return $"Tối đen ({ShadowClipPercent:F0}% tối)";
                return $"Đủ sáng (TB: {MeanBrightness:F0})";
            }
        }

        public string SummaryBadgeText
        {
            get
            {
                if (!string.IsNullOrEmpty(ErrorMessage)) return $"Lỗi AI: {ErrorMessage}";
                if (!Analyzed) return "Chưa phân tích khuôn mặt";
                if (FaceCount == 0) return "Không phát hiện khuôn mặt (Cảnh / Vật thể)";

                var issueTags = Faces
                    .Where(f => !f.IsGoodFace)
                    .Select(f =>
                    {
                        if (!f.HasFullFeatures) return $"#{f.Index}: thiếu mặt";
                        if (f.IsBlinking) return $"#{f.Index}: nhắm mắt";
                        if (f.IsHeadTurned) return $"#{f.Index}: {f.HeadPoseLabel.ToLowerInvariant()}";
                        return $"#{f.Index}: {f.GazeLabel.ToLowerInvariant()}";
                    })
                    .ToList();

                if (issueTags.Count > 0)
                {
                    string detailList = string.Join(", ", issueTags.Take(4));
                    if (issueTags.Count > 4) detailList += $" (+{issueTags.Count - 4})";
                    return $"Cảnh báo ({FaceCount} mặt): {detailList}";
                }

                if (OpenEyesCount == 0)
                    return $"Đạt chuẩn: {FaceCount} mặt • Hướng thẳng ống kính (Mặt ở xa)";

                return $"Đạt chuẩn: {FaceCount} mặt • Nhìn thẳng ống kính • Mở mắt ({OpenEyesCount}/{OpenEyesCount})";
            }
        }
    }

    public static class FaceQualityService
    {
        private static readonly object _initLock = new();
        private static readonly object _inferLock = new();
        private static IFaceDetectorWithLandmarks? _faceDetector;
        private static IEyeStateDetector? _eyeDetector;
        private static IFaceEmbeddingsGenerator? _embeddingsGen;
        private static bool _initFailed;
        private static string _initError = "";

        private static string ResolveOnnxModelPath(string fileName)
        {
            string baseDir = AppContext.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                string p1 = Path.Combine(baseDir, "onnx", fileName);
                if (File.Exists(p1)) return p1;

                // Inside macOS .app bundle: Contents/MacOS/../Resources/onnx/
                string pMacRes = Path.GetFullPath(Path.Combine(baseDir, "..", "Resources", "onnx", fileName));
                if (File.Exists(pMacRes)) return pMacRes;
            }

            string p2 = Path.Combine(Directory.GetCurrentDirectory(), "onnx", fileName);
            if (File.Exists(p2)) return p2;

            throw new FileNotFoundException($"Không tìm thấy tệp model AI '{fileName}' trong thư mục onnx.");
        }

        private static void EnsureModelsLoaded(bool needEmbeddings = false)
        {
            if (_faceDetector != null && _eyeDetector != null && (!needEmbeddings || _embeddingsGen != null))
                return;
            if (_initFailed)
                return;

            lock (_initLock)
            {
                if (_initFailed) return;

                try
                {
#if FACEAISHARP_0_5
                    _faceDetector ??= new ScrfdDetector(
                        new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()),
                        new ScrfdDetectorOptions
                        {
                            ModelPath = ResolveOnnxModelPath("scrfd_2.5g_kps.onnx")
                        },
                        null);
#else
                    _faceDetector ??= new ScrfdDetector(new ScrfdDetectorOptions
                    {
                        ModelPath = ResolveOnnxModelPath("scrfd_2.5g_kps.onnx")
                    });
#endif
                    _eyeDetector ??= new OpenVinoOpenClosedEye0001(new OpenVinoOpenClosedEye0001Options
                    {
                        ModelPath = ResolveOnnxModelPath("open_closed_eye.onnx")
                    });
                    if (needEmbeddings && _embeddingsGen == null)
                    {
                        _embeddingsGen = new ArcFaceEmbeddingsGenerator(new ArcFaceEmbeddingsGeneratorOptions
                        {
                            ModelPath = ResolveOnnxModelPath("arcfaceresnet100-11-int8.onnx")
                        });
                    }
                }
                catch (Exception ex)
                {
                    _initFailed = true;
                    _initError = ex.InnerException?.Message ?? ex.Message;
                }
            }
        }

        public static FaceQualityAnalysisResult AnalyzeImage(string filePath, bool computeEmbeddings = false)
        {
            var result = new FaceQualityAnalysisResult();

            try
            {
                byte[]? bytes = ImageService.ExtractDisplayableImageBytes(filePath);
                if (bytes == null || bytes.Length == 0)
                    return result;

                using var ms = new MemoryStream(bytes);
                using Image<Rgb24> fullImage = Image.Load<Rgb24>(ms);
                fullImage.Mutate(x => x.AutoOrient());

                // Cap extremely large 45MP-100MP images to 2800px max side to prevent 300MB+ RAM spikes while keeping crisp eye crops
                const int fullCapDim = 2800;
                if (fullImage.Width > fullCapDim || fullImage.Height > fullCapDim)
                {
                    double capScale = (double)fullCapDim / Math.Max(fullImage.Width, fullImage.Height);
                    int cw = Math.Max(1, (int)Math.Round(fullImage.Width * capScale));
                    int ch = Math.Max(1, (int)Math.Round(fullImage.Height * capScale));
                    fullImage.Mutate(x => x.Resize(cw, ch));
                }

                // Create detection-sized image (max 1600px) for fast SCRFD face localization,
                // while keeping fullImage in memory for high-resolution eye & face sharpness inspection!
                const int detectMaxDim = 1600;
                Image<Rgb24> detectImage = fullImage;
                bool ownsDetectImage = false;
                float scaleToFull = 1.0f;

                if (fullImage.Width > detectMaxDim || fullImage.Height > detectMaxDim)
                {
                    double scale = (double)detectMaxDim / Math.Max(fullImage.Width, fullImage.Height);
                    int nw = Math.Max(1, (int)Math.Round(fullImage.Width * scale));
                    int nh = Math.Max(1, (int)Math.Round(fullImage.Height * scale));
                    detectImage = fullImage.Clone(x => x.Resize(nw, nh));
                    ownsDetectImage = true;
                    scaleToFull = (float)fullImage.Width / nw;
                }

                try
                {
                    result.AnalyzedWidth = detectImage.Width;
                    result.AnalyzedHeight = detectImage.Height;

                    // 1. Compute global exposure histogram + baseline sharpness
                    ComputeExposureAndCenterSharpness(detectImage, result);

                    // 2. Run Face + 5-Point Landmark + High-Res Eye State AI
                    EnsureModelsLoaded(computeEmbeddings);
                    if (_faceDetector == null || _eyeDetector == null)
                    {
                        result.ErrorMessage = string.IsNullOrEmpty(_initError) ? "Không nạp được model AI" : _initError;
                        result.Analyzed = true;
                        return result;
                    }

                    IReadOnlyCollection<FaceDetectorResult> faces;
                    lock (_inferLock)
                    {
                        faces = _faceDetector.DetectFaces(detectImage);
                    }

                    var validFaces = faces
                        .Where(f => f.Confidence >= 0.35f && f.Box.Width >= 14 && f.Box.Height >= 14)
                        .OrderByDescending(f => f.Box.Width * f.Box.Height)
                        .ToList();

                    result.FaceCount = validFaces.Count;

                    double maxFaceSharpness = 0;

                    for (int idx = 0; idx < validFaces.Count; idx++)
                    {
                        var face = validFaces[idx];

                        // Map face box to full-resolution coordinates for crisp eye & sharpness analysis
                        int fullBoxX = Math.Max(0, (int)Math.Floor(face.Box.X * scaleToFull));
                        int fullBoxY = Math.Max(0, (int)Math.Floor(face.Box.Y * scaleToFull));
                        int fullBoxW = Math.Min(fullImage.Width - fullBoxX, Math.Max(16, (int)Math.Ceiling(face.Box.Width * scaleToFull)));
                        int fullBoxH = Math.Min(fullImage.Height - fullBoxY, Math.Max(16, (int)Math.Ceiling(face.Box.Height * scaleToFull)));

                        // Compute sharpness directly on the face region (prevents f/1.8 bokeh from looking "blurry")
                        double faceSharp = ComputeRegionSharpness(fullImage, new Rectangle(fullBoxX, fullBoxY, fullBoxW, fullBoxH));
                        if (faceSharp > maxFaceSharpness)
                            maxFaceSharpness = faceSharp;

                        // Re-run SCRFD on high-res padded face crop when scaleToFull > 1.25 for razor-sharp landmarks
                        FaceDetectorResult refinedFace = face;
                        Image<Rgb24>? highResCrop = null;
                        bool usingHighResCrop = false;

                        try
                        {
                            if (scaleToFull > 1.2f && fullBoxW >= 32 && fullBoxW < 900)
                            {
                                int pad = (int)(Math.Max(fullBoxW, fullBoxH) * 0.45);
                                int cx = Math.Max(0, fullBoxX - pad);
                                int cy = Math.Max(0, fullBoxY - pad);
                                int cw = Math.Min(fullImage.Width - cx, fullBoxW + pad * 2);
                                int ch = Math.Min(fullImage.Height - cy, fullBoxH + pad * 2);

                                if (cw >= 40 && ch >= 40)
                                {
                                    highResCrop = fullImage.Clone(x => x.Crop(new Rectangle(cx, cy, cw, ch)));
                                    IReadOnlyCollection<FaceDetectorResult> subFaces;
                                    lock (_inferLock)
                                    {
                                        subFaces = _faceDetector.DetectFaces(highResCrop);
                                    }
                                    var bestSub = subFaces
                                        .Where(sf => sf.Confidence >= 0.35f)
                                        .OrderByDescending(sf => sf.Box.Width * sf.Box.Height)
                                        .FirstOrDefault();

                                    if (bestSub.Landmarks != null && bestSub.Landmarks.Count >= 5)
                                    {
                                        refinedFace = bestSub;
                                        usingHighResCrop = true;
                                    }
                                }
                            }

                            var refImg = usingHighResCrop && highResCrop != null ? highResCrop : detectImage;
                            bool hasAllFeatures = ValidateFullFacialFeatures(refinedFace, refImg.Width, refImg.Height);
                            if (hasAllFeatures)
                            {
                                result.FullFeatureFaces++;
                            }

                            var detail = new DetectedFaceDetail
                            {
                                Index = idx + 1,
                                BoxX = face.Box.X,
                                BoxY = face.Box.Y,
                                BoxW = face.Box.Width,
                                BoxH = face.Box.Height,
                                HasFullFeatures = hasAllFeatures
                            };

                            if (refinedFace.Landmarks != null && refinedFace.Landmarks.Count >= 2)
                            {
                                var leftEyePt = refinedFace.Landmarks[0];
                                var rightEyePt = refinedFace.Landmarks[1];

                                // Official FaceAiSharp recommended eyeDistanceDivisor = 3.0f
                                // Square eye box length = eyeDistance / 3.0 * 2 (tight around the eye itself)
                                var (leftEyeBox, rightEyeBox) = ImageCalculations.GetEyeBoxesFromCenterPoints(leftEyePt, rightEyePt, 3.0f);

                                detail.LeftEyeOpen = CheckSingleEye(refImg, leftEyeBox, result);
                                detail.RightEyeOpen = CheckSingleEye(refImg, rightEyeBox, result);

                                // Accurate Head Pose (Yaw/Pitch) + Iris Gaze Direction Analysis
                                EvaluateHeadPoseAndGaze(refImg, refinedFace, detail);
                                if (detail.HasFullFeatures && !detail.IsBlinking)
                                {
                                    if (detail.IsHeadTurned || detail.IsGazeAverted)
                                        result.TurnedOrAvertedFacesCount++;
                                    else
                                        result.LookingAtCameraCount++;
                                }

                                if (computeEmbeddings && _embeddingsGen != null && refinedFace.Landmarks.Count >= 5)
                                {
                                    try
                                    {
                                        lock (_inferLock)
                                        {
                                            using var aligned = refImg.Clone();
                                            _embeddingsGen.AlignFaceUsingLandmarks(aligned, refinedFace.Landmarks);
                                            detail.Embedding = _embeddingsGen.GenerateEmbedding(aligned);
                                        }
                                    }
                                    catch { }
                                }
                            }

                            result.Faces.Add(detail);
                        }
                        finally
                        {
                            highResCrop?.Dispose();
                        }
                    }

                    // If faces were detected, use the sharpest face's sharpness so portrait bokeh doesn't skew blur detection
                    if (validFaces.Count > 0 && maxFaceSharpness > 0)
                    {
                        result.SharpnessScore = maxFaceSharpness;
                    }

                    result.Analyzed = true;
                }
                finally
                {
                    if (ownsDetectImage)
                        detectImage.Dispose();
                }
            }
            catch (Exception ex)
            {
                result.ErrorMessage = ex.Message;
            }

            return result;
        }

        public static float CalculateFaceSimilarity(float[] emb1, float[] emb2)
        {
            if (emb1 == null || emb2 == null || emb1.Length != emb2.Length)
                return 0f;
            return emb1.CosineSimilarity(emb2);
        }

        private static bool ValidateFullFacialFeatures(FaceDetectorResult face, int imgW, int imgH)
        {
            if (face.Landmarks == null || face.Landmarks.Count < 5)
                return false;

            var leftEye = face.Landmarks[0];
            var rightEye = face.Landmarks[1];
            var nose = face.Landmarks[2];
            var mouthLeft = face.Landmarks[3];
            var mouthRight = face.Landmarks[4];

            foreach (var pt in face.Landmarks)
            {
                if (pt.X < 0 || pt.Y < 0 || pt.X >= imgW || pt.Y >= imgH)
                    return false;
            }

            var box = face.Box;
            if (box.Width <= 10 || box.Height <= 10)
                return false;

            float eyeDist = MathF.Sqrt(MathF.Pow(rightEye.X - leftEye.X, 2) + MathF.Pow(rightEye.Y - leftEye.Y, 2));
            if (eyeDist < box.Width * 0.16f)
                return false;

            float mouthWidth = MathF.Sqrt(MathF.Pow(mouthRight.X - mouthLeft.X, 2) + MathF.Pow(mouthRight.Y - mouthLeft.Y, 2));
            if (mouthWidth < box.Width * 0.12f)
                return false;

            float eyeMidY = (leftEye.Y + rightEye.Y) / 2f;
            float mouthMidY = (mouthLeft.Y + mouthRight.Y) / 2f;
            if (nose.Y <= eyeMidY - box.Height * 0.05f || nose.Y >= mouthMidY + box.Height * 0.05f)
                return false;

            float padX = box.Width * 0.18f;
            float padY = box.Height * 0.18f;
            foreach (var pt in face.Landmarks)
            {
                if (pt.X < box.Left - padX || pt.X > box.Right + padX ||
                    pt.Y < box.Top - padY || pt.Y > box.Bottom + padY)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Phân tích hướng quay đầu (Yaw / Pitch) từ 5 điểm mốc khuôn mặt (2 mắt, mũi, 2 khóe miệng)
        /// và định vị tâm tròng đen (Iris Center) trong hốc mắt để xác định chính xác người mẫu có nhìn thẳng vào ống kính hay quay/liếc đi chỗ khác.
        /// </summary>
        private static void EvaluateHeadPoseAndGaze(Image<Rgb24> source, FaceDetectorResult face, DetectedFaceDetail detail)
        {
            if (face.Landmarks == null || face.Landmarks.Count < 5)
            {
                detail.IsHeadTurned = true;
                detail.HeadPoseLabel = "Không rõ hướng mặt";
                return;
            }

            var leftEye = face.Landmarks[0];
            var rightEye = face.Landmarks[1];
            var nose = face.Landmarks[2];
            var mouthLeft = face.Landmarks[3];
            var mouthRight = face.Landmarks[4];

            float dx = rightEye.X - leftEye.X;
            float dy = rightEye.Y - leftEye.Y;
            float eyeDist = MathF.Sqrt(dx * dx + dy * dy);
            if (eyeDist < 8f) return;

            // Orthonormal basis aligned with eye line
            float ux = dx / eyeDist;
            float uy = dy / eyeDist;
            float vx = -uy;
            float vy = ux;

            float eyeMidX = (leftEye.X + rightEye.X) * 0.5f;
            float eyeMidY = (leftEye.Y + rightEye.Y) * 0.5f;
            float mouthMidX = (mouthLeft.X + mouthRight.X) * 0.5f;
            float mouthMidY = (mouthLeft.Y + mouthRight.Y) * 0.5f;

            // 1. Horizontal Yaw: projection of nose & mouth midpoint onto eye axis
            float noseProj = ((nose.X - eyeMidX) * ux + (nose.Y - eyeMidY) * uy) / eyeDist;
            float mouthProj = ((mouthMidX - eyeMidX) * ux + (mouthMidY - eyeMidY) * uy) / eyeDist;
            float yawRatio = noseProj * 0.72f + mouthProj * 0.28f;
            detail.HeadYawRatio = yawRatio;

            // 2. Vertical Pitch: relative vertical position of nose between eyes and mouth
            float eyeToMouth = (mouthMidX - eyeMidX) * vx + (mouthMidY - eyeMidY) * vy;
            float eyeToNose = (nose.X - eyeMidX) * vx + (nose.Y - eyeMidY) * vy;
            float pitchRatio = eyeToMouth > 4f ? (eyeToNose / eyeToMouth) : 0.55f;
            detail.HeadPitchRatio = pitchRatio;

            bool yawTurned = MathF.Abs(yawRatio) > 0.22f;
            bool pitchUp = pitchRatio < 0.34f;
            bool pitchDown = pitchRatio > 0.78f;

            if (yawTurned || pitchUp || pitchDown)
            {
                detail.IsHeadTurned = true;
                if (yawTurned)
                    detail.HeadPoseLabel = yawRatio < 0 ? "Quay đầu sang phải" : "Quay đầu sang trái";
                else if (pitchUp)
                    detail.HeadPoseLabel = "Ngẩng mặt lên";
                else
                    detail.HeadPoseLabel = "Cúi đầu xuống";
                return;
            }

            detail.IsHeadTurned = false;
            detail.HeadPoseLabel = "Nhìn thẳng";

            // 3. Eye Gaze Check (only when both eyes are open and face is facing roughly forward)
            if (detail.LeftEyeOpen == true && detail.RightEyeOpen == true && eyeDist >= 42f)
            {
                float? leftIrisX = EstimateHorizontalIrisRatio(source, leftEye, eyeDist);
                float? rightIrisX = EstimateHorizontalIrisRatio(source, rightEye, eyeDist);

                if (leftIrisX.HasValue && rightIrisX.HasValue)
                {
                    float leftOffset = leftIrisX.Value - 0.5f;
                    float rightOffset = rightIrisX.Value - 0.5f;
                    float avgOffset = (leftOffset + rightOffset) * 0.5f;

                    // Both eyes shifted consistently away from center -> looking sideways!
                    if (MathF.Abs(avgOffset) > 0.145f && MathF.Sign(leftOffset) == MathF.Sign(rightOffset))
                    {
                        detail.IsGazeAverted = true;
                        detail.GazeLabel = avgOffset < 0 ? "Mắt liếc sang phải" : "Mắt liếc sang trái";
                        return;
                    }
                }
            }

            detail.IsGazeAverted = false;
            detail.GazeLabel = "Nhìn ống kính";
        }

        /// <summary>
        /// Định vị tâm ngang của tròng đen (Iris/Pupil) trong vùng mắt (0.0 = mép trái mắt, 0.5 = chính giữa, 1.0 = mép phải mắt).
        /// </summary>
        private static float? EstimateHorizontalIrisRatio(Image<Rgb24> source, SixLabors.ImageSharp.PointF eyeCenter, float eyeDist)
        {
            try
            {
                int halfW = Math.Max(10, (int)MathF.Round(eyeDist * 0.21f));
                int halfH = Math.Max(5, (int)MathF.Round(eyeDist * 0.09f));

                int x0 = Math.Max(0, (int)MathF.Round(eyeCenter.X) - halfW);
                int y0 = Math.Max(0, (int)MathF.Round(eyeCenter.Y) - halfH);
                int x1 = Math.Min(source.Width - 1, (int)MathF.Round(eyeCenter.X) + halfW);
                int y1 = Math.Min(source.Height - 1, (int)MathF.Round(eyeCenter.Y) + halfH);

                int w = x1 - x0 + 1;
                int h = y1 - y0 + 1;
                if (w < 16 || h < 6) return null;

                double[] colAvgLum = new double[w];
                source.ProcessPixelRows(accessor =>
                {
                    for (int y = y0; y <= y1; y++)
                    {
                        var row = accessor.GetRowSpan(y);
                        for (int x = 0; x < w; x++)
                        {
                            var p = row[x0 + x];
                            colAvgLum[x] += 0.299 * p.R + 0.587 * p.G + 0.114 * p.B;
                        }
                    }
                });

                double minLum = double.MaxValue;
                double maxLum = double.MinValue;
                for (int x = 0; x < w; x++)
                {
                    colAvgLum[x] /= h;
                    if (colAvgLum[x] < minLum) minLum = colAvgLum[x];
                    if (colAvgLum[x] > maxLum) maxLum = colAvgLum[x];
                }

                // Need sufficient contrast between sclera (white) and iris (dark)
                if (maxLum - minLum < 18.0) return null;

                // Focus on columns darker than 40% of the eye's contrast range (iris region)
                double threshold = minLum + (maxLum - minLum) * 0.38;
                double weightSum = 0;
                double weightedX = 0;

                // Ignore extreme 10% left/right edges (eye corners / shadows)
                int margin = Math.Max(1, w / 10);
                for (int x = margin; x < w - margin; x++)
                {
                    if (colAvgLum[x] <= threshold)
                    {
                        double weight = (maxLum - colAvgLum[x]);
                        weightSum += weight;
                        weightedX += x * weight;
                    }
                }

                if (weightSum <= 0) return null;
                return (float)((weightedX / weightSum) / (w - 1));
            }
            catch
            {
                return null;
            }
        }

        private static bool? CheckSingleEye(Image<Rgb24> source, RectangleF eyeRectF, FaceQualityAnalysisResult result)
        {
            try
            {
                int x = Math.Max(0, (int)Math.Floor(eyeRectF.X));
                int y = Math.Max(0, (int)Math.Floor(eyeRectF.Y));
                int w = Math.Min(source.Width - x, (int)Math.Ceiling(eyeRectF.Width));
                int h = Math.Min(source.Height - y, (int)Math.Ceiling(eyeRectF.Height));

                // OpenVino eye model requires at least ~14px eye crop for reliable open/closed prediction
                if (w < 14 || h < 14)
                    return null;

                var cropRect = new Rectangle(x, y, w, h);
                using var eyeCrop = source.Clone(ctx => ctx.Crop(cropRect));

                bool isOpen;
                lock (_inferLock)
                {
                    isOpen = _eyeDetector!.IsOpen(eyeCrop);
                }

                if (isOpen)
                    result.OpenEyesCount++;
                else
                    result.ClosedEyesCount++;

                return isOpen;
            }
            catch
            {
                return null;
            }
        }

        private static void ComputeExposureAndCenterSharpness(Image<Rgb24> img, FaceQualityAnalysisResult result)
        {
            int step = Math.Max(2, Math.Min(img.Width, img.Height) / 180);

            double sumLum = 0;
            int expCount = 0;
            int blownCount = 0;
            int darkCount = 0;

            img.ProcessPixelRows(accessor =>
            {
                for (int y = step; y < img.Height - step; y += step * 2)
                {
                    var row = accessor.GetRowSpan(y);
                    for (int x = step; x < img.Width - step; x += step * 2)
                    {
                        double l = Lum(row[x]);
                        sumLum += l;
                        expCount++;
                        if (l >= 250.0) blownCount++;
                        else if (l <= 12.0) darkCount++;
                    }
                }
            });

            result.MeanBrightness = expCount > 0 ? sumLum / expCount : 128.0;
            result.HighlightClipPercent = expCount > 0 ? (blownCount * 100.0 / expCount) : 0;
            result.ShadowClipPercent = expCount > 0 ? (darkCount * 100.0 / expCount) : 0;

            var centerRect = new Rectangle(img.Width / 6, img.Height / 6, img.Width * 2 / 3, img.Height * 2 / 3);
            result.SharpnessScore = ComputeRegionSharpness(img, centerRect);

            static double Lum(Rgb24 p) => 0.299 * p.R + 0.587 * p.G + 0.114 * p.B;
        }

        private static double ComputeRegionSharpness(Image<Rgb24> img, Rectangle region)
        {
            int startX = Math.Max(1, region.Left);
            int endX = Math.Min(img.Width - 2, region.Right);
            int startY = Math.Max(1, region.Top);
            int endY = Math.Min(img.Height - 2, region.Bottom);

            int span = Math.Min(endX - startX, endY - startY);
            if (span < 10) return 0;

            int step = Math.Max(1, span / 120);
            double sumLapSq = 0;
            int lapCount = 0;

            img.ProcessPixelRows(accessor =>
            {
                for (int y = startY + step; y < endY - step; y += step)
                {
                    var rowPrev = accessor.GetRowSpan(y - step);
                    var rowCurr = accessor.GetRowSpan(y);
                    var rowNext = accessor.GetRowSpan(y + step);

                    for (int x = startX + step; x < endX - step; x += step)
                    {
                        double c = Lum(rowCurr[x]);
                        double lap = 4 * c - Lum(rowCurr[x - step]) - Lum(rowCurr[x + step]) - Lum(rowPrev[x]) - Lum(rowNext[x]);
                        sumLapSq += lap * lap;
                        lapCount++;
                    }
                }
            });

            return lapCount > 0 ? Math.Sqrt(sumLapSq / lapCount) : 0;

            static double Lum(Rgb24 p) => 0.299 * p.R + 0.587 * p.G + 0.114 * p.B;
        }
    }
}
