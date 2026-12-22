using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.WebUtilities;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Http.CloudFlare;
using NzbDrone.Core.Indexers.Exceptions;
using NzbDrone.Core.Indexers.Settings;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.ThingiProvider;

namespace NzbDrone.Core.Indexers.Definitions
{
    public partial class TVStore : TorrentIndexerBase<UserPassTorrentBaseSettings>
    {
        private static readonly TimeSpan ImdbMapCacheLifetime = TimeSpan.FromHours(6);
        private static readonly TimeSpan ToggleRateLimit = TimeSpan.FromMilliseconds(200);

        [GeneratedRegex(@"catl\[\d+\]=(?<seriesID>\d+).*catIM\[\k<seriesID>]='(?<ImdbId>\d+)'", RegexOptions.Compiled)]
        private static partial Regex SeriesInfoMatchRegex();

        public override string Name => "TV Store";
        public override string[] IndexerUrls => new[] { "https://tvstore.me/" };
        public override string Description => "TV Store is a HUNGARIAN Private Torrent Tracker for TV";
        public override string Language => "hu-HU";
        public override IndexerPrivacy Privacy => IndexerPrivacy.Private;
        public override bool SupportsPagination => true;
        public override TimeSpan RateLimit => TimeSpan.FromSeconds(2);
        public override IndexerCapabilities Capabilities => SetCapabilities();

        public override ProviderMessage Message => new(
            "If a user does not log in to the site for 100 days (Tag, Storekeeper for 1 year), it is automatically deleted.",
            ProviderMessageType.Info);

        private string LoginPageUrl => Settings.BaseUrl + "login.php?returnto=%2F";
        private string LoginUrl => Settings.BaseUrl + "takelogin.php";
        private string BrowseUrl => Settings.BaseUrl + "torrent/browse.php";
        private string SearchUrl => Settings.BaseUrl + "torrent/br_process.php";
        private string DownloadUrl => Settings.BaseUrl + "torrent/download.php";

        private readonly ICached<TVStoreImdbMap> _imdbMapCache;
        private readonly ICached<string> _fileNameCache;
        private SearchCriteriaBase _currentCriteria;

        public TVStore(
            IIndexerHttpClient httpClient,
            IEventAggregator eventAggregator,
            IIndexerStatusService indexerStatusService,
            IConfigService configService,
            Logger logger,
            ICacheManager cacheManager)
            : base(httpClient, eventAggregator, indexerStatusService, configService, logger)
        {
            _imdbMapCache = cacheManager.GetCache<TVStoreImdbMap>(GetType(), "ImdbMap");
            _fileNameCache = cacheManager.GetCache<string>(GetType(), "TorrentFileNames");
        }

        public override IIndexerRequestGenerator GetRequestGenerator()
        {
            return new TVStoreRequestGenerator(Settings, () => _imdbMapCache.Find(Settings.BaseUrl));
        }

        public override IParseIndexerResponse GetParser()
        {
            return new TVStoreParser(
                DownloadUrl,
                () => _imdbMapCache.Find(Settings.BaseUrl),
                _fileNameCache,
                FetchToggleAsync,
                FetchPageByNumberAsync);
        }

        protected override async Task<IndexerPageableQueryResult> FetchReleases(
            Func<IIndexerRequestGenerator, IndexerPageableRequestChain> pageableRequestChainSelector,
            SearchCriteriaBase searchCriteria,
            bool isRecent = false)
        {
            var previousCriteria = _currentCriteria;
            _currentCriteria = searchCriteria;

            try
            {
                if (searchCriteria is TvSearchCriteria or MovieSearchCriteria)
                {
                    var isImdbSearch = (searchCriteria is TvSearchCriteria tv && tv.ImdbId.IsNotNullOrWhiteSpace()) ||
                                       (searchCriteria is MovieSearchCriteria movie && movie.ImdbId.IsNotNullOrWhiteSpace());

                    var imdbErrorResult = await TryPopulateImdbMapAsync(isImdbSearch);
                    if (imdbErrorResult != null)
                    {
                        return imdbErrorResult;
                    }
                }

                return await base.FetchReleases(pageableRequestChainSelector, searchCriteria, isRecent);
            }
            finally
            {
                _currentCriteria = previousCriteria;
            }
        }

        private async Task<IndexerPageableQueryResult> TryPopulateImdbMapAsync(bool isImdbSearch)
        {
            var result = new IndexerPageableQueryResult();
            var minimumBackoff = TimeSpan.FromHours(1);

            try
            {
                await GetImdbMapAsync();
                return null;
            }
            catch (Exception ex) when (!isImdbSearch)
            {
                _logger.Warn(ex, "Failed to populate TV Store IMDb map from [{0}]; continuing without IMDb mapping.", BrowseUrl);
                return null;
            }
            catch (WebException webException)
            {
                if (webException.Status is WebExceptionStatus.NameResolutionFailure or WebExceptionStatus.ConnectFailure)
                {
                    _indexerStatusService.RecordConnectionFailure(Definition.Id);
                }
                else
                {
                    _indexerStatusService.RecordFailure(Definition.Id);
                }

                _logger.Warn(webException, "{0} {1} {2}", this, BrowseUrl, webException.Message);
            }
            catch (TooManyRequestsException ex)
            {
                result.Queries.Add(new IndexerQueryResult { Response = ex.Response });
                var retryTime = ex.RetryAfter != TimeSpan.Zero ? ex.RetryAfter : minimumBackoff;
                _indexerStatusService.RecordFailure(Definition.Id, retryTime);
                _logger.Warn(ex, "Request Limit reached for {0}. Disabled for {1}", this, retryTime);
            }
            catch (HttpException ex)
            {
                result.Queries.Add(new IndexerQueryResult { Response = ex.Response });
                _indexerStatusService.RecordFailure(Definition.Id);
                _logger.Warn(ex, "{0} {1}", this, ex.Message);
            }
            catch (RequestLimitReachedException ex)
            {
                result.Queries.Add(new IndexerQueryResult { Response = ex.Response.HttpResponse });
                _indexerStatusService.RecordFailure(Definition.Id, minimumBackoff);
                _logger.Warn(ex, "Request Limit reached for {0}. Disabled for {1}", this, minimumBackoff);
            }
            catch (IndexerAuthException ex)
            {
                _indexerStatusService.RecordFailure(Definition.Id);
                _logger.Warn(ex, "Invalid Credentials for {0} [{1}]", this, BrowseUrl);
            }
            catch (CloudFlareProtectionException ex)
            {
                result.Queries.Add(new IndexerQueryResult { Response = ex.Response });
                _indexerStatusService.RecordFailure(Definition.Id);
                ex.WithData("FeedUrl", BrowseUrl);
                _logger.Error(ex, "Cloudflare protection detected for [{0}], Flaresolverr may be required.", this);
            }
            catch (IndexerException ex)
            {
                result.Queries.Add(new IndexerQueryResult { Response = ex.Response.HttpResponse });
                _indexerStatusService.RecordFailure(Definition.Id);
                _logger.Warn(ex, "{0}", BrowseUrl);
            }
            catch (HttpRequestException)
            {
                _indexerStatusService.RecordFailure(Definition.Id);
                _logger.Warn("Unable to connect to indexer [{0}]. This is typically caused by DNS/SSL issues.", BrowseUrl);
            }
            catch (TaskCanceledException)
            {
                _indexerStatusService.RecordFailure(Definition.Id);
                _logger.Warn("Unable to connect to indexer, possibly due to a timeout. [{0}]", BrowseUrl);
            }
            catch (Exception ex)
            {
                _indexerStatusService.RecordFailure(Definition.Id);
                ex.WithData("FeedUrl", BrowseUrl);
                _logger.Error(ex, "An error occurred while processing TV Store IMDb map. [{0}]", BrowseUrl);
            }

            return result;
        }

        protected override async Task<IndexerQueryResult> FetchPage(IndexerRequest request, IParseIndexerResponse parser)
        {
            var response = await FetchIndexerResponse(request);

            try
            {
                var limit = _currentCriteria?.Limit is > 0
                    ? _currentCriteria.Limit.Value
                    : (_currentCriteria == null ? 20 : 100);
                var offset = _currentCriteria?.Offset is > 0 ? _currentCriteria.Offset.Value : 0;

                var releases = parser is TVStoreParser tvStoreParser
                    ? await tvStoreParser.ParseResponseAsync(response, limit, offset)
                    : parser.ParseResponse(response).ToList();

                if (releases.Count == 0)
                {
                    _logger.Trace("No releases found. Response: {0}", response.Content);
                }

                return new IndexerQueryResult
                {
                    Releases = releases,
                    Response = response.HttpResponse
                };
            }
            catch (Exception ex)
            {
                ex.WithData(response.HttpResponse, 128 * 1024);
                _logger.Trace("Unexpected Response content ({0} bytes): {1}", response.HttpResponse.ResponseData.Length, response.HttpResponse.Content);
                throw;
            }
        }

        internal async Task<TVStoreImdbMap> GetImdbMapAsync()
        {
            _imdbMapCache.ClearExpired();

            var cached = _imdbMapCache.Find(Settings.BaseUrl);
            if (cached != null)
            {
                return cached;
            }

            var response = await FetchIndexerResponse(new IndexerRequest(BrowseUrl, HttpAccept.Html));
            if (response.HttpResponse.HasHttpError)
            {
                throw new HttpException(response.Request.HttpRequest, response.HttpResponse);
            }

            var internalToImdb = new Dictionary<int, int>();
            var imdbToInternal = new Dictionary<int, int>();

            foreach (Match match in SeriesInfoMatchRegex().Matches(response.Content ?? string.Empty))
            {
                var internalId = int.Parse(match.Groups["seriesID"].Value, CultureInfo.InvariantCulture);
                var imdbId = int.Parse(match.Groups["ImdbId"].Value, CultureInfo.InvariantCulture);
                internalToImdb[internalId] = imdbId;
                imdbToInternal[imdbId] = internalId;
            }

            if (internalToImdb.Count == 0)
            {
                throw new IndexerException(response, "Unable to parse TV Store IMDb map from browse.php.");
            }

            var map = new TVStoreImdbMap(internalToImdb, imdbToInternal);
            _imdbMapCache.Set(Settings.BaseUrl, map, ImdbMapCacheLifetime);

            return map;
        }

        internal async Task<IndexerResponse> FetchToggleAsync(string torrentId)
        {
            var queryParams = new NameValueCollection
            {
                { "func", "getToggle" },
                { "w", "F" },
                { "pg", "0" },
                { "id", torrentId },
                { "now", DateTimeUtil.DateTimeToUnixTimestamp(DateTime.UtcNow).ToString(CultureInfo.InvariantCulture) }
            };

            var request = new HttpRequestBuilder($"{SearchUrl}?{queryParams.GetQueryString()}")
                .Accept(new HttpAccept("text/plain, */*"))
                .WithRateLimit(ToggleRateLimit.TotalSeconds)
                .Build();

            request.SuppressHttpError = true;
            request.Encoding ??= Encoding;

            if (Settings?.BaseSettings is { QueryTimeout: > 0 } baseSettings)
            {
                request.RequestTimeout = TimeSpan.FromSeconds(Math.Clamp(baseSettings.QueryTimeout.Value, IndexerBaseSettings.MinQueryTimeout, IndexerBaseSettings.MaxQueryTimeout));
            }

            var originalUrl = request.Url;
            var cookies = GetCookies() ?? Cookies;
            if (cookies != null)
            {
                foreach (var cookie in cookies)
                {
                    request.Cookies[cookie.Key] = cookie.Value;
                }
            }

            var response = await RetryStrategy
                .ExecuteAsync(static async (state, _) => await state._httpClient.ExecuteProxiedAsync(state.request, state.Definition), (_httpClient, request, Definition))
                .ConfigureAwait(false);

            var indexerRequest = new IndexerRequest(request);

            if (CheckIfLoginNeeded(response))
            {
                _logger.Trace("Attempting to re-auth based on TV Store getToggle response");

                await DoLogin();

                request.Url = originalUrl;
                ModifyRequest(indexerRequest);

                response = await _httpClient.ExecuteProxiedAsync(request, Definition);
            }

            if (CloudFlareDetectionService.IsCloudflareProtected(response))
            {
                throw new CloudFlareProtectionException(response);
            }

            if (response.HasHttpError)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    throw new TooManyRequestsException(request, response);
                }

                if (response.HasHttpServerError)
                {
                    throw new HttpException(request, response);
                }
            }

            var updatedCookies = new Dictionary<string, string>(request.Cookies);
            foreach (var cookie in response.GetCookies())
            {
                updatedCookies[cookie.Key] = cookie.Value;
            }

            UpdateCookies(updatedCookies, DateTime.Now.AddDays(30));

            return new IndexerResponse(indexerRequest, response);
        }

        internal Task<IndexerResponse> FetchPageByNumberAsync(IndexerRequest initialRequest, int page)
        {
            var parsed = QueryHelpers.ParseQuery(initialRequest.Url.Query);
            var queryParams = new NameValueCollection();

            foreach (var pair in parsed)
            {
                foreach (var value in pair.Value)
                {
                    queryParams.Add(pair.Key, value);
                }
            }

            queryParams["page"] = page.ToString(CultureInfo.InvariantCulture);

            var pageRequest = new IndexerRequest($"{SearchUrl}?{queryParams.GetQueryString()}", new HttpAccept("text/plain, */*"));
            return FetchIndexerResponse(pageRequest);
        }

        protected override async Task DoLogin()
        {
            var loginPageRequest = new HttpRequestBuilder(LoginPageUrl)
            {
                AllowAutoRedirect = true
            }.Build();

            var loginPage = await ExecuteAuth(loginPageRequest);

            var authLoginRequest = new HttpRequestBuilder(LoginUrl)
            {
                LogResponseContent = true,
                AllowAutoRedirect = true
            }
                .Post()
                .SetCookies(loginPage.GetCookies())
                .AddFormParameter("username", Settings.Username)
                .AddFormParameter("password", Settings.Password)
                .AddFormParameter("back", "/")
                .AddFormParameter("logout", "1")
                .SetHeader("Content-Type", "application/x-www-form-urlencoded")
                .SetHeader("Referer", Settings.BaseUrl)
                .Build();

            var response = await ExecuteAuth(authLoginRequest);

            if (response.Content?.Contains("Főoldal") != true)
            {
                throw new IndexerAuthException("Error while trying to login.");
            }

            UpdateCookies(response.GetCookies(), DateTime.Now.AddDays(30));

            _logger.Debug("TV Store authentication succeeded.");
        }

        protected override bool CheckIfLoginNeeded(HttpResponse httpResponse)
        {
            if (httpResponse.StatusCode == HttpStatusCode.Unauthorized)
            {
                return true;
            }

            if (httpResponse.HasHttpRedirect && httpResponse.RedirectUrl.ContainsIgnoreCase("login"))
            {
                return true;
            }

            if (httpResponse.Content?.ContainsIgnoreCase("takelogin.php") == true ||
                httpResponse.Content?.ContainsIgnoreCase("login.php") == true)
            {
                return true;
            }

            var url = httpResponse.Request?.Url;
            if (url != null && url.Path.ContainsIgnoreCase("br_process.php"))
            {
                if (url.Query.ContainsIgnoreCase("func=getToggle"))
                {
                    return string.IsNullOrWhiteSpace(httpResponse.Content);
                }

                if (!IsValidSearchPayload(httpResponse.Content))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsValidSearchPayload(string content)
        {
            if (string.IsNullOrEmpty(content))
            {
                return false;
            }

            var separatorIndex = content.IndexOf('\\');
            if (separatorIndex <= 0)
            {
                return false;
            }

            return int.TryParse(content.AsSpan(0, separatorIndex), NumberStyles.None, CultureInfo.InvariantCulture, out _);
        }

        private static IndexerCapabilities SetCapabilities()
        {
            var caps = new IndexerCapabilities
            {
                TvSearchParams = new List<TvSearchParam>
                {
                    TvSearchParam.Q, TvSearchParam.Season, TvSearchParam.Ep, TvSearchParam.ImdbId
                },
                MovieSearchParams = new List<MovieSearchParam>
                {
                    MovieSearchParam.Q, MovieSearchParam.ImdbId
                }
            };

            caps.Categories.AddCategoryMapping(1, NewznabStandardCategory.TV);
            caps.Categories.AddCategoryMapping(2, NewznabStandardCategory.TVHD);
            caps.Categories.AddCategoryMapping(3, NewznabStandardCategory.TVSD);
            caps.Categories.AddCategoryMapping(4, NewznabStandardCategory.TVUHD);

            return caps;
        }
    }

    internal sealed class TVStoreImdbMap
    {
        public TVStoreImdbMap(IReadOnlyDictionary<int, int> internalToImdb, IReadOnlyDictionary<int, int> imdbToInternal)
        {
            InternalToImdb = internalToImdb;
            ImdbToInternal = imdbToInternal;
        }

        public IReadOnlyDictionary<int, int> InternalToImdb { get; }
        public IReadOnlyDictionary<int, int> ImdbToInternal { get; }
    }

    public partial class TVStoreRequestGenerator : IIndexerRequestGenerator
    {
        [GeneratedRegex(@"(?<![A-Za-z0-9])S(?<season>\d{1,3})(?:E(?<episode>\d{1,3}))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex SeriesInfoSearchRegex();

        private readonly UserPassTorrentBaseSettings _settings;
        private readonly Func<TVStoreImdbMap> _getImdbMap;

        internal TVStoreRequestGenerator(UserPassTorrentBaseSettings settings, Func<TVStoreImdbMap> getImdbMap)
        {
            _settings = settings;
            _getImdbMap = getImdbMap;
        }

        public Func<IDictionary<string, string>> GetCookies { get; set; }
        public Action<IDictionary<string, string>, DateTime?> CookiesUpdater { get; set; }

        public IndexerPageableRequestChain GetSearchRequests(MovieSearchCriteria searchCriteria)
        {
            var pageableRequests = new IndexerPageableRequestChain();
            pageableRequests.Add(GetRequests(searchCriteria.SanitizedSearchTerm, null, null, searchCriteria.ImdbId));
            return pageableRequests;
        }

        public IndexerPageableRequestChain GetSearchRequests(MusicSearchCriteria searchCriteria)
        {
            return new IndexerPageableRequestChain();
        }

        public IndexerPageableRequestChain GetSearchRequests(TvSearchCriteria searchCriteria)
        {
            var pageableRequests = new IndexerPageableRequestChain();
            pageableRequests.Add(GetRequests(searchCriteria.SanitizedSearchTerm, searchCriteria.Season, searchCriteria.Episode, searchCriteria.ImdbId));
            return pageableRequests;
        }

        public IndexerPageableRequestChain GetSearchRequests(BookSearchCriteria searchCriteria)
        {
            return new IndexerPageableRequestChain();
        }

        public IndexerPageableRequestChain GetSearchRequests(BasicSearchCriteria searchCriteria)
        {
            var pageableRequests = new IndexerPageableRequestChain();
            pageableRequests.Add(GetRequests(searchCriteria.SanitizedSearchTerm, null, null, null));
            return pageableRequests;
        }

        private IEnumerable<IndexerRequest> GetRequests(string sanitizedSearchTerm, int? season, string episode, string imdbId)
        {
            var queryParams = new NameValueCollection
            {
                { "now", DateTimeUtil.DateTimeToUnixTimestamp(DateTime.UtcNow).ToString(CultureInfo.InvariantCulture) },
                { "p", "1" }
            };

            if (imdbId.IsNotNullOrWhiteSpace())
            {
                var parsedImdbId = ParseUtil.GetImdbId(imdbId);
                var imdbMap = _getImdbMap?.Invoke();

                if (!parsedImdbId.HasValue || imdbMap == null || !imdbMap.ImdbToInternal.TryGetValue(parsedImdbId.Value, out var internalId))
                {
                    yield break;
                }

                queryParams.Add("g", internalId.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                queryParams.Add("g", "0");

                var searchString = sanitizedSearchTerm ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(searchString) && season is null or 0 && episode.IsNullOrWhiteSpace())
                {
                    var searchMatch = SeriesInfoSearchRegex().Match(searchString);
                    if (searchMatch.Success)
                    {
                        season = int.Parse(searchMatch.Groups["season"].Value, CultureInfo.InvariantCulture);
                        episode = searchMatch.Groups["episode"].Success
                            ? $"{int.Parse(searchMatch.Groups["episode"].Value, CultureInfo.InvariantCulture):00}"
                            : null;
                        searchString = searchString.Remove(searchMatch.Index, searchMatch.Length).Trim();
                    }
                }

                var plainTextBytes = Encoding.UTF8.GetBytes(searchString);
                queryParams.Add("c", Convert.ToBase64String(plainTextBytes));
            }

            if (season is > 0)
            {
                queryParams.Add("s", season.Value.ToString(CultureInfo.InvariantCulture));

                if (episode.IsNotNullOrWhiteSpace())
                {
                    queryParams.Add("e", episode);
                }
            }

            yield return new IndexerRequest($"{_settings.BaseUrl}torrent/br_process.php?{queryParams.GetQueryString()}", new HttpAccept("text/plain, */*"));
        }
    }

    public partial class TVStoreParser : IParseIndexerResponse
    {
        private const int FieldsPerTorrent = 27;
        private static readonly TimeSpan FileNameCacheLifetime = TimeSpan.FromDays(7);

        [GeneratedRegex(@"\.\w{3}$", RegexOptions.Compiled)]
        private static partial Regex FileExtensionRegex();

        [GeneratedRegex(@"(?<=S\d+)E\d{2,3}", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex SeasonPackEpisodeRegex();

        [GeneratedRegex(@"\b(?:(?<bluray>BluRay|Blu-Ray|HDDVD|BD)|(?<webdl>WEB[-_. ]DL|WEBDL|WebRip|iTunesHD|WebHD)|(?<hdtv>HDTV)|(?<bdrip>BDRip)|(?<brrip>BRRip)|(?<dvd>DVD|DVDRip|NTSC|PAL|xvidvd)|(?<dsr>WS[-_. ]DSR|DSR)|(?<pdtv>PDTV)|(?<sdtv>SDTV)|(?<tvrip>TVRip))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex SourceRegex();

        [GeneratedRegex(@"\b(?<rawhd>TrollHD|RawHD|1080i[-_. ]HDTV|Raw[-_. ]HD|MPEG[-_. ]?2)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex RawHdRegex();

        [GeneratedRegex(@"\b(?:(?<q480p>480p|640x480|848x480)|(?<q576p>576p)|(?<q720p>720p|1280x720)|(?<q1080p>1080p|1920x1080)|(?<q2160p>2160p|3840x2160|uhd))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex ResolutionRegex();

        [GeneratedRegex(@"\b(?:(?<x264>x264)|(?<h264>h264)|(?<xvidhd>XvidHD)|(?<xvid>Xvid)|(?<divx>divx))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex CodecRegex();

        [GeneratedRegex(@"hr[-_. ]ws", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex HighDefPdtvRegex();

        private readonly string _downloadUrl;
        private readonly Func<TVStoreImdbMap> _getImdbMap;
        private readonly ICached<string> _fileNameCache;
        private readonly Func<string, Task<IndexerResponse>> _fetchToggleAsync;
        private readonly Func<IndexerRequest, int, Task<IndexerResponse>> _fetchPageAsync;

        internal TVStoreParser(
            string downloadUrl,
            Func<TVStoreImdbMap> getImdbMap,
            ICached<string> fileNameCache,
            Func<string, Task<IndexerResponse>> fetchToggleAsync,
            Func<IndexerRequest, int, Task<IndexerResponse>> fetchPageAsync)
        {
            _downloadUrl = downloadUrl;
            _getImdbMap = getImdbMap;
            _fileNameCache = fileNameCache;
            _fetchToggleAsync = fetchToggleAsync;
            _fetchPageAsync = fetchPageAsync;
        }

        public Action<IDictionary<string, string>, DateTime?> CookiesUpdater { get; set; }

        public IList<ReleaseInfo> ParseResponse(IndexerResponse indexerResponse)
        {
            throw new NotSupportedException("Use ParseResponseAsync via TVStore.FetchPage.");
        }

        public async Task<IList<ReleaseInfo>> ParseResponseAsync(IndexerResponse response, int limit, int offset)
        {
            var content = response.Content ?? string.Empty;
            var splits = content.Split('\\');

            if (splits.Length < 3 ||
                !int.TryParse(splits[0], NumberStyles.None, CultureInfo.InvariantCulture, out var totalFound) ||
                !int.TryParse(splits[1], NumberStyles.None, CultureInfo.InvariantCulture, out var torrentPerPage))
            {
                throw new IndexerException(response, "Malformed TV Store search response.");
            }

            if (totalFound <= 0 || torrentPerPage <= 0 || offset >= totalFound)
            {
                return Array.Empty<ReleaseInfo>();
            }

            _fileNameCache.ClearExpired();

            var releases = new List<ReleaseInfo>();
            var startPage = (offset / torrentPerPage) + 1;
            var previouslyParsedOnPage = offset % torrentPerPage;
            var pages = ((totalFound - 1) / torrentPerPage) + 1;

            if (startPage == 1)
            {
                releases.AddRange(await ParsePageRowsAsync(response, releases.Count, limit, previouslyParsedOnPage));
                previouslyParsedOnPage = 0;
                startPage++;
            }

            for (var page = startPage; page <= pages && releases.Count < limit; page++)
            {
                var pageResponse = await _fetchPageAsync(response.Request, page);
                var pageReleases = await ParsePageRowsAsync(pageResponse, releases.Count, limit, previouslyParsedOnPage);
                if (pageReleases.Count == 0)
                {
                    break;
                }

                releases.AddRange(pageReleases);
                previouslyParsedOnPage = 0;
            }

            return releases;
        }

        public static double CalculateUploadFactor(DateTime publishDate, bool isSeasonPack, DateTime? referenceNow = null)
        {
            var dd = ((referenceNow ?? DateTime.Now) - publishDate).Days;

            if (isSeasonPack)
            {
                if (dd >= 90)
                {
                    return 4;
                }

                if (dd >= 30)
                {
                    return 2;
                }

                if (dd >= 14)
                {
                    return 1.5;
                }
            }
            else
            {
                if (dd >= 60)
                {
                    return 2;
                }

                if (dd >= 30)
                {
                    return 1.5;
                }
            }

            return 1;
        }

        public static IndexerCategory ParseTvShowCategory(string title)
        {
            var normalizedName = (title ?? string.Empty).Trim().Replace('_', ' ').Trim().ToLowerInvariant();

            var sourceMatch = SourceRegex().Match(normalizedName);
            var resolutionMatch = ResolutionRegex().Match(normalizedName);
            var codecMatch = CodecRegex().Match(normalizedName);

            if (resolutionMatch.Groups["q2160p"].Success)
            {
                return NewznabStandardCategory.TVUHD;
            }

            if (sourceMatch.Groups["webdl"].Success)
            {
                if (resolutionMatch.Groups["q1080p"].Success || resolutionMatch.Groups["q720p"].Success)
                {
                    return NewznabStandardCategory.TVHD;
                }

                if (resolutionMatch.Groups["q480p"].Success)
                {
                    return NewznabStandardCategory.TVSD;
                }
            }

            if (RawHdRegex().IsMatch(normalizedName))
            {
                return NewznabStandardCategory.TVHD;
            }

            if (sourceMatch.Groups["hdtv"].Success)
            {
                return resolutionMatch.Groups["q1080p"].Success || resolutionMatch.Groups["q720p"].Success
                    ? NewznabStandardCategory.TVHD
                    : NewznabStandardCategory.TVSD;
            }

            if (sourceMatch.Groups["bluray"].Success || sourceMatch.Groups["bdrip"].Success || sourceMatch.Groups["brrip"].Success)
            {
                if (codecMatch.Groups["xvid"].Success || codecMatch.Groups["divx"].Success)
                {
                    return NewznabStandardCategory.TVSD;
                }

                if (resolutionMatch.Groups["q1080p"].Success || resolutionMatch.Groups["q720p"].Success)
                {
                    return NewznabStandardCategory.TVHD;
                }

                if (resolutionMatch.Groups["q480p"].Success || resolutionMatch.Groups["q576p"].Success)
                {
                    return NewznabStandardCategory.TVSD;
                }
            }

            if (sourceMatch.Groups["dvd"].Success)
            {
                return NewznabStandardCategory.TVSD;
            }

            if (sourceMatch.Groups["pdtv"].Success || sourceMatch.Groups["sdtv"].Success || sourceMatch.Groups["dsr"].Success || sourceMatch.Groups["tvrip"].Success)
            {
                return HighDefPdtvRegex().IsMatch(normalizedName)
                    ? NewznabStandardCategory.TVHD
                    : NewznabStandardCategory.TVSD;
            }

            return NewznabStandardCategory.TV;
        }

        private async Task<List<ReleaseInfo>> ParsePageRowsAsync(IndexerResponse pageResponse, int alreadyFound, int limit, int previouslyParsedOnPage)
        {
            var releases = new List<ReleaseInfo>();
            var parameters = (pageResponse.Content ?? string.Empty).Split('\\');

            if (parameters.Length < 3 ||
                !int.TryParse(parameters[2], NumberStyles.None, CultureInfo.InvariantCulture, out var torrentsThisPage))
            {
                throw new IndexerException(pageResponse, "Malformed TV Store search page response.");
            }

            var maxTorrents = Math.Min(torrentsThisPage - previouslyParsedOnPage, limit - alreadyFound);
            if (maxTorrents <= 0)
            {
                return releases;
            }

            var rows = parameters.Skip(3)
                .Select((value, index) => (index, value))
                .GroupBy(n => n.index / FieldsPerTorrent)
                .Select(entry => entry.Select(item => item.value).ToList())
                .Where(row => row.Count >= 23)
                .Skip(previouslyParsedOnPage)
                .Take(maxTorrents);

            var imdbMap = _getImdbMap?.Invoke();
            var htmlParser = new HtmlParser();

            foreach (var row in rows)
            {
                var torrentId = row[(int)TorrentParts.TorrentId];
                var internalId = int.Parse(row[(int)TorrentParts.InternalId], CultureInfo.InvariantCulture);
                var episodeInfo = row[(int)TorrentParts.EpisodeInfo];
                var isSeasonPack = episodeInfo.Contains("évad");
                var downloadUrl = _downloadUrl + "?id=" + torrentId;

                using var dom = htmlParser.ParseDocument(row[(int)TorrentParts.Genre]);
                var genreText = (dom.Body?.TextContent ?? string.Empty).Replace("\xA0", string.Empty).Trim();
                var genres = genreText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

                var imdbId = imdbMap != null && imdbMap.InternalToImdb.TryGetValue(internalId, out var mappedImdb)
                    ? mappedImdb
                    : 0;
                var files = int.Parse(row[(int)TorrentParts.Files], CultureInfo.InvariantCulture);
                var size = long.Parse(row[(int)TorrentParts.SizeBytes], CultureInfo.InvariantCulture);
                var seeders = int.Parse(row[(int)TorrentParts.Seeders], CultureInfo.InvariantCulture);
                var leechers = int.Parse(row[(int)TorrentParts.Leechers], CultureInfo.InvariantCulture);
                var grabs = int.Parse(row[(int)TorrentParts.Grabs], CultureInfo.InvariantCulture);
                var publishDate = DateTime.Parse(row[(int)TorrentParts.PublishDate], CultureInfo.InvariantCulture);

                var firstFileName = await ResolveFirstFileNameAsync(torrentId, isSeasonPack);

                releases.Add(new TorrentInfo
                {
                    Title = firstFileName,
                    DownloadUrl = downloadUrl,
                    Guid = downloadUrl,
                    PublishDate = publishDate,
                    Files = files,
                    Size = size,
                    Categories = new[] { ParseTvShowCategory(firstFileName) },
                    Seeders = seeders,
                    Peers = leechers + seeders,
                    Grabs = grabs,
                    Description = genreText,
                    Genres = genres,
                    MinimumRatio = 1,
                    MinimumSeedTime = 172800,
                    DownloadVolumeFactor = 0,
                    UploadVolumeFactor = CalculateUploadFactor(publishDate, isSeasonPack),
                    ImdbId = imdbId
                });
            }

            return releases;
        }

        private async Task<string> ResolveFirstFileNameAsync(string torrentId, bool isSeasonPack)
        {
            var cached = _fileNameCache.Find(torrentId);
            if (cached != null)
            {
                return cached;
            }

            var toggleResponse = await _fetchToggleAsync(torrentId);
            var parts = (toggleResponse.Content ?? string.Empty).Split(new[] { @"\\" }, StringSplitOptions.None);
            if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1]))
            {
                throw new IndexerException(toggleResponse, "Malformed getToggle response for torrent {0}.", torrentId);
            }

            var firstFileName = FileExtensionRegex().Replace(parts[1], string.Empty);
            if (isSeasonPack)
            {
                firstFileName = SeasonPackEpisodeRegex().Replace(firstFileName, string.Empty);
            }

            _fileNameCache.Set(torrentId, firstFileName, FileNameCacheLifetime);

            return firstFileName;
        }

        private enum TorrentParts
        {
            InternalId = 1,
            TorrentId = 2,
            EpisodeInfo = 3,
            PublishDate = 6,
            Genre = 7,
            Files = 10,
            SizeBytes = 11,
            Seeders = 20,
            Leechers = 21,
            Grabs = 22
        }
    }
}
