using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;

namespace NzbDrone.Core.Spotarr
{
    public class SongSearchResult
    {
        public string RecordingId { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Disambiguation { get; set; }
        public string FirstReleaseDate { get; set; }
        public string ReleaseTitle { get; set; }
        public int Duration { get; set; }
        [JsonIgnore]
        public int Score { get; set; }
        [JsonIgnore]
        public int ReleaseCount { get; set; }
    }

    public class SongSearchPage
    {
        public List<SongSearchResult> Records { get; set; } = new();
        public int TotalRecords { get; set; }
        public int Offset { get; set; }
    }

    public interface ISongSearchService
    {
        SongSearchPage Search(string title, string artist, int offset, bool albumReleasesOnly = false);
    }

    public class SongSearchService : ISongSearchService
    {
        private readonly IHttpClient _http;
        private readonly ICached<SongSearchPage> _cache;

        public SongSearchService(IHttpClient http, ICacheManager cache)
        {
            _http = http;
            _cache = cache.GetCache<SongSearchPage>(GetType());
        }

        public static string Query(string title, string artist, bool albumReleasesOnly = false)
        {
            static string Quote(string value) => "\"" + value.Trim().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            if (string.IsNullOrWhiteSpace(title) || title.Trim().Length < 2 || title.Length > 200 || (artist?.Length ?? 0) > 200)
            {
                throw new ArgumentException("Enter a song title between 2 and 200 characters");
            }

            // Filter at the search index so totals, pagination and the cache all use the same scope.
            // Do not exclude words in the song title: "Live Forever" can be a studio recording.
            return "recording:" + Quote(title) + (string.IsNullOrWhiteSpace(artist) ? string.Empty : " AND artist:" + Quote(artist)) + " AND video:false" +
                (albumReleasesOnly ? " AND primarytype:album AND NOT secondarytype:(live OR remix) AND NOT comment:(live OR remix* OR demo)" : string.Empty);
        }

        public SongSearchPage Search(string title, string artist, int offset, bool albumReleasesOnly = false)
        {
            if (offset < 0 || offset > 1000)
            {
                throw new ArgumentException("Search offset must be between 0 and 1000");
            }

            var query = Query(title, artist, albumReleasesOnly);
            // MusicBrainz score ties are not ordered by popularity. Rank a larger batch before paging.
            var batchOffset = (offset / 100) * 100;
            var batch = _cache.Get(query + "|" + batchOffset, () =>
            {
                var request = new HttpRequestBuilder("https://musicbrainz.org/ws/2/recording/")
                    .AddQueryParam("query", query).AddQueryParam("fmt", "json")
                    .AddQueryParam("limit", 100).AddQueryParam("offset", batchOffset).WithRateLimit(1.1).Build();
                // Lidarr's dispatcher supplies its versioned application User-Agent.
                request.RequestTimeout = TimeSpan.FromSeconds(30);
                return Parse(_http.Get(request).Content, batchOffset, albumReleasesOnly);
            }, TimeSpan.FromMinutes(10));
            return new SongSearchPage { Offset = offset, TotalRecords = batch.TotalRecords, Records = batch.Records.Skip(offset - batchOffset).Take(25).ToList() };
        }

        public static SongSearchPage Parse(string json, int offset, bool albumReleasesOnly = false)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            static string Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : string.Empty;
            var page = new SongSearchPage { Offset = offset, TotalRecords = root.GetProperty("count").GetInt32() };
            foreach (var recording in root.GetProperty("recordings").EnumerateArray())
            {
                var id = Text(recording, "id");
                if (!Guid.TryParse(id, out _))
                {
                    continue;
                }

                var artist = recording.TryGetProperty("artist-credit", out var credits)
                    ? string.Concat(credits.EnumerateArray().Select(c => Text(c, "name") + Text(c, "joinphrase"))) : string.Empty;
                var album = recording.TryGetProperty("releases", out var releases) && releases.GetArrayLength() > 0 ? Text(releases[0], "title") : string.Empty;
                if (albumReleasesOnly && releases.ValueKind == JsonValueKind.Array)
                {
                    // A recording can also appear on singles; show an album title when supplied.
                    album = releases.EnumerateArray().Where(r => r.TryGetProperty("release-group", out var group) &&
                        Text(group, "primary-type").Equals("Album", StringComparison.OrdinalIgnoreCase) &&
                        (!group.TryGetProperty("secondary-types", out var types) || !types.EnumerateArray().Any(t =>
                            t.GetString().Equals("Live", StringComparison.OrdinalIgnoreCase) || t.GetString().Equals("Remix", StringComparison.OrdinalIgnoreCase))))
                        .Select(r => Text(r, "title")).FirstOrDefault() ?? string.Empty;
                }
                page.Records.Add(new SongSearchResult
                {
                    RecordingId = id, Title = Text(recording, "title"), Artist = artist,
                    Disambiguation = Text(recording, "disambiguation"), ReleaseTitle = album,
                    FirstReleaseDate = Text(recording, "first-release-date"),
                    Score = recording.TryGetProperty("score", out var score) && int.TryParse(score.ToString(), out var scoreValue) ? scoreValue : 0,
                    ReleaseCount = releases.ValueKind == JsonValueKind.Array ? releases.GetArrayLength() : 0,
                    Duration = recording.TryGetProperty("length", out var length) && length.ValueKind == JsonValueKind.Number && length.TryGetInt32(out var duration) ? duration : 0
                });
            }

            page.Records = page.Records.OrderByDescending(r => r.Score).ThenByDescending(r => r.ReleaseCount).ToList();
            return page;
        }
    }
}
