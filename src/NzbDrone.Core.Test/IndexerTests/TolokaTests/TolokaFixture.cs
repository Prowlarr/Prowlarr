using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Definitions;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerTests.TolokaTests
{
    [TestFixture]
    public class TolokaFixture : CoreTest<Toloka>
    {
        private const string NewSessionId = "0123456789abcdef0123456789abcdef";
        private const string NewAutologinKey = "new-autologin-key";

        private const string LoggedOutPage = "<html><body><a href=\"login.php\">Вхід</a></body></html>";
        private const string LoggedInPage = "<html><body><a href=\"login.php?logout=true&amp;sid=" + NewSessionId + "\">Вихід</a>" +
                                            "<a href=\"download.php?id=1\">Download</a></body></html>";
        private const string AutologinPage = "<html><body><a href=\"login.php?logout=true&amp;sid=" + NewSessionId + "\">Вихід</a>" +
                                             "<a href=\"download.php?id=1&amp;sid=" + NewSessionId + "\">Download</a></body></html>";

        [SetUp]
        public void Setup()
        {
            Subject.Definition = new IndexerDefinition
            {
                Id = 1,
                Name = "Toloka.to",
                Settings = new TolokaSettings { Username = "someuser", Password = "somepass" }
            };
        }

        private static HttpResponse SearchResponse(HttpRequest request, string page, CookieCollection cookies = null, params string[] setCookieHeaders)
        {
            var headers = new HttpHeader { { "Content-Type", "text/html" } };

            foreach (var header in setCookieHeaders)
            {
                headers.Add("Set-Cookie", header);
            }

            return new HttpResponse(request, headers, cookies ?? new CookieCollection(), page);
        }

        private void GivenLoginResponse(string content)
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(It.Is<HttpRequest>(r => r.Method == HttpMethod.Post), Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => new HttpResponse(r, new HttpHeader(), new CookieCollection(), content));
        }

        private void GivenSearchResponses(params HttpResponse[] responses)
        {
            var sequence = Mocker.GetMock<IIndexerHttpClient>()
                .SetupSequence(o => o.ExecuteProxiedAsync(It.Is<HttpRequest>(r => r.Method == HttpMethod.Get), Subject.Definition));

            foreach (var response in responses)
            {
                sequence = sequence.ReturnsAsync(response);
            }
        }

        private static bool HasNewSession(IDictionary<string, string> cookies)
        {
            return cookies != null &&
                   cookies.TryGetValue("toloka_sid", out var sid) && sid == NewSessionId &&
                   cookies.TryGetValue("toloka_data", out var data) && data == NewAutologinKey &&
                   cookies.TryGetValue("toloka_ssl", out var ssl) && ssl == "1";
        }

        private void VerifyLogins(Times times)
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(o => o.ExecuteProxiedAsync(It.Is<HttpRequest>(r => r.Method == HttpMethod.Post && r.Url.FullUri.EndsWith("login.php")), Subject.Definition), times);
        }

        private Task Search()
        {
            return Subject.Fetch(new BasicSearchCriteria { SearchTerm = "Anora" });
        }

        [Test]
        public async Task should_store_new_session_cookies_from_autologin_response()
        {
            var request = new HttpRequest("https://toloka.to/tracker.php");

            // The cookies of the request merged with the ones the response sets.
            var cookies = new CookieCollection
            {
                new Cookie("toloka_data", NewAutologinKey, "/", "toloka.to"),
                new Cookie("toloka_sid", NewSessionId, "/", "toloka.to"),
                new Cookie("toloka_ssl", "1", "/", "toloka.to")
            };

            GivenSearchResponses(SearchResponse(
                request,
                AutologinPage,
                cookies,
                $"toloka_data={NewAutologinKey}; path=/; domain=toloka.to",
                $"toloka_sid={NewSessionId}; path=/; domain=toloka.to"));

            await Search();

            VerifyLogins(Times.Never());

            Mocker.GetMock<IIndexerStatusService>()
                .Verify(
                    o => o.UpdateCookies(
                        Subject.Definition.Id,
                        It.Is<IDictionary<string, string>>(c => HasNewSession(c)),
                        It.IsAny<System.DateTime?>()),
                    Times.Once());
        }

        [Test]
        public async Task should_relogin_when_search_page_is_logged_out()
        {
            var request = new HttpRequest("https://toloka.to/tracker.php");

            GivenLoginResponse(LoggedInPage);
            GivenSearchResponses(SearchResponse(request, LoggedOutPage), SearchResponse(request, LoggedInPage));

            await Search();

            VerifyLogins(Times.Once());
        }

        [Test]
        public async Task should_not_relogin_when_session_is_valid()
        {
            GivenSearchResponses(SearchResponse(new HttpRequest("https://toloka.to/tracker.php"), LoggedInPage));

            await Search();

            VerifyLogins(Times.Never());
        }
    }
}
