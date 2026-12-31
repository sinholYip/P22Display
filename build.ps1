$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fxDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$winMdDir = 'C:\Windows\System32\WinMetadata'
$dir = $PSScriptRoot
$srcFiles = Get-ChildItem (Join-Path $dir 'src') -Filter '*.cs' | ForEach-Object { $_.FullName }

& $csc /nologo /platform:x64 /optimize+ /target:winexe `
    /win32manifest:"$dir\app.manifest" `
    /win32icon:"$dir\app.ico" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:"$fxDir\System.Runtime.dll" `
    /r:"$fxDir\System.Runtime.WindowsRuntime.dll" `
    /r:"$fxDir\System.Runtime.InteropServices.WindowsRuntime.dll" `
    /r:"$winMdDir\Windows.Foundation.winmd" `
    /r:"$winMdDir\Windows.Media.winmd" `
    /r:"$winMdDir\Windows.Storage.winmd" `
    /r:"$winMdDir\Windows.UI.winmd" `
    /out:"$dir\P22Display.exe" $srcFiles

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Output "Built $dir\P22Display.exe successfully!"
