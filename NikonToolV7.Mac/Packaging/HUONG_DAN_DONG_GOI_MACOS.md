# Hướng dẫn đóng gói & phát hành **Nikon Studio Tool V7** trên macOS (`.app` & `.dmg`)

Dự án bản macOS đa nền tảng (Avalonia UI + .NET 9 + SkiaSharp + FaceAiSharp ONNX) nằm độc lập trong thư mục `NikonToolV7.Mac/` — **không làm ảnh hưởng bản Windows V7 gốc**.

---

## Cách 1: Tự động xuất file `.dmg` chuẩn (Khuyên dùng — không cần máy Mac)

Dự án đã tích hợp sẵn GitHub Actions tại `.github/workflows/build-macos.yml`.

1. Đẩy thư mục dự án này lên một kho GitHub (Public hoặc Private đều được).
2. Trên GitHub → chọn tab **Actions** → chọn workflow **"Build macOS (.app & .dmg) - Nikon Studio Tool V7"** → bấm **Run workflow** (hoặc đẩy tag `v7.0.0`).
3. GitHub sẽ dùng máy Mac thật trên cloud (`macos-latest`) để tự động:
   - Biên dịch 2 bản Self-Contained độc lập:
     - **Apple Silicon (M1 / M2 / M3 / M4):** `Nikon_Studio_Tool_V7_osx-arm64.dmg`
     - **Mac Intel:** `Nikon_Studio_Tool_V7_osx-x64.dmg`
   - Chuyển đổi tự động `hinh/logo1.png` → biểu tượng macOS chuẩn `AppIcon.icns`.
   - Cấp quyền thực thi `chmod +x`, ký Ad-hoc (`codesign`) và tạo file cài đặt `.dmg` (có sẵn shortcut kéo thả vào `/Applications`).
4. Vào mục **Artifacts** cuối trang Action để tải 2 file `.dmg` về gửi khách.

---

## Cách 2: Đóng gói trực tiếp trên máy Mac thật

Mở Terminal tại thư mục dự án trên máy Mac và chạy:

```bash
chmod +x NikonToolV7.Mac/Packaging/build_macos_app.sh

# Xuất .dmg cho Mac chip M1 / M2 / M3 / M4:
./NikonToolV7.Mac/Packaging/build_macos_app.sh osx-arm64

# Xuất .dmg cho Mac chip Intel:
./NikonToolV7.Mac/Packaging/build_macos_app.sh osx-x64
```

File `.dmg` sẽ nằm tại `NikonToolV7.Mac/dist/`.

---

## Cách 3: Biên dịch gói `.app` (`.zip`) ngay trên Windows

Chạy file `NikonToolV7.Mac\Packaging\build_from_windows.bat`.
Script sẽ biên dịch và tạo sẵn 2 gói trong `NikonToolV7.Mac\dist\`:
- `Nikon_Studio_Tool_V7_macOS_AppleSilicon_M1-M4.zip`
- `Nikon_Studio_Tool_V7_macOS_Intel.zip`

> **Lưu ý khi dùng file `.zip` đóng gói từ Windows:** Vì Windows không lưu cờ thực thi Unix (`+x`), sau khi kéo `Nikon Studio Tool V7.app` vào `/Applications` trên máy Mac, cần mở **Terminal** trên Mac và chạy 1 lần:
> ```bash
> chmod +x "/Applications/Nikon Studio Tool V7.app/Contents/MacOS/AIPhotoManagerPro"
> xattr -cr "/Applications/Nikon Studio Tool V7.app"
> ```

---

## Lưu ý về chip Mac Apple Silicon vs Mac Intel

- **Mac Apple Silicon (M1 / M2 / M3 / M4 — `osx-arm64`):** Chạy đầy đủ **100% tính năng** (bao gồm AI lọc nhắm mắt / nhận diện khuôn mặt ONNX native `libonnxruntime.dylib`).
- **Mac Intel (`osx-x64`):** Chạy đầy đủ giao diện, quản lý ảnh RAW/JPG, lọc thủ công, trùng lặp, EXIF, Watermark, Web chọn ảnh, Cứu ảnh. Riêng thư viện `Microsoft.ML.OnnxRuntime 1.26.0` đã ngừng đóng gói `libonnxruntime.dylib` cho Mac Intel cũ — nếu cần AI lọc khuôn mặt trên Mac Intel đời cũ, chỉ cần hạ phiên bản `Microsoft.ML.OnnxRuntime` trong `NikonToolV7.Core.csproj` về `1.22.0`.

---

## Lưu ý về Gatekeeper & Ký số Apple Developer khi bán thương mại

- **Chưa có tài khoản Apple Developer ($99/năm):**
  Khi khách tải `.dmg` từ Internet về máy Mac lần đầu, macOS Gatekeeper sẽ báo *"App is damaged"* hoặc *"Unidentified Developer"*. Hướng dẫn khách mở Terminal dán 1 dòng lệnh duy nhất:
  ```bash
  xattr -cr "/Applications/Nikon Studio Tool V7.app"
  ```
  Sau đó mở bình thường vĩnh viễn.
- **Có tài khoản Apple Developer ($99/năm):**
  Thiết lập biến môi trường `APPLE_SIGN_IDENTITY="Developer ID Application: Ten Cua Ban (TEAMID)"` trước khi chạy `build_macos_app.sh` (và thêm bước `xcrun notarytool submit` để Apple Notarize), khi đó khách tải về mở được ngay lập tức không bị cảnh báo.

---

## Chạy thử giao diện Avalonia ngay trên máy Windows

Bạn có thể mở thử ngay bản giao diện mới trên Windows bằng lệnh:
```powershell
dotnet run --project "NikonToolV7.Mac\NikonToolV7.Mac.csproj" -c Release
```
