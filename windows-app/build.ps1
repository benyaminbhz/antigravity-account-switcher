$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$wpfLib = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\WPF"
$root = Split-Path -Parent $PSScriptRoot
$outExe = Join-Path $root "AntigravitySwitcher.exe"
$srcDir = Join-Path $PSScriptRoot "src"
$icon = Join-Path $env:LOCALAPPDATA "Programs\antigravity\resources\app.asar.unpacked\icon.ico"

$argsList = @(
    "/nologo", "/target:winexe", "/optimize+", "/lib:$wpfLib",
    "/out:$outExe",
    "/r:PresentationFramework.dll", "/r:PresentationCore.dll", "/r:WindowsBase.dll",
    "/r:System.Xaml.dll", "/r:System.Net.Http.dll", "/r:System.Web.Extensions.dll",
    "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll"
)
if (Test-Path $icon) { $argsList += "/win32icon:$icon" }
$argsList += (Get-ChildItem $srcDir -Filter "*.cs" | Select-Object -ExpandProperty FullName)

& $csc @argsList
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }
Write-Host "Built: $outExe"
