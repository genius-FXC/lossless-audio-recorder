$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "未找到 Windows 内置 C# 编译器: $csc"
}

$outExe = Join-Path $root "LosslessRecorder.exe"
$sources = @(
    (Join-Path $root "src\WasapiNative.cs"),
    (Join-Path $root "src\AudioSessionHelper.cs"),
    (Join-Path $root "src\AudioWriters.cs"),
    (Join-Path $root "src\LoopbackRecorder.cs"),
    (Join-Path $root "src\MainForm.cs"),
    (Join-Path $root "src\SelfTestRunner.cs"),
    (Join-Path $root "src\Program.cs")
)

Write-Host "Compiling LosslessRecorder.exe (x64, .NET Framework 4.x)..."
& $csc `
    /nologo `
    /target:winexe `
    /platform:x64 `
    /optimize+ `
    /utf8output `
    /out:$outExe `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    $sources

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$info = Get-Item $outExe
Write-Host "Build succeeded: $($info.FullName) ($([Math]::Round($info.Length / 1KB, 1)) KB)"
