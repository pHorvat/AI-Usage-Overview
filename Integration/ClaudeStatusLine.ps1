$ErrorActionPreference = 'Stop'
$temporary = $null
$mutex = $null
$held = $false
try {
    $payload = [Console]::In.ReadToEnd()
    if (!$payload -or $payload.Length -gt 262144) { return }
    $reportedAt = [DateTimeOffset]::UtcNow
    $data = ConvertFrom-Json -InputObject $payload
    $windows = [ordered]@{}
    foreach ($name in @('five_hour', 'seven_day')) {
        $window = $data.rate_limits.$name
        $used = $window.used_percentage
        if (($used -isnot [int] -and $used -isnot [long] -and $used -isnot [double] -and $used -isnot [decimal]) -or
            [double]::IsNaN($used) -or $used -lt 0 -or $used -gt 100) { continue }
        $reset = $window.resets_at
        if (($reset -isnot [int] -and $reset -isnot [long]) -or $reset -lt 0 -or $reset -gt 253402300799) { $reset = $null }
        $windows[$name] = [ordered]@{ used = $used; resetsAt = $reset }
    }
    if (!$windows.Count) { return }

    $reportPath = Join-Path $PSScriptRoot 'usage.json'
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $mutex = New-Object Threading.Mutex($false, "Local\AIUsageOverview-Claude-$sid")
    try { $held = $mutex.WaitOne(250) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (!$held -or !(Test-Path -LiteralPath $PSCommandPath)) { return }
    $same = $false
    if (Test-Path -LiteralPath $reportPath) {
        try {
            $previous = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
            if ($previous.schema -eq 1 -and [DateTimeOffset]::Parse($previous.reportedAt) -gt $reportedAt) { return }
            $same = $previous.schema -eq 1 -and @($previous.windows.PSObject.Properties).Count -eq $windows.Count
            foreach ($name in $windows.Keys) {
                $prior = $previous.windows.$name
                $same = $same -and ($null -ne $prior) -and $prior.used -eq $windows[$name].used -and
                    $prior.resetsAt -eq $windows[$name].resetsAt
            }
            # An idle session can replay cached limits. Track the connection separately.
            if ($same) {
                $lastSeen = [DateTimeOffset]::Parse($previous.reportedAt)
                if ($previous.seenAt) { $lastSeen = [DateTimeOffset]::Parse($previous.seenAt) }
                if (($reportedAt - $lastSeen).TotalSeconds -lt 55) { return }
            }
        } catch { $same = $false }
    }
    $report = [ordered]@{ schema = 1; reportedAt = $reportedAt.ToString('O'); windows = $windows }
    if ($same) {
        $report.seenAt = $report.reportedAt
        $report.reportedAt = $previous.reportedAt
    }
    $temporary = $reportPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    [IO.File]::WriteAllText($temporary, (ConvertTo-Json -InputObject $report -Depth 4 -Compress))
    if ([IO.File]::Exists($reportPath)) { [IO.File]::Replace($temporary, $reportPath, [NullString]::Value) }
    else { [IO.File]::Move($temporary, $reportPath) }
} catch {
    # Status-line data and errors can include session context. Never print or log them.
} finally {
    if ($temporary -and [IO.File]::Exists($temporary)) {
        try { [IO.File]::Delete($temporary) } catch { }
    }
    if ($held) { $mutex.ReleaseMutex() }
    if ($mutex) { $mutex.Dispose() }
}
