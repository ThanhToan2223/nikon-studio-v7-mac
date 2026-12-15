<#
.SYNOPSIS
    Tiện ích làm mới Avalonia XAML Source Generator & xóa cache gạch đỏ giả (CS0103) trong IDE.
#>
param(
    [switch]$AlsoPackageMac
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$macProjectDir = Resolve-Path (Join-Path $scriptDir "..")
$repoRoot = Resolve-Path (Join-Path $macProjectDir "..")
$macCsproj = Join-Path $macProjectDir "NikonToolV7.Mac.csproj"
$slnPath = Join-Path $repoRoot "NikonStudioToolV7.sln"

Write-Host "============================================================" -ForegroundColor Yellow
Write-Host "  TIỆN ÍCH LÀM MỚI AVALONIA XAML & XÓA GẠCH ĐỎ GIẢ (IDE)" -ForegroundColor Yellow
Write-Host "============================================================" -ForegroundColor Yellow

# 1. Đóng app nếu đang chạy để tránh khóa file bin/
Get-Process AIPhotoManagerPro -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

# 2. Xóa các file Avalonia.Generators cũ trong obj (giữ nguyên project.assets.json để không cần tải mạng lại)
Write-Host "[1/4] Dọn cache Avalonia Source Generator cũ..." -ForegroundColor Cyan
foreach ($cfg in @("Debug", "Release")) {
    $genDir = Join-Path $macProjectDir "obj\$cfg\net9.0\Avalonia.Generators"
    if (Test-Path $genDir) {
        Remove-Item $genDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    $refGen = Join-Path $macProjectDir "obj\$cfg\net9.0\generated"
    if (Test-Path $refGen) {
        Remove-Item $refGen -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# 3. Build lại Debug & Release để sinh đầy đủ *.g.cs mới nhất
Write-Host "[2/4] Tái sinh mã Avalonia XAML (Debug & Release)..." -ForegroundColor Cyan
dotnet build $macCsproj -c Debug --no-restore -v minimal
if ($LASTEXITCODE -ne 0) { throw "Build Debug thất bại!" }

dotnet build $macCsproj -c Release --no-restore -v minimal
if ($LASTEXITCODE -ne 0) { throw "Build Release thất bại!" }

# 4. Cập nhật timestamp .axaml và .csproj để ép Roslyn / C# Language Server nạp lại ngay
Write-Host "[3/4] Kích hoạt C# Language Server nạp lại file .axaml & .csproj..." -ForegroundColor Cyan
$now = Get-Date
Get-ChildItem -Path $macProjectDir -Recurse -Filter "*.axaml" | ForEach-Object {
    $_.LastWriteTime = $now
}
(Get-Item $macCsproj).LastWriteTime = $now
if (Test-Path $slnPath) {
    (Get-Item $slnPath).LastWriteTime = $now
}

# 5. Kiểm tra số lượng file *.g.cs vừa sinh
$genFiles = Get-ChildItem -Path (Join-Path $macProjectDir "obj\Debug\net9.0") -Recurse -Filter "*.g.cs" -ErrorAction SilentlyContinue
Write-Host "[4/4] Hoàn tất! Đã tái sinh $($genFiles.Count) tệp Avalonia *.g.cs (0 lỗi)." -ForegroundColor Green

if ($AlsoPackageMac) {
    Write-Host "`n[Bonus] Đang xuất lại 2 gói macOS (.app & .zip)..." -ForegroundColor Cyan
    dotnet publish $macCsproj -c Release -r osx-arm64 --self-contained true --no-restore -p:DebugType=None -p:DebugSymbols=false -o (Join-Path $macProjectDir "dist\osx-arm64\publish") -v minimal
    dotnet publish $macCsproj -c Release -r osx-x64 --self-contained true --no-restore -p:DebugType=None -p:DebugSymbols=false -o (Join-Path $macProjectDir "dist\osx-x64\publish") -v minimal

    foreach ($rid in @("osx-arm64", "osx-x64")) {
        $pub = Join-Path $macProjectDir "dist\$rid\publish"
        $app = Join-Path $macProjectDir "dist\$rid\Nikon Studio Tool V7.app"
        if (Test-Path $app) { Remove-Item $app -Recurse -Force }
        New-Item -ItemType Directory -Force -Path "$app\Contents\MacOS", "$app\Contents\Resources" | Out-Null
        Copy-Item "$pub\*" "$app\Contents\MacOS" -Recurse -Force
        Copy-Item (Join-Path $macProjectDir "Packaging\Info.plist") "$app\Contents\Info.plist" -Force
        $icnsPath = Join-Path $macProjectDir "Packaging\AppIcon.icns"
        if (Test-Path $icnsPath) { Copy-Item $icnsPath "$app\Contents\Resources\AppIcon.icns" -Force }
        if (Test-Path (Join-Path $repoRoot "hinh")) { Copy-Item (Join-Path $repoRoot "hinh") "$app\Contents\Resources\hinh" -Recurse -Force }
        if (Test-Path (Join-Path $repoRoot "web_chon_anh")) { Copy-Item (Join-Path $repoRoot "web_chon_anh") "$app\Contents\Resources\web_chon_anh" -Recurse -Force }
        $zipName = if ($rid -eq "osx-arm64") { "Nikon_Studio_Tool_V7_macOS_AppleSilicon_M1-M4.zip" } else { "Nikon_Studio_Tool_V7_macOS_Intel.zip" }
        Compress-Archive -Path $app -DestinationPath (Join-Path $macProjectDir "dist\$zipName") -Force
    }
    Write-Host "Đã cập nhật xong cả 2 gói .zip macOS!" -ForegroundColor Green
}

Write-Host ""
Write-Host "Gợi ý: Nếu IDE vẫn còn lưu cache cũ trên tab đang mở, bấm Ctrl+Shift+P -> 'C#: Restart Language Server'." -ForegroundColor DarkGray
