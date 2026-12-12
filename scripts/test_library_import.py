import json
import sqlite3
import unittest

from import_lidarr_library import merge_library


SCHEMA = '''
CREATE TABLE VersionInfo(Version INTEGER);
INSERT INTO VersionInfo VALUES(81);
CREATE TABLE ArtistMetadata(Id INTEGER PRIMARY KEY, ForeignArtistId TEXT, Name TEXT);
CREATE TABLE Artists(Id INTEGER PRIMARY KEY, ArtistMetadataId INTEGER, Monitored INTEGER, MonitorNewItems INTEGER, AddOptions TEXT);
CREATE TABLE Albums(Id INTEGER PRIMARY KEY, ForeignAlbumId TEXT, ArtistMetadataId INTEGER, Monitored INTEGER, AddOptions TEXT);
CREATE TABLE AlbumReleases(Id INTEGER PRIMARY KEY, ForeignReleaseId TEXT, AlbumId INTEGER, Monitored INTEGER);
CREATE TABLE TrackFiles(Id INTEGER PRIMARY KEY, AlbumId INTEGER, Path TEXT);
CREATE TABLE Tracks(Id INTEGER PRIMARY KEY, ForeignTrackId TEXT, ForeignRecordingId TEXT, ArtistMetadataId INTEGER, AlbumReleaseId INTEGER, TrackFileId INTEGER);
'''


def seed(db, suffix, has_file):
    db.execute('INSERT INTO ArtistMetadata VALUES(1,?,?)', ('artist-' + suffix, suffix))
    db.execute('INSERT INTO Artists VALUES(1,1,1,0,NULL)')
    db.execute('INSERT INTO Albums(Id,ForeignAlbumId,ArtistMetadataId,Monitored) VALUES(1,?,1,1)', ('album-' + suffix,))
    db.execute('INSERT INTO AlbumReleases VALUES(1,?,1,1)', ('release-' + suffix,))
    if has_file:
        db.execute('INSERT INTO TrackFiles VALUES(1,1,?)', ('/music/' + suffix + '.flac',))
    db.execute('INSERT INTO Tracks(Id,ForeignTrackId,ForeignRecordingId,ArtistMetadataId,AlbumReleaseId,TrackFileId) VALUES(1,?,?,1,1,?)',
               ('track-' + suffix, 'recording-' + suffix, int(has_file)))
    db.commit()


class LibraryImportTests(unittest.TestCase):
    def setUp(self):
        self.source = sqlite3.connect(':memory:')
        self.target = sqlite3.connect(':memory:')
        for db in (self.source, self.target):
            db.executescript(SCHEMA)
            self.addCleanup(db.close)
        self.target.executescript('ALTER TABLE Albums ADD SpotarrSelectedRecordings TEXT; ALTER TABLE Tracks ADD SpotarrMonitored INTEGER DEFAULT 1;')
        seed(self.source, 'existing', True)
        seed(self.target, 'wanted', False)
        self.target.execute('UPDATE Albums SET SpotarrSelectedRecordings=?', (json.dumps(['recording:recording-wanted']),))
        self.target.commit()

    def test_merges_colliding_ids_without_changing_existing_selection_or_source(self):
        before = list(self.source.iterdump())
        result = merge_library(self.source, self.target, lambda path: True)
        self.assertEqual(result['linkedTracks'], 1)
        self.assertEqual(self.target.execute('SELECT SpotarrSelectedRecordings FROM Albums WHERE Id=1').fetchone()[0], '["recording:recording-wanted"]')
        imported = self.target.execute('SELECT t.Id,a.Id,r.Id,t.TrackFileId,t.SpotarrMonitored,a.Monitored,a.SpotarrSelectedRecordings,f.Path FROM Tracks t JOIN AlbumReleases r ON t.AlbumReleaseId=r.Id JOIN Albums a ON r.AlbumId=a.Id JOIN TrackFiles f ON t.TrackFileId=f.Id').fetchone()
        self.assertEqual(imported, (2, 2, 2, 1, 0, 0, '[]', '/music/existing.flac'))
        self.assertEqual(self.target.execute('SELECT MonitorNewItems FROM Artists WHERE Id=2').fetchone()[0], 1)
        self.assertEqual(list(self.source.iterdump()), before)
        self.assertEqual(sum(merge_library(self.source, self.target, lambda path: True)['added'].values()), 0)

    def test_links_files_to_matching_tracks_without_overwriting_monitoring(self):
        self.source.close()
        self.source = sqlite3.connect(':memory:')
        self.addCleanup(self.source.close)
        self.source.executescript(SCHEMA)
        seed(self.source, 'wanted', True)
        merge_library(self.source, self.target, lambda path: True)
        self.assertEqual(self.target.execute('SELECT TrackFileId,SpotarrMonitored FROM Tracks WHERE Id=1').fetchone(), (1, 1))
        self.assertEqual(self.target.execute('SELECT COUNT(*) FROM Albums').fetchone()[0], 1)

    def test_missing_files_are_not_shown_as_imported(self):
        merge_library(self.source, self.target, lambda path: False)
        self.assertEqual(self.target.execute('SELECT COUNT(*) FROM TrackFiles').fetchone()[0], 0)
        self.assertEqual(self.target.execute('SELECT TrackFileId FROM Tracks WHERE Id=2').fetchone()[0], 0)

    def test_schema_mismatch_is_rejected_without_changes(self):
        self.source.execute('UPDATE VersionInfo SET Version=999')
        self.source.commit()
        before = list(self.target.iterdump())
        with self.assertRaises(ValueError):
            merge_library(self.source, self.target, lambda path: True)
        self.assertEqual(list(self.target.iterdump()), before)


if __name__ == '__main__':
    unittest.main()
