using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Core.Spotarr;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Spotarr
{
    [TestFixture]
    public class SongSearchFixture : CoreTest<SongSearchService>
    {
        [Test]
        public void should_apply_album_filter_before_paging_and_keep_caches_separate()
        {
            Mocker.SetConstant<ICacheManager>(Mocker.Resolve<CacheManager>());
            var requests = new List<string>();
            Mocker.GetMock<IHttpClient>().Setup(h => h.Get(It.IsAny<HttpRequest>()))
                .Returns<HttpRequest>(request =>
                {
                    var url = Uri.UnescapeDataString(request.Url.FullUri);
                    requests.Add(url);
                    var filtered = url.Contains("primarytype:album");
                    var json = JsonSerializer.Serialize(new
                    {
                        count = filtered ? 30 : 100,
                        recordings = Enumerable.Range(0, filtered ? 30 : 100).Select(i => new
                        {
                            id = Guid.NewGuid(), title = (filtered ? "Album " : "Any ") + i
                        })
                    });
                    return new HttpResponse(request, new HttpHeader(), json);
                });
            Subject.Search("Live Forever", null, 0, true).Records.Should().HaveCount(25);
            var page = Subject.Search("Live Forever", null, 25, true);
            page.TotalRecords.Should().Be(30);
            page.Records.Select(r => r.Title).Should().Equal(Enumerable.Range(25, 5).Select(i => "Album " + i));
            Subject.Search("Live Forever", null, 0, false).TotalRecords.Should().Be(100);
            requests.Should().HaveCount(2);
            requests[0].Should().Contain("recording:\"Live Forever\"").And.Contain("NOT secondarytype:(live OR remix)")
                .And.Contain("NOT comment:(live OR remix* OR demo)");
            requests[1].Should().NotContain("primarytype:").And.NotContain("NOT comment:");
        }

        [Test]
        public void should_display_album_instead_of_single_or_remix_release()
        {
            const string json = """
                {"count":1,"recordings":[{"id":"11111111-1111-1111-1111-111111111111","title":"Song",
                  "releases":[
                    {"title":"Single","release-group":{"primary-type":"Single"}},
                    {"title":"Remixes","release-group":{"primary-type":"Album","secondary-types":["Remix"]}},
                    {"title":"Studio Album","release-group":{"primary-type":"Album","secondary-types":[]}}
                  ]}]}
                """;
            SongSearchService.Parse(json, 0, true).Records[0].ReleaseTitle.Should().Be("Studio Album");
            SongSearchService.Parse(json, 0, false).Records[0].ReleaseTitle.Should().Be("Single");
        }

        [Test]
        public void should_keep_title_and_artist_as_literal_phrases()
        {
            SongSearchService.Query("  Song \"Live\"  ", "A OR artist:*").Should()
                .Be("recording:\"Song \\\"Live\\\"\" AND artist:\"A OR artist:*\" AND video:false");
            SongSearchService.Query("Song", null).Should().Be("recording:\"Song\" AND video:false");
        }

        [TestCase(null)]
        [TestCase(" ")]
        [TestCase("x")]
        public void should_reject_empty_searches(string title)
        {
            Action action = () => SongSearchService.Query(title, null);
            action.Should().Throw<ArgumentException>();
        }

        [Test]
        public void should_preserve_versions_credits_and_missing_durations()
        {
            var page = SongSearchService.Parse("""
                {"count":2,"recordings":[
                  {"id":"11111111-1111-1111-1111-111111111111","title":"Song","length":123456,
                   "artist-credit":[{"name":"One","joinphrase":" & "},{"name":"Two"}],
                   "disambiguation":"live","first-release-date":"2001","releases":[{"title":"Live Album"}]},
                  {"id":"22222222-2222-2222-2222-222222222222","title":"Song","length":null}
                ]}
                """, 25);
            page.Offset.Should().Be(25);
            page.Records.Should().HaveCount(2);
            page.Records[0].Artist.Should().Be("One & Two");
            page.Records[0].Disambiguation.Should().Be("live");
            page.Records[0].Duration.Should().Be(123456);
            page.Records[1].Duration.Should().Be(0);
        }

        [Test]
        public void should_rank_relevance_first_and_common_recordings_ahead_of_score_ties()
        {
            var page = SongSearchService.Parse("""
                {"count":3,"recordings":[
                  {"id":"11111111-1111-1111-1111-111111111111","title":"Rare edition","score":100,"releases":[{}]},
                  {"id":"22222222-2222-2222-2222-222222222222","title":"Common recording","score":100,"releases":[{},{},{}]},
                  {"id":"33333333-3333-3333-3333-333333333333","title":"Less relevant","score":70,"releases":[{},{},{},{}]}
                ]}
                """, 0);
            page.Records.ConvertAll(r => r.Title).Should().Equal("Common recording", "Rare edition", "Less relevant");
        }
    }
}
