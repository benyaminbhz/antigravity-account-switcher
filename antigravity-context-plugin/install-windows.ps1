$srcPlugin = $PSScriptRoot
$dstPlugin = Join-Path $env:USERPROFILE ".gemini\config\plugins\antigravity-context-monitor"
New-Item -ItemType Directory -Path $dstPlugin -Force | Out-Null

Copy-Item -Path (Join-Path $srcPlugin "plugin.json") -Destination (Join-Path $dstPlugin "plugin.json") -Force
foreach ($sub in @("assets", "sidecars", "skills")) {
    $srcSub = Join-Path $srcPlugin $sub
    $dstSub = Join-Path $dstPlugin $sub
    if (Test-Path $srcSub) {
        if (Test-Path $dstSub) { Remove-Item $dstSub -Recurse -Force }
        Copy-Item -Path $srcSub -Destination $dstSub -Recurse -Force
    }
}

Write-Host "Installed antigravity-context-monitor plugin to $dstPlugin"
