param(
    [string]$Version = "1.5.0"
)

$ErrorActionPreference = "Stop"
$projDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$distDir = Join-Path $projDir "dist"
if (-not (Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir | Out-Null }

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fw  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wm  = "C:\Windows\System32\WinMetadata"
$outExe = Join-Path $distDir "豆包每日自动签到助手.exe"

$sources = @(
    (Join-Path $projDir "Models.cs"),
    (Join-Path $projDir "AppLocator.cs"),
    (Join-Path $projDir "NativeWin32.cs"),
    (Join-Path $projDir "RecognitionEngine.cs"),
    (Join-Path $projDir "CheckInRunner.cs"),
    (Join-Path $projDir "AutoUpdater.cs"),
    (Join-Path $projDir "ModernControls.cs"),
    (Join-Path $projDir "SettingsForm.cs"),
    (Join-Path $projDir "MainForm.cs"),
    (Join-Path $projDir "Program.cs")
)

$argsList = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/utf8output",
    "/out:$outExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Runtime.Serialization.dll",
    "/r:$fw\System.Runtime.dll",
    "/r:$fw\System.IO.dll",
    "/r:$fw\System.Threading.Tasks.dll",
    "/r:$fw\System.Runtime.InteropServices.dll",
    "/r:$fw\System.Runtime.WindowsRuntime.dll",
    "/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
    "/r:$fw\WPF\WindowsBase.dll",
    "/r:$fw\WPF\UIAutomationClient.dll",
    "/r:$fw\WPF\UIAutomationTypes.dll",
    "/r:$wm\Windows.Foundation.winmd",
    "/r:$wm\Windows.Globalization.winmd",
    "/r:$wm\Windows.Graphics.winmd",
    "/r:$wm\Windows.Media.winmd",
    "/r:$wm\Windows.Storage.winmd"
) + $sources

& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$winReadme = Join-Path $projDir "使用说明_Windows版.txt"
if (Test-Path $winReadme) {
    Copy-Item $winReadme (Join-Path $distDir "使用说明.txt") -Force
}

$zipPath = Join-Path $projDir ("DoubaoAutoCheckIn-v{0}-win-x64.zip" -f $Version)
$enExePath = Join-Path $projDir ("DoubaoAutoCheckIn-v{0}-win-x64.exe" -f $Version)
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path "$distDir\*" -DestinationPath $zipPath
Copy-Item $outExe $enExePath -Force

$info = Get-Item $outExe
$zinfo = Get-Item $zipPath
Write-Output ("Build succeeded: {0} ({1:N1} KB)" -f $info.FullName, ($info.Length / 1KB))
Write-Output ("Zip packaged:    {0} ({1:N1} KB)" -f $zinfo.FullName, ($zinfo.Length / 1KB))
