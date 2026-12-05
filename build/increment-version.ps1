param([string]$ProjectFile = (Join-Path (Join-Path $PSScriptRoot '..') 'AIUsageOverview.csproj'))
$ErrorActionPreference = 'Stop'

$path = [IO.Path]::GetFullPath($ProjectFile)
$content = [IO.File]::ReadAllText($path)
$pattern = '<Version>(\d+)\.(\d+)\.(\d+)(?:\.\d+)?</Version>'
$match = [regex]::Match($content, $pattern)
if (-not $match.Success -or [regex]::Matches($content, '<Version>').Count -ne 1) {
    throw 'Expected one numeric Version element in the project file.'
}
# The 1.2.6 updater only accepts three-component release tags.
$patch = [int]$match.Groups[3].Value
if ($patch -ge 65534) { throw 'The patch version has reached its limit. Increase the major or minor version.' }
$next = '{0}.{1}.{2}' -f $match.Groups[1].Value, $match.Groups[2].Value, ($patch + 1)
$updated = $content.Remove($match.Index, $match.Length).Insert($match.Index, "<Version>$next</Version>")
[IO.File]::WriteAllText($path, $updated, [Text.UTF8Encoding]::new($false))
Write-Output $next
