using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Definitions;
using NzbDrone.Core.Indexers.Settings;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.ThingiProvider;

namespace NzbDrone.Core.Test.IndexerTests.TVStoreTests
{
    [TestFixture]
    public class TVStoreFixture : CoreTest<TVStore>
    {
        private const string BaseUrl = "https://tvstore.me/";
        private const string EmptySearchResponse = "0\\15\\0\\1\\\\\\";

        [SetUp]
        public void Setup()
        {
            Subject.Definition = new IndexerDefinition
            {
                Id = 1,
                Name = "TV Store",
                Settings = new UserPassTorrentBaseSettings
                {
                    BaseUrl = BaseUrl,
                    Username = "someuser",
                    Password = "somepass"
                }
            };
        }

        private static HttpResponse TextResponse(HttpRequest request, string content, CookieCollection cookies = null)
        {
            return new HttpResponse(
                request,
                new HttpHeader { { "Content-Type", "text/html; charset=utf-8" } },
                cookies ?? new CookieCollection(),
                content);
        }

        private static HttpResponse LoginRedirectResponse(HttpRequest request)
        {
            return new HttpResponse(
                request,
                new HttpHeader { { "Location", BaseUrl + "login.php?returnto=%2F" } },
                new CookieCollection(),
                string.Empty,
                statusCode: HttpStatusCode.Found);
        }

        private void GivenLoginFlow(string loginResponseBody, CookieCollection loginCookies = null)
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.FullUri.Contains("login.php?returnto=%2F")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(
                    r,
                    "<html><form action=\"takelogin.php\"></form></html>",
                    new CookieCollection { new Cookie("PHPSESSID", "abc", "/", "tvstore.me") }));

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Post && r.Url.FullUri.EndsWith("takelogin.php")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(
                    r,
                    loginResponseBody,
                    loginCookies ?? new CookieCollection { new Cookie("uid", "123", "/", "tvstore.me") }));
        }

        [Test]
        public void should_expose_expected_metadata_message_and_capabilities()
        {
            Subject.Name.Should().Be("TV Store");
            Subject.IndexerUrls.Should().Equal(BaseUrl);
            Subject.Language.Should().Be("hu-HU");
            Subject.Privacy.Should().Be(IndexerPrivacy.Private);
            Subject.SupportsPagination.Should().BeTrue();
            Subject.Message.Should().NotBeNull();
            Subject.Message.Type.Should().Be(ProviderMessageType.Info);
            Subject.Message.Message.Should().Contain("100 days");

            Subject.Capabilities.TvSearchParams.Should().BeEquivalentTo(new[]
            {
                TvSearchParam.Q,
                TvSearchParam.Season,
                TvSearchParam.Ep,
                TvSearchParam.ImdbId
            });
            Subject.Capabilities.MovieSearchParams.Should().BeEquivalentTo(new[]
            {
                MovieSearchParam.Q,
                MovieSearchParam.ImdbId
            });
            Subject.Capabilities.Categories.GetTrackerCategories().Should().Equal("1", "2", "3", "4");
        }

        [Test]
        public async Task should_login_and_save_cookies_when_search_triggers_reauth()
        {
            GivenLoginFlow("<html><body><a href=\"/\">Főoldal</a></body></html>");

            var callIndex = 0;
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => callIndex++ == 0
                    ? LoginRedirectResponse(r)
                    : TextResponse(r, EmptySearchResponse));

            await Subject.Fetch(new BasicSearchCriteria { SearchTerm = "test" });

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r =>
                            r.Method == HttpMethod.Post &&
                            r.Url.FullUri == BaseUrl + "takelogin.php" &&
                            r.Cookies.ContainsKey("PHPSESSID") &&
                            r.Cookies["PHPSESSID"] == "abc" &&
                            r.GetContent() == "username=someuser&password=somepass&back=%2F&logout=1"),
                        Subject.Definition),
                    Times.Once());

            Mocker.GetMock<IIndexerStatusService>()
                .Verify(
                    o => o.UpdateCookies(
                        Subject.Definition.Id,
                        It.Is<IDictionary<string, string>>(c => c != null && c.ContainsKey("uid") && c["uid"] == "123"),
                        It.IsAny<DateTime?>()),
                    Times.AtLeastOnce());
        }

        [Test]
        public void should_throw_indexer_auth_exception_when_login_response_lacks_fooldal()
        {
            GivenLoginFlow("<html><body>Hibás jelszó</body></html>");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => LoginRedirectResponse(r));

            var result = Subject.Test();

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.ErrorMessage.Contains("Error while trying to login."));
        }

        private void GivenBrowseHtml()
        {
            var browseHtml = ReadAllText(@"Files/Indexers/TVStore/browse.html");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("torrent/browse.php")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, browseHtml));
        }

        private void GivenEmptySearchResponse()
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, EmptySearchResponse));
        }

        [Test]
        public async Task should_not_treat_valid_br_process_response_as_logged_out()
        {
            GivenEmptySearchResponse();

            await Subject.Fetch(new BasicSearchCriteria { SearchTerm = "test" });

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Post && r.Url.FullUri.EndsWith("takelogin.php")),
                        Subject.Definition),
                    Times.Never());
        }

        [Test]
        public async Task should_populate_and_cache_imdb_map_across_queries()
        {
            GivenBrowseHtml();
            GivenEmptySearchResponse();

            var criteria = new TvSearchCriteria
            {
                ImdbId = "tt0944947",
                Season = 1,
                Episode = "08"
            };

            var secondInstance = Mocker.Resolve<TVStore>();
            secondInstance.Definition = Subject.Definition;

            await Subject.Fetch(criteria);
            await secondInstance.Fetch(criteria);

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("torrent/browse.php")),
                        Subject.Definition),
                    Times.Once());

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r =>
                            r.Method == HttpMethod.Get &&
                            r.Url.Path.Contains("br_process.php") &&
                            r.Url.Query.Contains("g=1727") &&
                            r.Url.Query.Contains("s=1") &&
                            r.Url.Query.Contains("e=08") &&
                            r.Url.Query.Contains("p=1") &&
                            !r.Url.Query.Contains("c=")),
                        Subject.Definition),
                    Times.Exactly(2));
        }

        [Test]
        public async Task should_return_empty_when_imdb_id_not_in_map()
        {
            GivenBrowseHtml();

            var result = await Subject.Fetch(new TvSearchCriteria { ImdbId = "tt9999999" });

            result.Releases.Should().BeEmpty();
            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("torrent/browse.php")),
                        Subject.Definition),
                    Times.Once());
            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php")),
                        Subject.Definition),
                    Times.Never());
        }

        [Test]
        public async Task should_support_movie_imdb_search()
        {
            GivenBrowseHtml();
            GivenEmptySearchResponse();

            await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt1234567" });

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r =>
                            r.Method == HttpMethod.Get &&
                            r.Url.Path.Contains("br_process.php") &&
                            r.Url.Query.Contains("g=1850")),
                        Subject.Definition),
                    Times.Once());
        }

        [Test]
        public async Task should_extract_snnenn_from_search_term_and_base64_encode_title()
        {
            GivenBrowseHtml();
            GivenEmptySearchResponse();

            await Subject.Fetch(new TvSearchCriteria { SearchTerm = "Show Name s02e05" });

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r =>
                            r.Method == HttpMethod.Get &&
                            r.Url.Path.Contains("br_process.php") &&
                            r.Url.Query.Contains("g=0") &&
                            r.Url.Query.Contains("s=2") &&
                            r.Url.Query.Contains("e=05") &&
                            r.Url.Query.Contains("c=U2hvdyBOYW1l")),
                        Subject.Definition),
                    Times.Once());
        }

        [Test]
        public async Task should_handle_season_only_in_search_term_without_episode()
        {
            GivenBrowseHtml();
            GivenEmptySearchResponse();

            await Subject.Fetch(new TvSearchCriteria { SearchTerm = "Show Name S03" });

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r =>
                            r.Method == HttpMethod.Get &&
                            r.Url.Path.Contains("br_process.php") &&
                            r.Url.Query.Contains("g=0") &&
                            r.Url.Query.Contains("s=3") &&
                            !r.Url.Query.Contains("e=") &&
                            r.Url.Query.Contains("c=U2hvdyBOYW1l")),
                        Subject.Definition),
                    Times.Once());
        }

        private void GivenToggleResponse(string torrentId, string content)
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r =>
                        r.Method == HttpMethod.Get &&
                        r.Url.Path.Contains("br_process.php") &&
                        r.Url.Query.Contains("func=getToggle") &&
                        r.Url.Query.Contains($"id={torrentId}")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, content));
        }

        [Test]
        public async Task should_parse_search_results_and_resolve_toggle_filenames_with_imdb_id()
        {
            GivenBrowseHtml();
            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt");
            var toggle207244 = ReadAllText(@"Files/Indexers/TVStore/toggle_207244.txt");
            var toggle207243 = ReadAllText(@"Files/Indexers/TVStore/toggle_207243.txt");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r =>
                        r.Method == HttpMethod.Get &&
                        r.Url.Path.Contains("br_process.php") &&
                        !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page1));

            GivenToggleResponse("207244", toggle207244);
            GivenToggleResponse("207243", toggle207243);

            var releases = (await Subject.Fetch(new TvSearchCriteria { SearchTerm = "Show Name" })).Releases;

            releases.Should().HaveCount(2);

            var first = releases[0].Should().BeOfType<TorrentInfo>().Subject;
            first.Title.Should().Be("Show.Name.S01E08.720p.WEB-DL.H264-AJP69");
            first.Categories.Should().Contain(NewznabStandardCategory.TVHD);
            first.ImdbId.Should().Be(944947);
            first.Genres.Should().Equal("dráma", "romantika");
            first.Description.Should().Be("dráma, romantika");
            first.DownloadUrl.Should().Be("https://tvstore.me/torrent/download.php?id=207244");
            first.Guid.Should().Be(first.DownloadUrl);
            first.Files.Should().Be(1);
            first.Size.Should().Be(191170047);
            first.Seeders.Should().Be(4);
            first.Peers.Should().Be(4);
            first.Grabs.Should().Be(174);
            first.DownloadVolumeFactor.Should().Be(0);
            first.MinimumRatio.Should().Be(1);
            first.MinimumSeedTime.Should().Be(172800);

            var second = releases[1].Should().BeOfType<TorrentInfo>().Subject;
            second.Title.Should().Be("Show.Name.S01.DVDRip.XviD-GRP");
            second.Categories.Should().Contain(NewznabStandardCategory.TVSD);
            second.Genres.Should().BeEmpty();
            second.Description.Should().BeEmpty();
            second.Peers.Should().Be(10);
        }

        [Test]
        public async Task should_cache_toggle_filenames_across_queries()
        {
            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt");
            var toggle207244 = ReadAllText(@"Files/Indexers/TVStore/toggle_207244.txt");
            var toggle207243 = ReadAllText(@"Files/Indexers/TVStore/toggle_207243.txt");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r =>
                        r.Method == HttpMethod.Get &&
                        r.Url.Path.Contains("br_process.php") &&
                        !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page1));

            GivenToggleResponse("207244", toggle207244);
            GivenToggleResponse("207243", toggle207243);

            var secondInstance = Mocker.Resolve<TVStore>();
            secondInstance.Definition = Subject.Definition;

            await Subject.Fetch(new BasicSearchCriteria { SearchTerm = "Show Name" });
            await secondInstance.Fetch(new BasicSearchCriteria { SearchTerm = "Show Name" });

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r =>
                            r.Method == HttpMethod.Get &&
                            r.Url.Query.Contains("func=getToggle") &&
                            r.Url.Query.Contains("w=F") &&
                            r.Url.Query.Contains("pg=0") &&
                            r.Url.Query.Contains("id=207244")),
                        Subject.Definition),
                    Times.Once());
        }

        [TestCase(13, true, 1.0)]
        [TestCase(14, true, 1.5)]
        [TestCase(30, true, 2.0)]
        [TestCase(90, true, 4.0)]
        [TestCase(29, false, 1.0)]
        [TestCase(30, false, 1.5)]
        [TestCase(60, false, 2.0)]
        public void should_calculate_upload_volume_factor_for_episodes_and_season_packs(int ageDays, bool isSeasonPack, double expected)
        {
            var referenceNow = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
            var publishDate = referenceNow.AddDays(-ageDays);

            TVStoreParser.CalculateUploadFactor(publishDate, isSeasonPack, referenceNow).Should().Be(expected);
        }

        [TestCase("Show.S01E01.720p.WEB-DL.mkv", 5040)]
        [TestCase("Show.S01E01.1080p.HDTV.x264", 5040)]
        [TestCase("Show.S01E01.1080i.HDTV.MPEG2", 5040)]
        [TestCase("Show.S01E01.HDTV.x264", 5030)]
        [TestCase("Show.S01E01.DVDRip.XviD", 5030)]
        [TestCase("Show.S01E01.BluRay.1080p.x264", 5040)]
        [TestCase("Show.S01E01.2160p.WEB-DL.DDP5.1.H.265", 5045)]
        [TestCase("Show.S01E01.2160p.HDTV.x265", 5045)]
        [TestCase("Show.S01E01.UHD.BluRay.2160p.x265", 5045)]
        [TestCase("Show.S01E01.2160p.WEB.H265", 5045)]
        [TestCase("Show.S01E01.3840x2160.Remux", 5045)]
        [TestCase("Show.S01E01.Unknown", 5000)]
        public void should_classify_tv_quality_categories(string title, int expectedCategoryId)
        {
            TVStoreParser.ParseTvShowCategory(title).Id.Should().Be(expectedCategoryId);
        }

        [Test]
        public async Task should_paginate_with_offset_and_limit()
        {
            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt").Replace("2\\15\\2\\", "3\\2\\2\\");
            var page2 = ReadAllText(@"Files/Indexers/TVStore/search_page2.txt");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r =>
                        r.Method == HttpMethod.Get &&
                        r.Url.Path.Contains("br_process.php") &&
                        !r.Url.Query.Contains("func=getToggle") &&
                        !r.Url.Query.Contains("page=")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page1));

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r =>
                        r.Method == HttpMethod.Get &&
                        r.Url.Path.Contains("br_process.php") &&
                        !r.Url.Query.Contains("func=getToggle") &&
                        r.Url.Query.Contains("page=2")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page2));

            GivenToggleResponse("207243", ReadAllText(@"Files/Indexers/TVStore/toggle_207243.txt"));
            GivenToggleResponse("207245", "0\\\\Show.Name.S01E09.1080p.WEB-DL.H264-GRP.mkv\\\\405729738\\\\1");

            var releases = (await Subject.Fetch(new BasicSearchCriteria { Offset = 1, Limit = 2 })).Releases;

            releases.Should().HaveCount(2);
            releases.Select(r => r.Title).Should().Equal(
                "Show.Name.S01.DVDRip.XviD-GRP",
                "Show.Name.S01E09.1080p.WEB-DL.H264-GRP");

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Url.Query.Contains("func=getToggle") && r.Url.Query.Contains("id=207244")),
                        Subject.Definition),
                    Times.Never());
        }

        [Test]
        public async Task should_return_empty_when_total_found_is_zero_or_offset_exceeds_total()
        {
            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php") && !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, EmptySearchResponse));

            var zeroResult = await Subject.Fetch(new BasicSearchCriteria { SearchTerm = "nothing" });
            zeroResult.Releases.Should().BeEmpty();

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php") && !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page1));

            var offsetResult = await Subject.Fetch(new BasicSearchCriteria { Offset = 50 });
            offsetResult.Releases.Should().BeEmpty();

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Url.Query.Contains("func=getToggle")),
                        Subject.Definition),
                    Times.Never());
        }

        [Test]
        public async Task should_relogin_when_get_toggle_redirects_to_login()
        {
            GivenLoginFlow("<html><body><a href=\"/\">Főoldal</a></body></html>");

            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt");
            var toggle207244 = ReadAllText(@"Files/Indexers/TVStore/toggle_207244.txt");
            var toggle207243 = ReadAllText(@"Files/Indexers/TVStore/toggle_207243.txt");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php") && !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page1));

            var toggleCall = 0;
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Query.Contains("func=getToggle") && r.Url.Query.Contains("id=207244")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => toggleCall++ == 0
                    ? LoginRedirectResponse(r)
                    : TextResponse(r, toggle207244));

            GivenToggleResponse("207243", toggle207243);

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchTerm = "Show Name" })).Releases;

            releases.Should().HaveCount(2);
            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Post && r.Url.FullUri.EndsWith("takelogin.php")),
                        Subject.Definition),
                    Times.Once());
        }

        [Test]
        public void should_throw_indexer_exception_on_malformed_toggle_response()
        {
            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php") && !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page1));

            GivenToggleResponse("207244", "unexpected");

            var result = Subject.Test();

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.ErrorMessage.Contains("Unable to connect to indexer."));
        }

        [Test]
        public async Task should_not_cache_empty_imdb_map_when_browse_returns_http_error_or_empty_html()
        {
            var browseHtml = ReadAllText(@"Files/Indexers/TVStore/browse.html");
            var callCount = 0;

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("torrent/browse.php")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) =>
                {
                    callCount++;
                    return callCount switch
                    {
                        1 => new HttpResponse(r, new HttpHeader(), new CookieCollection(), "Forbidden", statusCode: HttpStatusCode.Forbidden),
                        2 => TextResponse(r, "<html><body>Maintenance</body></html>"),
                        _ => TextResponse(r, browseHtml)
                    };
                });

            GivenEmptySearchResponse();

            var criteria = new TvSearchCriteria { ImdbId = "tt0944947" };
            await Subject.Fetch(criteria);
            await Subject.Fetch(criteria);
            await Subject.Fetch(criteria);

            callCount.Should().Be(3);
            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php") && r.Url.Query.Contains("g=1727")),
                        Subject.Definition),
                    Times.Once());
        }

        [Test]
        public async Task should_continue_text_search_when_browse_fails_without_imdb_id()
        {
            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("torrent/browse.php")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => new HttpResponse(r, new HttpHeader(), new CookieCollection(), "Not Found", statusCode: HttpStatusCode.NotFound));

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php") && !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page1));

            GivenToggleResponse("207244", ReadAllText(@"Files/Indexers/TVStore/toggle_207244.txt"));
            GivenToggleResponse("207243", ReadAllText(@"Files/Indexers/TVStore/toggle_207243.txt"));

            var result = await Subject.Fetch(new TvSearchCriteria { SearchTerm = "Show Name" });

            result.Releases.Should().HaveCount(2);
        }

        [Test]
        public async Task should_respect_retry_after_and_populate_queries_when_browse_returns_429()
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("torrent/browse.php")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => new HttpResponse(
                    r,
                    new HttpHeader { { "Retry-After", "120" } },
                    new CookieCollection(),
                    "Too Many Requests",
                    statusCode: HttpStatusCode.TooManyRequests));

            var result = await Subject.Fetch(new TvSearchCriteria { ImdbId = "tt0944947" });

            result.Releases.Should().BeEmpty();
            result.Queries.Should().HaveCount(1);
            Mocker.GetMock<IIndexerStatusService>()
                .Verify(o => o.RecordFailure(Subject.Definition.Id, TimeSpan.FromSeconds(120)), Times.Once());
        }

        [Test]
        public async Task should_handle_task_canceled_exception_from_browse_without_throwing()
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("torrent/browse.php")),
                    Subject.Definition))
                .ThrowsAsync(new TaskCanceledException("timeout"));

            var result = await Subject.Fetch(new TvSearchCriteria { ImdbId = "tt0944947" });

            result.Releases.Should().BeEmpty();
            Mocker.GetMock<IIndexerStatusService>()
                .Verify(o => o.RecordFailure(Subject.Definition.Id), Times.Once());
        }

        [Test]
        public async Task should_relogin_when_response_contains_login_php_marker()
        {
            GivenLoginFlow("<html><body><a href=\"/\">Főoldal</a></body></html>");

            var callIndex = 0;
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => callIndex++ == 0
                    ? TextResponse(r, "<html><a href=\"login.php\">Sign in</a></html>")
                    : TextResponse(r, EmptySearchResponse));

            await Subject.Fetch(new BasicSearchCriteria { SearchTerm = "test" });

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Post && r.Url.FullUri.EndsWith("takelogin.php")),
                        Subject.Definition),
                    Times.Once());
        }

        [Test]
        public async Task should_relogin_when_get_toggle_contains_login_php_marker()
        {
            GivenLoginFlow("<html><body><a href=\"/\">Főoldal</a></body></html>");

            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt");
            var toggle207244 = ReadAllText(@"Files/Indexers/TVStore/toggle_207244.txt");
            var toggle207243 = ReadAllText(@"Files/Indexers/TVStore/toggle_207243.txt");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php") && !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page1));

            var toggleCall = 0;
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Query.Contains("func=getToggle") && r.Url.Query.Contains("id=207244")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => toggleCall++ == 0
                    ? TextResponse(r, "<script>window.location='login.php';</script>")
                    : TextResponse(r, toggle207244));

            GivenToggleResponse("207243", toggle207243);

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchTerm = "Show Name" })).Releases;

            releases.Should().HaveCount(2);
            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Post && r.Url.FullUri.EndsWith("takelogin.php")),
                        Subject.Definition),
                    Times.Once());
        }

        [Test]
        public async Task should_not_split_title_ending_with_s_and_digits_as_season()
        {
            GivenBrowseHtml();
            GivenEmptySearchResponse();

            await Subject.Fetch(new TvSearchCriteria { SearchTerm = "Star Trek DS9" });

            var expectedBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Star Trek DS9"));
            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r =>
                            r.Method == HttpMethod.Get &&
                            r.Url.Path.Contains("br_process.php") &&
                            r.Url.Query.Contains("g=0") &&
                            !r.Url.Query.Contains("s=") &&
                            r.Url.Query.Contains($"c={Uri.EscapeDataString(expectedBase64)}")),
                        Subject.Definition),
                    Times.Once());
        }

        [Test]
        public async Task should_extract_snnenn_when_season_is_zero()
        {
            GivenBrowseHtml();
            GivenEmptySearchResponse();

            await Subject.Fetch(new TvSearchCriteria { SearchTerm = "Show Name S02E05", Season = 0 });

            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r =>
                            r.Method == HttpMethod.Get &&
                            r.Url.Path.Contains("br_process.php") &&
                            r.Url.Query.Contains("g=0") &&
                            r.Url.Query.Contains("s=2") &&
                            r.Url.Query.Contains("e=05") &&
                            r.Url.Query.Contains("c=U2hvdyBOYW1l")),
                        Subject.Definition),
                    Times.Once());
        }

        [Test]
        public async Task should_reuse_in_memory_cookies_for_get_toggle_when_indexer_id_is_zero()
        {
            Subject.Definition.Id = 0;

            Mocker.GetMock<IIndexerStatusService>()
                .Setup(o => o.GetIndexerCookies(0))
                .Returns((IDictionary<string, string>)null);

            GivenLoginFlow("<html><body><a href=\"/\">Főoldal</a></body></html>");

            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt");
            var toggle207244 = ReadAllText(@"Files/Indexers/TVStore/toggle_207244.txt");
            var toggle207243 = ReadAllText(@"Files/Indexers/TVStore/toggle_207243.txt");

            var searchCall = 0;
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php") && !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => searchCall++ == 0
                    ? TextResponse(r, string.Empty)
                    : TextResponse(r, page1));

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Query.Contains("func=getToggle") && r.Url.Query.Contains("id=207244")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) =>
                    r.Cookies.TryGetValue("uid", out var uid) && uid == "123"
                        ? TextResponse(r, toggle207244)
                        : TextResponse(r, string.Empty));

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Query.Contains("func=getToggle") && r.Url.Query.Contains("id=207243")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) =>
                    r.Cookies.TryGetValue("uid", out var uid) && uid == "123"
                        ? TextResponse(r, toggle207243)
                        : TextResponse(r, string.Empty));

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchTerm = "Show Name" })).Releases;

            releases.Should().HaveCount(2);
            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Post && r.Url.FullUri.EndsWith("takelogin.php")),
                        Subject.Definition),
                    Times.Once());
        }

        [Test]
        public async Task should_relogin_when_get_toggle_returns_empty_response()
        {
            GivenLoginFlow("<html><body><a href=\"/\">Főoldal</a></body></html>");

            var page1 = ReadAllText(@"Files/Indexers/TVStore/search_page1.txt");
            var toggle207244 = ReadAllText(@"Files/Indexers/TVStore/toggle_207244.txt");
            var toggle207243 = ReadAllText(@"Files/Indexers/TVStore/toggle_207243.txt");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Path.Contains("br_process.php") && !r.Url.Query.Contains("func=getToggle")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => TextResponse(r, page1));

            var toggleCall = 0;
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(
                    It.Is<HttpRequest>(r => r.Method == HttpMethod.Get && r.Url.Query.Contains("func=getToggle") && r.Url.Query.Contains("id=207244")),
                    Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => toggleCall++ == 0
                    ? TextResponse(r, string.Empty)
                    : TextResponse(r, toggle207244));

            GivenToggleResponse("207243", toggle207243);

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchTerm = "Show Name" })).Releases;

            releases.Should().HaveCount(2);
            Mocker.GetMock<IIndexerHttpClient>()
                .Verify(
                    o => o.ExecuteProxiedAsync(
                        It.Is<HttpRequest>(r => r.Method == HttpMethod.Post && r.Url.FullUri.EndsWith("takelogin.php")),
                        Subject.Definition),
                    Times.Once());
        }
    }
}
