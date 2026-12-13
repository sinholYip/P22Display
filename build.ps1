$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dir = $PSScriptRoot

& $csc /nologo /platform:x64 /optimize+ /target:winexe `
    /win32manifest:"$dir\app.manifest" `
    /win32icon:"$dir\app.ico" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /out:"$dir\P22Display.exe" "$dir\P22Display.cs"

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Output "Built $dir\P22Display.exe successfully!"
