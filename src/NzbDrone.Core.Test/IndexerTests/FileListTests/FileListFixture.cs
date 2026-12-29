using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Definitions.FileList;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.IndexerTests.FileListTests
{
    [TestFixture]
    public class FileListFixture : CoreTest<FileList>
    {
        [SetUp]
        public void Setup()
        {
            Subject.Definition = new IndexerDefinition
            {
                Name = "FileList",
                Settings = new FileListSettings
                {
                    BaseUrl = "https://filelist.io/",
                    Username = "someuser",
                    Passkey = "somepass"
                }
            };
        }

        [Test]
        public async Task should_parse_recent_feed_from_FileList()
        {
            var recentFeed = ReadAllText(@"Files/Indexers/FileList/recentfeed.json");

            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(It.Is<HttpRequest>(v => v.Method == HttpMethod.Get), Subject.Definition))
                .ReturnsAsync((HttpRequest r, IndexerDefinition _) => new HttpResponse(r, new HttpHeader { { "Content-Type", "application/json" } }, new CookieCollection(), recentFeed));

            var releases = (await Subject.Fetch(new MovieSearchCriteria { Categories = [2000] })).Releases;

            releases.Should().HaveCount(4);
            releases.First().Should().BeOfType<TorrentInfo>();

            var torrentInfo = releases.First() as TorrentInfo;

            torrentInfo.Title.Should().Be("Storming.Juno.2010.1080p.BluRay.x264-GUACAMOLE");
            torrentInfo.DownloadProtocol.Should().Be(DownloadProtocol.Torrent);
            torrentInfo.DownloadUrl.Should().Be("https://filelist.io/download.php?id=665873&passkey=somepass");
            torrentInfo.InfoUrl.Should().Be("https://filelist.io/details.php?id=665873");
            torrentInfo.CommentUrl.Should().BeNullOrEmpty();
            torrentInfo.Indexer.Should().Be(Subject.Definition.Name);
            torrentInfo.PublishDate.Should().Be(DateTime.Parse("2020-01-25 20:20:19"));
            torrentInfo.Size.Should().Be(8300512414);
            torrentInfo.InfoHash.Should().Be(null);
            torrentInfo.MagnetUrl.Should().Be(null);
            torrentInfo.Peers.Should().Be(2 + 12);
            torrentInfo.Seeders.Should().Be(12);

            releases.Any(t => t.IndexerFlags.Contains(IndexerFlag.Internal)).Should().Be(true);
        }

        [Test]
        public async Task should_retry_when_connection_is_reset()
        {
            var recentFeed = ReadAllText(@"Files/Indexers/FileList/recentfeed.json");

            Mocker.GetMock<IIndexerHttpClient>()
                .SetupSequence(o => o.ExecuteProxiedAsync(It.IsAny<HttpRequest>(), Subject.Definition))
                .ThrowsAsync(RequestException(HttpRequestError.Unknown, SocketError.ConnectionReset))
                .ReturnsAsync(new HttpResponse(new HttpRequest("https://filelist.io"), new HttpHeader { { "Content-Type", "application/json" } }, new CookieCollection(), recentFeed));

            var releases = (await Subject.Fetch(new MovieSearchCriteria { Categories = new[] { 2000 } })).Releases;

            releases.Should().HaveCount(4);
            Mocker.GetMock<IIndexerHttpClient>().Verify(o => o.ExecuteProxiedAsync(It.IsAny<HttpRequest>(), Subject.Definition), Times.Exactly(2));
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_not_retry_when_connection_is_refused()
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(It.IsAny<HttpRequest>(), Subject.Definition))
                .ThrowsAsync(RequestException(HttpRequestError.ConnectionError, SocketError.ConnectionRefused));

            var releases = (await Subject.Fetch(new MovieSearchCriteria { Categories = new[] { 2000 } })).Releases;

            releases.Should().BeEmpty();
            Mocker.GetMock<IIndexerHttpClient>().Verify(o => o.ExecuteProxiedAsync(It.IsAny<HttpRequest>(), Subject.Definition), Times.Once());
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_not_retry_grab_when_connection_is_reset()
        {
            Mocker.GetMock<IIndexerHttpClient>()
                .Setup(o => o.ExecuteProxiedAsync(It.IsAny<HttpRequest>(), Subject.Definition))
                .ThrowsAsync(RequestException(HttpRequestError.Unknown, SocketError.ConnectionReset));

            Assert.ThrowsAsync<HttpRequestException>(() => Subject.Download(new Uri("https://filelist.io/download.php?id=1")));

            Mocker.GetMock<IIndexerHttpClient>().Verify(o => o.ExecuteProxiedAsync(It.IsAny<HttpRequest>(), Subject.Definition), Times.Once());
            ExceptionVerification.IgnoreErrors();
        }

        // The shape .NET gives these failures
        private static HttpRequestException RequestException(HttpRequestError error, SocketError socketError)
        {
            var inner = new IOException("Unable to read data from the transport connection.", new SocketException((int)socketError));

            return new HttpRequestException(error, "An error occurred while sending the request.", inner);
        }
    }
}
