using System;
using System.Collections.Generic;
using System.Linq;
using Dapper;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Music;
using NzbDrone.Core.Music.Events;

namespace NzbDrone.Core.Spotarr
{
    public interface ITrackSelectionService
    {
        void Select(int albumId, List<int> trackIds, bool wholeAlbum = false);
    }

    public class TrackSelectionService : ITrackSelectionService
    {
        private readonly IMainDatabase _database;
        private readonly IAlbumService _albums;
        private readonly ITrackService _tracks;
        private readonly IEventAggregator _events;

        public TrackSelectionService(IMainDatabase database, IAlbumService albums, ITrackService tracks, IEventAggregator events)
        {
            _database = database;
            _albums = albums;
            _tracks = tracks;
            _events = events;
        }

        public static string Key(Track track)
        {
            return string.IsNullOrWhiteSpace(track.ForeignRecordingId) ? "track:" + track.ForeignTrackId : "recording:" + track.ForeignRecordingId;
        }

        public static bool IsSelected(Album album, Track track)
        {
            return album?.SpotarrSelectedRecordings == null || album.SpotarrSelectedRecordings.Contains(Key(track)) ||
                track.OldForeignRecordingIds.Any(id => album.SpotarrSelectedRecordings.Contains("recording:" + id)) ||
                track.OldForeignTrackIds.Any(id => album.SpotarrSelectedRecordings.Contains("track:" + id));
        }

        public void Select(int albumId, List<int> trackIds, bool wholeAlbum = false)
        {
            var album = _albums.GetAlbum(albumId);
            var releases = album.AlbumReleases.Value.Select(r => r.Id).ToList();
            var tracks = _tracks.GetTracksByReleases(releases);
            if (trackIds.Except(tracks.Select(t => t.Id)).Any())
            {
                throw new ArgumentException("Every selected track must belong to this album");
            }

            album.SpotarrSelectedRecordings = wholeAlbum ? null : tracks.Where(t => trackIds.Contains(t.Id)).Select(Key).Distinct().ToList();
            album.Monitored = wholeAlbum || album.SpotarrSelectedRecordings.Count > 0;
            using (var connection = _database.OpenConnection())
            using (var transaction = connection.BeginTransaction())
            {
                connection.Execute("UPDATE \"Albums\" SET \"SpotarrSelectedRecordings\" = @value, \"Monitored\" = @monitored WHERE \"Id\" = @albumId",
                    new { value = album.SpotarrSelectedRecordings == null ? null : album.SpotarrSelectedRecordings.ToJson(), monitored = album.Monitored, albumId }, transaction);
                foreach (var track in tracks)
                {
                    connection.Execute("UPDATE \"Tracks\" SET \"SpotarrMonitored\" = @monitored WHERE \"Id\" = @id",
                        new { monitored = IsSelected(album, track), id = track.Id }, transaction);
                }

                transaction.Commit();
            }

            _events.PublishEvent(new AlbumEditedEvent(album, album));
        }
    }
}
