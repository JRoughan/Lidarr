using System;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Spotarr;

namespace NzbDrone.Core.Test.Spotarr
{
    [TestFixture]
    public class SongSearchFixture
    {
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
