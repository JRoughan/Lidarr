using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.Music;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.RootFolders;
using NzbDrone.Core.Spotarr;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Spotarr
{
    public class SongLibraryFixture : CoreTest<SongLibraryService>
    {
        private const string Recording = "11111111-1111-1111-1111-111111111111";
        private const string OtherRecording = "22222222-2222-2222-2222-222222222222";
        private Album _album;
        private AlbumRelease _release;
        private List<Track> _tracks;
        private AddSongRequest _request;

        [SetUp]
        public void Setup()
        {
            _tracks = new List<Track>
            {
                new Track { Id = 11, ForeignRecordingId = Recording, Title = "Wanted" },
                new Track { Id = 12, ForeignRecordingId = OtherRecording, Title = "Other" }
            };
            _release = new AlbumRelease { Id = 7, AlbumId = 42, Monitored = true, Tracks = _tracks, TrackCount = 2 };
            _album = new Album
            {
                Title = "Album", AlbumType = "Album", ForeignAlbumId = Guid.NewGuid().ToString(),
                Artist = new Artist { Name = "Artist" }, AlbumReleases = new List<AlbumRelease> { _release }
            };
            _request = new AddSongRequest { RecordingId = Recording, RootFolderId = 1, QualityProfileId = 2 };
            Mocker.GetMock<IRootFolderService>().Setup(s => s.All()).Returns(new List<RootFolder>
            {
                new RootFolder { Id = 1, Path = "/music", DefaultMetadataProfileId = 3, DefaultQualityProfileId = 2 }
            });
            Mocker.GetMock<IQualityProfileService>().Setup(s => s.All()).Returns(new List<QualityProfile> { new QualityProfile { Id = 2 } });
            Mocker.GetMock<IReleaseService>().Setup(s => s.GetReleasesByRecordingIds(It.IsAny<List<string>>())).Returns(new List<AlbumRelease>());
            Mocker.GetMock<IAlbumService>().Setup(s => s.GetAllAlbums()).Returns(new List<Album>());
            Mocker.GetMock<IAlbumService>().Setup(s => s.GetAlbum(42)).Returns(() => _album);
            Mocker.GetMock<ISearchForNewAlbum>().Setup(s => s.SearchForNewAlbumByRecordingIds(It.IsAny<List<string>>())).Returns(new List<Album> { _album });
            Mocker.GetMock<IAddAlbumService>().Setup(s => s.AddAlbum(It.IsAny<Album>(), false)).Returns<Album, bool>((album, _) =>
            {
                album.Id = 42;
                album.Artist.Value.Id = 9;
                return album;
            });
            Mocker.GetMock<ITrackService>().Setup(s => s.GetTracksByReleases(It.IsAny<List<int>>())).Returns(_tracks);
        }

        [Test]
        public void should_add_from_an_album_when_search_was_limited_to_albums()
        {
            _request.AlbumReleasesOnly = true;
            var single = new Album
            {
                Title = "Single", AlbumType = "Single", ReleaseDate = DateTime.MinValue,
                AlbumReleases = _album.AlbumReleases
            };
            var live = new Album
            {
                Title = "Live", AlbumType = "Album", ReleaseDate = DateTime.MinValue,
                SecondaryTypes = new List<SecondaryAlbumType> { SecondaryAlbumType.Live },
                AlbumReleases = _album.AlbumReleases
            };
            Mocker.GetMock<ISearchForNewAlbum>().Setup(s => s.SearchForNewAlbumByRecordingIds(It.IsAny<List<string>>()))
                .Returns(new List<Album> { single, live, _album });
            Subject.Add(_request).AlbumTitle.Should().Be("Album");
            Mocker.GetMock<IAddAlbumService>().Verify(s => s.AddAlbum(_album, false), Times.Once);
        }

        [TestCase("Single", null)]
        [TestCase("Album", "Live")]
        [TestCase("Album", "Remix")]
        public void should_not_silently_fall_back_to_an_excluded_release(string type, string secondary)
        {
            _request.AlbumReleasesOnly = true;
            _album.AlbumType = type;
            if (secondary != null)
            {
                _album.SecondaryTypes.Add(new SecondaryAlbumType { Name = secondary });
            }

            Action add = () => Subject.Add(_request);
            add.Should().Throw<ArgumentException>().WithMessage("*Album releases only*");
            Mocker.GetMock<IAddAlbumService>().Verify(s => s.AddAlbum(It.IsAny<Album>(), It.IsAny<bool>()), Times.Never);
        }

        [Test]
        public void should_add_only_one_song_without_monitoring_artist_catalogue()
        {
            Mocker.GetMock<IAddAlbumService>().Setup(s => s.AddAlbum(It.IsAny<Album>(), false)).Returns<Album, bool>((album, _) =>
            {
                album.Monitored.Should().BeFalse();
                album.SpotarrSelectedRecordings.Should().Equal("recording:" + Recording);
                album.AddOptions.SearchForNewAlbum.Should().BeFalse();
                var artist = album.Artist.Value;
                artist.MonitorNewItems.Should().Be(NewItemMonitorTypes.None);
                artist.AddOptions.Monitor.Should().Be(MonitorTypes.None);
                artist.AddOptions.SearchForMissingAlbums.Should().BeFalse();
                artist.RootFolderPath.Should().Be("/music");
                artist.Id = 9;
                album.Id = 42;
                return album;
            });
            var result = Subject.Add(_request);
            result.RecordingId.Should().Be(Recording);
            result.ArtistMonitored.Should().BeTrue();
            Mocker.GetMock<ITrackSelectionService>().Verify(s => s.Select(42, It.Is<List<int>>(ids => ids.SequenceEqual(new[] { 11 })), false));
            Mocker.GetMock<IManageCommandQueue>().Verify(s => s.Push(It.IsAny<AlbumSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Never);
        }

        private void ExistingAlbum()
        {
            _album.Id = 42;
            _album.Artist.Value.Id = 9;
            _album.Monitored = true;
            Mocker.GetMock<IReleaseService>().Setup(s => s.GetReleasesByRecordingIds(It.IsAny<List<string>>())).Returns(new List<AlbumRelease> { _release });
        }

        [Test]
        public void should_preserve_previous_selections_and_not_add_duplicates()
        {
            ExistingAlbum();
            _album.SpotarrSelectedRecordings = new List<string> { "recording:" + OtherRecording };
            Subject.Add(_request);
            Subject.Add(_request);
            Mocker.GetMock<ITrackSelectionService>().Verify(s => s.Select(42, It.Is<List<int>>(ids => ids.Count == 2 && ids.Contains(11) && ids.Contains(12)), false), Times.Exactly(2));
            Mocker.GetMock<IAddAlbumService>().Verify(s => s.AddAlbum(It.IsAny<Album>(), It.IsAny<bool>()), Times.Never);
            Mocker.GetMock<IArtistService>().Verify(s => s.UpdateArtist(It.IsAny<Artist>(), It.IsAny<bool>()), Times.Never);
        }

        [Test]
        public void should_leave_existing_whole_album_monitoring_intact()
        {
            ExistingAlbum();
            Subject.Add(_request);
            Mocker.GetMock<ITrackSelectionService>().Verify(s => s.Select(42, It.IsAny<List<int>>(), true));
        }

        [Test]
        public void should_only_queue_download_search_after_selection_is_saved()
        {
            ExistingAlbum();
            _request.SearchForSong = true;
            var order = new List<string>();
            Mocker.GetMock<ITrackSelectionService>().Setup(s => s.Select(42, It.IsAny<List<int>>(), true)).Callback(() => order.Add("selected"));
            Mocker.GetMock<IManageCommandQueue>().Setup(s => s.Push(It.IsAny<AlbumSearchCommand>(), CommandPriority.Normal, CommandTrigger.Unspecified)).Callback(() => order.Add("search"));
            Subject.Add(_request);
            order.Should().Equal("selected", "search");
        }

        [Test]
        public void should_choose_an_edition_containing_all_wanted_recordings()
        {
            _album.SpotarrSelectedRecordings = new List<string> { "recording:" + OtherRecording };
            var incomplete = new AlbumRelease { Id = 8, Monitored = true, Tracks = new List<Track> { _tracks[0] }, TrackCount = 1 };
            _release.Monitored = false;
            _album.AlbumReleases = new List<AlbumRelease> { incomplete, _release };
            SongLibraryService.ChooseRelease(_album, Recording).Should().BeSameAs(_release);
            _album.AlbumReleases = new List<AlbumRelease> { incomplete };
            SongLibraryService.ChooseRelease(_album, Recording).Should().BeNull();
        }

        [Test]
        public void should_reject_missing_configuration_before_adding_metadata()
        {
            _request.RootFolderId = 99;
            Action add = () => Subject.Add(_request);
            add.Should().Throw<ArgumentException>();
            Mocker.GetMock<ISearchForNewAlbum>().Verify(s => s.SearchForNewAlbumByRecordingIds(It.IsAny<List<string>>()), Times.Never);
            Mocker.GetMock<IAddAlbumService>().Verify(s => s.AddAlbum(It.IsAny<Album>(), It.IsAny<bool>()), Times.Never);
        }

        [Test]
        public void should_not_start_a_download_when_metadata_refresh_fails()
        {
            _request.SearchForSong = true;
            Mocker.GetMock<IRefreshAlbumService>().Setup(s => s.RefreshAlbumInfo(It.IsAny<Album>(), null, false)).Throws(new InvalidOperationException("offline"));
            Action add = () => Subject.Add(_request);
            add.Should().Throw<InvalidOperationException>();
            _album.Monitored.Should().BeFalse();
            _album.SpotarrSelectedRecordings.Should().Contain("recording:" + Recording);
            Mocker.GetMock<IManageCommandQueue>().Verify(s => s.Push(It.IsAny<AlbumSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Never);
        }

        [Test]
        public void should_resume_an_interrupted_metadata_add_without_another_album()
        {
            _album.Id = 42;
            _album.SpotarrSelectedRecordings = new List<string> { "recording:" + Recording };
            _album.AlbumReleases = new List<AlbumRelease>();
            Mocker.GetMock<IAlbumService>().Setup(s => s.GetAllAlbums()).Returns(new List<Album> { _album });
            Mocker.GetMock<IRefreshAlbumService>().Setup(s => s.RefreshAlbumInfo(_album, null, false))
                .Callback(() => _album.AlbumReleases = new List<AlbumRelease> { _release }).Returns(true);
            Subject.Add(_request).TrackId.Should().Be(11);
            Mocker.GetMock<IAddAlbumService>().Verify(s => s.AddAlbum(It.IsAny<Album>(), It.IsAny<bool>()), Times.Never);
            Mocker.GetMock<ITrackSelectionService>().Verify(s => s.Select(42, It.Is<List<int>>(ids => ids.SequenceEqual(new[] { 11 })), false));
        }

        [Test]
        public void should_ignore_before_deleting_only_the_confirmed_song_file()
        {
            ExistingAlbum();
            _release.Album = _album;
            _tracks[0].AlbumRelease = _release;
            _tracks[0].TrackFileId = 123;
            var file = new TrackFile { Id = 123, Artist = _album.Artist, Path = "/music/Artist/song.flac" };
            Mocker.GetMock<ITrackService>().Setup(s => s.GetTrack(11)).Returns(_tracks[0]);
            Mocker.GetMock<ITrackService>().Setup(s => s.GetTracksByFileId(123)).Returns(new List<Track> { _tracks[0] });
            Mocker.GetMock<IMediaFileService>().Setup(s => s.Get(123)).Returns(file);
            var order = new List<string>();
            Mocker.GetMock<ITrackSelectionService>().Setup(s => s.Select(42, It.Is<List<int>>(ids => ids.SequenceEqual(new[] { 12 })), false))
                .Callback(() => order.Add("ignore"));
            Mocker.GetMock<IDeleteMediaFiles>().Setup(s => s.DeleteTrackFile(_album.Artist.Value, file))
                .Callback(() => order.Add("delete"));
            Subject.DeleteFile(11, 123);
            order.Should().Equal("ignore", "delete");
            Mocker.GetMock<IAlbumService>().Verify(s => s.DeleteAlbum(It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>()), Times.Never);
        }

        [TestCase(0, false)]
        [TestCase(124, false)]
        [TestCase(123, true)]
        public void should_reject_stale_file_choices_and_files_containing_other_tracks(int expectedFile, bool shared)
        {
            _tracks[0].TrackFileId = 123;
            Mocker.GetMock<ITrackService>().Setup(s => s.GetTrack(11)).Returns(_tracks[0]);
            Mocker.GetMock<ITrackService>().Setup(s => s.GetTracksByFileId(123)).Returns(shared ? _tracks : new List<Track> { _tracks[0] });
            Action delete = () => Subject.DeleteFile(11, expectedFile);
            delete.Should().Throw<ArgumentException>();
            Mocker.GetMock<ITrackSelectionService>().Verify(s => s.Select(It.IsAny<int>(), It.IsAny<List<int>>(), It.IsAny<bool>()), Times.Never);
            Mocker.GetMock<IDeleteMediaFiles>().Verify(s => s.DeleteTrackFile(It.IsAny<Artist>(), It.IsAny<TrackFile>()), Times.Never);
        }

        [Test]
        public void should_ignore_a_song_without_deleting_files_or_other_choices()
        {
            ExistingAlbum();
            _release.Album = _album;
            _tracks[0].AlbumRelease = _release;
            _tracks[0].TrackFileId = 123;
            Mocker.GetMock<ITrackService>().Setup(s => s.GetTrack(11)).Returns(_tracks[0]);
            Subject.Ignore(11);
            Mocker.GetMock<ITrackSelectionService>().Verify(s => s.Select(42, It.Is<List<int>>(ids => ids.SequenceEqual(new[] { 12 })), false));
            _tracks[0].TrackFileId.Should().Be(123);
            Mocker.GetMock<IAlbumService>().Verify(s => s.DeleteAlbum(It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>()), Times.Never);
        }
    }
}
