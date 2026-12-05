# Run tests without publishing or replacing release executables.
param([switch]$CoreOnly, [switch]$Smoke)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$testProject = Join-Path $projectRoot 'tests\AIUsageOverview.Tests.csproj'

function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE" }
}

function Test-ReleaseVersion {
    $fixture = Join-Path ([IO.Path]::GetTempPath()) ('usage-version-' + [Guid]::NewGuid().ToString('N') + '.csproj')
    try {
        foreach ($prior in @('2.0.0', '2.0.0.1')) {
            [IO.File]::WriteAllText($fixture, "<Project><PropertyGroup><Version>$prior</Version></PropertyGroup></Project>")
            $next = & (Join-Path $PSScriptRoot 'increment-version.ps1') -ProjectFile $fixture
            $actual = ([xml][IO.File]::ReadAllText($fixture)).Project.PropertyGroup.Version
            if ($next -cne '2.0.1' -or $actual -cne $next -or [version]$next -le [version]$prior) {
                throw "A patch bump from $prior must produce a newer three-component release version."
            }
        }
    }
    finally { Remove-Item -LiteralPath $fixture -ErrorAction SilentlyContinue }
}

function Test-Executable([string]$Executable, [string]$Report, [string]$Edition) {
    $process = Start-Process -FilePath $Executable -ArgumentList @('--smoke-test', ('"' + $Report + '"')) -WindowStyle Hidden -PassThru
    if (-not $process.WaitForExit(15000)) {
        Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
        throw "Smoke test timed out: $Executable"
    }
    $process.Refresh()
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $Report) -or
        -not (Select-String -LiteralPath $Report -Pattern '^trayRegistered=True$' -Quiet) -or
        -not (Select-String -LiteralPath $Report -Pattern "^edition=$Edition$" -Quiet) -or
        -not (Select-String -LiteralPath $Report -Pattern '^stripAtTopCenter=True$' -Quiet) -or
        -not (Select-String -LiteralPath $Report -Pattern '^previewInteractive=False$' -Quiet)) {
        throw "Smoke test failed: $Executable"
    }
}

Test-ReleaseVersion
Invoke-Dotnet @('run', '--project', $testProject, '-c', 'Release')
if (-not $CoreOnly) {
    Invoke-Dotnet @('run', '--project', $testProject, '-c', 'Release', '--no-build', '--', '--ui')
}
if ($Smoke) {
    foreach ($name in @('AIUsageOverview', 'AIUsageOverview-lite')) {
        $executable = Join-Path $projectRoot ($name + '.exe')
        if (-not (Test-Path -LiteralPath $executable)) { throw "Build the releases before smoke testing: $executable" }
        $report = Join-Path $PSScriptRoot ($name + '-smoke.txt')
        if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report }
        $edition = if ($name.EndsWith('-lite')) { 'Lite' } else { 'Portable' }
        Test-Executable $executable $report $edition
        Remove-Item -LiteralPath $report
    }
}
Write-Output 'All requested tests passed.'
