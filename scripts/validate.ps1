param([switch]$Container)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$previousPythonPath = $env:PYTHONPATH
Push-Location $repo
try {
    $dotnet = if (Test-Path '.local/dotnet/dotnet.exe') { Join-Path $repo '.local/dotnet/dotnet.exe' } else { 'dotnet' }
    $platform = if ($IsWindows) { 'Windows' } else { 'Mono' }
    $rid = if ($IsWindows) { 'win-x64' } else { 'linux-x64' }
    foreach ($project in @("src/NzbDrone.$platform/Lidarr.$platform.csproj", 'src/NzbDrone.Core.Test/Lidarr.Core.Test.csproj')) {
        & $dotnet build $project -m:1 -nr:false -p:EnableAnalyzers=false "-p:RuntimeIdentifiers=$rid"
        if ($LASTEXITCODE) { throw "Build failed: $project" }
    }
    # Upstream loads its platform assembly dynamically; it is not a project reference.
    Get-ChildItem '_output/net10.0' -File | Where-Object { $_.Name -match '^Lidarr\.(Windows|Mono)\.|^(Openur\.)?Mono\.Unix\.|^libMono\.Unix\.' } | Copy-Item -Destination '_tests/net10.0'
    $filter = (Get-Content -Raw 'scripts/core-test-filter.txt').Trim()
    & $dotnet vstest '_tests/net10.0/Lidarr.Core.Test.dll' "/TestCaseFilter:$filter" '/Logger:trx;LogFileName=spotarr.trx' '/ResultsDirectory:.local/test-results'
    if ($LASTEXITCODE) { throw 'Core tests failed' }
    python -m pip install --disable-pip-version-check --target .local/python -r scripts/requirements.txt
    if ($LASTEXITCODE) { throw 'Python test dependency installation failed' }
    $env:PYTHONPATH = (Join-Path $repo '.local/python') + [IO.Path]::PathSeparator + $previousPythonPath
    python -m unittest discover -s scripts -p 'test_*.py' -v
    if ($LASTEXITCODE) { throw 'Upgrade/maintenance tests failed' }
    $yarn = if (Test-Path '.local/tools/node_modules/.bin/yarn.cmd') { Join-Path $repo '.local/tools/node_modules/.bin/yarn.cmd' } else { 'yarn' }
    & $yarn install --frozen-lockfile --non-interactive
    if ($LASTEXITCODE) { throw 'Frontend dependency installation failed' }
    & $yarn eslint frontend/src/Spotarr frontend/src/Statistics frontend/src/Store/Actions/statisticsActions.ts frontend/src/Utilities/Number/formatPercent.ts frontend/src/Components/Page/Page.js frontend/src/Components/Page/Header/PageHeader.js frontend/src/App/AppRoutes.js frontend/src/Components/Page/Sidebar/PageSidebar.js frontend/src/Components/keyboardShortcuts.js frontend/src/Settings/UI/UISettings.js frontend/src/Artist/Details/ArtistDetails.js frontend/src/Album/Details/AlbumDetails.js frontend/src/Album/Details/AlbumDetailsMedium.js frontend/src/Album/Details/TrackRow.js
    if ($LASTEXITCODE) { throw 'Frontend lint failed' }
    & $yarn webpack --config frontend/build/webpack.config.js --env production
    if ($LASTEXITCODE) { throw 'Frontend build failed' }
    if ($Container) {
        docker build --tag spotarr:validated .
        if ($LASTEXITCODE) { throw 'Container build failed' }
    }
} finally {
    $env:PYTHONPATH = $previousPythonPath
    Pop-Location
}
