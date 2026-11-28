using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Lidarr.Http;
using Lidarr.Http.REST;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Clients.QBittorrent;
using NzbDrone.Core.Spotarr;

namespace Lidarr.Api.V1.Tracks
{
    public class DownloadSelectionResource
    {
        public List<SelectedFile> Files { get; set; } = new List<SelectedFile>();
        public bool FullAlbum { get; set; }
    }

    [V1ApiController("spotarr/download")]
    public class SelectiveDownloadController : Controller
    {
        private readonly ISelectiveDownloadService _downloads;
        private readonly IProvideDownloadClient _clients;

        public SelectiveDownloadController(ISelectiveDownloadService downloads, IProvideDownloadClient clients)
        {
            _downloads = downloads;
            _clients = clients;
        }

        [HttpGet]
        public List<SelectiveDownload> All([FromQuery] int? albumId)
        {
            return _downloads.All().Where(d => !albumId.HasValue || d.Songs.Any(s => s.AlbumId == albumId)).ToList();
        }

        [HttpGet("{clientId:int}/{hash}")]
        public object Files(int clientId, string hash)
        {
            var client = Client(clientId, hash);
            return new { download = _downloads.Find(clientId, hash), files = client.GetSelectedDownloadFiles(hash) };
        }

        [HttpPut("{clientId:int}/{hash}")]
        public void Select(int clientId, string hash, [FromBody] DownloadSelectionResource resource)
        {
            if (resource.Files == null)
            {
                throw new BadRequestException("Supply file selections");
            }

            try
            {
                Client(clientId, hash).SelectDownloadFiles(hash, resource.Files, resource.FullAlbum);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is DownloadClientException)
            {
                throw new BadRequestException(ex.Message);
            }
        }

        private QBittorrent Client(int clientId, string hash)
        {
            if (!Regex.IsMatch(hash, @"\A[a-fA-F0-9]{40,64}\z") || _downloads.Find(clientId, hash) == null)
            {
                throw new BadRequestException("Unknown Spotarr download");
            }

            var client = _clients.GetDownloadClients().SingleOrDefault(c => c.Definition.Id == clientId) as QBittorrent;
            return client ?? throw new BadRequestException("The qBittorrent client is disabled or missing");
        }
    }
}
