using System;
using System.Collections.Generic;
using Lidarr.Http;
using Lidarr.Http.REST;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Core.Spotarr;

namespace Lidarr.Api.V1.Tracks
{
    [V1ApiController("spotarr/song")]
    public class SongController : Controller
    {
        private readonly ISongSearchService _search;
        private readonly ISongLibraryService _library;

        public SongController(ISongSearchService search, ISongLibraryService library)
        {
            _search = search;
            _library = library;
        }

        [HttpGet]
        public List<LibrarySong> All() => _library.All();

        [HttpGet("lookup")]
        public SongSearchPage Search([FromQuery] string title, [FromQuery] string artist, [FromQuery] int offset = 0, [FromQuery] bool albumReleasesOnly = false)
        {
            try
            {
                return _search.Search(title, artist, offset, albumReleasesOnly);
            }
            catch (ArgumentException ex)
            {
                throw new BadRequestException(ex.Message);
            }
        }

        [HttpPost]
        public LibrarySong Add([FromBody] AddSongRequest request)
        {
            try
            {
                return _library.Add(request);
            }
            catch (ArgumentException ex)
            {
                throw new BadRequestException(ex.Message);
            }
        }

        [HttpDelete("{trackId:int}")]
        public void Ignore(int trackId) => _library.Ignore(trackId);

        [HttpDelete("{trackId:int}/file")]
        public void DeleteFile(int trackId, [FromQuery] int trackFileId)
        {
            try
            {
                _library.DeleteFile(trackId, trackFileId);
            }
            catch (ArgumentException ex)
            {
                throw new BadRequestException(ex.Message);
            }
        }
    }
}
