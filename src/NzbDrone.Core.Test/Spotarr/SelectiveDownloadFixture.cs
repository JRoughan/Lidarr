using System;
using System.Collections.Generic;
using Dapper;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Download.Clients.QBittorrent;
using NzbDrone.Core.Spotarr;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Spotarr
{
    public class SelectiveDownloadFixture : DbTest
    {
        private SelectiveDownloadService _service;
        private Mock<IQBittorrentProxy> _proxy;
        private QBittorrentSettings _settings;
        private SelectiveDownload _download;
        private List<QBittorrentTorrentFile> _files;

        [SetUp]
        public void Setup()
        {
            _service = new SelectiveDownloadService(Mocker.Resolve<IMainDatabase>());
            _proxy = new Mock<IQBittorrentProxy>();
            _settings = new QBittorrentSettings();
            _download = new SelectiveDownload
            {
                ClientId = 2, DownloadId = new string('a', 40), Title = "Artist - Album",
                Songs = new List<SelectedSong> { new SelectedSong { AlbumId = 1, Key = "recording:one", Title = "Wanted Song", Artist = "Artist" } }
            };
            _files = new List<QBittorrentTorrentFile>
            {
                new QBittorrentTorrentFile { Index = 0, Name = "Album/01 Wanted Song.flac" },
                new QBittorrentTorrentFile { Index = 1, Name = "Album/02 Ignored Song.flac" },
                new QBittorrentTorrentFile { Index = 2, Name = "Album/cover.jpg" }
            };
            _proxy.Setup(p => p.GetTorrentFiles(_download.DownloadId, _settings)).Returns(_files);
            _service.Save(_download);
        }

        [Test]
        public void should_stop_ignore_every_file_select_wanted_and_resume_in_order()
        {
            var operations = new List<string>();
            _proxy.Setup(p => p.SetTorrentStopped(It.IsAny<string>(), It.IsAny<bool>(), _settings))
                .Callback<string, bool, QBittorrentSettings>((_, stopped, _) => operations.Add(stopped ? "stop" : "start"));
            _proxy.Setup(p => p.SetFilePriority(It.IsAny<string>(), It.IsAny<List<int>>(), It.IsAny<int>(), _settings))
                .Callback<string, List<int>, int, QBittorrentSettings>((_, ids, priority, _) => operations.Add($"{priority}:{string.Join(',', ids)}"));
            _service.Process(_download, _proxy.Object, _settings);
            operations.Should().ContainInOrder("stop", "0:0,1,2", "1:0", "start");
            _service.Find(2, _download.DownloadId).State.Should().Be("selected");
        }

        [Test]
        public void should_replay_unfinished_selection_after_restart_without_starting_on_failure()
        {
            _proxy.Setup(p => p.SetFilePriority(It.IsAny<string>(), It.IsAny<List<int>>(), 1, _settings)).Throws(new InvalidOperationException("network interrupted"));
            Action action = () => _service.Process(_download, _proxy.Object, _settings);
            action.Should().Throw<InvalidOperationException>();
            _service.Find(2, _download.DownloadId).State.Should().Be("selecting");
            _proxy.Verify(p => p.SetTorrentStopped(It.IsAny<string>(), false, _settings), Times.Never);
            _proxy.Setup(p => p.SetFilePriority(It.IsAny<string>(), It.IsAny<List<int>>(), 1, _settings));
            new SelectiveDownloadService(Mocker.Resolve<IMainDatabase>()).Process(_download, _proxy.Object, _settings);
            _service.Find(2, _download.DownloadId).State.Should().Be("selected");
            _proxy.Verify(p => p.SetTorrentStopped(It.IsAny<string>(), false, _settings), Times.Once);
        }

        [Test]
        public void should_hold_ambiguous_torrent_for_review()
        {
            _files.Add(new QBittorrentTorrentFile { Index = 3, Name = "Bonus/Wanted Song.flac" });
            _service.Process(_download, _proxy.Object, _settings);
            _service.Find(2, _download.DownloadId).State.Should().Be("review");
            _proxy.Verify(p => p.SetTorrentStopped(It.IsAny<string>(), false, _settings), Times.Never);
        }

        [Test]
        public void should_allow_explicit_whole_release_fallback()
        {
            _service.Select(_download, new List<SelectedFile>(), true, _proxy.Object, _settings);
            _proxy.Verify(p => p.SetFilePriority(_download.DownloadId, It.Is<List<int>>(ids => ids.Count == 3), 1, _settings), Times.Once);
            _service.Find(2, _download.DownloadId).FullAlbum.Should().BeTrue();
        }

        [Test]
        public void should_preserve_data_on_repeat_schema_initialization_and_reject_downgrade()
        {
            SpotarrSchema.Ensure(Mocker.Resolve<IMainDatabase>());
            _service.Find(2, _download.DownloadId).Songs.Should().HaveCount(1);
            using var connection = Db.OpenConnection();
            connection.Execute("UPDATE \"SpotarrSchema\" SET \"Version\" = 99");
            Action action = () => SpotarrSchema.Ensure(Mocker.Resolve<IMainDatabase>());
            action.Should().Throw<InvalidOperationException>();
            _service.Find(2, _download.DownloadId).Songs.Should().HaveCount(1);
        }
    }
}
