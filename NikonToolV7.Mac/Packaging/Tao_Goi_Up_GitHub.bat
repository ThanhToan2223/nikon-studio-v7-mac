@echo off
chcp 65001 >nul
title Tạo thư mục mã nguồn gọn nhẹ (~1.5 MB) để up lên GitHub build .dmg
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$root = Resolve-Path '%~dp0..\..'; " ^
  "$macSrc = Join-Path $root 'NikonToolV7.Mac'; " ^
  "$stage = Join-Path $macSrc 'dist\GITHUB_UPLOAD_SOURCE'; " ^
  "if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }; " ^
  "New-Item -ItemType Directory -Path $stage -Force | Out-Null; " ^
  "Copy-Item (Join-Path $root '.github') (Join-Path $stage '.github') -Recurse -Force; " ^
  "Copy-Item (Join-Path $root '.gitignore') (Join-Path $stage '.gitignore') -Force; " ^
  "Copy-Item (Join-Path $root 'hinh') (Join-Path $stage 'hinh') -Recurse -Force; " ^
  "Copy-Item (Join-Path $root 'web_chon_anh') (Join-Path $stage 'web_chon_anh') -Recurse -Force; " ^
  "$macDst = Join-Path $stage 'NikonToolV7.Mac'; " ^
  "Get-ChildItem -Path $macSrc -Recurse -File | Where-Object { $rel = $_.FullName.Substring($macSrc.Length); $rel -notmatch '^\\(bin|obj|dist)\\' -and $rel -notmatch '^\\NikonToolV7\.Core\\(bin|obj)\\' } | ForEach-Object { $r = $_.FullName.Substring($macSrc.Length).TrimStart('\'); $t = Join-Path $macDst $r; New-Item -ItemType Directory -Path (Split-Path -Parent $t) -Force | Out-Null; Copy-Item $_.FullName $t -Force }; " ^
  "$cnt = (Get-ChildItem -Path $stage -Recurse -File).Count; " ^
  "Write-Host \"Da tao xong $cnt tep trong: $stage\" -ForegroundColor Green; " ^
  "Start-Process explorer.exe $stage"
pause
