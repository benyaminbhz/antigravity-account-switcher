$srcPlugin = Join-Path $PSScriptRoot "antigravity-context-monitor"
$dstPlugin = Join-Path $env:USERPROFILE ".gemini\config\plugins\antigravity-context-monitor"
if (Test-Path $dstPlugin) { Remove-Item $dstPlugin -Recurse -Force }
Copy-Item -Path $srcPlugin -Destination $dstPlugin -Recurse -Force

$stateDir = Join-Path $env:USERPROFILE ".antigravity-context-monitor"
New-Item -ItemType Directory -Path $stateDir -Force | Out-Null
$stateFile = Join-Path $stateDir "state-v1.json"
if (Test-Path $stateFile) {
    $st = Get-Content $stateFile -Raw | ConvertFrom-Json
    if ($null -eq $st.settings) { $st | Add-Member -MemberType NoteProperty -Name settings -Value ([PSCustomObject]@{}) -Force }
    $st.settings | Add-Member -MemberType NoteProperty -Name appComposerRingEnabled -Value $true -Force
    $st.settings | Add-Member -MemberType NoteProperty -Name appTopBarEnabled -Value $true -Force
    $st | ConvertTo-Json -Depth 10 | Set-Content $stateFile -Encoding UTF8
} else {
    @{ settings = @{ appComposerRingEnabled = $true; appTopBarEnabled = $true } } | ConvertTo-Json -Depth 5 | Set-Content $stateFile -Encoding UTF8
}
Write-Host "Installed antigravity-context-monitor plugin to $dstPlugin"
