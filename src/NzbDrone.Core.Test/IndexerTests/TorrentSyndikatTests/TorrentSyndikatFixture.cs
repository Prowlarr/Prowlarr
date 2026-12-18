using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Definitions;
using NzbDrone.Core.Indexers.Exceptions;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerTests.TorrentSyndikatTests
{
    [TestFixture]
    public class TorrentSyndikatFixture : CoreTest<TorrentSyndikat>
    {
        private const string ApiUrl = "https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2/torrents/";

        private string _recentFeed;
        private List<HttpRequest> _requests;

        [SetUp]
        public void Setup()
        {
            _recentFeed = ReadAllText(@"Files/Indexers/TorrentSyndikat/recentfeed.json");
            _requests = new List<HttpRequest>();

            Mocker.SetConstant<ICacheManager>(new CacheManager());

            Subject.Definition = new IndexerDefinition
            {
                Id = 1,
                Name = "TorrentSyndikat",
                Settings = new TorrentSyndikatSettings
                {
                    BaseUrl = "https://torrent-syndikat.org/",
                    ApiKey = "someapikey"
                }
            };
        }

        private TorrentSyndikatSettings Settings => (TorrentSyndikatSettings)Subject.Definition.Settings;

        private void GivenResponses(params string[] responses)
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(It.Is<HttpRequest>(v => v.Method == HttpMethod.Get), Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) =>
                {
                    var content = responses[Math.Min(_requests.Count, responses.Length - 1)];
                    _requests.Add(r);

                    return new HttpResponse(r, new HttpHeader { { "Content-Type", "application/json; charset=utf-8" } }, new CookieCollection(), content);
                });
        }

        private string GetPage(int idOffset, long nextPageId, int? totalResults = null, Dictionary<long, string> names = null)
        {
            var page = JObject.Parse(_recentFeed);

            foreach (var row in page["data"])
            {
                var id = row.Value<long>("id");

                if (names != null && names.TryGetValue(id, out var name))
                {
                    row["name"] = name;
                }

                row["id"] = id + idOffset;
            }

            page["nextPageId"] = nextPageId;

            if (totalResults.HasValue)
            {
                page["totalResults"] = totalResults.Value;
            }

            return page.ToString();
        }

        private IndexerRequest GetFirstRequest(SearchCriteriaBase searchCriteria)
        {
            var generator = Subject.GetRequestGenerator();

            var chain = searchCriteria switch
            {
                MovieSearchCriteria movie => generator.GetSearchRequests(movie),
                TvSearchCriteria tv => generator.GetSearchRequests(tv),
                _ => generator.GetSearchRequests((BasicSearchCriteria)searchCriteria)
            };

            return chain.GetAllTiers().First().First();
        }

        [Test]
        public async Task should_parse_recent_feed_from_TorrentSyndikat()
        {
            GivenResponses(_recentFeed);

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchType = "search" })).Releases;

            releases.Should().HaveCount(9);
            releases.First().Should().BeOfType<TorrentInfo>();

            var torrentInfo = (TorrentInfo)releases.First();

            torrentInfo.Title.Should().Be("Sample.Movie.1989.German.Dubbed.AC3.DL.1080p.BluRay.AVC.Remux-GRP");
            torrentInfo.DownloadProtocol.Should().Be(DownloadProtocol.Torrent);
            torrentInfo.DownloadUrl.Should().Be(ApiUrl + "download.php?id=3869336");
            torrentInfo.InfoUrl.Should().Be("https://torrent-syndikat.org/details.php?id=3869336");
            torrentInfo.Guid.Should().Be("https://torrent-syndikat.org/details.php?id=3869336");
            torrentInfo.PublishDate.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1796756719).UtcDateTime);
            torrentInfo.Size.Should().Be(24485566757);
            torrentInfo.Files.Should().Be(2);
            torrentInfo.Grabs.Should().Be(0);
            torrentInfo.Seeders.Should().Be(0);
            torrentInfo.Peers.Should().Be(0);
            torrentInfo.Scene.Should().BeFalse();
            torrentInfo.ImdbId.Should().Be(98681);
            torrentInfo.TmdbId.Should().Be(2648);
            torrentInfo.TvdbId.Should().Be(0);
            torrentInfo.Year.Should().Be(1989);
            torrentInfo.Genres.Should().BeEquivalentTo("Action", "Comedy", "Crime");
            torrentInfo.Description.Should().Contain("Product-Link: https://torrent-syndikat.org/product.php?pid=11072");
            torrentInfo.DownloadVolumeFactor.Should().Be(1);
            torrentInfo.UploadVolumeFactor.Should().Be(1);

            var series = (TorrentInfo)releases.Single(r => r.Title.StartsWith("Sample.Series"));
            series.TvdbId.Should().Be(463649);
            series.TvMazeId.Should().Be(84641);
            series.Scene.Should().BeTrue();
            series.Seeders.Should().Be(1);
        }

        [TestCase(3869336, 2040)] // movie, 1080p
        [TestCase(3869338, 3020)] // music video
        [TestCase(3869323, 5045)] // series pack, 2160p
        [TestCase(3869335, 2010)] // movie, foreign
        [TestCase(3869327, 3040)] // music, flac
        [TestCase(3869320, 3010)] // music, mp3
        [TestCase(3869328, 4050)] // windows game
        [TestCase(3869308, 3030)] // audiobook
        [TestCase(458489, 8000)] // misc, without tags
        public async Task should_map_categories(int torrentId, int expectedCategory)
        {
            GivenResponses(_recentFeed);

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchType = "search" })).Releases;

            var release = releases.Single(r => r.InfoUrl.EndsWith($"id={torrentId}"));

            release.Categories.Select(c => c.Id).Where(id => id < 100000).Should().BeEquivalentTo(new[] { expectedCategory });
        }

        [Test]
        public async Task should_send_api_key_as_header_and_request_json()
        {
            GivenResponses(_recentFeed);

            await Subject.Fetch(new BasicSearchCriteria { SearchType = "search" });

            _requests.Should().HaveCount(1);
            _requests[0].Url.FullUri.Should().StartWith(ApiUrl + "all.php");
            _requests[0].Url.FullUri.Should().NotContain("someapikey");
            _requests[0].Headers.GetSingleValue("apiKey").Should().Be("someapikey");
            _requests[0].Headers.Accept.Should().Be("application/json");
        }

        [Test]
        public async Task should_follow_cursor_for_unique_id_searches()
        {
            GivenResponses(GetPage(0, 458489), GetPage(-100000, 0));

            var releases = (await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt0098681", Limit = 12 })).Releases;

            _requests.Should().HaveCount(2);
            _requests[0].Url.FullUri.Should().StartWith(ApiUrl + "uniqueId.php");
            _requests[0].Url.Query.Should().Contain("imdb");
            _requests[0].Url.Query.Should().Contain("98681");
            _requests[0].Url.Query.Should().NotContain("pageId");
            _requests[1].Url.Query.Should().Contain("pageId=458489");

            releases.Should().HaveCount(12);
        }

        [Test]
        public async Task should_stop_paging_when_no_next_page()
        {
            GivenResponses(GetPage(0, 0));

            var releases = (await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt0098681", Limit = 100 })).Releases;

            _requests.Should().HaveCount(1);
            releases.Should().HaveCount(9);
        }

        [Test]
        public async Task should_jump_to_page_number_for_offset_with_search_term()
        {
            GivenResponses(GetPage(0, 4));

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchType = "search", SearchTerm = "test", Offset = 62, Limit = 5 })).Releases;

            _requests.Should().HaveCount(1);
            _requests[0].Url.Query.Should().Contain("searchTerm=test");
            _requests[0].Url.Query.Should().Contain("pageId=3");

            // offset 62 => page 3, skipping the first 2 rows of that page
            releases.Should().HaveCount(5);
            releases.First().InfoUrl.Should().EndWith("id=3869323");
        }

        [Test]
        public async Task should_return_nothing_for_page_numbers_past_the_end()
        {
            GivenResponses(GetPage(0, 0, totalResults: 137));

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchType = "search", SearchTerm = "test", Offset = 150, Limit = 100 })).Releases;

            _requests.Should().HaveCount(1);
            _requests[0].Url.Query.Should().Contain("pageId=6");
            releases.Should().BeEmpty();
        }

        [TestCase(null, 3)]
        [TestCase(1, 1)]
        [TestCase(5, 5)]
        public async Task should_limit_pages_per_search(int? maxPages, int expectedRequests)
        {
            if (maxPages.HasValue)
            {
                Settings.MaxPages = maxPages.Value;
            }

            // The API always reports a further page, so only the page limit stops paging
            GivenResponses(Enumerable.Range(0, 10).Select(i => GetPage(-i * 10000, 458489 - (i * 10000))).ToArray());

            await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt0098681", Limit = 1000 });

            _requests.Should().HaveCount(expectedRequests);
        }

        // Serves pages by cursor: no pageId => first page, pageId=1000 => second page, ... pageId=3000 => last page
        private void GivenCursorPages()
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(It.Is<HttpRequest>(v => v.Method == HttpMethod.Get), Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) =>
                {
                    _requests.Add(r);

                    var match = System.Text.RegularExpressions.Regex.Match(r.Url.Query, @"pageId=(\d+)");
                    var page = match.Success ? int.Parse(match.Groups[1].Value) / 1000 : 0;
                    var content = GetPage(-page * 10000, page < 3 ? (page + 1) * 1000 : 0);

                    return new HttpResponse(r, new HttpHeader { { "Content-Type", "application/json" } }, new CookieCollection(), content);
                });
        }

        [TestCase(true, 3)]
        [TestCase(false, 1)]
        public async Task should_fill_limit_for_interactive_searches_only(bool interactive, int expectedRequests)
        {
            Settings.MaxPages = 1;
            GivenCursorPages();

            var releases = (await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt0098681", Limit = 20, InteractiveSearch = interactive })).Releases;

            _requests.Should().HaveCount(expectedRequests);
            releases.Should().HaveCount(interactive ? 20 : 9);
        }

        [Test]
        public async Task should_continue_from_remembered_cursor_on_next_offset()
        {
            GivenCursorPages();

            await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt0098681", Limit = 20, InteractiveSearch = true });
            _requests.Clear();

            var releases = (await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt0098681", Limit = 5, Offset = 20, InteractiveSearch = true })).Releases;

            // Offset 20 starts at the cursor remembered for position 18 (after two pages of 9 rows) and skips 2 rows
            _requests.Should().HaveCount(1);
            _requests[0].Url.Query.Should().Contain("pageId=2000");
            releases.Should().HaveCount(5);
            releases.First().InfoUrl.Should().EndWith("id=3849323");
        }

        [Test]
        public async Task should_walk_from_start_for_offsets_without_remembered_cursor()
        {
            GivenCursorPages();

            var releases = (await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt0098681", Limit = 5, Offset = 20, InteractiveSearch = true })).Releases;

            _requests.Should().HaveCount(3);
            _requests[0].Url.Query.Should().NotContain("pageId");
            releases.Should().HaveCount(5);
            releases.First().InfoUrl.Should().EndWith("id=3849323");
        }

        [Test]
        public async Task should_not_use_remembered_cursors_with_client_side_filters()
        {
            Settings.ProductsOnly = true;
            GivenCursorPages();

            await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt0098681", Limit = 6, InteractiveSearch = true });
            _requests.Clear();

            await Subject.Fetch(new MovieSearchCriteria { ImdbId = "tt0098681", Limit = 2, Offset = 6, InteractiveSearch = true });

            _requests[0].Url.Query.Should().NotContain("pageId");
        }

        [TestCase(0, false)]
        [TestCase(1, true)]
        [TestCase(10, true)]
        [TestCase(11, false)]
        public void should_validate_max_pages(int maxPages, bool isValid)
        {
            Settings.MaxPages = maxPages;

            Settings.Validate().IsValid.Should().Be(isValid);
        }

        [Test]
        public async Task should_fetch_only_one_page_for_rss()
        {
            GivenResponses(GetPage(0, 458489));

            await Subject.Fetch(new BasicSearchCriteria { SearchType = "search", Limit = 100 });

            _requests.Should().HaveCount(1);
        }

        [Test]
        public async Task should_filter_multiple_release_types_client_side()
        {
            Settings.ReleaseTypes = new[] { (int)TorrentSyndikatReleaseTypes.P2P, (int)TorrentSyndikatReleaseTypes.Scene };
            GivenResponses(_recentFeed);

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchType = "search" })).Releases;

            _requests[0].Url.Query.Should().NotContain("releaseType");
            releases.Should().HaveCount(5);
        }

        [Test]
        public async Task should_filter_products_only_client_side()
        {
            Settings.ProductsOnly = true;
            GivenResponses(_recentFeed);

            var releases = (await Subject.Fetch(new BasicSearchCriteria { SearchType = "search" })).Releases;

            releases.Should().HaveCount(4);
        }

        [Test]
        public void should_send_single_release_type()
        {
            Settings.ReleaseTypes = new[] { (int)TorrentSyndikatReleaseTypes.O_Scene };

            GetFirstRequest(new BasicSearchCriteria { SearchTerm = "test" }).Url.Query.Should().Contain("releaseType=oscene");
        }

        [TestCase(new[] { 2040 }, "subCat=movie")]
        [TestCase(new[] { 2000 }, "subCat=movie")]
        [TestCase(new[] { 2000, 5000 }, "cat=video")]
        [TestCase(new[] { 5000 }, "cat=video")]
        [TestCase(new[] { 5020, 5030, 5040, 5045 }, "subCat=series")]
        [TestCase(new[] { 5060 }, "subCat=sports")]
        [TestCase(new[] { 5040, 5060 }, "cat=video")]
        [TestCase(new[] { 3040 }, "subCat=amusic")]
        [TestCase(new[] { 7000 }, "cat=ebook")]
        public void should_map_query_categories_to_api_filter(int[] categories, string expectedParameter)
        {
            GetFirstRequest(new BasicSearchCriteria { SearchTerm = "test", Categories = categories }).Url.Query.Should().Contain(expectedParameter);
        }

        [Test]
        public void should_not_filter_categories_spanning_multiple_api_categories()
        {
            var query = GetFirstRequest(new BasicSearchCriteria { SearchTerm = "test", Categories = new[] { 2000, 3000 } }).Url.Query;

            query.Should().NotContain("cat=");
            query.Should().NotContain("subCat=");
        }

        [TestCase(392256, null, null, "tvdb:392256")]
        [TestCase(null, "tt3581920", null, "imdb:3581920")]
        [TestCase(null, null, 100088, "tmdb:100088")]
        public void should_search_tv_by_unique_id(int? tvdbId, string imdbId, int? tmdbId, string expectedId)
        {
            var request = GetFirstRequest(new TvSearchCriteria { TvdbId = tvdbId, ImdbId = imdbId, TmdbId = tmdbId, Season = 2, Episode = "1" });

            request.Url.FullUri.Should().StartWith(ApiUrl + "uniqueId.php");
            System.Uri.UnescapeDataString(request.Url.Query).Should().Contain("id=" + expectedId);
        }

        [Test]
        public async Task should_filter_tv_id_search_by_season_and_episode()
        {
            GivenResponses(GetPage(0, 0));

            var releases = (await Subject.Fetch(new TvSearchCriteria { TvdbId = 463649, Season = 2, Episode = "3" })).Releases;

            // Only the season pack of season 2 matches, the text fallback is not needed
            _requests.Should().HaveCount(1);
            releases.Should().HaveCount(1);
            releases.First().Title.Should().Be("Sample.Series.2025.S02.GERMAN.DL.DV.2160p.WEB.h265-GRP");
        }

        [Test]
        public async Task should_fall_back_to_text_search_with_title_from_id_search()
        {
            var textResults = GetPage(0, 0, names: new Dictionary<long, string>
            {
                { 3869336, "Sample.Series.2025.S09E09.GERMAN.DL.1080p.WEB.h264-GRP" },
                { 3869338, "A.Brave.End.Hero.S09E09.GERMAN.DL.1080p.WEB.H264-GRP" }
            });

            GivenResponses(GetPage(0, 0), textResults);

            var releases = (await Subject.Fetch(new TvSearchCriteria { TvdbId = 463649, Season = 9, Episode = "9" })).Releases;

            _requests.Should().HaveCount(2);
            _requests[0].Url.FullUri.Should().StartWith(ApiUrl + "uniqueId.php");
            _requests[1].Url.FullUri.Should().StartWith(ApiUrl + "all.php");

            var query = System.Uri.UnescapeDataString(_requests[1].Url.Query).Replace('+', ' ');
            query.Should().Contain("searchTerm=Sample Series S09E09");

            // Results of other series found by the full-text search are dropped
            releases.Should().HaveCount(1);
            releases.First().Title.Should().Be("Sample.Series.2025.S09E09.GERMAN.DL.1080p.WEB.h264-GRP");
        }

        [Test]
        public async Task should_stop_paging_after_page_containing_the_episode()
        {
            var names = new Dictionary<long, string> { { 3869323, "Sample.Series.2025.S02E03.GERMAN.DL.1080p.WEB.h264-GRP" } };
            GivenResponses(Enumerable.Range(0, 3).Select(i => GetPage(-i * 10000, 458489 - (i * 10000), names: names)).ToArray());

            var releases = (await Subject.Fetch(new TvSearchCriteria { TvdbId = 463649, Season = 2, Episode = "3" })).Releases;

            _requests.Should().HaveCount(1);
            releases.Should().HaveCount(1);
        }

        [Test]
        public async Task should_continue_paging_when_episode_matches_continue_on_next_page()
        {
            var names = new Dictionary<long, string> { { 458489, "Sample.Series.2025.S02E03.GERMAN.DL.1080p.WEB.h264-GRP" } };
            GivenResponses(Enumerable.Range(0, 3).Select(i => GetPage(-i * 10000, 458489 - (i * 10000), names: names)).ToArray());

            var releases = (await Subject.Fetch(new TvSearchCriteria { TvdbId = 463649, Season = 2, Episode = "3" })).Releases;

            _requests.Should().HaveCount(3);

            // Per page the episode and the season 2 pack
            releases.Should().HaveCount(6);
        }

        [Test]
        public async Task should_not_stop_paging_on_season_packs()
        {
            GivenResponses(Enumerable.Range(0, 3).Select(i => GetPage(-i * 10000, 458489 - (i * 10000))).ToArray());

            await Subject.Fetch(new TvSearchCriteria { TvdbId = 463649, Season = 2, Episode = "3" });

            _requests.Should().HaveCount(3);
        }

        [TestCase("The.End.Of.It.S02E01.German.DL.1080p.WEB.h264-GRP", "The End of It", true)]
        [TestCase("The.End.of.It.2023.S01E01.German.DL.1080p.WEB.h264-GRP", "The End Of It", true)]
        [TestCase("A.Brave.End.Hero.S02E01.GERMAN.DL.1080p.WEB.H264-GRP", "The End Of It", false)]
        [TestCase("Time.Doctor.2005.S01E01.German.720p.WEB.h264-GRP", "Time Doctor 2005", true)]
        [TestCase("Sample.Daily.2024.12.31.German.720p.WEB.h264-GRP", "Sample Daily", true)]
        public void should_match_series_title(string releaseName, string seriesTitle, bool expected)
        {
            new TorrentSyndikatTvSearch(1, "1") { SeriesTitle = seriesTitle }.IsSameSeries(releaseName).Should().Be(expected);
        }

        [TestCase("The.End.Of.It.S02E01.German.DL.1080p.WEB.h264-GRP", 2, "1", true)]
        [TestCase("The.End.Of.It.S02E02.German.DL.1080p.WEB.h264-GRP", 2, "1", false)]
        [TestCase("The.End.Of.It.S01E01.German.DL.1080p.WEB.h264-GRP", 2, "1", false)]
        [TestCase("The.End.Of.It.S02.German.DL.1080p.BluRay.x264-GRP", 2, "1", true)]
        [TestCase("The.End.Of.It.S02.German.DL.1080p.BluRay.x264-GRP", 1, "1", false)]
        [TestCase("The.End.Of.It.S01-S02.German.DL.1080p.BluRay.x264-GRP", 2, "5", true)]
        [TestCase("Show.S01E01E02.German.1080p.WEB.h264-GRP", 1, "2", true)]
        [TestCase("Show.S01E01-E03.German.1080p.WEB.h264-GRP", 1, "2", true)]
        [TestCase("Show.S01E01-E03.German.1080p.WEB.h264-GRP", 1, "4", false)]
        [TestCase("The.End.Of.It.S02E01.German.DL.1080p.WEB.h264-GRP", 2, null, true)]
        [TestCase("The.End.Of.It.S01E01.German.DL.1080p.WEB.h264-GRP", 2, null, false)]
        [TestCase("The.End.Of.It.S01E01.German.DL.1080p.WEB.h264-GRP", null, null, true)]
        [TestCase("Sample.Daily.2024.12.31.German.720p.WEB.h264-GRP", 2024, "12/31", true)]
        [TestCase("Sample.Daily.2024.12.30.German.720p.WEB.h264-GRP", 2024, "12/31", false)]
        public void should_match_season_and_episode(string releaseName, int? season, string episode, bool expected)
        {
            new TorrentSyndikatTvSearch(season, episode).IsMatch(releaseName).Should().Be(expected);
        }

        [Test]
        public void should_get_series_title_from_release_names()
        {
            var names = new[]
            {
                "The.End.Of.It.S02.German.DL.720p.BluRay.x264-GRP",
                "The.End.Of.It.S02E01.German.DL.1080p.WEB.h264-GRP",
                "The.End.of.It.2023.S01.German.DL.1080p.BluRay.x264-GRP",
                "Some.Movie.2023.German.1080p.BluRay.x264-GRP"
            };

            TorrentSyndikatTvSearch.GetSeriesTitle(names).Should().BeEquivalentTo("The End Of It");
        }

        [Test]
        public void should_search_tv_by_text()
        {
            var request = GetFirstRequest(new TvSearchCriteria { SearchTerm = "Sample Series", Season = 2 });

            request.Url.FullUri.Should().StartWith(ApiUrl + "all.php");
            request.Url.Query.Should().Contain("searchTerm=");
            request.Url.Query.Should().Contain("Series");
            request.Url.Query.Should().Contain("S02");
        }

        [Test]
        public void should_use_tmdb_id_when_imdb_id_is_missing()
        {
            var request = GetFirstRequest(new MovieSearchCriteria { TmdbId = 2648 });

            request.Url.FullUri.Should().StartWith(ApiUrl + "uniqueId.php");
            request.Url.Query.Should().Contain("2648");
            request.Url.Query.Should().Contain("tmdb");
        }

        [Test]
        public async Task should_send_api_key_as_header_on_download()
        {
            // Minimal hand-made torrent, just enough to pass the torrent validation
            var torrent = System.Text.Encoding.ASCII.GetBytes("d4:infod6:lengthi1e4:name1:a12:piece lengthi16384e6:pieces20:aaaaaaaaaaaaaaaaaaaaee");
            HttpRequest downloadRequest = null;

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(It.IsAny<HttpRequest>(), Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) =>
                {
                    downloadRequest = r;

                    return new HttpResponse(r, new HttpHeader { { "Content-Type", "application/x-bittorrent" } }, new CookieCollection(), torrent);
                });

            await Subject.Download(new Uri(ApiUrl + "download.php?id=3869336"));

            downloadRequest.Should().NotBeNull();
            downloadRequest.Url.FullUri.Should().Be(ApiUrl + "download.php?id=3869336");
            downloadRequest.Headers.GetSingleValue("apiKey").Should().Be("someapikey");
        }

        [TestCase(HttpStatusCode.Unauthorized)]
        [TestCase(HttpStatusCode.Forbidden)]
        public void should_throw_auth_exception_on_auth_errors(HttpStatusCode statusCode)
        {
            var parser = Subject.GetParser();
            var request = new IndexerRequest(ApiUrl + "all.php", HttpAccept.Json);
            var response = new HttpResponse(request.HttpRequest, new HttpHeader { { "Content-Type", "application/json" } }, new CookieCollection(), "{\"msg\":null}", statusCode: statusCode);

            Assert.Throws<IndexerAuthException>(() => parser.ParseResponse(new IndexerResponse(request, response)));
        }

        [Test]
        public void should_throw_indexer_exception_with_message_on_bad_request()
        {
            var parser = Subject.GetParser();
            var request = new IndexerRequest(ApiUrl + "download.php?id=999999999", HttpAccept.Json);
            var response = new HttpResponse(request.HttpRequest, new HttpHeader { { "Content-Type", "application/json" } }, new CookieCollection(), "{\"msg\":\"Ungültige Torrent-ID\"}", statusCode: HttpStatusCode.BadRequest);

            var exception = Assert.Throws<IndexerException>(() => parser.ParseResponse(new IndexerResponse(request, response)));
            exception.Message.Should().Contain("Ungültige Torrent-ID");
        }
    }
}
