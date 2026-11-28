using System.Linq;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Download;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Spotarr;

namespace NzbDrone.Core.MediaFiles.TrackImport.Specifications
{
    public class SelectedTrackSpecification : IImportDecisionEngineSpecification<LocalTrack>
    {
        public const string IgnoredReason = "Track is ignored in Spotarr";

        public Decision IsSatisfiedBy(LocalTrack item, DownloadClientItem downloadClientItem)
        {
            // Existing-library scans still index files already owned by the user.
            if (!item.ExistingFile && item.Album?.SpotarrSelectedRecordings != null &&
                (item.Tracks == null || item.Tracks.Count == 0 || item.Tracks.Any(t => !TrackSelectionService.IsSelected(item.Album, t))))
            {
                return Decision.Reject(IgnoredReason);
            }

            return Decision.Accept();
        }
    }
}
