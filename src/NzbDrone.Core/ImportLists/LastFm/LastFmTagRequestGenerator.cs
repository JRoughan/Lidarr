using System.Collections.Generic;
using System.Web;
using NzbDrone.Common.Http;

namespace NzbDrone.Core.ImportLists.LastFm
{
    public class LastFmTagRequestGenerator : IImportListRequestGenerator
    {
        public LastFmTagSettings Settings { get; set; }

        public int MaxPages { get; set; }
        public int PageSize { get; set; }

        public LastFmTagRequestGenerator()
        {
            MaxPages = 1;
            PageSize = 1000;
        }

        public virtual ImportListPageableRequestChain GetListItems()
        {
            var pageableRequests = new ImportListPageableRequestChain();

            pageableRequests.Add(GetPagedRequests());

            return pageableRequests;
        }

        private IEnumerable<ImportListRequest> GetPagedRequests()
        {
            // Saved settings from earlier versions include the method in BaseUrl.
            var baseUrl = new HttpUri(Settings.BaseUrl);
            var query = HttpUtility.ParseQueryString(baseUrl.Query);
            query.Remove("method");

            var request = new HttpRequestBuilder(baseUrl.SetQuery(query.ToString()).FullUri)
                .AddQueryParam("api_key", Settings.ApiKey)
                .AddQueryParam("method", "tag.gettopartists")
                .AddQueryParam("tag", Settings.TagId)
                .AddQueryParam("limit", Settings.Count)
                .AddQueryParam("format", "json")
                .Accept(HttpAccept.Json)
                .Build();
            request.SuppressHttpError = true;

            yield return new ImportListRequest(request);
        }
    }
}
