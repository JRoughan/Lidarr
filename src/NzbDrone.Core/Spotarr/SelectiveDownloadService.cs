using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Clients.QBittorrent;
using NzbDrone.Core.Music;

namespace NzbDrone.Core.Spotarr
{
    public class SelectedSong
    {
        public int AlbumId { get; set; }
        public string Key { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
    }

    public class SelectedFile
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public string SongKey { get; set; }
        public int AlbumId { get; set; }
    }

    public class SelectiveDownload
    {
        public string DownloadId { get; set; }
        public int ClientId { get; set; }
        public string Title { get; set; }
        public string State { get; set; } = "metadata";
        public string Message { get; set; }
        public bool FullAlbum { get; set; }
        public List<SelectedSong> Songs { get; set; } = new List<SelectedSong>();
        public List<SelectedFile> Files { get; set; } = new List<SelectedFile>();
    }

    public interface ISelectiveDownloadService
    {
        SelectiveDownload Prepare(int clientId, string hash, string title, List<Album> albums);
        SelectiveDownload Find(int clientId, string hash);
        List<SelectiveDownload> All();
        void Save(SelectiveDownload download);
        void Forget(int clientId, string hash);
        void Process(SelectiveDownload download, IQBittorrentProxy proxy, QBittorrentSettings settings);
        void Select(SelectiveDownload download, List<SelectedFile> selection, bool fullAlbum, IQBittorrentProxy proxy, QBittorrentSettings settings);
    }

    public class SelectiveDownloadService : ISelectiveDownloadService
    {
        private readonly IMainDatabase _database;
        private readonly object _gate = new object();
        private static readonly HashSet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".flac", ".m4a", ".ogg", ".opus", ".wav", ".aiff", ".aif", ".ape", ".wv", ".alac"
        };

        public SelectiveDownloadService(IMainDatabase database)
        {
            _database = database;
        }

        public SelectiveDownload Find(int clientId, string hash)
        {
            using var connection = _database.OpenConnection();
            var value = connection.QuerySingleOrDefault<string>("SELECT \"Value\" FROM \"SpotarrDownloads\" WHERE \"ClientId\"=@clientId AND \"DownloadId\"=@hash", new { clientId, hash = hash.ToLowerInvariant() });
            return value == null ? null : Json.Deserialize<SelectiveDownload>(value);
        }

        public List<SelectiveDownload> All()
        {
            using var connection = _database.OpenConnection();
            return connection.Query<string>("SELECT \"Value\" FROM \"SpotarrDownloads\"").Select(Json.Deserialize<SelectiveDownload>).ToList();
        }

        public void Save(SelectiveDownload download)
        {
            using var connection = _database.OpenConnection();
            connection.Execute("INSERT INTO \"SpotarrDownloads\" (\"DownloadId\", \"ClientId\", \"Value\") VALUES (@hash,@clientId,@value) ON CONFLICT (\"DownloadId\",\"ClientId\") DO UPDATE SET \"Value\"=excluded.\"Value\"",
                new { hash = download.DownloadId.ToLowerInvariant(), clientId = download.ClientId, value = download.ToJson() });
        }

        public void Forget(int clientId, string hash)
        {
            using var connection = _database.OpenConnection();
            connection.Execute("DELETE FROM \"SpotarrDownloads\" WHERE \"ClientId\"=@clientId AND \"DownloadId\"=@hash", new { clientId, hash = hash.ToLowerInvariant() });
        }

        public SelectiveDownload Prepare(int clientId, string hash, string title, List<Album> albums)
        {
            var download = new SelectiveDownload { ClientId = clientId, DownloadId = hash.ToLowerInvariant(), Title = title };
            foreach (var album in albums)
            {
                var tracks = album.AlbumReleases.Value.Where(r => r.Monitored).SelectMany(r => r.Tracks.Value)
                    .Where(t => TrackSelectionService.IsSelected(album, t)).DistinctBy(TrackSelectionService.Key).ToList();
                if (album.SpotarrSelectedRecordings != null && tracks.Count < album.SpotarrSelectedRecordings.Distinct().Count())
                {
                    throw new DownloadClientException("Some selected songs are missing from this album edition. Choose a matching edition before downloading.");
                }

                download.Songs.AddRange(tracks.Select(t => new SelectedSong { AlbumId = album.Id, Key = TrackSelectionService.Key(t), Title = t.Title, Artist = album.Artist.Value.Name }));
            }

            if (download.Songs.Count == 0)
            {
                throw new DownloadClientException("Select at least one song before downloading");
            }

            Save(download);
            return download;
        }

        public static string Normalize(string text)
        {
            var decomposed = (text ?? string.Empty).Normalize(NormalizationForm.FormD);
            var characters = decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                .Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray();
            return Regex.Replace(new string(characters), @"\s+", " ").Trim();
        }

        public static List<SelectedFile> Match(List<SelectedSong> songs, List<QBittorrentTorrentFile> files)
        {
            var selected = new List<SelectedFile>();
            foreach (var song in songs)
            {
                var matches = files.Where(f => AudioExtensions.Contains(Path.GetExtension(f.Name))).Where(f =>
                {
                    var stem = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
                    stem = Regex.Replace(stem, @"^\s*(?:(?:cd|disc)\s*\d+[ ._-]*)?\d{1,3}(?:[-.]\d{1,3})?[ ._-]+", string.Empty, RegexOptions.IgnoreCase);
                    var normalized = Normalize(stem);
                    return normalized == Normalize(song.Title) || normalized == Normalize(song.Artist + " " + song.Title);
                }).ToList();
                if (matches.Count != 1 || selected.Any(f => f.Index == matches[0].Index))
                {
                    return new List<SelectedFile>();
                }

                selected.Add(new SelectedFile { Index = matches[0].Index, Name = matches[0].Name, SongKey = song.Key, AlbumId = song.AlbumId });
            }

            return selected;
        }

        public void Process(SelectiveDownload download, IQBittorrentProxy proxy, QBittorrentSettings settings)
        {
            lock (_gate)
            {
                download = Find(download.ClientId, download.DownloadId) ?? download;
                if (download.State is "selected" or "imported")
                {
                    return;
                }

                var files = proxy.GetTorrentFiles(download.DownloadId, settings);
                if (files.Count == 0)
                {
                    return;
                }

                proxy.SetTorrentStopped(download.DownloadId, true, settings);
                if (download.State == "review")
                {
                    return;
                }

                if (download.State != "selecting")
                {
                    download.Files = Match(download.Songs, files);
                    if (download.Files.Count != download.Songs.Count)
                    {
                        download.State = "review";
                        download.Message = "Choose download files in Spotarr. Filenames could not be matched uniquely to every selected song.";
                        Save(download);
                        return;
                    }
                }

                Select(download, download.Files, download.FullAlbum, proxy, settings);
            }
        }

        public void Select(SelectiveDownload download, List<SelectedFile> selection, bool fullAlbum, IQBittorrentProxy proxy, QBittorrentSettings settings)
        {
            lock (_gate)
            {
                var files = proxy.GetTorrentFiles(download.DownloadId, settings);
                var fullDownloadOnly = fullAlbum && selection.Count == 0 && files.Count > 0;
                if (!fullDownloadOnly && (selection.Count == 0 || selection.Select(f => f.Index).Distinct().Count() != selection.Count ||
                    selection.Select(f => (f.AlbumId, f.SongKey)).Distinct().Count() != selection.Count ||
                    selection.Count != download.Songs.Count ||
                    selection.Any(f => !download.Songs.Any(s => s.AlbumId == f.AlbumId && s.Key == f.SongKey) || !files.Any(actual => actual.Index == f.Index && AudioExtensions.Contains(Path.GetExtension(actual.Name))))))
                {
                    throw new ArgumentException("Assign exactly one audio file to every selected song");
                }

                var selections = selection.Select(f => new SelectedFile { Index = f.Index, Name = files.Single(actual => actual.Index == f.Index).Name, AlbumId = f.AlbumId, SongKey = f.SongKey }).ToList();
                if (download.State == "selecting" && selections.Any(f => download.Files.Any(old => old.Index == f.Index && old.Name != f.Name)))
                {
                    throw new DownloadClientException("Torrent filenames changed while selecting. Review the files before retrying.");
                }

                proxy.SetTorrentStopped(download.DownloadId, true, settings);
                download.Files = selections;
                download.FullAlbum = fullAlbum;
                download.State = "selecting";
                Save(download); // Replay priorities after a crash before resuming.
                proxy.SetFilePriority(download.DownloadId, files.Select(f => f.Index).ToList(), 0, settings);
                proxy.SetFilePriority(download.DownloadId, fullAlbum ? files.Select(f => f.Index).ToList() : selections.Select(f => f.Index).ToList(), 1, settings);
                proxy.SetTorrentStopped(download.DownloadId, false, settings);
                download.State = "selected";
                download.Message = null;
                Save(download);
            }
        }
    }
}
