param([switch]$Container)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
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
    $filter = 'FullyQualifiedName~NzbDrone.Core.Test.Spotarr|FullyQualifiedName~QBittorrent|FullyQualifiedName~CompletedDownloadService|FullyQualifiedName~TrackedDownloadAlreadyImported|FullyQualifiedName~MonitoredAlbumSpecification|FullyQualifiedName~UpgradeDiskSpecification|FullyQualifiedName~RefreshAlbumReleaseService|FullyQualifiedName~AlbumRepositoryFixture|FullyQualifiedName~ArtistStatistics|FullyQualifiedName~ImportApprovedTracks|FullyQualifiedName~CloseAlbumMatch|FullyQualifiedName~NoMissingOrUnmatchedTracks|FullyQualifiedName~MoreTracks|FullyQualifiedName~BasicRssParserFixture|FullyQualifiedName~CutoffSpecificationFixture|FullyQualifiedName~UpgradeAllowedSpecificationFixture|FullyQualifiedName~NzbDrone.Core.Test.Datastore|FullyQualifiedName~NzbDrone.Core.Test.Instrumentation.DatabaseTargetFixture|FullyQualifiedName~FingerprintingServiceFixture|FullyQualifiedName~LocalizationServiceFixture'
    & $dotnet vstest '_tests/net10.0/Lidarr.Core.Test.dll' "/TestCaseFilter:$filter" '/Logger:trx;LogFileName=spotarr.trx' '/ResultsDirectory:.local/test-results'
    if ($LASTEXITCODE) { throw 'Core tests failed' }
    python -m unittest discover -s scripts -p 'test_*.py' -v
    if ($LASTEXITCODE) { throw 'Upgrade/maintenance tests failed' }
    $yarn = if (Test-Path '.local/tools/node_modules/.bin/yarn.cmd') { Join-Path $repo '.local/tools/node_modules/.bin/yarn.cmd' } else { 'yarn' }
    & $yarn install --frozen-lockfile --non-interactive
    if ($LASTEXITCODE) { throw 'Frontend dependency installation failed' }
    & $yarn eslint frontend/src/Spotarr frontend/src/App/AppRoutes.js frontend/src/Components/Page/Sidebar/PageSidebar.js frontend/src/Artist/Details/ArtistDetails.js frontend/src/Album/Details/AlbumDetails.js frontend/src/Album/Details/AlbumDetailsMedium.js frontend/src/Album/Details/TrackRow.js
    if ($LASTEXITCODE) { throw 'Frontend lint failed' }
    & $yarn webpack --config frontend/build/webpack.config.js --env production
    if ($LASTEXITCODE) { throw 'Frontend build failed' }
    if ($Container) {
        docker build --tag spotarr:validated .
        if ($LASTEXITCODE) { throw 'Container build failed' }
    }
} finally {
    Pop-Location
}
