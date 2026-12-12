import sqlite3
import xml.etree.ElementTree as ET
from pathlib import Path

config = Path('/config')
with sqlite3.connect(config / 'lidarr.db') as db:
    assert db.execute('SELECT COUNT(*) FROM Artists').fetchone()[0] == 0, 'Only seed an empty smoke database'
    db.execute('INSERT INTO ArtistMetadata(Id,ForeignArtistId,Name,Status,Images,Links,Genres,Ratings) VALUES(1,?,?,?,?,?,?,?)', ('00000000-0000-0000-0000-000000000001', 'Spotarr Test Artist', 0, '[]','[]','[]','{}'))
    db.execute('INSERT INTO Artists(Id,CleanName,Path,Monitored,SortName,QualityProfileId,Tags,Added,MetadataProfileId,ArtistMetadataId,MonitorNewItems) VALUES(1,?,?,?,?,?,?,?,?,?,?)', ('spotarrtestartist','/data/music/Spotarr Test Artist',1,'spotarrtestartist',1,'[]','2026-11-01',1,1,0))
    db.execute('INSERT INTO Albums(Id,ForeignAlbumId,Title,CleanTitle,Images,Monitored,ReleaseDate,Ratings,Genres,Added,AlbumType,SecondaryTypes,ArtistMetadataId,AnyReleaseOk,Links,OldForeignAlbumIds) VALUES(1,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)', ('00000000-0000-0000-0000-000000000002','Song Selection Demo','songselectiondemo','[]',1,'2026-01-01','{}','[]','2026-11-01','Album','[]',1,1,'[]','[]'))
    db.execute('INSERT INTO AlbumReleases(Id,ForeignReleaseId,AlbumId,Title,Status,Duration,Label,Country,ReleaseDate,Media,TrackCount,Monitored,OldForeignReleaseIds) VALUES(1,?,?,?,?,?,?,?,?,?,?,?,?)', ('00000000-0000-0000-0000-000000000003',1,'Song Selection Demo','Official',540000,'[]','[]','2026-01-01','[{"number":1,"name":"","format":"Digital Media"}]',3,1,'[]'))
    for i, title in enumerate(['First Song', 'Second Song', 'Third Song'],1):
        db.execute('INSERT INTO Tracks(Id,ForeignTrackId,Title,Explicit,TrackFileId,Ratings,Duration,MediumNumber,AbsoluteTrackNumber,TrackNumber,ForeignRecordingId,AlbumReleaseId,ArtistMetadataId) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?)',(i,f'track-{i}',title,0,0,'{}',180000,1,i,str(i),f'recording-{i}',1,1))
