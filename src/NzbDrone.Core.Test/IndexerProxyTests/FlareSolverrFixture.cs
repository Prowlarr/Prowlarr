using System.Collections.Generic;
using System.Net;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.IndexerProxies;
using NzbDrone.Core.IndexerProxies.FlareSolverr;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerProxyTests
{
    [TestFixture]
    public class FlareSolverrFixture : CoreTest<FlareSolverr>
    {
        private const string SolvedPage = "<html><body>solved</body></html>";
        private const string BrowserUserAgent = "Mozilla/5.0 (X11; Linux x86_64) Chrome/120.0";

        private readonly Queue<HttpResponse> _responses = new();

        [SetUp]
        public void Setup()
        {
            Mocker.SetConstant<ICacheManager>(new CacheManager());

            Subject.Definition = new IndexerProxyDefinition
            {
                Settings = new FlareSolverrSettings()
            };

            Mocker.GetMock<IHttpClient>()
                  .Setup(c => c.Execute(It.IsAny<HttpRequest>()))
                  .Returns(() => _responses.Dequeue());
        }

        private static HttpResponse Challenge(HttpRequest request)
        {
            var headers = new HttpHeader { { "Server", "cloudflare" } };

            return new HttpResponse(request, headers, new CookieCollection(),
                "<html><title>Just a moment...</title></html>",
                statusCode: HttpStatusCode.Forbidden);
        }

        private static HttpResponse Replay(HttpRequest request, string content, HttpStatusCode status = HttpStatusCode.OK)
        {
            return new HttpResponse(request, new HttpHeader(), new CookieCollection(), content, statusCode: status);
        }

        private static HttpResponse Solved(HttpRequest request)
        {
            var body = new
            {
                status = "ok",
                message = "Challenge not detected!",
                solution = new
                {
                    url = request.Url.ToString(),
                    status = "200",
                    headers = new { contentType = "text/html" },
                    response = SolvedPage,
                    cookies = new[] { new { name = "cf_clearance", value = "clearance" } },
                    userAgent = BrowserUserAgent
                }
            }.ToJson();

            return new HttpResponse(request, new HttpHeader(), new CookieCollection(), body);
        }

        private HttpResponse GivenASolve(HttpRequest request)
        {
            var challenge = Challenge(request);
            _responses.Enqueue(Solved(request));

            return challenge;
        }

        [Test]
        public void should_return_the_solved_page_when_the_replay_is_forbidden()
        {
            var request = new HttpRequest("https://xxxclub.to/torrents/browse/all/");
            var challenge = GivenASolve(request);
            _responses.Enqueue(Replay(request, "<html>blocked</html>", HttpStatusCode.Forbidden));

            var result = Subject.PostResponse(challenge);

            result.StatusCode.Should().Be(HttpStatusCode.OK);
            result.Content.Should().Be(SolvedPage);
        }

        [Test]
        public void should_return_the_solved_page_when_the_replay_is_unavailable()
        {
            var request = new HttpRequest("https://xxxclub.to/torrents/browse/all/");
            var challenge = GivenASolve(request);
            _responses.Enqueue(Replay(request, "origin down", HttpStatusCode.ServiceUnavailable));

            var result = Subject.PostResponse(challenge);

            result.Content.Should().Be(SolvedPage);
        }

        [Test]
        public void should_return_the_replay_when_it_succeeds()
        {
            var request = new HttpRequest("https://xxxclub.to/torrents/browse/all/");
            var challenge = GivenASolve(request);
            _responses.Enqueue(Replay(request, "<html>replay</html>"));

            var result = Subject.PostResponse(challenge);

            result.Content.Should().Be("<html>replay</html>");
        }

        [Test]
        public void should_return_an_error_status_when_the_replay_fails_and_there_is_no_solved_body()
        {
            var request = new HttpRequest("https://xxxclub.to/torrents/browse/all/");
            var challenge = GivenASolve(request);
            _responses.Enqueue(Replay(request, "not found", HttpStatusCode.NotFound));

            var result = Subject.PostResponse(challenge);

            result.StatusCode.Should().Be(HttpStatusCode.NotFound);
            result.Content.Should().Be("not found");
        }

        [Test]
        public void should_reuse_the_solved_identity_on_the_next_request()
        {
            var request = new HttpRequest("https://xxxclub.to/torrents/browse/all/");
            var challenge = GivenASolve(request);
            _responses.Enqueue(Replay(request, "<html>blocked</html>", HttpStatusCode.Forbidden));
            Subject.PostResponse(challenge);

            var next = new HttpRequest("https://xxxclub.to/torrents/search/all/test");
            Subject.PreRequest(next);

            next.Headers.UserAgent.Should().Be(BrowserUserAgent);
            next.Cookies.Should().ContainKey("cf_clearance").WhoseValue.Should().Be("clearance");
        }

        [Test]
        public void should_not_override_a_request_that_carries_its_own_user_agent()
        {
            var request = new HttpRequest("https://xxxclub.to/torrents/browse/all/");
            var challenge = GivenASolve(request);
            _responses.Enqueue(Replay(request, "<html>blocked</html>", HttpStatusCode.Forbidden));
            Subject.PostResponse(challenge);

            var next = new HttpRequest("https://xxxclub.to/torrents/search/all/test");
            next.Headers.UserAgent = "Custom/1.0";
            Subject.PreRequest(next);

            next.Headers.UserAgent.Should().Be("Custom/1.0");
            next.Cookies.Should().NotContainKey("cf_clearance");
        }
    }
}
