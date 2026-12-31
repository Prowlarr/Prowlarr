using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentValidation;
using Newtonsoft.Json;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Indexers.Exceptions;
using NzbDrone.Core.Indexers.Settings;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Indexers.Definitions
{
    public class TorrentSyndikat : TorrentIndexerBase<TorrentSyndikatSettings>
    {
        public override string Name => "TorrentSyndikat";
        public override string[] IndexerUrls => new[] { "https://torrent-syndikat.org/", "https://tee-stube.org/" };
        public override string Description => "A German general tracker";
        public override string Language => "de-DE";
        public override Encoding Encoding => Encoding.UTF8;
        public override IndexerPrivacy Privacy => IndexerPrivacy.Private;
        public override bool SupportsPagination => true;
        public override IndexerCapabilities Capabilities => SetCapabilities();

        private readonly ICached<ConcurrentDictionary<int, long>> _cursorCache;

        public TorrentSyndikat(IIndexerHttpClient httpClient, IEventAggregator eventAggregator, IIndexerStatusService indexerStatusService, IConfigService configService, Logger logger, ICacheManager cacheManager)
            : base(httpClient, eventAggregator, indexerStatusService, configService, logger)
        {
            _cursorCache = cacheManager.GetRollingCache<ConcurrentDictionary<int, long>>(GetType(), "cursors", TimeSpan.FromMinutes(5));
        }

        public override IIndexerRequestGenerator GetRequestGenerator()
        {
            return new TorrentSyndikatRequestGenerator(Settings, Capabilities, key => _cursorCache.Get($"{Definition?.Id}|{key}", () => new ConcurrentDictionary<int, long>()));
        }

        public override IParseIndexerResponse GetParser()
        {
            return new TorrentSyndikatParser(Settings, Capabilities.Categories);
        }

        protected override Task<HttpRequest> GetDownloadRequest(Uri link)
        {
            var request = new HttpRequestBuilder(link.AbsoluteUri)
                .SetHeader(TorrentSyndikatApi.ApiKeyHeader, Settings.ApiKey)
                .Build();

            return Task.FromResult(request);
        }

        // Paging is driven by the request generator, which stops on its own once the API reports no further pages.
        // Rows dropped by client-side filters must not end paging early, so every page counts as full.
        protected override bool IsFullPage(IList<ReleaseInfo> page, int pageSize) => true;

        private IndexerCapabilities SetCapabilities()
        {
            var caps = new IndexerCapabilities
            {
                TvSearchParams = new List<TvSearchParam>
                {
                    TvSearchParam.Q, TvSearchParam.Season, TvSearchParam.Ep, TvSearchParam.ImdbId, TvSearchParam.TvdbId, TvSearchParam.TmdbId, TvSearchParam.TvMazeId
                },
                MovieSearchParams = new List<MovieSearchParam>
                {
                    MovieSearchParam.Q, MovieSearchParam.ImdbId, MovieSearchParam.TmdbId
                },
                MusicSearchParams = new List<MusicSearchParam>
                {
                    MusicSearchParam.Q
                },
                BookSearchParams = new List<BookSearchParam>
                {
                    BookSearchParam.Q
                }
            };

            foreach (var mapping in TorrentSyndikatCategories.Mappings)
            {
                caps.Categories.AddCategoryMapping(mapping.Key, mapping.NewznabCategory, mapping.Description);
            }

            return caps;
        }
    }

    public static class TorrentSyndikatApi
    {
        public const string Path = "api_9djWe8Tb2NE3p6opyqnh/v2/torrents";
        public const string ApiKeyHeader = "apiKey";
        public const int PageSize = 30;

        public static string GetUrl(TorrentSyndikatSettings settings, string endpoint) =>
            $"{settings.BaseUrl.TrimEnd('/')}/{Path}/{endpoint}";

        public static string GetReleaseTypeValue(TorrentSyndikatReleaseTypes releaseType) => releaseType switch
        {
            TorrentSyndikatReleaseTypes.P2P => "p2p",
            TorrentSyndikatReleaseTypes.Scene => "scene",
            TorrentSyndikatReleaseTypes.O_Scene => "oscene",
            _ => null
        };
    }

    public record TorrentSyndikatCategoryMapping(string Key, string Cat, string SubCat, IndexerCategory NewznabCategory, string Description);

    // API v2 only knows coarse string categories (cat/subCat). Resolution and language are separate attributes,
    // so tracker categories are synthetic keys derived from subCat, resolution tag and the isForeign flag.
    public static class TorrentSyndikatCategories
    {
        public static readonly IReadOnlyList<TorrentSyndikatCategoryMapping> Mappings = new List<TorrentSyndikatCategoryMapping>
        {
            new("awindows", "apps", "awindows", NewznabStandardCategory.PC, "Apps / Windows"),
            new("alinux", "apps", "alinux", NewznabStandardCategory.PC, "Apps / Linux"),
            new("amacos", "apps", "amacos", NewznabStandardCategory.PCMac, "Apps / macOS"),

            new("gwindows", "games", "gwindows", NewznabStandardCategory.PCGames, "Games / Windows"),
            new("glinux", "games", "glinux", NewznabStandardCategory.PCGames, "Games / Linux"),
            new("gmacos", "games", "gmacos", NewznabStandardCategory.PCGames, "Games / macOS"),
            new("playstation", "games", "playstation", NewznabStandardCategory.ConsoleOther, "Games / PlayStation"),
            new("nintendo", "games", "nintendo", NewznabStandardCategory.ConsoleOther, "Games / Nintendo"),
            new("xbox", "games", "xbox", NewznabStandardCategory.ConsoleOther, "Games / Xbox"),

            new("movie", "video", "movie", NewznabStandardCategory.Movies, "Video / Movies"),
            new("movie-sd", "video", "movie", NewznabStandardCategory.MoviesSD, "Video / Movies / SD"),
            new("movie-hd", "video", "movie", NewznabStandardCategory.MoviesHD, "Video / Movies / HD"),
            new("movie-uhd", "video", "movie", NewznabStandardCategory.MoviesUHD, "Video / Movies / UHD"),
            new("movie-foreign", "video", "movie", NewznabStandardCategory.MoviesForeign, "Video / Movies / Foreign"),
            new("series", "video", "series", NewznabStandardCategory.TV, "Video / Series"),
            new("series-sd", "video", "series", NewznabStandardCategory.TVSD, "Video / Series / SD"),
            new("series-hd", "video", "series", NewznabStandardCategory.TVHD, "Video / Series / HD"),
            new("series-uhd", "video", "series", NewznabStandardCategory.TVUHD, "Video / Series / UHD"),
            new("series-foreign", "video", "series", NewznabStandardCategory.TVForeign, "Video / Series / Foreign"),
            new("sports", "video", "sports", NewznabStandardCategory.TVSport, "Video / Sports"),
            new("vmusic", "video", "vmusic", NewznabStandardCategory.AudioVideo, "Video / Music"),

            new("amusic", "audio", "amusic", NewznabStandardCategory.Audio, "Audio / Music"),
            new("amusic-lossless", "audio", "amusic", NewznabStandardCategory.AudioLossless, "Audio / Music / Lossless"),
            new("amusic-mp3", "audio", "amusic", NewznabStandardCategory.AudioMP3, "Audio / Music / MP3"),
            new("audiobook", "audio", "audiobook", NewznabStandardCategory.AudioAudiobook, "Audio / Audiobooks"),
            new("podcast", "audio", "podcast", NewznabStandardCategory.AudioOther, "Audio / Podcasts"),

            new("novel", "ebook", "novel", NewznabStandardCategory.BooksEBook, "eBook / Novels"),
            new("nfiction", "ebook", "nfiction", NewznabStandardCategory.BooksTechnical, "eBook / Non-Fiction"),
            new("comic", "ebook", "comic", NewznabStandardCategory.BooksComics, "eBook / Comics"),
            new("npaper", "ebook", "npaper", NewznabStandardCategory.BooksMags, "eBook / Newspapers"),
            new("magazine", "ebook", "magazine", NewznabStandardCategory.BooksMags, "eBook / Magazines"),
            new("ebook-foreign", "ebook", null, NewznabStandardCategory.BooksForeign, "eBook / Foreign"),

            new("misc", "misc", "misc", NewznabStandardCategory.Other, "Misc / Misc"),
            new("grabbel", "misc", "grabbel", NewznabStandardCategory.OtherMisc, "Misc / Grabbelkiste"),
        };

        private static readonly string[] UhdResolutions = { "2160p", "4320p" };
        private static readonly string[] HdResolutions = { "720p", "1080i", "1080p" };
        private static readonly string[] LosslessAudioCodecs = { "flac", "alac", "pcm" };

        public static string GetTrackerCategory(TorrentSyndikatTorrent torrent)
        {
            var tags = torrent.Tags ?? new List<string>();
            var subCat = torrent.SubCat;

            if (subCat is "movie" or "series")
            {
                if (torrent.IsForeign)
                {
                    return $"{subCat}-foreign";
                }

                if (tags.Any(t => UhdResolutions.Contains(t)))
                {
                    return $"{subCat}-uhd";
                }

                if (tags.Any(t => HdResolutions.Contains(t)))
                {
                    return $"{subCat}-hd";
                }

                return tags.Contains("sd") ? $"{subCat}-sd" : subCat;
            }

            if (subCat == "amusic")
            {
                if (tags.Any(t => LosslessAudioCodecs.Contains(t)))
                {
                    return "amusic-lossless";
                }

                return tags.Contains("mp3") ? "amusic-mp3" : subCat;
            }

            if (torrent.Cat == "ebook" && torrent.IsForeign)
            {
                return "ebook-foreign";
            }

            return subCat;
        }

        // The API accepts a single cat or subCat only; anything broader is left to Prowlarr's category post-filter.
        public static (string Cat, string SubCat) GetApiFilter(ICollection<string> trackerCategories)
        {
            var mappings = Mappings.Where(m => trackerCategories.Contains(m.Key)).ToList();

            if (mappings.Count == 0)
            {
                return (null, null);
            }

            var subCats = mappings.Select(m => m.SubCat).Distinct().ToList();

            if (subCats.Count == 1 && subCats[0] != null)
            {
                return (null, subCats[0]);
            }

            var cats = mappings.Select(m => m.Cat).Distinct().ToList();

            return cats.Count == 1 ? (cats[0], null) : (null, null);
        }
    }

    public enum TorrentSyndikatTvMatch
    {
        None,
        SeasonOrSeries,
        Episode
    }

    // Season/episode filter for TV searches by unique id, which the API cannot filter by itself.
    public class TorrentSyndikatTvSearch
    {
        private const string Boundary = "(?<=^|[^a-z0-9])";
        private const string BoundaryEnd = "(?=$|[^a-z0-9])";

        private static readonly Regex EpisodeRegex = new($@"{Boundary}S(?<season>\d{{1,4}})(?<episodes>(?:-?E\d{{1,4}})+){BoundaryEnd}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SeasonPackRegex = new($@"{Boundary}S(?<start>\d{{1,4}})(?:-S?(?<end>\d{{1,4}}))?{BoundaryEnd}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SeriesTitleRegex = new(@"^(?<title>.+?)[._ ](?:(?:19|20)\d{2}[._ ])?S\d{1,4}(?:E\d{1,4})?(?:[._ -]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly int? _season;
        private readonly int? _episode;
        private readonly Regex _dateRegex;

        public TorrentSyndikatTvSearch(int? season, string episode)
        {
            _season = season;

            if (season.HasValue && DateTime.TryParseExact($"{season} {episode}", "yyyy MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var airDate))
            {
                _dateRegex = new Regex($@"{Boundary}{airDate:yyyy}[._ -]{airDate:MM}[._ -]{airDate:dd}{BoundaryEnd}");
            }
            else if (int.TryParse(episode, NumberStyles.Integer, CultureInfo.InvariantCulture, out var episodeNumber))
            {
                _episode = episodeNumber;
            }
        }

        // Series title as written in the release names, used for the text search fallback
        public string SeriesTitle { get; set; }

        // Drop results of other series, needed for text searches
        public bool FilterBySeriesTitle { get; set; }

        public bool IsEpisodeSearch => _episode.HasValue || _dateRegex != null;

        public bool IsMatch(string releaseName) => Match(releaseName) != TorrentSyndikatTvMatch.None;

        public TorrentSyndikatTvMatch Match(string releaseName)
        {
            if (!_season.HasValue)
            {
                return TorrentSyndikatTvMatch.SeasonOrSeries;
            }

            if (releaseName.IsNullOrWhiteSpace())
            {
                return TorrentSyndikatTvMatch.None;
            }

            if (_dateRegex != null)
            {
                return _dateRegex.IsMatch(releaseName) ? TorrentSyndikatTvMatch.Episode : TorrentSyndikatTvMatch.None;
            }

            foreach (Match match in EpisodeRegex.Matches(releaseName))
            {
                if (int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture) != _season)
                {
                    continue;
                }

                if (!_episode.HasValue)
                {
                    return TorrentSyndikatTvMatch.SeasonOrSeries;
                }

                var episodes = match.Groups["episodes"].Value;
                var numbers = Regex.Matches(episodes, @"\d+").Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();

                // S01E01-E03 is a range, S01E01E02 a list of episodes
                var isMatch = episodes.Contains('-') && numbers.Count == 2
                    ? _episode >= numbers.Min() && _episode <= numbers.Max()
                    : numbers.Contains(_episode.Value);

                if (isMatch)
                {
                    return TorrentSyndikatTvMatch.Episode;
                }
            }

            // Season packs (S02, S01-S03) contain the requested episode as well
            foreach (Match match in SeasonPackRegex.Matches(releaseName))
            {
                var start = int.Parse(match.Groups["start"].Value, CultureInfo.InvariantCulture);
                var end = match.Groups["end"].Success ? int.Parse(match.Groups["end"].Value, CultureInfo.InvariantCulture) : start;

                if (_season >= start && _season <= end)
                {
                    return TorrentSyndikatTvMatch.SeasonOrSeries;
                }
            }

            return TorrentSyndikatTvMatch.None;
        }

        // Compares letters and digits only, e.g. "The.End.Of.It.S02..." belongs to "The End of It", "A.Brave.End.Hero..." does not
        public bool IsSameSeries(string releaseName)
        {
            var title = Normalize(Regex.Replace(SeriesTitle ?? string.Empty, @"\s(?:19|20)\d{2}$", string.Empty));

            return title.Length > 0 && Normalize(releaseName).StartsWith(title, StringComparison.Ordinal);
        }

        private static string Normalize(string value) =>
            Regex.Replace(value?.ToLowerInvariant() ?? string.Empty, "[^a-z0-9]", string.Empty);

        public static string GetSeriesTitle(IEnumerable<string> releaseNames)
        {
            return releaseNames
                .Where(n => n.IsNotNullOrWhiteSpace())
                .Select(n => SeriesTitleRegex.Match(n))
                .Where(m => m.Success)
                .Select(m => Regex.Replace(m.Groups["title"].Value, @"[._\s]+", " ").Trim())
                .Where(t => t.IsNotNullOrWhiteSpace())
                .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .FirstOrDefault();
        }
    }

    public class TorrentSyndikatPagingState
    {
        public int ToSkip { get; set; }
        public int Remaining { get; set; }
        public long NextPageId { get; set; }

        // Set by the parser when further pages are not expected to contain more matches
        public bool StopPaging { get; set; }

        // Number of rows before the current page, used to remember cursors for later offsets
        public int Position { get; set; }

        // Cursor (nextPageId) by position, only set for cursor paging without client-side filters
        public ConcurrentDictionary<int, long> Cursors { get; set; }
    }

    public class TorrentSyndikatRequest : IndexerRequest
    {
        public TorrentSyndikatRequest(HttpRequest httpRequest, TorrentSyndikatPagingState state, int? pageNumber, TorrentSyndikatTvSearch tvSearch)
            : base(httpRequest)
        {
            State = state;
            PageNumber = pageNumber;
            TvSearch = tvSearch;
        }

        public TorrentSyndikatPagingState State { get; }

        // Only set for TV searches by unique id, which need client-side season/episode filtering.
        public TorrentSyndikatTvSearch TvSearch { get; }

        // Only set for page-number paging (search term queries), null for cursor paging.
        public int? PageNumber { get; }
    }

    public class TorrentSyndikatRequestGenerator : IIndexerRequestGenerator
    {
        // Manual searches in Prowlarr fill the requested limit regardless of the configured maximum pages,
        // otherwise its "More" button (offset += limit) would skip results.
        private const int MaxInteractivePages = 10;

        private readonly TorrentSyndikatSettings _settings;
        private readonly IndexerCapabilities _capabilities;
        private readonly Func<string, ConcurrentDictionary<int, long>> _getCursors;

        public TorrentSyndikatRequestGenerator(TorrentSyndikatSettings settings, IndexerCapabilities capabilities, Func<string, ConcurrentDictionary<int, long>> getCursors = null)
        {
            _settings = settings;
            _capabilities = capabilities;
            _getCursors = getCursors;
        }

        public IndexerPageableRequestChain GetSearchRequests(MovieSearchCriteria searchCriteria)
        {
            var pageableRequests = new IndexerPageableRequestChain();
            var uniqueId = GetUniqueId(searchCriteria);

            if (uniqueId == null)
            {
                pageableRequests.Add(GetSearchRequests(searchCriteria, searchCriteria.SanitizedSearchTerm));

                return pageableRequests;
            }

            pageableRequests.Add(GetPagedRequests(searchCriteria, "uniqueId.php", new Dictionary<string, string> { { "id", uniqueId } }, false));

            // Torrents without a linked product are not found by id, so fall back to a text search
            if (searchCriteria.SanitizedSearchTerm.IsNotNullOrWhiteSpace())
            {
                pageableRequests.AddTier(GetSearchRequests(searchCriteria, searchCriteria.SanitizedSearchTerm));
            }

            return pageableRequests;
        }

        public IndexerPageableRequestChain GetSearchRequests(MusicSearchCriteria searchCriteria)
        {
            var pageableRequests = new IndexerPageableRequestChain();

            pageableRequests.Add(GetSearchRequests(searchCriteria, searchCriteria.SanitizedSearchTerm));

            return pageableRequests;
        }

        public IndexerPageableRequestChain GetSearchRequests(TvSearchCriteria searchCriteria)
        {
            var pageableRequests = new IndexerPageableRequestChain();
            var uniqueId = GetUniqueId(searchCriteria);

            if (uniqueId == null)
            {
                pageableRequests.Add(GetSearchRequests(searchCriteria, searchCriteria.SanitizedTvSearchString));

                return pageableRequests;
            }

            // Searching by unique id finds series whose titles consist of short or common words, which the full-text search drops,
            // but returns all torrents of a series newest first without season/episode filter.
            var tvSearch = new TorrentSyndikatTvSearch(searchCriteria.Season, searchCriteria.Episode);

            pageableRequests.Add(GetPagedRequests(searchCriteria, "uniqueId.php", new Dictionary<string, string> { { "id", uniqueId } }, false, tvSearch));

            // Older episodes of long running series may not be within the fetched pages, so fall back to a text search
            pageableRequests.AddTier(GetTitleFallbackRequests(searchCriteria, tvSearch));

            return pageableRequests;
        }

        public IndexerPageableRequestChain GetSearchRequests(BookSearchCriteria searchCriteria)
        {
            var pageableRequests = new IndexerPageableRequestChain();

            pageableRequests.Add(GetSearchRequests(searchCriteria, searchCriteria.SanitizedSearchTerm));

            return pageableRequests;
        }

        public IndexerPageableRequestChain GetSearchRequests(BasicSearchCriteria searchCriteria)
        {
            var pageableRequests = new IndexerPageableRequestChain();

            pageableRequests.Add(GetSearchRequests(searchCriteria, searchCriteria.SanitizedSearchTerm));

            return pageableRequests;
        }

        private static string GetUniqueId(MovieSearchCriteria searchCriteria)
        {
            var imdbId = ParseUtil.GetImdbId(searchCriteria.ImdbId);

            if (imdbId is > 0)
            {
                return $"imdb:{imdbId}";
            }

            return searchCriteria.TmdbId is > 0 ? $"tmdb:{searchCriteria.TmdbId}" : null;
        }

        private static string GetUniqueId(TvSearchCriteria searchCriteria)
        {
            if (searchCriteria.TvdbId is > 0)
            {
                return $"tvdb:{searchCriteria.TvdbId}";
            }

            var imdbId = ParseUtil.GetImdbId(searchCriteria.ImdbId);

            if (imdbId is > 0)
            {
                return $"imdb:{imdbId}";
            }

            if (searchCriteria.TmdbId is > 0)
            {
                return $"tmdb:{searchCriteria.TmdbId}";
            }

            return searchCriteria.TvMazeId is > 0 ? $"tvmaze:{searchCriteria.TvMazeId}" : null;
        }

        // Lazily evaluated: Prowlarr only runs this tier when the id search found nothing,
        // at which point the parser has derived the series title from the id search results.
        private IEnumerable<IndexerRequest> GetTitleFallbackRequests(TvSearchCriteria searchCriteria, TorrentSyndikatTvSearch tvSearch)
        {
            var title = tvSearch.SeriesTitle ?? searchCriteria.SanitizedSearchTerm;

            if (title.IsNullOrWhiteSpace())
            {
                yield break;
            }

            // The full-text search ignores short and common words, so results of other series have to be dropped
            var fallbackSearch = new TorrentSyndikatTvSearch(searchCriteria.Season, searchCriteria.Episode)
            {
                SeriesTitle = title,
                FilterBySeriesTitle = true
            };

            foreach (var request in GetSearchRequests(searchCriteria, $"{title} {searchCriteria.EpisodeSearchString}".Trim(), fallbackSearch))
            {
                yield return request;
            }
        }

        private IEnumerable<IndexerRequest> GetSearchRequests(SearchCriteriaBase searchCriteria, string term, TorrentSyndikatTvSearch tvSearch = null)
        {
            var parameters = new Dictionary<string, string>();

            // Note: search terms seem to be matched via full-text search, words that occur in most torrents (e.g. "German") yield no results
            if (term.IsNotNullOrWhiteSpace())
            {
                parameters.Add("searchTerm", term.Trim());
            }

            var (cat, subCat) = TorrentSyndikatCategories.GetApiFilter(_capabilities.Categories.MapTorznabCapsToTrackers(searchCriteria.Categories));

            if (cat != null)
            {
                parameters.Add("cat", cat);
            }
            else if (subCat != null)
            {
                parameters.Add("subCat", subCat);
            }

            var releaseTypes = _settings.ReleaseTypes.ToList();

            // Only a single release type can be filtered by the API, multiple ones are filtered by the parser
            if (releaseTypes.Count == 1)
            {
                parameters.Add("releaseType", TorrentSyndikatApi.GetReleaseTypeValue((TorrentSyndikatReleaseTypes)releaseTypes[0]));
            }

            return GetPagedRequests(searchCriteria, "all.php", parameters, term.IsNotNullOrWhiteSpace(), tvSearch);
        }

        // The API returns a fixed number of results per page. Queries with a search term page by page number,
        // all other queries (latest torrents, unique ids) page by a cursor, which is the id of the last torrent on the page.
        // Both are returned as `nextPageId`, which the parser stores in the paging state after every page.
        private IEnumerable<IndexerRequest> GetPagedRequests(SearchCriteriaBase searchCriteria, string endpoint, Dictionary<string, string> parameters, bool usesPageNumbers, TorrentSyndikatTvSearch tvSearch = null)
        {
            var offset = Math.Max(searchCriteria.Offset ?? 0, 0);
            var limit = searchCriteria.Limit is > 0 ? searchCriteria.Limit.Value : _capabilities.LimitsDefault.GetValueOrDefault(100);

            var state = new TorrentSyndikatPagingState
            {
                ToSkip = offset,
                Remaining = limit
            };

            long? pageId = null;
            var hasClientSideFilters = _settings.ProductsOnly || _settings.ReleaseTypes.Count() > 1 || tvSearch != null;

            // Page numbers allow to jump to the requested offset, unless filtered rows shift the offset
            if (usesPageNumbers && !hasClientSideFilters && offset >= TorrentSyndikatApi.PageSize)
            {
                pageId = (offset / TorrentSyndikatApi.PageSize) + 1;
                state.ToSkip = offset % TorrentSyndikatApi.PageSize;
            }

            // Cursors can't be calculated from an offset, so remember the cursors of recent queries to continue from there.
            // Rows dropped by client-side filters would shift the positions, so filtered queries walk from the start.
            if (!usesPageNumbers && !hasClientSideFilters && _getCursors != null)
            {
                state.Cursors = _getCursors($"{endpoint}?{string.Join("&", parameters.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"))}");
            }

            if (state.Cursors != null)
            {
                var start = state.Cursors.Keys.Where(p => p <= offset).DefaultIfEmpty(0).Max();

                if (start > 0 && state.Cursors.TryGetValue(start, out var cursor))
                {
                    pageId = cursor;
                    state.Position = start;
                    state.ToSkip = offset - start;
                }
            }

            // Every page counts against the daily request limit of the API key, RSS syncs only need the latest page
            var maxPages = searchCriteria.InteractiveSearch
                ? MaxInteractivePages
                : searchCriteria.IsRssSearch && offset == 0 ? 1 : Math.Max(_settings.MaxPages, 1);

            for (var page = 0; page < maxPages; page++)
            {
                state.NextPageId = 0;
                state.StopPaging = false;

                yield return CreateRequest(endpoint, parameters, pageId, usesPageNumbers, state, tvSearch);

                if (state.Remaining <= 0 || state.NextPageId <= 0 || state.StopPaging)
                {
                    yield break;
                }

                pageId = state.NextPageId;
            }
        }

        private IndexerRequest CreateRequest(string endpoint, Dictionary<string, string> parameters, long? pageId, bool usesPageNumbers, TorrentSyndikatPagingState state, TorrentSyndikatTvSearch tvSearch)
        {
            var requestBuilder = new HttpRequestBuilder(TorrentSyndikatApi.GetUrl(_settings, endpoint))
                .Accept(HttpAccept.Json)
                .SetHeader(TorrentSyndikatApi.ApiKeyHeader, _settings.ApiKey);

            foreach (var parameter in parameters)
            {
                requestBuilder.AddQueryParam(parameter.Key, parameter.Value);
            }

            if (pageId.HasValue)
            {
                requestBuilder.AddQueryParam("pageId", pageId.Value);
            }

            var pageNumber = usesPageNumbers ? (int)pageId.GetValueOrDefault(1) : (int?)null;

            return new TorrentSyndikatRequest(requestBuilder.Build(), state, pageNumber, tvSearch);
        }

        public Func<IDictionary<string, string>> GetCookies { get; set; }
        public Action<IDictionary<string, string>, DateTime?> CookiesUpdater { get; set; }
    }

    public class TorrentSyndikatParser : IParseIndexerResponse
    {
        private readonly TorrentSyndikatSettings _settings;
        private readonly IndexerCapabilitiesCategories _categories;

        public TorrentSyndikatParser(TorrentSyndikatSettings settings, IndexerCapabilitiesCategories categories)
        {
            _settings = settings;
            _categories = categories;
        }

        public IList<ReleaseInfo> ParseResponse(IndexerResponse indexerResponse)
        {
            CheckResponse(indexerResponse);

            var response = Json.Deserialize<TorrentSyndikatResponse>(indexerResponse.Content);
            var request = indexerResponse.Request as TorrentSyndikatRequest;
            var state = request?.State;

            if (state != null)
            {
                state.NextPageId = response.NextPageId;

                if (state.Cursors != null)
                {
                    state.Position += response.Data?.Count ?? 0;

                    if (response.NextPageId > 0)
                    {
                        state.Cursors[state.Position] = response.NextPageId;
                    }
                }
            }

            // Page numbers past the last page return the last page again
            if (request?.PageNumber is > 1 && (request.PageNumber.Value - 1) * TorrentSyndikatApi.PageSize >= response.TotalResults)
            {
                state.NextPageId = 0;

                return Array.Empty<ReleaseInfo>();
            }

            var allowedReleaseTypes = _settings.ReleaseTypes
                .Select(t => TorrentSyndikatApi.GetReleaseTypeValue((TorrentSyndikatReleaseTypes)t))
                .Where(t => t != null)
                .ToHashSet();

            var rows = response.Data ?? new List<TorrentSyndikatTorrent>();
            var tvSearch = request?.TvSearch;

            if (tvSearch != null)
            {
                tvSearch.SeriesTitle ??= TorrentSyndikatTvSearch.GetSeriesTitle(rows.Select(r => r.Name));
            }

            var releaseInfos = new List<ReleaseInfo>();
            var foundEpisode = false;
            var lastRowIsEpisode = false;

            foreach (var row in rows)
            {
                if (tvSearch != null)
                {
                    var match = tvSearch.Match(row.Name);
                    lastRowIsEpisode = match == TorrentSyndikatTvMatch.Episode;

                    if (match == TorrentSyndikatTvMatch.None || (tvSearch.FilterBySeriesTitle && !tvSearch.IsSameSeries(row.Name)))
                    {
                        continue;
                    }

                    foundEpisode |= lastRowIsEpisode;
                }

                if (_settings.ProductsOnly && row.Product == null)
                {
                    continue;
                }

                if (allowedReleaseTypes.Any() && !allowedReleaseTypes.Contains(row.ReleaseType))
                {
                    continue;
                }

                if (state != null)
                {
                    if (state.ToSkip > 0)
                    {
                        state.ToSkip--;
                        continue;
                    }

                    if (state.Remaining <= 0)
                    {
                        break;
                    }

                    state.Remaining--;
                }

                releaseInfos.Add(CreateRelease(row));
            }

            // Releases of an episode are usually uploaded around the same time and the API returns the newest first,
            // so stop paging once a page contained the episode, unless the matches may continue on the next page.
            // Season packs don't stop paging, as single episodes are often older than the packs.
            if (state != null && tvSearch is { IsEpisodeSearch: true } && foundEpisode && !lastRowIsEpisode)
            {
                state.StopPaging = true;
            }

            return releaseInfos;
        }

        private static void CheckResponse(IndexerResponse indexerResponse)
        {
            var httpResponse = indexerResponse.HttpResponse;

            if (httpResponse.StatusCode != HttpStatusCode.OK)
            {
                var message = GetErrorMessage(indexerResponse.Content);

                switch (httpResponse.StatusCode)
                {
                    case HttpStatusCode.Unauthorized:
                        throw new IndexerAuthException("API key rejected. TorrentSyndikat API v2 requires a new API key, keys for API v1 are not accepted.");
                    case HttpStatusCode.Forbidden:
                        throw new IndexerAuthException($"Access denied by TorrentSyndikat: {message ?? "missing permissions"}");
                    default:
                        throw new IndexerException(indexerResponse, $"Unexpected response status {(int)httpResponse.StatusCode} from indexer request{(message != null ? $": {message}" : string.Empty)}");
                }
            }

            var contentType = httpResponse.Headers.ContentType;

            if (contentType == null || !contentType.Contains(HttpAccept.Json.Value))
            {
                throw new IndexerException(indexerResponse, $"Unexpected response header {contentType} from indexer request, expected {HttpAccept.Json.Value}");
            }
        }

        private static string GetErrorMessage(string content)
        {
            try
            {
                var message = Json.Deserialize<TorrentSyndikatErrorResponse>(content)?.Msg;

                return message.IsNotNullOrWhiteSpace() ? message : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private TorrentInfo CreateRelease(TorrentSyndikatTorrent row)
        {
            var details = $"{_settings.BaseUrl.TrimEnd('/')}/details.php?id={row.Id}";
            var product = row.Product;
            var genres = (row.Genres ?? product?.Genres)?
                .Select(g => g.Name)
                .Where(g => g.IsNotNullOrWhiteSpace())
                .ToList() ?? new List<string>();

            var categories = _categories.MapTrackerCatToNewznab(TorrentSyndikatCategories.GetTrackerCategory(row));

            if (!categories.Any())
            {
                categories = _categories.MapTrackerCatToNewznab(row.SubCat);
            }

            return new TorrentInfo
            {
                Guid = details,
                InfoUrl = details,
                DownloadUrl = $"{TorrentSyndikatApi.GetUrl(_settings, "download.php")}?id={row.Id}",
                Title = row.Name,
                Categories = categories,
                PublishDate = DateTimeOffset.FromUnixTimeSeconds(row.Added).UtcDateTime,
                Size = row.Size,
                Files = row.Files,
                Grabs = row.Downloads,
                Seeders = row.Seeders,

                // API v2 provides no leechers
                Peers = row.Seeders,
                Scene = row.ReleaseType == "scene",
                ImdbId = product?.ImdbId ?? 0,
                TmdbId = product?.TmdbId ?? 0,
                TvdbId = product?.TvdbId ?? 0,
                TvMazeId = product?.TvMazeId ?? 0,
                Year = product?.Year ?? 0,
                Genres = genres,
                Description = GetDescription(row, genres),
                MinimumRatio = 1,
                MinimumSeedTime = 96 * 60 * 60,
                DownloadVolumeFactor = 1,
                UploadVolumeFactor = 1
            };
        }

        private string GetDescription(TorrentSyndikatTorrent row, ICollection<string> genres)
        {
            var descriptions = new List<string>();
            var product = row.Product;

            if (product?.Title.IsNotNullOrWhiteSpace() == true)
            {
                descriptions.Add("Title: " + product.Title);
            }

            if (product?.TitleOrigin.IsNotNullOrWhiteSpace() == true)
            {
                descriptions.Add("Original Title: " + product.TitleOrigin);
            }

            if (product?.Year is > 0)
            {
                descriptions.Add("Year: " + product.Year);
            }

            if (product?.Pid is > 0)
            {
                descriptions.Add("Product-Link: " + _settings.BaseUrl.TrimEnd('/') + "/product.php?pid=" + product.Pid);
            }

            if (genres.Any())
            {
                descriptions.Add("Genres: " + string.Join(", ", genres));
            }

            if (row.Tags is { Count: > 0 })
            {
                descriptions.Add("Tags: " + string.Join(", ", row.Tags));
            }

            if (row.ReleaseType.IsNotNullOrWhiteSpace())
            {
                descriptions.Add("Release Type: " + row.ReleaseType);
            }

            return descriptions.Any() ? string.Join(Environment.NewLine, descriptions) : null;
        }

        public Action<IDictionary<string, string>, DateTime?> CookiesUpdater { get; set; }
    }

    public class TorrentSyndikatSettingsValidator : NoAuthSettingsValidator<TorrentSyndikatSettings>
    {
        public TorrentSyndikatSettingsValidator()
        {
            RuleFor(c => c.ApiKey).NotEmpty();
            RuleFor(c => c.MaxPages).InclusiveBetween(1, 10);
        }
    }

    public class TorrentSyndikatSettings : NoAuthTorrentBaseSettings
    {
        private static readonly TorrentSyndikatSettingsValidator Validator = new();

        public TorrentSyndikatSettings()
        {
            ApiKey = "";
            ReleaseTypes = new List<int>();
            MaxPages = 3;
        }

        [FieldDefinition(2, Label = "ApiKey", Privacy = PrivacyLevel.ApiKey, HelpText = "IndexerTorrentSyndikatSettingsApiKeyHelpText")]
        public string ApiKey { get; set; }

        [FieldDefinition(3, Label = "Products Only", Type = FieldType.Checkbox, HelpText = "Limit search to torrents linked to a product")]
        public bool ProductsOnly { get; set; }

        [FieldDefinition(4, Label = "Release Types", Type = FieldType.Select, SelectOptions = typeof(TorrentSyndikatReleaseTypes))]
        public IEnumerable<int> ReleaseTypes { get; set; }

        [FieldDefinition(5, Label = "Maximum Pages", Type = FieldType.Number, Advanced = true, HelpText = "Maximum number of result pages (30 results each) fetched per automatic search. Every page counts as one request against the daily API request limit. RSS syncs always fetch a single page, manual searches in Prowlarr fetch as many pages as needed for the requested number of results (up to 10).")]
        public int MaxPages { get; set; }

        public override NzbDroneValidationResult Validate()
        {
            return new NzbDroneValidationResult(Validator.Validate(this));
        }
    }

    public enum TorrentSyndikatReleaseTypes
    {
        [FieldOption]
        P2P = 1,
        [FieldOption]
        Scene = 2,
        [FieldOption(Label = "O-Scene")]
        O_Scene = 3
    }

    public class TorrentSyndikatResponse
    {
        public int TotalResults { get; set; }
        public int PerPage { get; set; }
        public long NextPageId { get; set; }
        public List<TorrentSyndikatTorrent> Data { get; set; }
    }

    public class TorrentSyndikatErrorResponse
    {
        public string Msg { get; set; }
    }

    public class TorrentSyndikatTorrent
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public long Added { get; set; }
        public bool IsPack { get; set; }
        public bool IsForeign { get; set; }
        public long Size { get; set; }
        public string Cat { get; set; }
        public string SubCat { get; set; }
        public int Files { get; set; }
        public int Downloads { get; set; }
        public int Seeders { get; set; }
        public string ReleaseType { get; set; }

        [JsonProperty("grpname")]
        public string GroupName { get; set; }
        public List<TorrentSyndikatGenre> Genres { get; set; }
        public List<string> Tags { get; set; }
        public TorrentSyndikatProduct Product { get; set; }
    }

    public class TorrentSyndikatProduct
    {
        public int Pid { get; set; }
        public string TitleOrigin { get; set; }
        public string Title { get; set; }
        public int? Year { get; set; }
        public int? ImdbId { get; set; }
        public int? TmdbId { get; set; }
        public int? TvdbId { get; set; }

        [JsonProperty("tvmazeId")]
        public int? TvMazeId { get; set; }
        public List<TorrentSyndikatGenre> Genres { get; set; }
    }

    public class TorrentSyndikatGenre
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }
}
