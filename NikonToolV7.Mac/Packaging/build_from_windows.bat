@echo off
chcp 65001 >nul
title Đóng gói Nikon Studio Tool V7 cho macOS (.app + .zip) từ Windows
cd /d "%~dp0.."

echo ============================================================
echo   ĐÓNG GÓI NIKON STUDIO TOOL V7 CHO MACOS (M1-M4 & INTEL)
echo ============================================================
echo.

echo [1/4] Biên dịch bản macOS Apple Silicon (M1 / M2 / M3 / M4 - osx-arm64)...
dotnet publish "NikonToolV7.Mac.csproj" -c Release -r osx-arm64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o "dist\osx-arm64\publish"
if errorlevel 1 goto :ERR

echo [2/4] Tạo gói Nikon Studio Tool V7.app (osx-arm64)...
powershell -NoProfile -Command ^
  "$app='dist\osx-arm64\Nikon Studio Tool V7.app'; if(Test-Path $app){Remove-Item $app -Recurse -Force}; " ^
  "New-Item -ItemType Directory -Force -Path \"$app\Contents\MacOS\", \"$app\Contents\Resources\" | Out-Null; " ^
  "Copy-Item 'dist\osx-arm64\publish\*' \"$app\Contents\MacOS\" -Recurse -Force; " ^
  "Copy-Item 'Packaging\Info.plist' \"$app\Contents\Info.plist\" -Force; " ^
  "if(Test-Path '..\hinh'){Copy-Item '..\hinh' \"$app\Contents\Resources\hinh\" -Recurse -Force}; " ^
  "if(Test-Path '..\web_chon_anh'){Copy-Item '..\web_chon_anh' \"$app\Contents\Resources\web_chon_anh\" -Recurse -Force}; " ^
  "if(Test-Path 'dist\Nikon_Studio_Tool_V7_macOS_AppleSilicon_M1-M4.zip'){Remove-Item 'dist\Nikon_Studio_Tool_V7_macOS_AppleSilicon_M1-M4.zip' -Force}; " ^
  "Compress-Archive -Path $app -DestinationPath 'dist\Nikon_Studio_Tool_V7_macOS_AppleSilicon_M1-M4.zip' -Force"

echo [3/4] Biên dịch bản macOS Intel (osx-x64)...
dotnet publish "NikonToolV7.Mac.csproj" -c Release -r osx-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o "dist\osx-x64\publish"
if errorlevel 1 goto :ERR

echo [4/4] Tạo gói Nikon Studio Tool V7.app (osx-x64)...
powershell -NoProfile -Command ^
  "$app='dist\osx-x64\Nikon Studio Tool V7.app'; if(Test-Path $app){Remove-Item $app -Recurse -Force}; " ^
  "New-Item -ItemType Directory -Force -Path \"$app\Contents\MacOS\", \"$app\Contents\Resources\" | Out-Null; " ^
  "Copy-Item 'dist\osx-x64\publish\*' \"$app\Contents\MacOS\" -Recurse -Force; " ^
  "Copy-Item 'Packaging\Info.plist' \"$app\Contents\Info.plist\" -Force; " ^
  "if(Test-Path '..\hinh'){Copy-Item '..\hinh' \"$app\Contents\Resources\hinh\" -Recurse -Force}; " ^
  "if(Test-Path '..\web_chon_anh'){Copy-Item '..\web_chon_anh' \"$app\Contents\Resources\web_chon_anh\" -Recurse -Force}; " ^
  "if(Test-Path 'dist\Nikon_Studio_Tool_V7_macOS_Intel.zip'){Remove-Item 'dist\Nikon_Studio_Tool_V7_macOS_Intel.zip' -Force}; " ^
  "Compress-Archive -Path $app -DestinationPath 'dist\Nikon_Studio_Tool_V7_macOS_Intel.zip' -Force"

echo.
echo ============================================================
echo   HOÀN TẤT! File đã xuất tại thư mục: %cd%\dist\
echo   - Nikon_Studio_Tool_V7_macOS_AppleSilicon_M1-M4.zip
echo   - Nikon_Studio_Tool_V7_macOS_Intel.zip
echo.
echo   LƯU Ý QUAN TRỌNG KHI COPY SANG MACOS:
echo   1. Nếu dùng GitHub Actions (.github\workflows\build-macos.yml)
echo      thì sẽ tự động xuất thẳng file .dmg + icon .icns + chmod +x chuẩn nhất!
echo   2. Nếu giải nén file .zip tạo từ Windows trên máy Mac, chạy 2 lệnh sau
echo      trong Terminal trên Mac một lần duy nhất:
echo        chmod +x "/Applications/Nikon Studio Tool V7.app/Contents/MacOS/AIPhotoManagerPro"
echo        xattr -cr "/Applications/Nikon Studio Tool V7.app"
echo ============================================================
pause
exit /b 0

:ERR
echo [LOI] Qua trinh bien dich gap su co!
pause
exit /b 1
