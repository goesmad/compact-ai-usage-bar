$ErrorActionPreference = 'Stop'
$inputJson = [Console]::In.ReadToEnd()
$status = $inputJson | ConvertFrom-Json
$quotas = [ordered]@{}
foreach ($key in 'five_hour', 'seven_day') {
    if ($null -eq $status.rate_limits) { break }
    $window = $status.rate_limits.$key
    if ($null -ne $window.used_percentage -and $null -ne $window.resets_at) {
        $quotas[$key] = @{
            used_percentage = $window.used_percentage
            resets_at = $window.resets_at
        }
    }
}

if ($quotas.Count -gt 0) {
    $directory = Join-Path $env:LOCALAPPDATA 'CompactAiUsageBar'
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    $file = Join-Path $directory 'claude-quota.json'
    $temporary = Join-Path $directory ([Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllText($temporary, ($quotas | ConvertTo-Json -Compress))
        [IO.File]::Move($temporary, $file, $true)
    } finally {
        if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
    }
}

$segments = foreach ($key in 'five_hour', 'seven_day') {
    if ($quotas.Contains($key)) {
        $label = if ($key -eq 'five_hour') { '5H' } else { '7D' }
        "$label $($quotas[$key].used_percentage)%"
    }
}
$segments -join ' / '
