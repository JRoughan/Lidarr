using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Download.Clients.QBittorrent;
using NzbDrone.Core.History;
using NzbDrone.Core.MediaFiles.TrackImport.Specifications;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Spotarr;

namespace NzbDrone.Core.Test.Spotarr
{
    [TestFixture]
    public class TrackSelectionFixture
    {
        private static Track Song(int id, string title = "Wanted Song") => new Track
        {
            Id = id, Title = title, ForeignRecordingId = "recording-" + id, ForeignTrackId = "track-" + id
        };

        [Test]
        public void should_preserve_existing_whole_album_behavior()
        {
            TrackSelectionService.IsSelected(new Album(), Song(1)).Should().BeTrue();
            new Track().SpotarrMonitored.Should().BeTrue();
        }

        [Test]
        public void should_follow_recording_across_editions_and_recording_merges()
        {
            var album = new Album { SpotarrSelectedRecordings = new List<string> { "recording:recording-1" } };
            var track = Song(1);
            track.ForeignTrackId = "another-edition";
            TrackSelectionService.IsSelected(album, track).Should().BeTrue();
            track.OldForeignRecordingIds.Add(track.ForeignRecordingId);
            track.ForeignRecordingId = "merged-recording";
            TrackSelectionService.IsSelected(album, track).Should().BeTrue();
            TrackSelectionService.IsSelected(album, Song(2)).Should().BeFalse();
        }

        [Test]
        public void should_not_import_ignored_tracks_but_should_index_existing_files()
        {
            var track = new LocalTrack { Album = new Album { SpotarrSelectedRecordings = new List<string>() }, Tracks = new List<Track> { Song(1) } };
            var specification = new SelectedTrackSpecification();
            specification.IsSatisfiedBy(track, null).Accepted.Should().BeFalse();
            track.ExistingFile = true;
            specification.IsSatisfiedBy(track, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_not_treat_one_imported_song_as_a_complete_selection()
        {
            var album = new Album { Id = 1, SpotarrSelectedRecordings = new List<string> { "recording:recording-1", "recording:recording-2" } };
            album.AlbumReleases = new List<AlbumRelease> { new AlbumRelease { Monitored = true, Tracks = new List<Track> { Song(1), Song(2), Song(3) } } };
            var history = new List<EntityHistory> { new EntityHistory { AlbumId = 1, TrackId = 1, Date = DateTime.UtcNow, EventType = EntityHistoryEventType.TrackFileImported } };
            SelectedImportCompletion.IsComplete(new List<Album> { album }, history).Should().BeFalse();
            history.Add(new EntityHistory { AlbumId = 1, TrackId = 2, Date = DateTime.UtcNow, EventType = EntityHistoryEventType.TrackFileImported });
            SelectedImportCompletion.IsComplete(new List<Album> { album }, history).Should().BeTrue();
            history.Add(new EntityHistory { AlbumId = 1, Date = DateTime.UtcNow.AddMinutes(1), EventType = EntityHistoryEventType.Grabbed });
            SelectedImportCompletion.IsComplete(new List<Album> { album }, history).Should().BeFalse();
        }

        [TestCase("Album/01 - Wanted Song.flac", true)]
        [TestCase("Album/01 - Wanted Song (Live).flac", false)]
        [TestCase("Album/01 - Wanted Song Remix.flac", false)]
        [TestCase("Album/01 - Wanted Song.exe", false)]
        public void should_match_exact_song_versions_only(string name, bool expected)
        {
            var songs = new List<SelectedSong> { new SelectedSong { Key = "one", Title = "Wanted Song", Artist = "Artist" } };
            var files = new List<QBittorrentTorrentFile> { new QBittorrentTorrentFile { Name = name, Index = 4 } };
            SelectiveDownloadService.Match(songs, files).Any().Should().Be(expected);
        }

        [Test]
        public void should_request_review_for_duplicate_or_missing_matches()
        {
            var songs = new List<SelectedSong> { new SelectedSong { Key = "one", Title = "Wanted Song", Artist = "Artist" } };
            var files = new List<QBittorrentTorrentFile>
            {
                new QBittorrentTorrentFile { Name = "01 Wanted Song.flac", Index = 0 },
                new QBittorrentTorrentFile { Name = "02 Wanted Song.flac", Index = 1 }
            };
            SelectiveDownloadService.Match(songs, files).Should().BeEmpty();
            SelectiveDownloadService.Match(songs, new List<QBittorrentTorrentFile>()).Should().BeEmpty();
        }
    }
}
