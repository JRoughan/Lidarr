# Local CI and Dockge deployment

This installer is scoped to Jared's `media` stack on `jared@192.168.1.5`:

- Compose: `/opt/stacks/media/compose.yaml`
- Spotarr: `http://192.168.1.5:8687`
- All project files: `/opt/stacks/media/spotarr`
- Config bind volume: `/opt/stacks/media/spotarr/config`
- Existing shared media mount: `/mnt/MediaServer:/MediaServer`
- Source: `https://github.com/JRoughan/Lidarr.git`, branch `codex/single-songs`

Lidarr remains on port 8686 with its existing config. Spotarr starts with its own settings and database. Complete its authentication setup and configure the library and services in the app. Existing download paths under `/MediaServer` remain usable.

The current server installation has the standard Lidarr settings copied over: Music folder, profiles, naming, four Prowlarr indexers, qBittorrent, and Plex. Spotarr's login and API key were retained. Tubifarry, its YouTube downloader, and plugin-specific metadata were excluded. A verified snapshot from before the copy is in `config/Backups/before-lidarr-settings-*.tar.gz`. The qBittorrent connection uses its own `spotarr` category.

## Costs and execution

CI runs entirely on the existing server. It uses no GitHub Actions jobs, Actions artifacts/cache, cloud build machines, paid subscriptions, or container registry storage. Source is fetched from the public GitHub fork. Images and logs stay on the server. Existing hardware, electricity, internet, and disk use still apply.

The dedicated `spotarr-ci-scheduler` container checks for new commits immediately on startup and every five minutes after a check finishes. Only the configured branch is deployed; pull requests are never executed. A lock prevents overlapping runs. The scheduler contains its own Python, PyYAML, Git and Docker CLI, with private Docker configuration under the project directory. It installs no global language SDKs, cron jobs, or system services. It runs as UID 1000 with access to the Docker socket to manage Spotarr, like Dockge does.

Each new commit must pass the Docker `validation` stage (focused .NET tests, Python safety/deployment tests, frontend lint and production build), then a network-isolated synthetic-song upgrade/restart smoke test. The production service is changed only after those checks pass. Nothing downloads music during CI.

Before replacing a running Spotarr, CI stops just that service and saves a full config snapshot under `rollback`, verifies its SQLite files, updates just the marked Spotarr Compose block, and starts the candidate. If health fails, it restores the previous image **and its matching config snapshot**. Failed upgraded state remains in `failed-config-*` for inspection. Other Compose services and edits are retained.

A failed commit is not retried automatically. Review `state.json` and the latest file under `logs`, then use `check --retry`. Only the latest five logs and the current/previous successful image tags are retained after successful updates. The dedicated `spotarr-local-ci` BuildKit cache targets 4 GB with at least 5 GB free, builds one step at a time with a 3 GB memory limit, and stops when idle. Building requires at least 6 GiB free. BuildKit's cache limit is a garbage-collection target, not a peak disk quota.

## Installation and operation

Copy this directory to a temporary directory on the server, then run:

```sh
python3 local_ci.py install
python3 /opt/stacks/media/spotarr/bin/local_ci.py check
python3 /opt/stacks/media/spotarr/bin/local_ci.py enable
```

Delete the temporary installer copy afterward. `enable` refuses until the first deployment succeeds. Commit and push validated changes to `codex/single-songs` to make them eligible for CI. Merely committing on a laptop does not deploy anything.

```sh
# Inspect the last result and its log location:
python3 /opt/stacks/media/spotarr/bin/local_ci.py status

# Pause deployment checks, or retry a fixed environmental failure:
python3 /opt/stacks/media/spotarr/bin/local_ci.py disable
python3 /opt/stacks/media/spotarr/bin/local_ci.py check --retry
```

The installed controller and smoke scripts in `bin` are the reviewed installer version, not arbitrary scripts pulled on each check. App source updates automatically; changes to the deployment controller itself require a deliberate update of those installed files.

The initial library import merged 2,011 existing music files from Lidarr while preserving Spotarr's new song selections. Only library metadata was copied; audio stays in the shared folder and newly imported albums start unmonitored. The verified pre-import config is under `config/Backups/before-library-import-*.tar.gz`. Subsequent file changes use the normal library watcher/rescan; the two apps do not synchronize monitoring settings. CI tests single-file deletion only against disposable files in its isolated container.

## Cancel and clean up

Run this over SSH to stop and remove Spotarr, its Compose block, scheduled check, dedicated builder/cache, and locally tagged images:

```sh
python3 /opt/stacks/media/spotarr/bin/local_ci.py remove
```

The command removes the scheduler container/image, application container/images, dedicated builder/cache, private Docker configuration, and source/logs. It preserves saved config, the rollback snapshot, any failed config, and the small removal utility under `/opt/stacks/media/spotarr`. It never deletes music, downloads, other containers, shared networks, or other scheduled jobs. It refuses to run during an active deployment; disable the scheduler and wait for the current check first. Disabling requests a graceful exit after any active deployment finishes.

Downloads remain in qBittorrent. Once its `spotarr` category is empty and no longer needed, that category can also be removed from qBittorrent's sidebar.

To also erase Spotarr's saved settings and the entire project directory:

```sh
python3 /opt/stacks/media/spotarr/bin/local_ci.py remove --purge-config
```

No changes to global GitHub billing or paid services are needed for cleanup. Stop any separate nightly source-maintenance automation in Codex if the project is cancelled.
