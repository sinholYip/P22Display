$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fxDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$winMdDir = 'C:\Windows\System32\WinMetadata'
$inst = $PSScriptRoot
$root = Split-Path -Parent $inst
$dist = Join-Path $root 'dist'
$stage = Join-Path $inst '_stage'

$hwCandidates = @(
    (Join-Path $root 'HWiNFO64.dll'),
    'C:\Program Files (x86)\MSI_EZ_Display_P22\HWiNFO64.dll',
    'C:\Program Files\P22Display\HWiNFO64.dll'
)
$hwDll = $hwCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $hwDll) {
    throw "Missing HWiNFO64.dll. Please copy it into $root (e.g. from MSI EZ Display P22 install dir) before packaging."
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

$srcFiles = Get-ChildItem (Join-Path $root 'src') -Filter '*.cs' | ForEach-Object { $_.FullName }

# 1. Build fresh P22Display.exe into staging dir directly (never fails even if user is running main exe!)
Write-Output "[1/4] Building P22Display.exe..."
& $csc /nologo /platform:x64 /optimize+ /target:winexe `
    /win32manifest:"$root\app.manifest" `
    /win32icon:"$root\app.ico" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:"$fxDir\System.Runtime.dll" `
    /r:"$fxDir\System.Runtime.WindowsRuntime.dll" `
    /r:"$fxDir\System.Runtime.InteropServices.WindowsRuntime.dll" `
    /r:"$winMdDir\Windows.Foundation.winmd" `
    /r:"$winMdDir\Windows.Media.winmd" `
    /r:"$winMdDir\Windows.Storage.winmd" `
    /r:"$winMdDir\Windows.UI.winmd" `
    /out:"$stage\P22Display.exe" $srcFiles
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# 2. Build Uninstall.exe into staging dir
Write-Output "[2/4] Building Uninstall.exe..."
& $csc /nologo /platform:x64 /optimize+ /target:winexe `
    /win32manifest:"$root\app.manifest" `
    /win32icon:"$root\app.ico" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /out:"$stage\Uninstall.exe" "$inst\Uninstall.cs"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# 3. Copy HWiNFO64.dll and app.ico into staging and compress into payload.zip
Write-Output "[3/4] Compressing payload.zip (HWiNFO64.dll from $hwDll)..."
Copy-Item $hwDll "$stage\HWiNFO64.dll" -Force
Copy-Item "$root\app.ico" "$stage\app.ico" -Force

$payloadZip = Join-Path $inst 'payload.zip'
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# 4. Build standalone single-file P22Display_Setup.exe with embedded payload.zip
Write-Output "[4/4] Building P22Display_Setup.exe..."
$setupExe = Join-Path $dist 'P22Display_Setup.exe'
& $csc /nologo /platform:x64 /optimize+ /target:winexe `
    /win32manifest:"$root\app.manifest" `
    /win32icon:"$root\app.ico" `
    /resource:"$payloadZip,payload.zip" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll `
    /r:"$fxDir\System.Runtime.dll" `
    /r:"$fxDir\System.Runtime.WindowsRuntime.dll" `
    /r:"$fxDir\System.Runtime.InteropServices.WindowsRuntime.dll" `
    /r:"$winMdDir\Windows.Foundation.winmd" `
    /r:"$winMdDir\Windows.UI.winmd" `
    /out:"$setupExe" "$inst\Setup.cs"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Cleanup staging files
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $payloadZip -Force -ErrorAction SilentlyContinue

$fi = Get-Item $setupExe
Write-Output ("SUCCESS! Built {0} ({1:F2} MB, Version={2})" -f $fi.FullName, ($fi.Length / 1MB), $fi.VersionInfo.FileVersion)
