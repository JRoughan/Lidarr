using System;
using System.Linq;
using System.Net;
using System.Text;
using FluentAssertions;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Clients.Sabnzbd;
using NzbDrone.Core.ImportLists;
using NzbDrone.Core.ImportLists.Exceptions;
using NzbDrone.Core.ImportLists.LastFm;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Spotarr
{
    public class UpstreamHttpJsonFixture : CoreTest<SabnzbdProxy>
    {
        public class Payload
        {
            public string Name { get; set; }
        }

        [TestCase("utf-8")]
        [TestCase("utf-16")]
        [TestCase("iso-8859-1")]
        public void should_preserve_non_ascii_metadata_in_typed_http_responses(string charset)
        {
            var headers = new HttpHeader { ContentType = "application/json; charset=" + charset };
            var response = new HttpResponse(new HttpRequest("https://example.test"), headers,
                Encoding.GetEncoding(charset).GetBytes("{\"name\":\"Björk\"}"));
            var typed = new HttpResponse<Payload>(response);
            typed.Resource.Name.Should().Be("Björk");
            typed.Resource.Should().BeSameAs(typed.Resource);
        }

        [Test]
        public void should_handle_utf8_byte_order_mark_and_reject_additional_json_content()
        {
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("{\"name\":\"Music\"}")).ToArray();
            Json.Deserialize<Payload>(bytes, Encoding.UTF8).Name.Should().Be("Music");
            Action parse = () => Json.Deserialize<Payload>(Encoding.UTF8.GetBytes("{} {}"), Encoding.UTF8);
            parse.Should().Throw<JsonReaderException>();
        }

        [Test]
        public void should_keep_json_error_location_and_bound_the_context_snippet()
        {
            var json = "{\n\"name\": !bad value here\n}\n" + new string('x', 10000);
            Action parse = () => Json.Deserialize<Payload>(Encoding.UTF8.GetBytes(json), Encoding.UTF8);
            var error = parse.Should().Throw<JsonReaderException>().Which;
            error.LineNumber.Should().Be(2);
            error.Path.Should().Be("name");
            error.Message.Should().Contain("<--error-->").And.NotContain(new string('x', 100));
        }

        [Test]
        public void should_parse_stjson_utf8_without_losing_unicode_and_report_invalid_input()
        {
            STJson.Deserialize<Payload>(Encoding.UTF8.GetBytes("{\"name\":\"音楽\"}")).Name.Should().Be("音楽");
            STJson.TryDeserialize<Payload>(Encoding.UTF8.GetBytes("{bad}"), out var result).Should().BeFalse();
            result.Should().BeNull();
        }

        private void WithSabResponse(string json)
        {
            Mocker.GetMock<IHttpClient>().Setup(h => h.Execute(It.IsAny<HttpRequest>()))
                .Returns<HttpRequest>(request => new HttpResponse(request, new HttpHeader { ContentType = "application/json" }, Encoding.UTF8.GetBytes(json)));
        }

        private static SabnzbdSettings SabSettings() => new SabnzbdSettings { Host = "localhost", Port = 8080, ApiKey = "test", MusicCategory = "music" };

        [Test]
        public void should_parse_sab_queue_and_history_envelopes()
        {
            WithSabResponse("{\"queue\":{\"paused\":false,\"slots\":[{\"filename\":\"Björk\",\"nzo_id\":\"one\"}]}}");
            Subject.GetQueue(0, 10, SabSettings()).Items.Should().HaveCount(1);
            WithSabResponse("{\"history\":{\"slots\":[{\"name\":\"Album\",\"nzo_id\":\"one\"}]}}");
            Subject.GetHistory(0, 10, SabSettings()).Items.Should().HaveCount(1);
        }

        [TestCase("{\"status\":false,\"error\":\"API key incorrect\"}")]
        [TestCase("error: API key incorrect")]
        public void should_keep_sab_error_responses_actionable(string response)
        {
            WithSabResponse(response);
            Action queue = () => Subject.GetQueue(0, 10, SabSettings());
            queue.Should().Throw<DownloadClientException>().WithMessage("*API key incorrect*");
            Action history = () => Subject.GetHistory(0, 10, SabSettings());
            history.Should().Throw<DownloadClientException>().WithMessage("*API key incorrect*");
        }

        [Test]
        public void should_surface_lastfm_validation_details()
        {
            var request = new HttpRequest("https://example.test", HttpAccept.Json);
            var response = new ImportListResponse(new ImportListRequest(request),
                new HttpResponse(request, new HttpHeader(), "{\"error\":6,\"message\":\"User not found\"}", HttpStatusCode.BadRequest));
            Action parse = () => new LastFmParser().ParseResponse(response);
            parse.Should().Throw<ImportListException>().WithMessage("*Code 6*User not found*");
        }

        [TestCase("https://ws.audioscrobbler.com/2.0/")]
        [TestCase("https://ws.audioscrobbler.com/2.0/?method=tag.gettopartists")]
        public void should_encode_lastfm_tags_and_keep_existing_base_urls_working(string baseUrl)
        {
            var generator = new LastFmTagRequestGenerator
            {
                Settings = new LastFmTagSettings { BaseUrl = baseUrl, TagId = "rock & roll", Count = 12, ApiKey = "test" }
            };
            var request = generator.GetListItems().GetAllTiers().Single().Single().HttpRequest;
            request.SuppressHttpError.Should().BeTrue();
            var query = System.Web.HttpUtility.ParseQueryString(new Uri(request.Url.FullUri).Query);
            query["tag"].Should().Be("rock & roll");
            query["method"].Should().Be("tag.gettopartists");
            query["limit"].Should().Be("12");
        }
    }
}
