"""Merge library records into an OFFLINE Spotarr database; never modify source or audio.

Call merge_library with read-only source and a staged destination connection, after
backing up and stopping Spotarr. Deployment-specific staging lives outside the app.
Settings, users, commands, history, plugins and existing monitoring are not copied.
"""
import json


TABLES = ('ArtistMetadata', 'Artists', 'Albums', 'AlbumReleases', 'TrackFiles', 'Tracks')


def merge_library(source, destination, file_exists):
    def rows(connection, table):
        cursor = connection.execute(f'SELECT * FROM "{table}"')
        columns = [c[0] for c in cursor.description]
        return [dict(zip(columns, row)) for row in cursor]

    def insert(table, row):
        row = {key: value for key, value in row.items() if key != 'Id'}
        columns = ','.join('"' + key + '"' for key in row)
        placeholders = ','.join('?' for _ in row)
        return destination.execute(f'INSERT INTO "{table}" ({columns}) VALUES ({placeholders})', list(row.values())).lastrowid

    source.execute('BEGIN')  # One consistent read snapshot while Lidarr stays online.
    try:
        source_version = source.execute('SELECT MAX(Version) FROM VersionInfo').fetchone()[0]
        if source_version != destination.execute('SELECT MAX(Version) FROM VersionInfo').fetchone()[0]:
            raise ValueError('Lidarr and Spotarr must use the same upstream database schema')
        for table in TABLES:
            src = {r[1] for r in source.execute(f'PRAGMA table_info("{table}")')}
            dst = {r[1] for r in destination.execute(f'PRAGMA table_info("{table}")')}
            if src - dst:
                raise ValueError(f'Unsupported source columns in {table}')

        maps = {table: {} for table in TABLES}
        added = {table: 0 for table in TABLES}
        existing_albums = {r['Id']: r for r in rows(destination, 'Albums')}
        selected = {i: json.loads(a['SpotarrSelectedRecordings']) if a['SpotarrSelectedRecordings'] is not None else None
                    for i, a in existing_albums.items()}
        album_for_release = {}
        imported_files = 0
        with destination:
            for table in TABLES:
                existing = rows(destination, table)
                def key(row):
                    if table == 'Artists':
                        return row['ArtistMetadataId']
                    if table == 'Tracks':
                        return (row['AlbumReleaseId'], row['ForeignTrackId'])
                    return row[{'ArtistMetadata': 'ForeignArtistId', 'Albums': 'ForeignAlbumId',
                                'AlbumReleases': 'ForeignReleaseId', 'TrackFiles': 'Path'}[table]]

                lookup = {key(row): row for row in existing}
                for row in rows(source, table):
                    source_id = row['Id']
                    if table in ('Artists', 'Albums', 'Tracks'):
                        row['ArtistMetadataId'] = maps['ArtistMetadata'][row['ArtistMetadataId']]
                    if table in ('AlbumReleases', 'TrackFiles'):
                        row['AlbumId'] = maps['Albums'][row['AlbumId']]
                    if table == 'Tracks':
                        row['AlbumReleaseId'] = maps['AlbumReleases'][row['AlbumReleaseId']]
                        row['TrackFileId'] = maps['TrackFiles'].get(row['TrackFileId'], 0)
                    if table == 'TrackFiles' and not file_exists(row['Path']):
                        continue

                    match = lookup.get(key(row))
                    if match:
                        target_id = match['Id']
                        if table == 'Tracks' and row['TrackFileId'] and not match['TrackFileId']:
                            destination.execute('UPDATE Tracks SET TrackFileId=? WHERE Id=?', (row['TrackFileId'], target_id))
                            imported_files += 1
                    else:
                        if table == 'Artists':
                            row.update(Monitored=1, MonitorNewItems=1, AddOptions='{"monitor":"none","searchForMissingAlbums":false}')
                        if table == 'Albums':
                            row.update(Monitored=0, SpotarrSelectedRecordings='[]', AddOptions='{"searchForNewAlbum":false}')
                        if table == 'AlbumReleases' and row['AlbumId'] in existing_albums:
                            row['Monitored'] = 0
                        if table == 'Tracks':
                            choices = selected.get(album_for_release[row['AlbumReleaseId']], [])
                            identities = ['recording:' + row['ForeignRecordingId'], 'track:' + row['ForeignTrackId']]
                            identities += ['recording:' + i for i in json.loads(row.get('OldForeignRecordingIds') or '[]')]
                            identities += ['track:' + i for i in json.loads(row.get('OldForeignTrackIds') or '[]')]
                            row['SpotarrMonitored'] = choices is None or any(i in choices for i in identities)
                            imported_files += bool(row['TrackFileId'])
                        target_id = insert(table, row)
                        added[table] += 1
                        lookup[key(row)] = {**row, 'Id': target_id}
                    maps[table][source_id] = target_id
                    if table == 'AlbumReleases':
                        album_for_release[target_id] = row['AlbumId']
            if destination.execute('PRAGMA integrity_check').fetchone()[0] != 'ok':
                raise ValueError('Merged database failed integrity check')
            for sql in (
                'SELECT COUNT(*) FROM Tracks t LEFT JOIN AlbumReleases r ON t.AlbumReleaseId=r.Id WHERE r.Id IS NULL',
                'SELECT COUNT(*) FROM Tracks t LEFT JOIN TrackFiles f ON t.TrackFileId=f.Id WHERE t.TrackFileId>0 AND f.Id IS NULL',
                'SELECT COUNT(*) FROM Albums a LEFT JOIN ArtistMetadata m ON a.ArtistMetadataId=m.Id WHERE m.Id IS NULL',
            ):
                if destination.execute(sql).fetchone()[0]:
                    raise ValueError('Merged database contains broken library references')
        return {'added': added, 'linkedTracks': imported_files}
    finally:
        source.rollback()
