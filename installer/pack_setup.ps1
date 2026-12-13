$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$inst = $PSScriptRoot
$root = Split-Path -Parent $inst
$dist = Join-Path $root 'dist'
$stage = Join-Path $inst '_stage'

if (-not (Test-Path (Join-Path $root 'HWiNFO64.dll'))) {
    throw "Missing HWiNFO64.dll in $root. Please copy it from your MSI EZ Display P22 installation directory before packaging."
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

# 1. Build fresh P22Display.exe into staging dir directly (never fails even if user is running main exe!)
Write-Output "[1/4] Building P22Display.exe..."
& $csc /nologo /platform:x64 /optimize+ /target:winexe `
    /win32manifest:"$root\app.manifest" `
    /win32icon:"$root\app.ico" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /out:"$stage\P22Display.exe" "$root\P22Display.cs"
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
Write-Output "[3/4] Compressing payload.zip..."
Copy-Item "$root\HWiNFO64.dll" "$stage\HWiNFO64.dll" -Force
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
    /out:"$setupExe" "$inst\Setup.cs"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Cleanup staging files
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $payloadZip -Force -ErrorAction SilentlyContinue

$fi = Get-Item $setupExe
Write-Output ("SUCCESS! Built {0} ({1:F2} MB, Version={2})" -f $fi.FullName, ($fi.Length / 1MB), $fi.VersionInfo.FileVersion)
