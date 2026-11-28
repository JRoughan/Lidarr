using System;
using System.Collections.Generic;
using Lidarr.Http;
using Lidarr.Http.REST;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Core.Spotarr;

namespace Lidarr.Api.V1.Tracks
{
    public class TrackSelectionResource
    {
        public int AlbumId { get; set; }
        public List<int> TrackIds { get; set; } = new List<int>();
        public bool WholeAlbum { get; set; }
    }

    [V1ApiController("track/selection")]
    public class TrackSelectionController : Controller
    {
        private readonly ITrackSelectionService _selection;

        public TrackSelectionController(ITrackSelectionService selection)
        {
            _selection = selection;
        }

        [HttpPut]
        public void Select([FromBody] TrackSelectionResource resource)
        {
            if (resource.AlbumId <= 0 || resource.TrackIds == null)
            {
                throw new BadRequestException("Supply an album and its selected track IDs");
            }

            try
            {
                _selection.Select(resource.AlbumId, resource.TrackIds, resource.WholeAlbum);
            }
            catch (ArgumentException ex)
            {
                throw new BadRequestException(ex.Message);
            }
        }
    }
}
