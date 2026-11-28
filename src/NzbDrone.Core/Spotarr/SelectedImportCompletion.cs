using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.History;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.Music;

namespace NzbDrone.Core.Spotarr
{
    public static class SelectedImportCompletion
    {
        public static bool IsComplete(List<Album> albums, List<EntityHistory> history, List<ImportResult> results = null)
        {
            foreach (var album in albums)
            {
                var tracks = album.AlbumReleases.Value.SelectMany(r => r.Tracks.Value).ToList();
                var lastGrab = history.Where(h => h.AlbumId == album.Id && h.EventType == EntityHistoryEventType.Grabbed)
                    .Select(h => h.Date).DefaultIfEmpty().Max();
                var importedIds = history.Where(h => h.AlbumId == album.Id && h.Date >= lastGrab && h.EventType == EntityHistoryEventType.TrackFileImported)
                    .Select(h => h.TrackId).ToHashSet();
                var imported = tracks.Where(t => importedIds.Contains(t.Id)).ToList();
                imported.AddRange((results ?? new List<ImportResult>())
                    .Where(r => r.Result == ImportResultType.Imported && r.ImportDecision.Item.Album?.Id == album.Id)
                    .SelectMany(r => r.ImportDecision.Item.Tracks));
                var keys = imported.SelectMany(t => new[] { TrackSelectionService.Key(t) }
                    .Concat(t.OldForeignRecordingIds.Select(id => "recording:" + id))
                    .Concat(t.OldForeignTrackIds.Select(id => "track:" + id))).ToHashSet();
                var wanted = album.SpotarrSelectedRecordings ?? album.AlbumReleases.Value.Where(r => r.Monitored)
                    .SelectMany(r => r.Tracks.Value).Select(TrackSelectionService.Key).Distinct().ToList();
                if (wanted.Count == 0 || wanted.Any(key => !keys.Contains(key)))
                {
                    return false;
                }
            }

            return albums.Count > 0;
        }
    }
}
