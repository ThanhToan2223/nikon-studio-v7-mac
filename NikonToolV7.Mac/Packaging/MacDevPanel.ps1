Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$macDir = (Resolve-Path (Join-Path $scriptDir "..")).Path
$macCsproj = Join-Path $macDir "NikonToolV7.Mac.csproj"
$distDir = Join-Path $macDir "dist"
$refreshScript = Join-Path $scriptDir "lam_moi_ide.ps1"

$form = New-Object System.Windows.Forms.Form
$form.Text = "Nikon Studio Tool V7 — Bảng Điều Khiển Bản macOS"
$form.Size = New-Object System.Drawing.Size(560, 440)
$form.StartPosition = "CenterScreen"
$form.FormBorderStyle = "FixedDialog"
$form.MaximizeBox = $false
$form.BackColor = [System.Drawing.Color]::FromArgb(30, 30, 30)
$form.ForeColor = [System.Drawing.Color]::FromArgb(232, 232, 232)
$form.Font = New-Object System.Drawing.Font("Segoe UI", 9.5)

$icoPath = Join-Path (Split-Path -Parent $macDir) "hinh\logo1.ico"
if (Test-Path $icoPath) {
    try { $form.Icon = New-Object System.Drawing.Icon($icoPath) } catch {}
}

$lblTitle = New-Object System.Windows.Forms.Label
$lblTitle.Text = "NIKON STUDIO TOOL V7 — TIỆN ÍCH BẢN MACOS"
$lblTitle.Font = New-Object System.Drawing.Font("Segoe UI", 11.5, [System.Drawing.FontStyle]::Bold)
$lblTitle.ForeColor = [System.Drawing.Color]::FromArgb(230, 180, 76)
$lblTitle.Location = New-Object System.Drawing.Point(18, 14)
$lblTitle.AutoSize = $true
$form.Controls.Add($lblTitle)

$lblSub = New-Object System.Windows.Forms.Label
$lblSub.Text = "Nhấn 1 nút để làm mới XAML (hết gạch đỏ), chạy thử app hoặc đóng gói .app / .zip cho macOS."
$lblSub.Font = New-Object System.Drawing.Font("Segoe UI", 8.5)
$lblSub.ForeColor = [System.Drawing.Color]::FromArgb(165, 165, 170)
$lblSub.Location = New-Object System.Drawing.Point(18, 38)
$lblSub.AutoSize = $true
$form.Controls.Add($lblSub)

function New-StudioButton($text, $x, $y, $w, $h, $bgHex, $fgHex) {
    $btn = New-Object System.Windows.Forms.Button
    $btn.Text = $text
    $btn.Location = New-Object System.Drawing.Point($x, $y)
    $btn.Size = New-Object System.Drawing.Size($w, $h)
    $btn.FlatStyle = "Flat"
    $btn.FlatAppearance.BorderColor = [System.Drawing.Color]::FromArgb(70, 70, 76)
    $btn.FlatAppearance.BorderSize = 1
    $btn.BackColor = [System.Drawing.ColorTranslator]::FromHtml($bgHex)
    $btn.ForeColor = [System.Drawing.ColorTranslator]::FromHtml($fgHex)
    $btn.Font = New-Object System.Drawing.Font("Segoe UI", 9.5, [System.Drawing.FontStyle]::Bold)
    $btn.Cursor = [System.Windows.Forms.Cursors]::Hand
    return $btn
}

$btnFixRed = New-StudioButton "1. Làm mới XAML (Hết gạch đỏ IDE)" 18 70 250 42 "#D99B16" "#141414"
$btnRunApp = New-StudioButton "2. Chạy thử bản macOS (Release)" 278 70 250 42 "#0078D4" "#FFFFFF"
$btnPackMac = New-StudioButton "3. Đóng gói macOS (.app + .zip)" 18 122 250 42 "#2EA043" "#FFFFFF"
$btnOpenDist = New-StudioButton "4. Mở thư mục file xuất (dist)" 278 122 250 42 "#333337" "#E8E8E8"

$form.Controls.AddRange(@($btnFixRed, $btnRunApp, $btnPackMac, $btnOpenDist))

$txtLog = New-Object System.Windows.Forms.TextBox
$txtLog.Multiline = $true
$txtLog.ReadOnly = $true
$txtLog.ScrollBars = "Vertical"
$txtLog.Location = New-Object System.Drawing.Point(18, 178)
$txtLog.Size = New-Object System.Drawing.Size(510, 205)
$txtLog.BackColor = [System.Drawing.Color]::FromArgb(20, 20, 22)
$txtLog.ForeColor = [System.Drawing.Color]::FromArgb(215, 220, 225)
$txtLog.Font = New-Object System.Drawing.Font("Consolas", 9)
$txtLog.Text = "Sẵn sàng. Hãy nhấn một nút phía trên."
$form.Controls.Add($txtLog)

function Append-Log($msg) {
    $txtLog.AppendText("`r`n" + $msg)
    $txtLog.SelectionStart = $txtLog.Text.Length
    $txtLog.ScrollToCaret()
    [System.Windows.Forms.Application]::DoEvents()
}

function Set-ButtonsEnabled($enabled) {
    $btnFixRed.Enabled = $enabled
    $btnRunApp.Enabled = $enabled
    $btnPackMac.Enabled = $enabled
}

function Run-ScriptAsync($arguments, $doneMsg) {
    Set-ButtonsEnabled $false
    $txtLog.Text = "Đang thực thi... vui lòng đợi trong giây lát..."
    [System.Windows.Forms.Application]::DoEvents()

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "powershell.exe"
    $psi.Arguments = $arguments
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8

    $proc = [System.Diagnostics.Process]::Start($psi)
    while (-not $proc.HasExited) {
        while (-not $proc.StandardOutput.EndOfStream) {
            $line = $proc.StandardOutput.ReadLine()
            if ($null -ne $line) { Append-Log $line }
        }
        [System.Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 60
    }
    $restOut = $proc.StandardOutput.ReadToEnd()
    $restErr = $proc.StandardError.ReadToEnd()
    if ($restOut) { Append-Log $restOut }
    if ($restErr) { Append-Log ("[LỖI] " + $restErr) }

    if ($proc.ExitCode -eq 0) {
        Append-Log ("`r`n=== " + $doneMsg + " ===")
    } else {
        Append-Log ("`r`n=== CÓ LỖI XẢY RA (ExitCode: $($proc.ExitCode)) ===")
    }
    Set-ButtonsEnabled $true
}

$btnFixRed.Add_Click({
    Run-ScriptAsync "-NoProfile -ExecutionPolicy Bypass -File `"$refreshScript`"" "ĐÃ LÀM MỚI XAML XONG! (Nếu IDE vẫn còn cache cũ, nhấn Ctrl+Shift+P -> Restart Language Server)"
})

$btnRunApp.Add_Click({
    Set-ButtonsEnabled $false
    $txtLog.Text = "Đang biên dịch & mở Nikon Studio Tool V7 (Release)..."
    [System.Windows.Forms.Application]::DoEvents()
    Get-Process AIPhotoManagerPro -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    $out = & dotnet build $macCsproj -c Release --no-restore -v minimal 2>&1 | Out-String
    Append-Log $out
    if ($LASTEXITCODE -eq 0) {
        $exe = Join-Path $macDir "bin\Release\net9.0\AIPhotoManagerPro.exe"
        Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe)
        Append-Log "=== ĐÃ KHỞI CHẠY PHẦN MỀM! ==="
    }
    Set-ButtonsEnabled $true
})

$btnPackMac.Add_Click({
    Run-ScriptAsync "-NoProfile -ExecutionPolicy Bypass -File `"$refreshScript`" -AlsoPackageMac" "ĐÃ ĐÓNG GÓI XONG 2 FILE .ZIP MACOS TRONG THƯ MỤC dist!"
})

$btnOpenDist.Add_Click({
    if (-not (Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir -Force | Out-Null }
    Start-Process "explorer.exe" $distDir
})

[void]$form.ShowDialog()
