using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using FluentValidation.Results;
using MonoTorrent;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Http.CloudFlare;
using NzbDrone.Core.Indexers.Events;
using NzbDrone.Core.Indexers.Exceptions;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Validation;
using Polly;
using Polly.Retry;

namespace NzbDrone.Core.Indexers
{
    public abstract class HttpIndexerBase<TSettings> : IndexerBase<TSettings>
        where TSettings : IIndexerSettings, new()
    {
        protected const int MaxNumResultsPerQuery = 1000;
        private const int MaxRedirects = 5;
        private const int MaxDownloadWaitSeconds = 120;

        protected readonly IIndexerHttpClient _httpClient;
        protected readonly IEventAggregator _eventAggregator;

        protected ResiliencePipeline<HttpResponse> RetryStrategy => new ResiliencePipelineBuilder<HttpResponse>()
            .AddRetry(new RetryStrategyOptions<HttpResponse>
            {
                ShouldHandle = static args => args.Outcome switch
                {
                    { Result.HasHttpServerError: true } => PredicateResult.True(),
                    { Result.StatusCode: HttpStatusCode.RequestTimeout } => PredicateResult.True(),
                    { Exception: HttpException { Response.HasHttpServerError: true } } => PredicateResult.True(),
                    _ => PredicateResult.False()
                },
                Delay = RateLimit,
                MaxRetryAttempts = 2,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                OnRetry = args =>
                {
                    var exception = args.Outcome.Exception;

                    if (exception is not null)
                    {
                        _logger.Warn(exception, "Request for {0} failed with exception '{1}'. Retrying in {2}s.", Definition.Name, exception.Message, args.RetryDelay.TotalSeconds);
                    }
                    else
                    {
                        _logger.Warn("Request for {0} failed with status {1}. Retrying in {2}s.", Definition.Name, args.Outcome.Result?.StatusCode, args.RetryDelay.TotalSeconds);
                    }

                    return default;
                }
            })
            .Build();

        public IDictionary<string, string> Cookies { get; set; }

        public override bool SupportsRss => true;
        public override bool SupportsSearch => true;
        public override bool SupportsRedirect => false;
        public override bool SupportsPagination => false;

        public override Encoding Encoding => Encoding.UTF8;
        public override string Language => "en-US";
        public override string[] LegacyUrls => Array.Empty<string>();

        public override bool FollowRedirect => false;
        public override IndexerCapabilities Capabilities { get; protected set; }
        public virtual int PageSize => 0;
        public virtual TimeSpan RateLimit => TimeSpan.FromSeconds(2);

        public abstract IIndexerRequestGenerator GetRequestGenerator();
        public abstract IParseIndexerResponse GetParser();

        public HttpIndexerBase(IIndexerHttpClient httpClient, IEventAggregator eventAggregator, IIndexerStatusService indexerStatusService, IConfigService configService, Logger logger)
            : base(indexerStatusService, configService, logger)
        {
            _httpClient = httpClient;
            _eventAggregator = eventAggregator;
        }

        public override Task<IndexerPageableQueryResult> Fetch(MovieSearchCriteria searchCriteria)
        {
            if (!SupportsSearch && !SupportsRss)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            if (!SupportsPagination && searchCriteria.Offset is > 0)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            var caps = GetCapabilities();

            if ((searchCriteria.ImdbId.IsNotNullOrWhiteSpace() && !caps.MovieSearchImdbAvailable) ||
                (searchCriteria.TmdbId.HasValue && !caps.MovieSearchTmdbAvailable) ||
                (searchCriteria.TraktId.HasValue && !caps.MovieSearchTraktAvailable) ||
                (searchCriteria.DoubanId.HasValue && !caps.MovieSearchDoubanAvailable) ||
                (searchCriteria.Genre.IsNotNullOrWhiteSpace() && !caps.MovieSearchGenreAvailable) ||
                (searchCriteria.Year.HasValue && !caps.MovieSearchYearAvailable))
            {
                _logger.Debug("Movie search skipped due to unsupported capabilities used: {0}", Definition.Name);

                return Task.FromResult(new IndexerPageableQueryResult());
            }

            return FetchReleases(g => SetCookieFunctions(g).GetSearchRequests(searchCriteria), searchCriteria);
        }

        public override Task<IndexerPageableQueryResult> Fetch(MusicSearchCriteria searchCriteria)
        {
            if (!SupportsSearch && !SupportsRss)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            if (!SupportsPagination && searchCriteria.Offset is > 0)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            var caps = GetCapabilities();

            if ((searchCriteria.Album.IsNotNullOrWhiteSpace() && !caps.MusicSearchAlbumAvailable) ||
                (searchCriteria.Artist.IsNotNullOrWhiteSpace() && !caps.MusicSearchArtistAvailable) ||
                (searchCriteria.Label.IsNotNullOrWhiteSpace() && !caps.MusicSearchLabelAvailable) ||
                (searchCriteria.Track.IsNotNullOrWhiteSpace() && !caps.MusicSearchTrackAvailable) ||
                (searchCriteria.Genre.IsNotNullOrWhiteSpace() && !caps.MusicSearchGenreAvailable) ||
                (searchCriteria.Year.HasValue && !caps.MusicSearchYearAvailable))
            {
                _logger.Debug("Music search skipped due to unsupported capabilities used: {0}", Definition.Name);

                return Task.FromResult(new IndexerPageableQueryResult());
            }

            return FetchReleases(g => SetCookieFunctions(g).GetSearchRequests(searchCriteria), searchCriteria);
        }

        public override Task<IndexerPageableQueryResult> Fetch(TvSearchCriteria searchCriteria)
        {
            if (!SupportsSearch && !SupportsRss)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            if (!SupportsPagination && searchCriteria.Offset is > 0)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            var caps = GetCapabilities();

            if ((searchCriteria.ImdbId.IsNotNullOrWhiteSpace() && !caps.TvSearchImdbAvailable) ||
                (searchCriteria.TvdbId.HasValue && !caps.TvSearchTvdbAvailable) ||
                (searchCriteria.RId.HasValue && !caps.TvSearchTvRageAvailable) ||
                (searchCriteria.TvMazeId.HasValue && !caps.TvSearchTvMazeAvailable) ||
                (searchCriteria.TraktId.HasValue && !caps.TvSearchTraktAvailable) ||
                (searchCriteria.TmdbId.HasValue && !caps.TvSearchTmdbAvailable) ||
                (searchCriteria.DoubanId.HasValue && !caps.TvSearchDoubanAvailable) ||
                (searchCriteria.Genre.IsNotNullOrWhiteSpace() && !caps.TvSearchGenreAvailable) ||
                (searchCriteria.Year.HasValue && !caps.TvSearchYearAvailable))
            {
                _logger.Debug("TV search skipped due to unsupported capabilities used: {0}", Definition.Name);

                return Task.FromResult(new IndexerPageableQueryResult());
            }

            return FetchReleases(g => SetCookieFunctions(g).GetSearchRequests(searchCriteria), searchCriteria);
        }

        public override Task<IndexerPageableQueryResult> Fetch(BookSearchCriteria searchCriteria)
        {
            if (!SupportsSearch && !SupportsRss)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            if (!SupportsPagination && searchCriteria.Offset is > 0)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            var caps = GetCapabilities();

            if ((searchCriteria.Title.IsNotNullOrWhiteSpace() && !caps.BookSearchTitleAvailable) ||
                (searchCriteria.Author.IsNotNullOrWhiteSpace() && !caps.BookSearchAuthorAvailable) ||
                (searchCriteria.Publisher.IsNotNullOrWhiteSpace() && !caps.BookSearchPublisherAvailable) ||
                (searchCriteria.Genre.IsNotNullOrWhiteSpace() && !caps.BookSearchGenreAvailable) ||
                (searchCriteria.Year.HasValue && !caps.BookSearchYearAvailable))
            {
                _logger.Debug("Book search skipped due to unsupported capabilities used: {0}", Definition.Name);

                return Task.FromResult(new IndexerPageableQueryResult());
            }

            return FetchReleases(g => SetCookieFunctions(g).GetSearchRequests(searchCriteria), searchCriteria);
        }

        public override Task<IndexerPageableQueryResult> Fetch(BasicSearchCriteria searchCriteria)
        {
            if (!SupportsSearch && !SupportsRss)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            if (!SupportsPagination && searchCriteria.Offset is > 0)
            {
                return Task.FromResult(new IndexerPageableQueryResult());
            }

            return FetchReleases(g => SetCookieFunctions(g).GetSearchRequests(searchCriteria), searchCriteria);
        }

        public override async Task<IndexerDownloadResponse> Download(Uri link)
        {
            Cookies = GetCookies();

            DownloadWaitPolicy waitPolicy;
            try
            {
                waitPolicy = GetDownloadWaitPolicy();
            }
            catch (WebException ex)
            {
                throw new ReleaseDownloadException("Download failed", ex);
            }

            var request = await GetDownloadRequest(link);

            if (request.Url.Scheme == "magnet")
            {
                ValidateMagnet(request.Url.FullUri);
                return new IndexerDownloadResponse(Encoding.UTF8.GetBytes(request.Url.FullUri));
            }

            if (request.RateLimit < RateLimit)
            {
                request.RateLimit = RateLimit;
            }

            request.AllowAutoRedirect = false;

            byte[] fileData;
            long elapsedTime;

            try
            {
                HttpResponse response;
                if (waitPolicy != null)
                {
                    // Configured cookies move into a single jar that is the source of truth for the whole download.
                    var downloadCookies = CreateDownloadCookieContainer(request.Cookies, new Uri(request.Url.FullUri));
                    request.Cookies.Clear();
                    request.CookieContainer = downloadCookies;

                    response = await ExecuteDownloadRequest(request, downloadCookies);
                    if (response.HasHttpError)
                    {
                        throw new HttpException(request, response, "Download request failed.");
                    }

                    request.AllowAutoRedirect = false;
                    response = await HandleDownloadWait(request, response, waitPolicy, downloadCookies);
                }
                else
                {
                    response = await _httpClient.ExecuteProxiedAsync(request, Definition);
                }

                if (waitPolicy == null && response.StatusCode is HttpStatusCode.MovedPermanently
                    or HttpStatusCode.Found
                    or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect
                    or HttpStatusCode.PermanentRedirect)
                {
                    var autoRedirectChain = new List<string> { request.Url.ToString() };

                    do
                    {
                        var redirectUrl = response.RedirectUrl;

                        _logger.Debug("Download request is being redirected to: {0}", redirectUrl);

                        if (redirectUrl.IsNullOrWhiteSpace())
                        {
                            throw new WebException("Remote website tried to redirect without providing a location.");
                        }

                        if (redirectUrl.StartsWith("magnet:"))
                        {
                            return await Download(new Uri(redirectUrl));
                        }

                        request.Url = new HttpUri(redirectUrl);
                        autoRedirectChain.Add(request.Url.ToString());

                        if (autoRedirectChain.Count > MaxRedirects)
                        {
                            throw new WebException($"Too many download redirections were attempted for {autoRedirectChain.Join(" -> ")}", WebExceptionStatus.ProtocolError);
                        }

                        response = await _httpClient.ExecuteProxiedAsync(request, Definition);
                    }
                    while (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect);
                }

                fileData = response.ResponseData;
                elapsedTime = response.ElapsedTime;

                _logger.Debug("Downloaded for release finished ({0} bytes from {1})", fileData.Length, link.AbsoluteUri);

                if (waitPolicy == null && response.Headers?.ContentType?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true)
                {
                    throw new HttpException(request, response, "Site responded with html content.");
                }

                ValidateDownloadData(fileData);
            }
            catch (HttpException ex)
            {
                if (ex.Response.StatusCode == HttpStatusCode.NotFound)
                {
                    _logger.Error(ex, "Downloading file for release failed since it no longer exists ({0})", link.AbsoluteUri);
                    throw new ReleaseUnavailableException("Download failed", ex);
                }

                if (ex.Response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    _logger.Error("API Grab Limit reached for {0}", link.AbsoluteUri);
                }
                else
                {
                    _logger.Error(ex, "Downloading for release failed ({0})", link.AbsoluteUri);
                }

                throw new ReleaseDownloadException("Download failed", ex);
            }
            catch (WebException ex)
            {
                _logger.Error(ex, "Downloading for release failed ({0})", link.AbsoluteUri);

                throw new ReleaseDownloadException("Download failed", ex);
            }
            catch (Exception ex)
            {
                _indexerStatusService.RecordFailure(Definition.Id);
                _logger.Error(ex, "Release download failed ({0})", link.AbsoluteUri);
                throw;
            }

            return new IndexerDownloadResponse(fileData, elapsedTime);
        }

        protected virtual Task<HttpRequest> GetDownloadRequest(Uri link)
        {
            var requestBuilder = new HttpRequestBuilder(link.AbsoluteUri);

            if (Cookies != null)
            {
                requestBuilder.SetCookies(Cookies);
            }

            var request = requestBuilder.Build();

            return Task.FromResult(request);
        }

        protected virtual DownloadWaitPolicy GetDownloadWaitPolicy() => null;

        protected virtual Task WaitForDownloadAsync(TimeSpan delay) => Task.Delay(delay);

        private async Task<HttpResponse> HandleDownloadWait(HttpRequest request, HttpResponse response, DownloadWaitPolicy policy, CookieContainer cookies)
        {
            var originalUri = new Uri(request.Url.FullUri);
            var redirectChain = new List<string> { originalUri.AbsoluteUri };
            var waited = false;

            while (true)
            {
                if (!HasSameOrigin(originalUri, new Uri(response.Request.Url.FullUri)))
                {
                    throw new WebException("Download response changed origin; refusing to forward authentication material.");
                }

                if (response.HasHttpError)
                {
                    throw new HttpException(request, response, "Download request failed.");
                }

                if (response.HasHttpRedirect)
                {
                    var redirectUrl = response.RedirectUrl;
                    if (redirectUrl.IsNullOrWhiteSpace())
                    {
                        throw new WebException("Remote website tried to redirect without providing a location.");
                    }

                    var redirectUri = new Uri(originalUri, redirectUrl);
                    if (!HasSameOrigin(originalUri, redirectUri))
                    {
                        throw new WebException("Cross-origin redirect rejected for configured download wait.");
                    }

                    redirectChain.Add(redirectUri.AbsoluteUri);
                    if (redirectChain.Count > MaxRedirects)
                    {
                        throw new WebException("Too many download redirections were attempted.", WebExceptionStatus.ProtocolError);
                    }

                    request.Url = new HttpUri(redirectUri.AbsoluteUri);
                    response = await ExecuteDownloadRequest(request, cookies);
                    continue;
                }

                if (waited || !IsHtml(response))
                {
                    if (waited && IsHtml(response))
                    {
                        throw new WebException("Configured download continuation returned HTML instead of torrent data.");
                    }

                    return response;
                }

                var delay = ParseDownloadWait(response.Content, policy);
                try
                {
                    await WaitForDownloadAsync(TimeSpan.FromSeconds(delay));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new WebException("Configured download wait did not complete.", ex);
                }

                waited = true;

                request.Url = new HttpUri(originalUri.AbsoluteUri);
                request.Method = HttpMethod.Get;
                request.ContentData = null;
                request.ContentSummary = null;
                request.Headers.Set("Referer", originalUri.AbsoluteUri);
                request.AllowAutoRedirect = false;

                response = await ExecuteDownloadRequest(request, cookies);
            }
        }

        /// <summary>
        /// Sends one download request with the shared cookie jar, then records what it learned.
        /// Each response is merged exactly once here, so Max-Age is evaluated when the response arrives.
        /// </summary>
        private async Task<HttpResponse> ExecuteDownloadRequest(HttpRequest request, CookieContainer cookies)
        {
            var response = await _httpClient.ExecuteProxiedAsync(request, Definition);

            // Proxies such as FlareSolverr add cookies to the request object after it was sent. Keep them.
            SyncProxyAddedCookies(request, cookies);
            MergeResponseCookieHeaders(cookies, response);

            return response;
        }

        private static void SyncProxyAddedCookies(HttpRequest request, CookieContainer cookies)
        {
            var uri = new Uri(request.Url.FullUri);
            foreach (var cookie in request.Cookies)
            {
                if (cookie.Value == null)
                {
                    continue;
                }

                try
                {
                    cookies.Add(uri, new Cookie(cookie.Key, cookie.Value, "/"));
                }
                catch (CookieException)
                {
                    // Invalid proxy cookies are ignored by the underlying HTTP layer.
                }
            }

            request.Cookies.Clear();
        }

        private static CookieContainer CreateDownloadCookieContainer(IDictionary<string, string> cookies, Uri uri)
        {
            var container = new CookieContainer();
            if (cookies == null)
            {
                return container;
            }

            foreach (var cookie in cookies)
            {
                try
                {
                    container.Add(uri, new Cookie(cookie.Key, cookie.Value ?? string.Empty, "/"));
                }
                catch (CookieException)
                {
                    // Invalid configured cookies are ignored by the underlying HTTP layer.
                }
            }

            return container;
        }

        private static void MergeResponseCookieHeaders(CookieContainer container, HttpResponse response)
        {
            var uri = new Uri(response.Request.Url.FullUri);
            foreach (var header in response.GetCookieHeaders())
            {
                try
                {
                    container.SetCookies(uri, header);
                }
                catch (CookieException)
                {
                    // Invalid response cookies are ignored by the underlying HTTP layer.
                }
            }
        }

        private static bool IsHtml(HttpResponse response)
        {
            var content = response.Content.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            return Regex.IsMatch(content, @"\A(?:<!doctype\s+html\b|<!--|<[a-z][a-z0-9:-]*(?:\s|/|>))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static bool HasSameOrigin(Uri left, Uri right)
        {
            return string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase) &&
                   left.Port == right.Port;
        }

        private static int ParseDownloadWait(string html, DownloadWaitPolicy policy)
        {
            if (html.Length > 1024 * 1024)
            {
                throw new WebException("Configured download wait page is too large to parse.");
            }

            using var document = new HtmlParser().ParseDocument(html);
            var title = document.QuerySelector("title")?.TextContent?.Trim();
            if (!string.Equals(title, policy.Title, StringComparison.OrdinalIgnoreCase))
            {
                throw new WebException("Configured download wait page marker was not recognized.");
            }

            // The value must be a complete integer literal ended by ';' on the same statement.
            // "1\n+ 120;" is therefore not read as 1, and text inside a regex literal is removed before matching.
            var assignment = new Regex($@"(?<![A-Za-z0-9_$.]){Regex.Escape(policy.DelayVariable)}\s*=(?!=|>)\s*([0-9]+)\s*;", RegexOptions.CultureInvariant);
            var matches = document.QuerySelectorAll("script")
                .SelectMany(script => assignment.Matches(StripJavaScriptCommentsAndStrings(script.TextContent)).Cast<Match>())
                .ToList();
            if (matches.Count != 1)
            {
                throw new WebException("Configured download wait page has a missing or ambiguous delay assignment.");
            }

            var value = matches[0].Groups[1].Value;
            if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
            {
                throw new WebException("Configured download wait page has an invalid delay.");
            }

            if (seconds > MaxDownloadWaitSeconds)
            {
                throw new WebException("Configured download wait delay exceeds the 120 second limit.");
            }

            return seconds;
        }

        private static string StripJavaScriptCommentsAndStrings(string script)
        {
            var result = new StringBuilder(script.Length);
            var quote = '\0';
            var regexLiteral = false;
            var regexCharacterClass = false;
            var lineComment = false;
            var blockComment = false;

            // The last significant character decides whether '/' starts a regex literal (operator position)
            // or is a division (operand position).
            var lastSignificant = '\0';

            for (var i = 0; i < script.Length; i++)
            {
                var current = script[i];
                var next = i + 1 < script.Length ? script[i + 1] : '\0';

                if (lineComment)
                {
                    result.Append(current is '\r' or '\n' ? current : ' ');
                    lineComment = current is not '\r' and not '\n';
                    continue;
                }

                if (blockComment)
                {
                    result.Append(current is '\r' or '\n' ? current : ' ');
                    if (current == '*' && next == '/')
                    {
                        result.Append(' ');
                        i++;
                        blockComment = false;
                    }

                    continue;
                }

                if (quote != '\0')
                {
                    result.Append(current is '\r' or '\n' ? current : ' ');
                    if (current == '\\' && i + 1 < script.Length)
                    {
                        result.Append(' ');
                        i++;
                    }
                    else if (current == quote)
                    {
                        quote = '\0';
                        lastSignificant = 'a';
                    }

                    continue;
                }

                if (regexLiteral)
                {
                    result.Append(current is '\r' or '\n' ? current : ' ');
                    if (current == '\\' && i + 1 < script.Length)
                    {
                        result.Append(' ');
                        i++;
                    }
                    else if (current == '[')
                    {
                        regexCharacterClass = true;
                    }
                    else if (current == ']')
                    {
                        regexCharacterClass = false;
                    }
                    else if (current == '/' && !regexCharacterClass)
                    {
                        regexLiteral = false;
                        lastSignificant = 'a';
                    }

                    continue;
                }

                if (char.IsWhiteSpace(current))
                {
                    result.Append(current);
                    continue;
                }

                if (current == '/' && next == '/')
                {
                    result.Append("  ");
                    i++;
                    lineComment = true;
                }
                else if (current == '/' && next == '*')
                {
                    result.Append("  ");
                    i++;
                    blockComment = true;
                }
                else if (current == '/' && IsRegexLiteralStart(lastSignificant))
                {
                    result.Append(' ');
                    regexLiteral = true;
                    regexCharacterClass = false;
                }
                else if (current is '\'' or '"' or '`')
                {
                    quote = current;
                    result.Append(' ');
                }
                else
                {
                    result.Append(current);
                    lastSignificant = current;
                }
            }

            return result.ToString();
        }

        private static bool IsRegexLiteralStart(char previous)
        {
            return previous == '\0' || "(,=:[!&|?{};+-*%<>~^".Contains(previous);
        }

        protected virtual void ValidateDownloadData(byte[] fileData)
        {
        }

        protected void ValidateMagnet(string link)
        {
            MagnetLink.Parse(link);
        }

        protected IIndexerRequestGenerator SetCookieFunctions(IIndexerRequestGenerator generator)
        {
            //A func ensures cookies are always updated to the latest. This way, the first page could update the cookies and then can be reused by the second page.
            generator.GetCookies = () =>
            {
                var cookies = _indexerStatusService.GetIndexerCookies(Definition.Id);
                var expiration = _indexerStatusService.GetIndexerCookiesExpirationDate(Definition.Id);
                if (expiration < DateTime.Now)
                {
                    cookies = null;
                }

                return cookies;
            };

            generator.CookiesUpdater = (cookies, expiration) =>
            {
                UpdateCookies(cookies, expiration);
            };

            return generator;
        }

        protected virtual IDictionary<string, string> GetCookies()
        {
            var cookies = _indexerStatusService.GetIndexerCookies(Definition.Id);
            var expiration = _indexerStatusService.GetIndexerCookiesExpirationDate(Definition.Id);
            if (expiration < DateTime.Now)
            {
                cookies = null;
            }

            return cookies;
        }

        protected void UpdateCookies(IDictionary<string, string> cookies, DateTime? expiration)
        {
            Cookies = cookies;
            _indexerStatusService.UpdateCookies(Definition.Id, cookies, expiration);
        }

        protected virtual async Task<IndexerPageableQueryResult> FetchReleases(Func<IIndexerRequestGenerator, IndexerPageableRequestChain> pageableRequestChainSelector, SearchCriteriaBase searchCriteria, bool isRecent = false)
        {
            var releases = new List<ReleaseInfo>();
            var result = new IndexerPageableQueryResult();
            var url = string.Empty;
            var minimumBackoff = TimeSpan.FromHours(1);

            try
            {
                var generator = GetRequestGenerator();
                var parser = GetParser();
                parser.CookiesUpdater = (cookies, expiration) =>
                {
                    _indexerStatusService.UpdateCookies(Definition.Id, cookies, expiration);
                };

                var pageableRequestChain = pageableRequestChainSelector(generator);

                for (var i = 0; i < pageableRequestChain.Tiers; i++)
                {
                    var pageableRequests = pageableRequestChain.GetTier(i);

                    foreach (var pageableRequest in pageableRequests)
                    {
                        var pagedReleases = new List<ReleaseInfo>();

                        var pageSize = PageSize;

                        foreach (var request in pageableRequest)
                        {
                            url = request.Url.FullUri;

                            var page = await FetchPage(request, parser);

                            pageSize = pageSize == 1 ? page.Releases.Count : pageSize;

                            result.Queries.Add(page);

                            pagedReleases.AddRange(page.Releases);

                            if (!IsFullPage(page.Releases, pageSize))
                            {
                                break;
                            }
                        }

                        releases.AddRange(pagedReleases.Where(r => IsValidRelease(r, searchCriteria.InteractiveSearch)));
                    }

                    if (releases.Any())
                    {
                        break;
                    }
                }

                _indexerStatusService.RecordSuccess(Definition.Id);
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

                if (webException.Message.Contains("502") || webException.Message.Contains("503") ||
                    webException.Message.Contains("504") || webException.Message.Contains("timed out"))
                {
                    _logger.Warn(webException, "{0} server is currently unavailable. {1} {2}", this, url, webException.Message);
                }
                else
                {
                    _logger.Warn(webException, "{0} {1} {2}", this, url, webException.Message);
                }
            }
            catch (TooManyRequestsException ex)
            {
                result.Queries.Add(new IndexerQueryResult { Response = ex.Response });

                var retryTime = ex.RetryAfter != TimeSpan.Zero ? ex.RetryAfter : minimumBackoff;

                _indexerStatusService.RecordFailure(Definition.Id, retryTime, ex.RetryAfter != TimeSpan.Zero);
                _logger.Warn(ex, "Request Limit reached for {0}. Disabled for {1}", this, retryTime);
            }
            catch (HttpException ex)
            {
                result.Queries.Add(new IndexerQueryResult { Response = ex.Response });
                _indexerStatusService.RecordFailure(Definition.Id);

                if (ex.Response.HasHttpServerError)
                {
                    _logger.Warn(ex, "Unable to connect to {0} at [{1}]. Indexer's server is unavailable. Try again later. {2}", this, url, ex.Message);
                }
                else
                {
                    _logger.Warn(ex, "{0} {1}", this, ex.Message);
                }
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
                _logger.Warn(ex, "Invalid Credentials for {0} [{1}]", this, url);
            }
            catch (CloudFlareProtectionException ex)
            {
                result.Queries.Add(new IndexerQueryResult { Response = ex.Response });
                _indexerStatusService.RecordFailure(Definition.Id);
                ex.WithData("FeedUrl", url);
                _logger.Error(ex, "Cloudflare protection detected for [{0}], Flaresolverr may be required.", this);
            }
            catch (IndexerException ex)
            {
                result.Queries.Add(new IndexerQueryResult { Response = ex.Response.HttpResponse });
                _indexerStatusService.RecordFailure(Definition.Id);
                _logger.Warn(ex, "{0}", url);
            }
            catch (HttpRequestException ex)
            {
                _indexerStatusService.RecordFailure(Definition.Id);
                _logger.Warn(ex, "Unable to connect to indexer [{0}]. This is typically caused by DNS/SSL issues. Check DNS settings, ensure IPv6 is working or disabled, and consider using different DNS servers or a VPN. See: 'https://wiki.servarr.com/prowlarr/troubleshooting#dns-ssl-connection-issues'", url);
            }
            catch (TaskCanceledException ex)
            {
                _indexerStatusService.RecordFailure(Definition.Id);
                _logger.Warn(ex, "Unable to connect to indexer, possibly due to a timeout. [{0}]", url);
            }
            catch (Exception ex)
            {
                _indexerStatusService.RecordFailure(Definition.Id);
                ex.WithData("FeedUrl", url);
                _logger.Error(ex, "An error occurred while processing indexer feed. [{0}]", url);
            }

            result.Releases = CleanupReleases(releases, searchCriteria);

            return result;
        }

        public override IndexerCapabilities GetCapabilities()
        {
            return Capabilities ?? ((IndexerDefinition)Definition).Capabilities;
        }

        protected virtual bool IsValidRelease(ReleaseInfo release, bool interactiveSearch = false)
        {
            if (release.Title.IsNullOrWhiteSpace())
            {
                _logger.Error("Invalid Release: '{0}' from indexer: {1}. No title provided.", release.InfoUrl, Definition.Name);

                return false;
            }

            if (interactiveSearch)
            {
                // Show releases with issues in the interactive search
                return true;
            }

            if (release.Size == null)
            {
                _logger.Warn("Invalid Release: '{0}' from indexer: {1}. No size provided.", release.Title, Definition.Name);

                return false;
            }

            if (release.Categories == null || !release.Categories.Any())
            {
                _logger.Warn("Invalid Release: '{0}' from indexer: {1}. No categories provided.", release.Title, Definition.Name);

                return false;
            }

            return true;
        }

        protected virtual bool IsFullPage(IList<ReleaseInfo> page, int pageSize)
        {
            return pageSize != 0 && page.Count >= pageSize;
        }

        protected virtual async Task<IndexerQueryResult> FetchPage(IndexerRequest request, IParseIndexerResponse parser)
        {
            var response = await FetchIndexerResponse(request);

            try
            {
                var releases = parser.ParseResponse(response).ToList();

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

        protected virtual bool CheckIfLoginNeeded(HttpResponse httpResponse)
        {
            return httpResponse.StatusCode == HttpStatusCode.Unauthorized;
        }

        protected virtual Task DoLogin()
        {
            return Task.CompletedTask;
        }

        protected virtual void ModifyRequest(IndexerRequest request)
        {
            request.HttpRequest.Cookies.Clear();

            if (Cookies != null)
            {
                foreach (var cookie in Cookies)
                {
                    request.HttpRequest.Cookies.Add(cookie.Key, cookie.Value);
                }
            }
        }

        protected virtual async Task<IndexerResponse> FetchIndexerResponse(IndexerRequest request)
        {
            _logger.Debug("Downloading Feed " + request.HttpRequest.ToString(false));

            if (request.HttpRequest.RateLimit < RateLimit)
            {
                request.HttpRequest.RateLimit = RateLimit;
            }

            if (_configService.LogIndexerResponse)
            {
                request.HttpRequest.LogResponseContent = true;
            }

            var originalUrl = request.Url;

            Cookies = GetCookies();

            if (Cookies != null)
            {
                foreach (var cookie in Cookies)
                {
                    request.HttpRequest.Cookies[cookie.Key] = cookie.Value;
                }
            }

            request.HttpRequest.SuppressHttpError = true;
            request.HttpRequest.Encoding ??= Encoding;

            if (request.HttpRequest.RequestTimeout == TimeSpan.Zero && Settings?.BaseSettings is { QueryTimeout: > 0 } baseSettings)
            {
                request.HttpRequest.RequestTimeout = TimeSpan.FromSeconds(Math.Clamp(baseSettings.QueryTimeout.Value, IndexerBaseSettings.MinQueryTimeout, IndexerBaseSettings.MaxQueryTimeout));
            }

            var response = await RetryStrategy
                .ExecuteAsync(static async (state, _) => await state._httpClient.ExecuteProxiedAsync(state.HttpRequest, state.Definition), (_httpClient, request.HttpRequest, Definition))
                .ConfigureAwait(false);

            // Check response to see if auth is needed, if needed try again
            if (CheckIfLoginNeeded(response))
            {
                _logger.Trace("Attempting to re-auth based on indexer search response");

                await DoLogin();

                request.HttpRequest.Url = originalUrl;
                ModifyRequest(request);

                response = await _httpClient.ExecuteProxiedAsync(request.HttpRequest, Definition);
            }

            if (CloudFlareDetectionService.IsCloudflareProtected(response))
            {
                throw new CloudFlareProtectionException(response);
            }

            // Throw common http errors here before we try to parse
            if (response.HasHttpError && (request.HttpRequest.SuppressHttpErrorStatusCodes == null || !request.HttpRequest.SuppressHttpErrorStatusCodes.Contains(response.StatusCode)))
            {
                if (response.Request.LogHttpError)
                {
                    _logger.Warn("HTTP Error - {0}", response);
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    throw new TooManyRequestsException(request.HttpRequest, response);
                }

                if (response.HasHttpServerError)
                {
                    throw new HttpException(request.HttpRequest, response);
                }
            }

            UpdateCookies(request.HttpRequest.Cookies, DateTime.Now.AddDays(30));

            return new IndexerResponse(request, response);
        }

        protected async Task<HttpResponse> ExecuteAuth(HttpRequest request)
        {
            request.Encoding = Encoding;

            if (request.RequestTimeout == TimeSpan.Zero)
            {
                request.RequestTimeout = TimeSpan.FromSeconds(15);
            }

            if (request.RateLimit < RateLimit)
            {
                request.RateLimit = RateLimit;
            }

            var response = await _httpClient.ExecuteProxiedAsync(request, Definition);

            _eventAggregator.PublishEvent(new IndexerAuthEvent(Definition.Id, !response.HasHttpError, response.ElapsedTime));

            return response;
        }

        protected override async Task Test(List<ValidationFailure> failures)
        {
            failures.AddIfNotNull(await TestConnection());
        }

        protected virtual async Task<ValidationFailure> TestConnection()
        {
            try
            {
                var parser = GetParser();
                parser.CookiesUpdater = (cookies, expiration) =>
                {
                    _indexerStatusService.UpdateCookies(Definition.Id, cookies, expiration);
                };

                var generator = GetRequestGenerator();

                generator = SetCookieFunctions(generator);

                var testCriteria = new BasicSearchCriteria { SearchType = "search" };

                if (!SupportsRss)
                {
                    testCriteria.SearchTerm = "test";
                }

                var firstRequest = generator.GetSearchRequests(testCriteria).GetAllTiers().FirstOrDefault()?.FirstOrDefault();

                if (firstRequest == null)
                {
                    return new ValidationFailure(string.Empty, "No rss feed query available. This may be an issue with the indexer or your indexer category settings.");
                }

                var releases = await FetchPage(firstRequest, parser);

                if (releases.Releases.Empty())
                {
                    return new ValidationFailure(string.Empty, "Query successful, but no results were returned from your indexer. This may be an issue with the indexer, your indexer category settings, or other indexer settings such as search freeleech only etc. See the FAQ for details.");
                }
            }
            catch (IndexerAuthException ex)
            {
                _logger.Warn("Indexer returned result for RSS URL, Credentials appears to be invalid. Response: " + ex.Message);

                return new ValidationFailure("", "Indexer returned result for RSS URL, Credentials appears to be invalid. Response: " + ex.Message);
            }
            catch (RequestLimitReachedException ex)
            {
                _logger.Warn("Request limit reached: " + ex.Message);
            }
            catch (CloudFlareProtectionException ex)
            {
                return new ValidationFailure(string.Empty, ex.Message);
            }
            catch (UnsupportedFeedException ex)
            {
                _logger.Warn(ex, "Indexer feed is not supported");

                return new ValidationFailure(string.Empty, "Indexer feed is not supported: " + ex.Message);
            }
            catch (IndexerException ex)
            {
                _logger.Warn(ex, "Unable to connect to indexer");

                return new ValidationFailure(string.Empty, "Unable to connect to indexer. " + ex.Message);
            }
            catch (HttpException ex)
            {
                if (ex.Response.StatusCode == HttpStatusCode.BadRequest &&
                    ex.Response.Content.Contains("not support the requested query"))
                {
                    _logger.Warn(ex, "Indexer does not support the query");
                    return new ValidationFailure(string.Empty, "Indexer does not support the current query. Check if the categories and or searching for movies are supported. Check the log for more details.");
                }

                _logger.Warn(ex, "Unable to connect to indexer");

                if (ex.Response.HasHttpServerError)
                {
                    return new ValidationFailure(string.Empty, "Unable to connect to indexer, indexer's server is unavailable. Try again later. " + ex.Message);
                }

                return new ValidationFailure(string.Empty, "Unable to connect to indexer, check the log above the ValidationFailure for more details. " + ex.Message);
            }
            catch (HttpRequestException ex)
            {
                _logger.Warn(ex, "Unable to connect to indexer");

                return new NzbDroneValidationFailure(string.Empty, "Unable to connect to indexer. This is typically caused by DNS/SSL issues. Check DNS settings, ensure IPv6 is working or disabled, consider using different DNS servers, or try a VPN/proxy if needed. See: 'https://wiki.servarr.com/prowlarr/troubleshooting#dns-ssl-connection-issues' " + ex.Message)
                {
                    DetailedDescription = ex.InnerException?.Message
                };
            }
            catch (TaskCanceledException ex)
            {
                _logger.Warn(ex, "Unable to connect to indexer");

                return new ValidationFailure(string.Empty, "Unable to connect to indexer, possibly due to a timeout. Try again or check your network settings. " + ex.Message);
            }
            catch (WebException webException)
            {
                _logger.Warn(webException, "Unable to connect to indexer.");

                if (webException.Status is WebExceptionStatus.NameResolutionFailure or WebExceptionStatus.ConnectFailure)
                {
                    return new ValidationFailure(string.Empty, "Unable to connect to indexer connection failure. Check your connection to the indexer's server and DNS." + webException.Message);
                }

                if (webException.Message.Contains("502") || webException.Message.Contains("503") ||
                    webException.Message.Contains("504") || webException.Message.Contains("timed out"))
                {
                    return new ValidationFailure(string.Empty, "Unable to connect to indexer, indexer's server is unavailable. Try again later. " + webException.Message);
                }
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Unable to connect to indexer");

                return new NzbDroneValidationFailure(string.Empty, "Unable to connect to indexer, check the log above the ValidationFailure for more details. " + ex.Message)
                {
                    DetailedDescription = ex.InnerException?.Message
                };
            }

            return null;
        }
    }

    public sealed class DownloadWaitPolicy
    {
        public string Title { get; }
        public string DelayVariable { get; }

        public DownloadWaitPolicy(string title, string delayVariable)
        {
            Title = title;
            DelayVariable = delayVariable;
        }
    }
}
