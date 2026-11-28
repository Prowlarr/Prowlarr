using System.Collections.Specialized;
using System.Net;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.IndexerProxies;
using NzbDrone.Core.IndexerProxies.FlareSolverr;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerProxyTests
{
    [TestFixture]
    public class FlareSolverrCookieCacheFixture : CoreTest<FlareSolverr>
    {
        private const string SolvedUserAgent = "SolvedUserAgent/1.0";

        private Mock<IHttpClient> _httpClient;
        private int _solveCount;

        [SetUp]
        public void Setup()
        {
            _solveCount = 0;
            _httpClient = new Mock<IHttpClient>();

            // The first call is FlareSolverr's own API; the second re-sends the original request with the solved cookies.
            _httpClient.Setup(c => c.Execute(It.IsAny<HttpRequest>()))
                .Returns<HttpRequest>(request =>
                {
                    if (request.Url.Host == "flaresolverr.local")
                    {
                        _solveCount++;

                        return new HttpResponse(request, new HttpHeader(), new CookieCollection(), SolutionJson("cf_clearance", $"token-{_solveCount}"));
                    }

                    return new HttpResponse(request, new HttpHeader(), new CookieCollection(), "ok");
                });

            Mocker.SetConstant(_httpClient.Object);

            Subject.Definition = new IndexerProxyDefinition
            {
                Name = "FlareSolverr",
                Settings = new FlareSolverrSettings { Host = "http://flaresolverr.local:8191/", RequestTimeout = 60 }
            };
        }

        private static string SolutionJson(string cookieName, string cookieValue)
        {
            return "{\"status\":\"ok\",\"solution\":{\"userAgent\":\"" + SolvedUserAgent + "\",\"cookies\":[{\"name\":\"" + cookieName + "\",\"value\":\"" + cookieValue + "\"}]}}";
        }

        private static HttpResponse CloudflareChallenge(HttpRequest request)
        {
            var headers = new HttpHeader(new NameValueCollection { { "Server", "cloudflare" } });

            return new HttpResponse(request, headers, new CookieCollection(), "<title>Just a moment...</title>", 0, HttpStatusCode.Forbidden);
        }

        [Test]
        public void should_send_solved_cookies_and_user_agent_on_following_requests()
        {
            Subject.PostResponse(CloudflareChallenge(new HttpRequest("https://indexer.example/search")));

            var next = Subject.PreRequest(new HttpRequest("https://indexer.example/search?q=other"));

            next.Cookies.Should().ContainKey("cf_clearance").WhoseValue.Should().Be("token-1");
            next.Headers.UserAgent.Should().Be(SolvedUserAgent);
        }

        [Test]
        public void should_not_send_cookies_to_other_hosts()
        {
            Subject.PostResponse(CloudflareChallenge(new HttpRequest("https://indexer.example/search")));

            var other = Subject.PreRequest(new HttpRequest("https://other.example/search"));

            other.Cookies.Should().NotContainKey("cf_clearance");
        }

        [Test]
        public void should_not_send_cookies_when_the_request_uses_a_different_user_agent()
        {
            Subject.PostResponse(CloudflareChallenge(new HttpRequest("https://indexer.example/search")));

            var request = new HttpRequest("https://indexer.example/search");
            request.Headers.UserAgent = "SomethingElse/2.0";

            Subject.PreRequest(request).Cookies.Should().NotContainKey("cf_clearance");
        }

        [Test]
        public void should_replace_cached_cookies_when_cloudflare_rejects_them_again()
        {
            Subject.PostResponse(CloudflareChallenge(new HttpRequest("https://indexer.example/search")));
            Subject.PostResponse(CloudflareChallenge(new HttpRequest("https://indexer.example/search")));

            _solveCount.Should().Be(2);

            Subject.PreRequest(new HttpRequest("https://indexer.example/search")).Cookies["cf_clearance"].Should().Be("token-2");
        }

        [Test]
        public void should_drop_cached_cookies_on_a_forbidden_response_that_is_not_recognised_as_cloudflare()
        {
            Subject.PostResponse(CloudflareChallenge(new HttpRequest("https://indexer.example/search")));

            var request = Subject.PreRequest(new HttpRequest("https://indexer.example/search"));
            var forbidden = new HttpResponse(request, new HttpHeader(), new CookieCollection(), "denied", 0, HttpStatusCode.Forbidden);

            Subject.PostResponse(forbidden).Should().BeSameAs(forbidden);

            Subject.PreRequest(new HttpRequest("https://indexer.example/search")).Cookies.Should().NotContainKey("cf_clearance");
            _solveCount.Should().Be(1);
        }

        [Test]
        public void should_not_solve_again_when_cloudflare_does_not_challenge()
        {
            Subject.PostResponse(CloudflareChallenge(new HttpRequest("https://indexer.example/search")));

            var request = Subject.PreRequest(new HttpRequest("https://indexer.example/search"));
            var ok = new HttpResponse(request, new HttpHeader(), new CookieCollection(), "results");

            Subject.PostResponse(ok).Should().BeSameAs(ok);

            _solveCount.Should().Be(1);
        }
    }
}
