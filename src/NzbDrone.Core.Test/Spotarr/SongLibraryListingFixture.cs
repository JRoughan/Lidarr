using System.Collections.Generic;
using System.Linq;
using Dapper;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Spotarr;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Spotarr
{
    public class SongLibraryListingFixture : DbTest
    {
        [Test]
        public void should_show_existing_files_without_monitoring_the_missing_catalogue()
        {
            var database = Mocker.Resolve<IMainDatabase>();
            using (var connection = database.OpenConnection())
            {
                connection.Execute("""
                    INSERT INTO ArtistMetadata(Id, ForeignArtistId, Name, Status, Images) VALUES(1, 'artist', 'Artist', 0, '[]');
                    INSERT INTO Artists(Id, ArtistMetadataId, Monitored, CleanName, Path, MetadataProfileId, MonitorNewItems) VALUES(1, 1, FALSE, 'artist', '/music/Artist', 1, 1);
                    INSERT INTO Albums(Id, ArtistMetadataId, Title, Monitored, SpotarrSelectedRecordings, ForeignAlbumId, CleanTitle, Images, AlbumType, AnyReleaseOk, OldForeignAlbumIds)
                        VALUES(1, 1, 'Album', FALSE, '[]', 'album', 'album', '[]', 'Album', TRUE, '[]');
                    INSERT INTO AlbumReleases(Id, AlbumId, Monitored, ForeignReleaseId, Title, Status, Duration, OldForeignReleaseIds) VALUES(1, 1, FALSE, 'release', 'Album', 'Official', 300, '[]');
                    INSERT INTO TrackFiles(Id, AlbumId, Path, Quality, Size, DateAdded, Modified) VALUES(7, 1, '/music/song.flac', '{}', 1, '2026-01-01', '2026-01-01');
                    INSERT INTO Tracks(Id, ArtistMetadataId, AlbumReleaseId, Title, TrackFileId, SpotarrMonitored, ForeignTrackId, Explicit, Duration, MediumNumber, AbsoluteTrackNumber, ForeignRecordingId)
                        VALUES(1, 1, 1, 'Existing file', 7, FALSE, 'track1', FALSE, 100, 1, 1, 'recording1'),
                              (2, 1, 1, 'Missing file', 0, FALSE, 'track2', FALSE, 100, 1, 2, 'recording2'),
                              (3, 1, 1, 'Stale file reference', 99, FALSE, 'track3', FALSE, 100, 1, 3, 'recording3');
                    """);
            }

            var service = Mocker.Resolve<SongLibraryService>();
            var songs = service.All();
            songs.Select(s => s.Title).Should().Equal("Existing file");
            songs[0].HasFile.Should().BeTrue();
            songs[0].TrackFileId.Should().Be(7);
            songs[0].Path.Should().Be("/music/song.flac");
            songs[0].Monitored.Should().BeFalse();
            using (var connection = database.OpenConnection())
            {
                connection.Execute("UPDATE Albums SET Monitored=TRUE; UPDATE AlbumReleases SET Monitored=TRUE; UPDATE Tracks SET SpotarrMonitored=TRUE WHERE Id=2;");
            }

            service.All().Select(s => s.Title).Should().BeEquivalentTo(new List<string> { "Existing file", "Missing file" });
        }
    }
}
