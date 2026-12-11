param(
    [Parameter(Mandatory)][string]$Tag,
    [switch]$PrepareOnly
)
$ErrorActionPreference = 'Stop'
$repository = 'pHorvat/AI-Usage-Overview'
$staging = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'staging'))
$manifest = Get-Content -LiteralPath (Join-Path $staging 'release.json') -Raw | ConvertFrom-Json
if ($Tag -notmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') {
    throw 'Stable release tags must use three version components.'
}
if ($Tag -cne "v$($manifest.Version)") {
    throw 'The release tag must match the staged project version.'
}
if (!$PrepareOnly) {
    $repositoryHead = & git rev-parse HEAD
    $tagCommit = & git rev-list -n 1 $Tag
    if (!$tagCommit -or $repositoryHead -ne $tagCommit) { throw 'Release assets must be built from their version tag.' }
}

$expectedNames = @('AIUsageOverview.exe', 'AIUsageOverview-lite.exe')
if ($manifest.Artifacts.Count -ne $expectedNames.Count -or
    @($manifest.Artifacts.Name | Select-Object -Unique).Count -ne $expectedNames.Count) {
    throw 'Expected both canonical editions.'
}
$assetDirectory = Join-Path $staging 'assets'
New-Item -ItemType Directory -Path $assetDirectory -Force | Out-Null
$paths = @()
$digests = @{}
foreach ($artifact in $manifest.Artifacts) {
    $name = $artifact.Name
    if ($name -cnotin $expectedNames) { throw 'Unexpected release asset name.' }
    $source = [IO.Path]::GetFullPath($artifact.Source)
    if (!$source.StartsWith($staging + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $artifact.SHA256) {
        throw 'A staged executable differs from the verified build.'
    }
    $binaryVersion = [version][Diagnostics.FileVersionInfo]::GetVersionInfo($source).FileVersion
    $expectedVersion = [version]$manifest.Version
    if ($binaryVersion.Major -ne $expectedVersion.Major -or $binaryVersion.Minor -ne $expectedVersion.Minor -or
        $binaryVersion.Build -ne $expectedVersion.Build -or $binaryVersion.Revision -ne [Math]::Max(0, $expectedVersion.Revision)) {
        throw 'A staged executable has the wrong version.'
    }
    $path = Join-Path $assetDirectory $name
    Copy-Item -LiteralPath $source -Destination $path -Force
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $artifact.SHA256) { throw "Copy verification failed for $name." }
    $paths += $path
    $digests[$name] = "sha256:$($artifact.SHA256.ToLowerInvariant())"
}
if ($PrepareOnly) { Write-Output "Verified $($paths.Count) release assets for $Tag."; return }

function Invoke-Gh([string[]]$Arguments) {
    $result = & gh @Arguments
    if ($LASTEXITCODE -ne 0) { throw "GitHub CLI failed during $($Arguments[0]) $($Arguments[1])." }
    return $result
}

function Read-Release([string]$Ref) {
    return (Invoke-Gh @('api', "repos/$repository/releases/$Ref") | ConvertFrom-Json)
}

function Confirm-ReleaseAssets($Release, [switch]$MatchBuild) {
    if ($Release.tag_name -cne $Tag -or $Release.prerelease) { throw 'Unexpected release metadata.' }
    if ($Release.assets.Count -ne $expectedNames.Count) { throw 'Unexpected number of published assets.' }
    foreach ($name in $digests.Keys) {
        $asset = @($Release.assets | Where-Object name -CEQ $name)
        if ($asset.Count -ne 1 -or $asset[0].digest -cnotmatch '^sha256:[0-9a-f]{64}$' -or
            ($MatchBuild -and $asset[0].digest -cne $digests[$name])) {
            throw "Published asset failed digest verification for $name."
        }
    }
}

$releaseJson = & gh release view $Tag --repo $repository --json isDraft,databaseId 2>$null
if ($LASTEXITCODE -ne 0) {
    Invoke-Gh @('release', 'create', $Tag, '--repo', $repository, '--verify-tag', '--draft', '--generate-notes', '--title', "AI Usage Overview $Tag")
    $releaseJson = Invoke-Gh @('release', 'view', $Tag, '--repo', $repository, '--json', 'isDraft,databaseId')
}
$releaseInfo = $releaseJson | ConvertFrom-Json
if (!$releaseInfo.databaseId) { throw 'Could not identify the release.' }
if ($releaseInfo.isDraft) {
    Invoke-Gh (@('release', 'upload', $Tag, '--repo', $repository, '--clobber') + $paths)
    Confirm-ReleaseAssets (Read-Release $releaseInfo.databaseId) -MatchBuild
    $latestTag = (Read-Release 'latest').tag_name
    $latestFlag = if ($latestTag -match '^v\d+\.\d+\.\d+(\.\d+)?$' -and [version]$latestTag.Substring(1) -gt [version]$Tag.Substring(1)) {
        '--latest=false'
    } else { '--latest' }
    Invoke-Gh @('release', 'edit', $Tag, '--repo', $repository, '--draft=false', $latestFlag)
    if ($latestFlag -eq '--latest') { Confirm-ReleaseAssets (Read-Release 'latest') -MatchBuild }
}
Confirm-ReleaseAssets (Read-Release $releaseInfo.databaseId)
