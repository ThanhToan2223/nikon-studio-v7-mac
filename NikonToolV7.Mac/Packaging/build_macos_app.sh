#!/usr/bin/env bash
set -euo pipefail

# ==============================================================================
# Nikon Studio Tool V7 - macOS .app, .dmg & Auto-Update .zip Builder
# Chạy trên máy Mac thật hoặc GitHub Actions (runs-on: macos-latest)
# Usage: ./build_macos_app.sh [osx-arm64|osx-x64]
# ==============================================================================

RID="${1:-osx-arm64}"
APP_NAME="Nikon Studio Tool V7"
EXEC_NAME="AIPhotoManagerPro"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
REPO_ROOT="$(cd "$PROJECT_DIR/.." && pwd)"
OUT_ROOT="$PROJECT_DIR/dist/$RID"
PUBLISH_DIR="$OUT_ROOT/publish"
APP_BUNDLE="$OUT_ROOT/${APP_NAME}.app"

if [ "$RID" = "osx-arm64" ]; then
  LABEL="AppleSilicon_M1-M4"
else
  LABEL="Intel"
fi

DMG_PATH="$PROJECT_DIR/dist/Nikon_Studio_Tool_V7_macOS_${LABEL}.dmg"
ZIP_PATH="$PROJECT_DIR/dist/Nikon_Studio_Tool_V7_macOS_${LABEL}.zip"

echo "============================================================"
echo "  Đang đóng gói $APP_NAME ($RID -> $LABEL)"
echo "============================================================"

rm -rf "$OUT_ROOT" "$DMG_PATH" "$ZIP_PATH"
mkdir -p "$PUBLISH_DIR" "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"

echo "[1/6] Biên dịch .NET 9 Self-Contained ($RID)..."
dotnet publish "$PROJECT_DIR/NikonToolV7.Mac.csproj" \
  -c Release \
  -r "$RID" \
  --self-contained true \
  -p:TargetMacArch="$RID" \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  -o "$PUBLISH_DIR"

echo "[2/6] Tạo cấu trúc gói ${APP_NAME}.app (chuẩn Apple TN2206)..."
cp -R "$PUBLISH_DIR/." "$APP_BUNDLE/Contents/MacOS/"
cp "$SCRIPT_DIR/Info.plist" "$APP_BUNDLE/Contents/Info.plist"

# Di chuyển toàn bộ thư mục dữ liệu (hinh, web_chon_anh, onnx) sang Contents/Resources để Apple codesign không báo lỗi
rm -rf "$APP_BUNDLE/Contents/MacOS/hinh" "$APP_BUNDLE/Contents/MacOS/web_chon_anh"
if [ -d "$REPO_ROOT/hinh" ]; then
  cp -R "$REPO_ROOT/hinh" "$APP_BUNDLE/Contents/Resources/hinh"
fi
if [ -d "$REPO_ROOT/web_chon_anh" ]; then
  cp -R "$REPO_ROOT/web_chon_anh" "$APP_BUNDLE/Contents/Resources/web_chon_anh"
fi
if [ -d "$APP_BUNDLE/Contents/MacOS/onnx" ]; then
  mv "$APP_BUNDLE/Contents/MacOS/onnx" "$APP_BUNDLE/Contents/Resources/onnx"
  ln -s "../Resources/onnx" "$APP_BUNDLE/Contents/MacOS/onnx"
fi

chmod 755 "$APP_BUNDLE/Contents/MacOS/$EXEC_NAME"
find "$APP_BUNDLE/Contents/MacOS" -maxdepth 1 -type f \( -name "*.dylib" -o -name "*.so" -o -name "createdump" \) -exec chmod 755 {} \;

echo "[3/6] Tạo biểu tượng macOS chuẩn Retina (AppIcon.icns)..."
LOGO_PNG="$REPO_ROOT/hinh/logo_circle.png"
if [ ! -f "$LOGO_PNG" ]; then
  LOGO_PNG="$REPO_ROOT/hinh/logo1.png"
fi
if [ -f "$LOGO_PNG" ] && command -v sips >/dev/null 2>&1 && command -v iconutil >/dev/null 2>&1; then
  ICONSET_DIR="$OUT_ROOT/AppIcon.iconset"
  mkdir -p "$ICONSET_DIR"
  sips -z 16 16     "$LOGO_PNG" --out "$ICONSET_DIR/icon_16x16.png" >/dev/null
  sips -z 32 32     "$LOGO_PNG" --out "$ICONSET_DIR/icon_16x16@2x.png" >/dev/null
  sips -z 32 32     "$LOGO_PNG" --out "$ICONSET_DIR/icon_32x32.png" >/dev/null
  sips -z 64 64     "$LOGO_PNG" --out "$ICONSET_DIR/icon_32x32@2x.png" >/dev/null
  sips -z 128 128   "$LOGO_PNG" --out "$ICONSET_DIR/icon_128x128.png" >/dev/null
  sips -z 256 256   "$LOGO_PNG" --out "$ICONSET_DIR/icon_128x128@2x.png" >/dev/null
  sips -z 256 256   "$LOGO_PNG" --out "$ICONSET_DIR/icon_256x256.png" >/dev/null
  sips -z 512 512   "$LOGO_PNG" --out "$ICONSET_DIR/icon_256x256@2x.png" >/dev/null
  sips -z 512 512   "$LOGO_PNG" --out "$ICONSET_DIR/icon_512x512.png" >/dev/null
  sips -z 1024 1024 "$LOGO_PNG" --out "$ICONSET_DIR/icon_512x512@2x.png" >/dev/null
  iconutil -c icns "$ICONSET_DIR" -o "$APP_BUNDLE/Contents/Resources/AppIcon.icns"
  rm -rf "$ICONSET_DIR"
elif [ -f "$SCRIPT_DIR/AppIcon.icns" ]; then
  cp "$SCRIPT_DIR/AppIcon.icns" "$APP_BUNDLE/Contents/Resources/AppIcon.icns"
fi

echo "[4/6] Ký mã chuẩn Apple Inside-Out (hỗ trợ chạy mượt trên Apple Silicon M1–M4)..."
xattr -cr "$APP_BUNDLE" || true

SIGN_ID="${APPLE_SIGN_IDENTITY:--}"
SIGN_FLAGS=(--force --sign "$SIGN_ID")
if [ "$SIGN_ID" != "-" ]; then
  echo "  -> Đang ký chứng chỉ Apple Developer: $SIGN_ID"
  SIGN_FLAGS=(--force --options runtime --timestamp --sign "$SIGN_ID")
else
  echo "  -> Ký Ad-hoc toàn bộ thư viện .dylib & file thực thi..."
fi

# Ký toàn bộ tệp trong Contents/MacOS trước, sau đó ký file thực thi chính, cuối cùng ký gói .app
find "$APP_BUNDLE/Contents/MacOS" -maxdepth 1 -type f ! -name "$EXEC_NAME" -print0 | while IFS= read -r -d '' lib; do
  codesign "${SIGN_FLAGS[@]}" "$lib"
done
codesign "${SIGN_FLAGS[@]}" "$APP_BUNDLE/Contents/MacOS/$EXEC_NAME"
codesign "${SIGN_FLAGS[@]}" "$APP_BUNDLE"

echo "  -> Xác minh chữ ký .app:"
codesign --verify --deep --strict --verbose=1 "$APP_BUNDLE"

echo "[5/6] Tạo gói .zip chuẩn macOS (ditto — dùng cho Auto-Update)..."
ditto -c -k --sequesterRsrc --keepParent "$APP_BUNDLE" "$ZIP_PATH"

echo "[6/6] Tạo bộ cài đặt macOS (.dmg) kèm shortcut Applications..."
DMG_STAGE="$OUT_ROOT/dmg_stage"
rm -rf "$DMG_STAGE"
mkdir -p "$DMG_STAGE"
cp -R "$APP_BUNDLE" "$DMG_STAGE/"
ln -s /Applications "$DMG_STAGE/Applications"

# Tạo tiện ích mở nhanh lần đầu (nếu macOS Gatekeeper cảnh báo app chưa ký Developer ID)
cat > "$DMG_STAGE/Mo_Lan_Dau_Neu_Bi_Chan.command" <<'EOF'
#!/usr/bin/env bash
APP="/Applications/Nikon Studio Tool V7.app"
if [ ! -d "$APP" ]; then
  echo "Vui long keo 'Nikon Studio Tool V7.app' vao thu muc Applications truoc!"
  read -p "Nhan Enter de dong..."
  exit 1
fi
echo "Dang cap quyen chay cho Nikon Studio Tool V7..."
xattr -cr "$APP" 2>/dev/null || true
chmod +x "$APP/Contents/MacOS/AIPhotoManagerPro" 2>/dev/null || true
open "$APP"
EOF
chmod 755 "$DMG_STAGE/Mo_Lan_Dau_Neu_Bi_Chan.command"

hdiutil create \
  -volname "$APP_NAME" \
  -srcfolder "$DMG_STAGE" \
  -ov \
  -format UDZO \
  -imagekey zlib-level=9 \
  "$DMG_PATH"

rm -rf "$DMG_STAGE"

if [ "$SIGN_ID" != "-" ]; then
  codesign --force --timestamp --sign "$SIGN_ID" "$DMG_PATH" || true
fi

echo "============================================================"
echo "  HOÀN TẤT ĐÓNG GÓI MACOS!"
echo "  DMG (Cài đặt)     : $DMG_PATH"
echo "  ZIP (Auto-Update) : $ZIP_PATH"
echo "============================================================"
