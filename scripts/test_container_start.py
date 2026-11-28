import sqlite3
import tempfile
import unittest
import zipfile
from contextlib import closing
from pathlib import Path

from container_start import database_versions, prepare


class UpgradeTests(unittest.TestCase):
    def test_upgrade_backup_includes_wal_and_survives_repeated_start(self):
        with tempfile.TemporaryDirectory() as directory:
            config = Path(directory)
            with closing(sqlite3.connect(config / "lidarr.db")) as connection:
                connection.executescript('PRAGMA journal_mode=WAL; CREATE TABLE VersionInfo(Version INTEGER); INSERT INTO VersionInfo VALUES(81); CREATE TABLE Songs(Title TEXT); INSERT INTO Songs VALUES("Keep me");')
                (config / "config.xml").write_text("<Config />")
                prepare(config, {"upstream": 81, "spotarr": 1}, "build-two")
                archives = list((config / "Backups" / "spotarr").glob("*.zip"))
                self.assertEqual(len(archives), 1)
                restored = config / "restored"
                with zipfile.ZipFile(archives[0]) as archive:
                    archive.extract("lidarr.db", restored)
                    self.assertEqual(archive.read("config.xml"), b"<Config />")
                with closing(sqlite3.connect(restored / "lidarr.db")) as saved:
                    self.assertEqual(saved.execute("SELECT Title FROM Songs").fetchone()[0], "Keep me")
                prepare(config, {"upstream": 81, "spotarr": 1}, "build-two")
                self.assertEqual(len(list((config / "Backups" / "spotarr").glob("*.zip"))), 1)

    def test_downgrade_refuses_to_touch_newer_database(self):
        with tempfile.TemporaryDirectory() as directory:
            config = Path(directory)
            with closing(sqlite3.connect(config / "lidarr.db")) as connection:
                connection.executescript("CREATE TABLE VersionInfo(Version INTEGER); INSERT INTO VersionInfo VALUES(99);")
            with self.assertRaisesRegex(RuntimeError, "newer image"):
                prepare(config, {"upstream": 81, "spotarr": 1}, "old-build")
            self.assertEqual(database_versions(config / "lidarr.db"), (99, 0))
            self.assertFalse((config / ".spotarr-build").exists())

    def test_new_install_does_not_create_empty_database_or_backup(self):
        with tempfile.TemporaryDirectory() as directory:
            config = Path(directory)
            prepare(config, {"upstream": 81, "spotarr": 1}, "first")
            self.assertFalse((config / "lidarr.db").exists())
            self.assertFalse((config / "Backups").exists())


if __name__ == "__main__":
    unittest.main()
