using System;
using System.Collections.Generic;
using System.Linq;
using Dapper;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.Music;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.RootFolders;

namespace NzbDrone.Core.Spotarr
{
    public class AddSongRequest
    {
        public string RecordingId { get; set; }
        public int RootFolderId { get; set; }
        public int QualityProfileId { get; set; }
        public bool SearchForSong { get; set; }
        public bool AlbumReleasesOnly { get; set; }
    }

    public class LibrarySong
    {
        public int TrackId { get; set; }
        public int AlbumId { get; set; }
        public string AlbumForeignId { get; set; }
        public string RecordingId { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string AlbumTitle { get; set; }
        public bool HasFile { get; set; }
        public int TrackFileId { get; set; }
        public string Path { get; set; }
        public bool Monitored { get; set; }
        public bool ArtistMonitored { get; set; }
    }

    public interface ISongLibraryService
    {
        List<LibrarySong> All();
        LibrarySong Add(AddSongRequest request);
        void Ignore(int trackId);
        void DeleteFile(int trackId, int trackFileId);
    }

    public class SongLibraryService : ISongLibraryService
    {
        private readonly IMainDatabase _database;
        private readonly ISearchForNewAlbum _lookup;
        private readonly IAlbumService _albums;
        private readonly IAddAlbumService _addAlbums;
        private readonly IRefreshAlbumService _refresh;
        private readonly IReleaseService _releases;
        private readonly ITrackService _tracks;
        private readonly IArtistService _artists;
        private readonly ITrackSelectionService _selection;
        private readonly IRootFolderService _roots;
        private readonly IQualityProfileService _profiles;
        private readonly IManageCommandQueue _commands;
        private readonly IMediaFileService _files;
        private readonly IDeleteMediaFiles _deleteFiles;
        private readonly object _gate = new();

        public SongLibraryService(IMainDatabase database, ISearchForNewAlbum lookup, IAlbumService albums,
            IAddAlbumService addAlbums, IRefreshAlbumService refresh, IReleaseService releases, ITrackService tracks,
            IArtistService artists, ITrackSelectionService selection, IRootFolderService roots,
            IQualityProfileService profiles, IManageCommandQueue commands, IMediaFileService files, IDeleteMediaFiles deleteFiles)
        {
            _database = database;
            _lookup = lookup;
            _albums = albums;
            _addAlbums = addAlbums;
            _refresh = refresh;
            _releases = releases;
            _tracks = tracks;
            _artists = artists;
            _selection = selection;
            _roots = roots;
            _profiles = profiles;
            _commands = commands;
            _files = files;
            _deleteFiles = deleteFiles;
        }

        public List<LibrarySong> All()
        {
            using var connection = _database.OpenConnection();
            return connection.Query<LibrarySong>(@"
                SELECT t.""Id"" AS ""TrackId"", a.""Id"" AS ""AlbumId"", a.""ForeignAlbumId"" AS ""AlbumForeignId"",
                    t.""ForeignRecordingId"" AS ""RecordingId"", t.""Title"", m.""Name"" AS ""Artist"",
                    a.""Title"" AS ""AlbumTitle"", (f.""Id"" IS NOT NULL) AS ""HasFile"",
                    COALESCE(f.""Id"", 0) AS ""TrackFileId"", f.""Path"",
                    (t.""SpotarrMonitored""=TRUE AND a.""Monitored""=TRUE AND r.""Monitored""=TRUE) AS ""Monitored"",
                    ar.""Monitored"" AS ""ArtistMonitored""
                FROM ""Tracks"" t JOIN ""AlbumReleases"" r ON t.""AlbumReleaseId""=r.""Id""
                JOIN ""Albums"" a ON r.""AlbumId""=a.""Id""
                JOIN ""ArtistMetadata"" m ON t.""ArtistMetadataId""=m.""Id""
                JOIN ""Artists"" ar ON a.""ArtistMetadataId""=ar.""ArtistMetadataId""
                LEFT JOIN ""TrackFiles"" f ON t.""TrackFileId""=f.""Id""
                WHERE f.""Id"" IS NOT NULL OR (t.""SpotarrMonitored""=TRUE AND a.""Monitored""=TRUE AND r.""Monitored""=TRUE)
                ORDER BY a.""Added"" DESC, t.""Title"", t.""Id""").ToList();
        }

        public static bool Matches(Track track, string recordingId) => track.ForeignRecordingId == recordingId || track.OldForeignRecordingIds.Contains(recordingId);

        private static bool IsAlbumRelease(Album album) => string.Equals(album.AlbumType, "Album", StringComparison.OrdinalIgnoreCase) &&
            !album.SecondaryTypes.Any(t => string.Equals(t.Name, "Live", StringComparison.OrdinalIgnoreCase) || string.Equals(t.Name, "Remix", StringComparison.OrdinalIgnoreCase));

        // Retain previous choices and only choose an edition containing all of them.
        public static AlbumRelease ChooseRelease(Album album, string recordingId)
        {
            return album.AlbumReleases.Value.Where(r => r.Tracks.Value.Any(t => Matches(t, recordingId)))
                .Where(r => album.SpotarrSelectedRecordings == null || album.SpotarrSelectedRecordings.All(key =>
                    r.Tracks.Value.Any(t => TrackSelectionService.Key(t) == key || t.OldForeignRecordingIds.Any(id => "recording:" + id == key) || t.OldForeignTrackIds.Any(id => "track:" + id == key))))
                .OrderByDescending(r => r.Monitored).ThenByDescending(r => r.TrackCount).FirstOrDefault();
        }

        public LibrarySong Add(AddSongRequest request)
        {
            if (!Guid.TryParse(request.RecordingId, out var recordingGuid))
            {
                throw new ArgumentException("Choose a valid song recording from the search results");
            }

            var recordingId = recordingGuid.ToString();
            lock (_gate)
            {
                var root = _roots.All().SingleOrDefault(r => r.Id == request.RootFolderId)
                    ?? throw new ArgumentException("Choose a library folder in Settings → Media Management first");
                if (!_profiles.All().Any(p => p.Id == request.QualityProfileId))
                {
                    throw new ArgumentException("Choose a valid quality profile");
                }

                var existingReleases = _releases.GetReleasesByRecordingIds(new List<string> { recordingId });
                var candidates = existingReleases.Select(r => _albums.GetAlbum(r.AlbumId)).DistinctBy(a => a.Id).ToList();
                var album = candidates.FirstOrDefault(a => (!request.AlbumReleasesOnly || IsAlbumRelease(a)) && ChooseRelease(a, recordingId) != null);
                if (album == null)
                {
                    // Recover an interrupted first add without creating another album or widening monitoring.
                    var pending = _albums.GetAllAlbums().FirstOrDefault(a => !a.Monitored &&
                        (!request.AlbumReleasesOnly || IsAlbumRelease(a)) &&
                        a.SpotarrSelectedRecordings?.Contains("recording:" + recordingId) == true &&
                        !a.AlbumReleases.Value.Any(r => r.Tracks.Value.Any(t => Matches(t, recordingId))));
                    if (pending != null)
                    {
                        _refresh.RefreshAlbumInfo(pending, null, false);
                        album = _albums.GetAlbum(pending.Id);
                    }
                }

                if (album == null)
                {
                    album = _lookup.SearchForNewAlbumByRecordingIds(new List<string> { recordingId })
                        .Where(a => !request.AlbumReleasesOnly || IsAlbumRelease(a))
                        .Where(a => ChooseRelease(a, recordingId) != null)
                        .OrderByDescending(a => a.Id > 0)
                        .ThenBy(a => a.SecondaryTypes.Any(t => t.Name == "Compilation"))
                        .ThenBy(a => a.ReleaseDate ?? DateTime.MaxValue)
                        .FirstOrDefault();
                }

                if (album == null)
                {
                    throw new ArgumentException(request.AlbumReleasesOnly
                        ? "No matching album release is available in Lidarr's metadata. Try another recording or turn off Album releases only."
                        : "This recording is not available in Lidarr's album metadata yet, or no edition contains your existing song choices. Try another recording version.");
                }

                var isNew = album.Id == 0;
                if (isNew)
                {
                    var artist = album.Artist.Value;
                    var newArtist = artist.Id == 0;
                    if (newArtist)
                    {
                        artist.RootFolderPath = root.Path;
                        artist.QualityProfileId = request.QualityProfileId;
                        artist.MetadataProfileId = root.DefaultMetadataProfileId;
                        artist.Tags = new HashSet<int>(root.DefaultTags);
                        artist.MonitorNewItems = NewItemMonitorTypes.None;
                        artist.AddOptions = new AddArtistOptions { Monitor = MonitorTypes.None, SearchForMissingAlbums = false };
                    }

                    // Never expose a whole monitored album while its tracks are being populated.
                    album.Monitored = false;
                    album.SpotarrSelectedRecordings = new List<string> { "recording:" + recordingId };
                    album.AddOptions = new AddAlbumOptions { AddType = AlbumAddType.Manual, SearchForNewAlbum = false };
                    album = _addAlbums.AddAlbum(album, false);
                    if (newArtist)
                    {
                        var addedArtist = album.Artist.Value;
                        addedArtist.Monitored = true;
                        _artists.UpdateArtist(addedArtist);
                    }

                    _refresh.RefreshAlbumInfo(album, null, false);
                    album = _albums.GetAlbum(album.Id);
                }

                var release = ChooseRelease(album, recordingId)
                    ?? throw new ArgumentException("The selected recording is no longer in the available album editions. Retry after refreshing metadata.");
                // Existing whole-album monitoring is left intact.
                var wholeAlbum = !isNew && album.Monitored && album.SpotarrSelectedRecordings == null;
                var allTracks = _tracks.GetTracksByReleases(album.AlbumReleases.Value.Select(r => r.Id).ToList());
                var selected = allTracks.Where(t => Matches(t, recordingId) ||
                    (album.SpotarrSelectedRecordings != null && TrackSelectionService.IsSelected(album, t))).Select(t => t.Id).ToList();
                _releases.SetMonitored(release);
                _selection.Select(album.Id, selected, wholeAlbum);
                if (request.SearchForSong)
                {
                    _commands.Push(new AlbumSearchCommand(new List<int> { album.Id }));
                }

                var track = release.Tracks.Value.First(t => Matches(t, recordingId));
                return new LibrarySong
                {
                    TrackId = track.Id, AlbumId = album.Id, AlbumForeignId = album.ForeignAlbumId,
                    RecordingId = track.ForeignRecordingId, Title = track.Title, Artist = album.Artist.Value.Name,
                    AlbumTitle = album.Title, HasFile = track.HasFile, ArtistMonitored = album.Artist.Value.Monitored
                };
            }
        }

        public void Ignore(int trackId)
        {
            lock (_gate)
            {
                var track = _tracks.GetTrack(trackId);
                var album = _albums.GetAlbum(track.AlbumId);
                var tracks = _tracks.GetTracksByReleases(album.AlbumReleases.Value.Select(r => r.Id).ToList());
                _selection.Select(album.Id, tracks.Where(t => TrackSelectionService.IsSelected(album, t) &&
                    TrackSelectionService.Key(t) != TrackSelectionService.Key(track)).Select(t => t.Id).ToList());
            }
        }

        public void DeleteFile(int trackId, int trackFileId)
        {
            lock (_gate)
            {
                var track = _tracks.GetTrack(trackId);
                if (trackFileId <= 0 || track.TrackFileId != trackFileId)
                {
                    throw new ArgumentException("The song file has changed. Refresh your songs and try again.");
                }

                if (_tracks.GetTracksByFileId(trackFileId).Any(t => t.Id != trackId))
                {
                    throw new ArgumentException("This file contains more than one track. It cannot be deleted as an individual song.");
                }

                var file = _files.Get(trackFileId);
                // Save the ignore choice before deleting so RSS cannot immediately replace the file.
                // Use Lidarr's deletion service to respect the recycle bin and publish normal file events.
                Ignore(trackId);
                _deleteFiles.DeleteTrackFile(file.Artist.Value, file);
            }
        }
    }
}
