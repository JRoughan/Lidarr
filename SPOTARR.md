# Spotarr

Spotarr is a focused fork of Lidarr for selecting individual songs. It retains Lidarr's library, release search, quality profiles, Prowlarr integration, Plex notifications, authentication, and download handling. It currently follows Lidarr **v4 `develop`**, the source branch for nightly builds. This is an early implementation, not an official Lidarr release or a plugin.

## Run in a container

Requirements: Docker with Compose; qBittorrent 4.6+ for selective torrents. The image builds from this checkout; no public image registry is configured. Linux x64 has been built and smoke-tested. The Dockerfile also supports arm64, which has not been tested here.

For the existing Dockge `media` stack, see [local CI, deployment and complete removal](scripts/deploy/README.md). That deployment builds on the server, uses a separate config directory and port 8687, and does not use paid CI or registry storage.

```sh
cp .env.example .env
# Edit MEDIA_ROOT to the host directory containing downloads/ and music/.
docker compose up -d --build
```

On PowerShell, use `Copy-Item .env.example .env`. Open **http://localhost:8686** and complete Lidarr's authentication setup. The default port binding is localhost; set `SPOTARR_BIND` explicitly when deploying on your server. The image runs as UID/GID 1000. If you override `PUID`/`PGID`, grant that account ownership of the config volume and write access to the media directories before starting.

The named `spotarr_config` volume holds the database, settings, backups, and plugin data. Mount one common media tree at `/data` in Spotarr and qBittorrent, with downloads under `/data/downloads` and the library under `/data/music`. Plex needs access to `/data/music`. Matching paths and a common filesystem allow hardlinks while torrents seed.

Configure qBittorrent in **Settings → Download Clients**, using a dedicated category such as `spotarr`. A service on the Docker host is reachable as `host.docker.internal` on Docker Desktop; another container needs a shared Docker network and its service hostname. Add Spotarr to Prowlarr as a **Lidarr** application using Spotarr's URL and API key. Configure **Settings → Connect → Plex Media Server** for library notifications.

## Find and add songs

The home page is your **Songs** library, with **All songs**, **Downloaded**, and **Wanted** collections, title/artist filtering, and sorting by song or artist. **Find songs** opens a dedicated search page; enter a title and optionally an artist, choose the recording, and click **Add song**. The header search and `S` shortcut also open song search. You do not need to add an artist or album first. The calendar and its UI settings have been removed; old calendar links return to Songs.

Expand **Song preferences** on Find songs to choose a library folder and quality profile before the first add. If no folders exist, the page links to **Settings → Media Management**. Enable **Search download sources after adding** to queue a download search immediately, or add songs first and use **Find download** beside each wanted song later.

Spotarr creates the necessary artist and album records in the background, chooses an edition containing the recording, and monitors only the selected songs. New artists do not automatically monitor their other albums or future releases. Adding another song preserves existing selections; existing whole-album monitoring is also retained. Existing artists keep their location, quality profile, and monitoring preferences. An unmonitored artist is shown as **RSS paused**; explicit download searches remain available.

**Your songs** shows wanted songs and all indexed music files, including unmonitored tracks. The **More actions** menu offers **Stop monitoring**, which keeps existing files visible, **Choose download files**, and release details. **Delete file** shows the title, artist and path for confirmation, stops Spotarr monitoring, and removes that file using the configured recycle bin if enabled. It refuses stale file selections and files mapped to multiple tracks. Shared files also disappear from Lidarr and Plex; those applications have independent databases, and Lidarr may download a deleted song again if it remains monitored there. **Library tools → Artists & albums** retains the original Lidarr views. Album pages still offer **Choose songs**, **Monitor whole album**, and interactive release search when you need more control.

**Library tools → Statistics** provides artist, album, track, quality, genre, and storage breakdowns. Catalogue totals include tracks you have not selected; monitored and missing counts respect song selections. The Songs page remains the view for your downloaded and wanted songs.

The song-focused UI refresh was checked at desktop and phone widths in light and dark themes, including filtering, wanted/downloaded collections, paging, direct song search, deletion confirmation without deleting music, and calendar redirects.

The media-stack deployment copies existing Lidarr library records into Spotarr's own database without copying audio. Existing Spotarr selections are preserved; newly copied albums start unmonitored. The library watcher and normal rescans discover subsequent file changes. This is an initial library import, not ongoing synchronization of Lidarr's database or monitoring settings. `scripts/import_lidarr_library.py` supports a transactional merge into an offline, staged database with matching upstream schema; do not run it against a running instance.

Search uses MusicBrainz recordings, with rate limiting and a short cache. Adding depends on the recording being present in Lidarr's album metadata; recently added or unusual recordings may not be available yet. Recording versions are not silently substituted. Album releases remain the source for downloads.

**Album releases only** is enabled by default in song search. It requires an album appearance and excludes recordings tagged with live/remix release types or live/remix/demo disambiguation comments. The same scope is used for paging and adding; the add operation will not fall back to a single, live album, or remix album. MusicBrainz tagging can be incomplete, and a studio recording also included on an excluded release can be hidden. Turn off the option to search all versions.

Spotarr adds `.torrent` downloads stopped. Magnets obtain metadata and stop using qBittorrent's metadata stop condition. Once filenames match every wanted song uniquely, Spotarr ignores all files, enables the chosen audio files, and resumes. Ambiguous filenames keep the torrent stopped. Open **More actions → Choose download files** beside a song to assign each wanted song to a file, leaving others ignored. You can instead choose **Download the entire release and import only wanted songs**.

Only selected songs are imported into the music library. Existing library files are retained. Whole-release downloads remain in qBittorrent's download directory while seeding; Lidarr's normal completed-download removal and seed limits control cleanup. Archives require extraction before import. Selective torrents may fetch small boundary pieces belonging to ignored files, as with manual qBittorrent file selection.

Selections follow MusicBrainz recording IDs across editions. Different recordings, live versions, remixes, ambiguous names, and missing songs may require another edition or manual selection. Choose songs **before** grabbing a release; changing the desired songs during a download does not rewrite that download's saved selection. Manual file assignments control download priorities; import still verifies the audio's metadata using Lidarr.

Other download clients retain whole-release downloading; the import policy still restricts new imports to selected songs. This path has not been tested against live clients. qBittorrent selection tests use mocks; no user indexer, downloader, or Plex credentials were supplied for live end-to-end testing.

## Upgrades and recovery

```sh
# After integrating and validating a new source revision:
docker compose build --pull
docker compose up -d
```

Keep the same Compose project and config volume. Do not use `docker compose down -v` for upgrades. Do not point stock Lidarr, another running instance, or an older image at the same config.

Before starting a changed backend build, the entrypoint checks SQLite integrity and schema compatibility, then creates and verifies `/config/Backups/spotarr/before-*.zip`. SQLite's backup API includes committed WAL data. Backup failure stops startup. A process lock blocks two Spotarr containers using the same config. Spotarr has its own transactional migration ledger, so its migrations do not consume upstream Lidarr migration numbers. Newer schema versions are refused by older images. These protections cover SQLite; PostgreSQL backups are not provided by this container workflow.

The package explicitly disables the stock binary updater. Update by rebuilding the Spotarr image. Keep independent backups of the entire config volume and media; the automatic archive includes databases and `config.xml`, not music, plugin binaries, or arbitrary plugin state. Backups are retained without automatic pruning.

For rollback, stop Spotarr, save the current config separately, and restore an archive from before the upgrade into a **separate config volume**. Restore its `lidarr.db`, `logs.db` if present, and `config.xml`; do not mix them with stale `-wal`/`-shm` sidecars. Start the matching older image against that restored volume. Database schema checks cannot detect every behavioral incompatibility between nightly builds, so restoring the matching backup is preferable to running an older image over newer state.

## Nightly maintenance

`spotarr-upstream.json` records the upstream repository, last integrated SHA, `develop` branch, and stable-major stopping point (v4). `python scripts/upstream_status.py` checks the official GitHub latest stable release and reports the ref to integrate. It does not modify the checkout or deploy anything.

The 2026-12-14 maintenance run integrated `dd2562780a3d712a3d6399c9a2d53ecf86e47d02`: upstream library statistics and Selenium 4.55 test tooling. Statistics lives under **Library tools** to preserve the song-focused navigation and calendar removal. Its missing, monitored, and completion counts respect individual song selections; existing unmonitored files remain in file totals. Five regression tests cover those rules. The container still uses SDK 10.0.405 and runtime 10.0.16. Stable v4 was not yet published, so nightly tracking continues. Local validation and an isolated container upgrade/restart passed, including synthetic song selections, statistics API filtering, verified backup integrity, Docker updater protection, and single-file deletion. The server-local CI independently validates the pushed integration before deployment.

The requested daily maintenance is scheduled in this Codex chat for 08:00 Pacific/Auckland. It checks upstream, integrates changes in isolation, validates the fork, commits successful updates, and stops nightly tracking after successfully integrating the first stable v4 release. Validated changes on `codex/single-songs` are pushed to the fork for the server's local CI to test and deploy into Dockge's `media` stack. Local scheduled source maintenance depends on Codex and this workspace being available; server CI independently checks pushed commits every five minutes. It preserves the other media services and uses no hosted Actions, artifacts, or container registry.

Images currently build locally; no image registry is configured. To distribute images, publish the corresponding modified source under the existing GPL-3.0 license and retain upstream notices.

## Development and validation

Use the SDK in `global.json`, Node 24, Yarn 1, Python 3.11+, and PowerShell 7. On Windows x64 or Linux x64:

```powershell
pwsh -File scripts/validate.ps1 -Container
```

The validation script builds the platform library and core tests, runs the affected Lidarr and Spotarr tests, checks upgrade/maintenance/deployment logic, lints the UI, and builds the frontend and optional container. It installs its Python test dependency under `.local/python`. Test results go to `.local/test-results`. It does not connect to your media services. The Docker `validation` target provides the Linux CI checks without host SDK installations.

Validation on 2026-12-14: 624 focused .NET tests passed, including all upstream statistics repository tests and five Spotarr selection regressions; three tests remain disabled by upstream pending Dapper changes. All 18 Python upgrade, maintenance, library-import, and deployment tests passed, along with expanded frontend lint, the production frontend/container build, and a disposable-volume startup/upgrade/restart/deletion smoke test. The statistics API was checked before and after deleting a synthetic track, including filters and existing unmonitored files. The updated Selenium test project compiled successfully; its browser tests were not executed. Earlier live catalog tests verified direct song search, automatic artist/album creation, duplicate-add protection, and selection persistence. No production config or actual music was used for maintenance testing. The upstream test suite as a whole has not been run.
