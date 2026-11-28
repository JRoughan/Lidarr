"""Validate and back up persistent state before running a new container image."""

import hashlib
import json
import os
import sqlite3
import sys
import tempfile
import zipfile
from contextlib import closing
from datetime import UTC, datetime
from pathlib import Path


def database_versions(path):
    if not path.exists():
        return 0, 0
    with closing(sqlite3.connect(path)) as connection:
        if connection.execute("PRAGMA quick_check").fetchone()[0] != "ok":
            raise RuntimeError("Database integrity check failed. Restore a backup before starting.")
        tables = {row[0] for row in connection.execute("SELECT name FROM sqlite_master WHERE type='table'")}
        upstream = connection.execute('SELECT COALESCE(MAX("Version"),0) FROM "VersionInfo"').fetchone()[0] if "VersionInfo" in tables else 0
        spotarr = connection.execute('SELECT COALESCE(MAX("Version"),0) FROM "SpotarrSchema"').fetchone()[0] if "SpotarrSchema" in tables else 0
    return upstream, spotarr


def backup(config, build_id):
    directory = config / "Backups" / "spotarr"
    directory.mkdir(parents=True, exist_ok=True)
    stamp = datetime.now(UTC).strftime("%Y%m%dT%H%M%S%fZ")
    target = directory / f"before-{stamp}-{build_id[:12]}.zip"
    temporary = target.with_suffix(".partial")
    try:
        with tempfile.TemporaryDirectory(dir=directory) as staging:
            with zipfile.ZipFile(temporary, "x", zipfile.ZIP_DEFLATED) as archive:
                # SQLite's backup API includes committed WAL data. Never copy a live .db file.
                for name in ("lidarr.db", "logs.db"):
                    source = config / name
                    if not source.exists():
                        continue
                    with closing(sqlite3.connect(source)) as source_db, closing(sqlite3.connect(Path(staging) / name)) as dest_db:
                        source_db.backup(dest_db)
                        if dest_db.execute("PRAGMA integrity_check").fetchone()[0] != "ok":
                            raise RuntimeError(f"Backup verification failed for {name}")
                    archive.write(Path(staging) / name, name)
                for name in ("config.xml", ".spotarr-build"):
                    if (config / name).exists():
                        archive.write(config / name, name)
                archive.writestr("spotarr-backup.json", json.dumps({"createdAt": stamp, "beforeBuild": build_id}))
        with temporary.open("r+b") as stream:
            os.fsync(stream.fileno())
        temporary.replace(target)
        return target
    finally:
        temporary.unlink(missing_ok=True)


def prepare(config, schema, build_id):
    config.mkdir(parents=True, exist_ok=True)
    upstream, spotarr = database_versions(config / "lidarr.db")
    if upstream > schema["upstream"] or spotarr > schema["spotarr"]:
        raise RuntimeError("Database belongs to a newer image. Restore a matching backup to downgrade.")
    marker = config / ".spotarr-build"
    previous = marker.read_text().strip() if marker.exists() else ""
    if previous != build_id and (config / "lidarr.db").exists():
        target = backup(config, build_id)
        print(f"Spotarr: verified pre-upgrade backup at {target}", flush=True)
    temporary = marker.with_suffix(".tmp")
    with temporary.open("w") as stream:
        stream.write(build_id)
        stream.flush()
        os.fsync(stream.fileno())
    temporary.replace(marker)


def main():
    import fcntl

    config = Path(os.environ.get("SPOTARR_CONFIG", "/config"))
    config.mkdir(parents=True, exist_ok=True)
    lock = (config / ".spotarr.lock").open("a+")
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        raise RuntimeError("Another Spotarr container is using this config volume") from None
    os.set_inheritable(lock.fileno(), True)
    schema = json.loads(Path("/opt/spotarr/schema.json").read_text())
    with Path("/app/bin/Lidarr.Core.dll").open("rb") as stream:
        build_id = hashlib.file_digest(stream, "sha256").hexdigest()
    prepare(config, schema, build_id)
    if len(sys.argv) < 2:
        raise RuntimeError("Missing application command")
    os.execvp(sys.argv[1], sys.argv[1:])


if __name__ == "__main__":
    main()
