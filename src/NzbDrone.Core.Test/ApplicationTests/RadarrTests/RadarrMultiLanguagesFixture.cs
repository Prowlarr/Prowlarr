using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Applications;
using NzbDrone.Core.Applications.Radarr;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Newznab;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Profiles;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.ApplicationTests.RadarrTests
{
    [TestFixture]
    public class RadarrMultiLanguagesFixture : CoreTest<Radarr>
    {
        private const int RemoteIndexerId = 10;

        // Shape of Radarr's /api/v3/indexer/schema response (trimmed to relevant fields)
        private const string SchemaWithMultiLanguages = @"[
          {
            ""implementation"": ""Newznab"", ""configContract"": ""NewznabSettings"",
            ""fields"": [
              { ""name"": ""baseUrl"", ""value"": ""https://api.nzbgeek.info"" },
              { ""name"": ""apiPath"", ""value"": ""/api"" },
              { ""name"": ""apiKey"" },
              { ""name"": ""categories"", ""value"": [2000, 2010] },
              { ""name"": ""additionalParameters"" },
              { ""name"": ""multiLanguages"", ""value"": [], ""type"": ""select"", ""selectOptions"": [
                  { ""value"": -2, ""name"": ""Original"", ""order"": 0, ""dividerAfter"": true },
                  { ""value"": 51, ""name"": ""Afrikaans"", ""order"": 0 },
                  { ""value"": 31, ""name"": ""Arabic"", ""order"": 0 },
                  { ""value"": 1, ""name"": ""English"", ""order"": 0 },
                  { ""value"": 2, ""name"": ""French"", ""order"": 0 }
              ] },
              { ""name"": ""failDownloads"", ""value"": [] },
              { ""name"": ""removeYear"", ""value"": false }
            ]
          },
          {
            ""implementation"": ""Torznab"", ""configContract"": ""TorznabSettings"",
            ""fields"": [
              { ""name"": ""baseUrl"" }, { ""name"": ""apiPath"", ""value"": ""/api"" }, { ""name"": ""apiKey"" },
              { ""name"": ""categories"", ""value"": [] }, { ""name"": ""multiLanguages"", ""value"": [] }
            ]
          }
        ]";

        // Schema of a Radarr version without Multi Languages support
        private const string SchemaWithoutMultiLanguages = @"[
          { ""implementation"": ""Newznab"", ""configContract"": ""NewznabSettings"", ""fields"": [
              { ""name"": ""baseUrl"" }, { ""name"": ""apiPath"", ""value"": ""/api"" }, { ""name"": ""apiKey"" }, { ""name"": ""categories"", ""value"": [] } ] },
          { ""implementation"": ""Torznab"", ""configContract"": ""TorznabSettings"", ""fields"": [
              { ""name"": ""baseUrl"" }, { ""name"": ""apiPath"", ""value"": ""/api"" }, { ""name"": ""apiKey"" }, { ""name"": ""categories"", ""value"": [] } ] }
        ]";

        private IndexerDefinition _indexer;
        private NewznabSettings _indexerSettings;
        private List<RadarrIndexer> _added;
        private List<RadarrIndexer> _updated;

        [SetUp]
        public void Setup()
        {
            Mocker.SetConstant<ICacheManager>(Mocker.Resolve<CacheManager>());

            Subject.Definition = new ApplicationDefinition
            {
                Id = 1,
                Name = "Radarr",
                Settings = new RadarrSettings { BaseUrl = "http://radarr:7878", ApiKey = "radarrkey" }
            };

            _indexerSettings = new NewznabSettings { BaseUrl = "http://indexer.local/" };

            var capabilities = new IndexerCapabilities();
            capabilities.Categories.AddCategoryMapping(2000, NewznabStandardCategory.Movies);

            _indexer = new IndexerDefinition
            {
                Id = 1,
                Name = "Indexer",
                Enable = true,
                Priority = 25,
                Protocol = DownloadProtocol.Usenet,
                Settings = _indexerSettings,
                Capabilities = capabilities,
                AppProfile = new LazyLoaded<AppSyncProfile>(new AppSyncProfile { EnableRss = true, EnableAutomaticSearch = true, EnableInteractiveSearch = true })
            };

            var indexerInstance = new Mock<IIndexer>();
            indexerInstance.Setup(v => v.GetCapabilities()).Returns(capabilities);
            Mocker.GetMock<IIndexerFactory>().Setup(v => v.GetInstance(It.IsAny<IndexerDefinition>())).Returns(indexerInstance.Object);

            Mocker.GetMock<IConfigFileProvider>().SetupGet(v => v.ApiKey).Returns("prowlarrkey");

            Mocker.GetMock<IAppIndexerMapService>()
                .Setup(v => v.GetMappingsForApp(1))
                .Returns(new List<AppIndexerMap> { new() { Id = 5, AppId = 1, IndexerId = 1, RemoteIndexerId = RemoteIndexerId } });

            _added = new List<RadarrIndexer>();
            _updated = new List<RadarrIndexer>();

            Mocker.GetMock<IRadarrV3Proxy>()
                .Setup(v => v.AddIndexer(It.IsAny<RadarrIndexer>(), It.IsAny<RadarrSettings>()))
                .Callback<RadarrIndexer, RadarrSettings>((i, _) => _added.Add(RoundTrip(i)))
                .Returns<RadarrIndexer, RadarrSettings>((i, _) =>
                {
                    var remote = RoundTrip(i);
                    remote.Id = RemoteIndexerId;
                    return remote;
                });

            Mocker.GetMock<IRadarrV3Proxy>()
                .Setup(v => v.UpdateIndexer(It.IsAny<RadarrIndexer>(), It.IsAny<RadarrSettings>()))
                .Callback<RadarrIndexer, RadarrSettings>((i, _) => _updated.Add(RoundTrip(i)))
                .Returns<RadarrIndexer, RadarrSettings>((i, _) => i);

            GivenSchema(SchemaWithMultiLanguages);
        }

        private static RadarrIndexer RoundTrip(RadarrIndexer indexer)
        {
            return Json.Deserialize<RadarrIndexer>(indexer.ToJson());
        }

        private void GivenSchema(string schemaJson)
        {
            Mocker.GetMock<IRadarrV3Proxy>()
                .Setup(v => v.GetIndexerSchema(It.IsAny<RadarrSettings>()))
                .Returns(() => Json.Deserialize<List<RadarrIndexer>>(schemaJson));
        }

        private void GivenProwlarrLanguages(params Language[] languages)
        {
            _indexerSettings.BaseSettings.MultiLanguages = languages.Select(l => l.Id).ToArray();
        }

        // What Radarr returns for the already synced indexer
        private void GivenRemoteIndexer(params int[] remoteLanguages)
        {
            var remote = Json.Deserialize<RadarrIndexer>(@"{
              ""id"": 10, ""name"": ""Indexer (Prowlarr)"", ""enableRss"": true, ""enableAutomaticSearch"": true, ""enableInteractiveSearch"": true,
              ""priority"": 25, ""implementation"": ""Newznab"", ""configContract"": ""NewznabSettings"", ""downloadClientId"": 0, ""tags"": [],
              ""fields"": [
                { ""name"": ""baseUrl"", ""value"": ""http://localhost:9696/1/"" },
                { ""name"": ""apiPath"", ""value"": ""/api"" },
                { ""name"": ""apiKey"", ""value"": ""********"" },
                { ""name"": ""categories"", ""value"": [2000] },
                { ""name"": ""additionalParameters"" },
                { ""name"": ""multiLanguages"", ""value"": " + new JArray(remoteLanguages).ToString(Newtonsoft.Json.Formatting.None) + @" },
                { ""name"": ""failDownloads"", ""value"": [0] },
                { ""name"": ""removeYear"", ""value"": true }
              ]
            }");

            Mocker.GetMock<IRadarrV3Proxy>()
                .Setup(v => v.GetIndexer(RemoteIndexerId, It.IsAny<RadarrSettings>()))
                .Returns(remote);
        }

        private static int[] MultiLanguagesOf(RadarrIndexer indexer)
        {
            var field = indexer.Fields.SingleOrDefault(f => f.Name == "multiLanguages");

            return field == null ? null : ((JArray)field.Value).Select(t => t.Value<int>()).ToArray();
        }

        [Test]
        public void add_should_send_languages_chosen_in_prowlarr()
        {
            GivenProwlarrLanguages(Language.French, Language.Original, Language.Arabic);

            Subject.AddIndexer(_indexer);

            MultiLanguagesOf(_added.Single()).Should().BeEquivalentTo(new[] { -2, 2, 31 });
        }

        [Test]
        public void add_should_skip_languages_radarr_does_not_have()
        {
            GivenProwlarrLanguages(Language.French, Language.Malay);

            Subject.AddIndexer(_indexer);

            MultiLanguagesOf(_added.Single()).Should().BeEquivalentTo(new[] { 2 });
        }

        [Test]
        public void add_should_send_radarr_default_when_nothing_chosen_in_prowlarr()
        {
            Subject.AddIndexer(_indexer);

            MultiLanguagesOf(_added.Single()).Should().BeEmpty();
        }

        [Test]
        public void add_should_not_send_select_options_back_to_radarr()
        {
            GivenProwlarrLanguages(Language.French);

            Subject.AddIndexer(_indexer);

            Mocker.GetMock<IRadarrV3Proxy>()
                .Verify(v => v.AddIndexer(It.Is<RadarrIndexer>(i => !i.ToJson().Contains("selectOptions")), It.IsAny<RadarrSettings>()), Times.Once());
        }

        [Test]
        public void add_should_not_send_multi_languages_to_radarr_without_support()
        {
            GivenSchema(SchemaWithoutMultiLanguages);
            GivenProwlarrLanguages(Language.French);

            Subject.AddIndexer(_indexer);

            MultiLanguagesOf(_added.Single()).Should().BeNull();
        }

        [Test]
        public void add_should_not_change_cached_schema()
        {
            GivenProwlarrLanguages(Language.French);
            Subject.AddIndexer(_indexer);

            GivenProwlarrLanguages();
            Subject.AddIndexer(_indexer);

            MultiLanguagesOf(_added.Last()).Should().BeEmpty();
        }

        [Test]
        public void update_should_not_touch_radarr_value_when_nothing_chosen_in_prowlarr()
        {
            GivenRemoteIndexer(4);

            Subject.UpdateIndexer(_indexer);

            Mocker.GetMock<IRadarrV3Proxy>().Verify(v => v.UpdateIndexer(It.IsAny<RadarrIndexer>(), It.IsAny<RadarrSettings>()), Times.Never());
        }

        [Test]
        public void forced_update_should_keep_radarr_value_when_nothing_chosen_in_prowlarr()
        {
            GivenRemoteIndexer(4);

            Subject.UpdateIndexer(_indexer, true);

            var updated = _updated.Single();
            MultiLanguagesOf(updated).Should().BeEquivalentTo(new[] { 4 });
            updated.Fields.Single(f => f.Name == "removeYear").Value.Should().Be(true);
        }

        [Test]
        public void update_should_push_languages_when_they_differ()
        {
            GivenRemoteIndexer(4);
            GivenProwlarrLanguages(Language.French, Language.Original);

            Subject.UpdateIndexer(_indexer);

            MultiLanguagesOf(_updated.Single()).Should().BeEquivalentTo(new[] { -2, 2 });
        }

        [Test]
        public void update_should_not_push_when_languages_match_in_another_order()
        {
            GivenRemoteIndexer(2, -2);
            GivenProwlarrLanguages(Language.Original, Language.French);

            Subject.UpdateIndexer(_indexer);

            Mocker.GetMock<IRadarrV3Proxy>().Verify(v => v.UpdateIndexer(It.IsAny<RadarrIndexer>(), It.IsAny<RadarrSettings>()), Times.Never());
        }

        [Test]
        public void update_should_keep_other_radarr_fields_when_pushing_languages()
        {
            GivenRemoteIndexer(4);
            GivenProwlarrLanguages(Language.French);

            Subject.UpdateIndexer(_indexer);

            var updated = _updated.Single();
            updated.Fields.Single(f => f.Name == "removeYear").Value.Should().Be(true);
            ((JArray)updated.Fields.Single(f => f.Name == "failDownloads").Value).Should().HaveCount(1);
        }

        [Test]
        public void test_connection_should_work_without_indexer_settings()
        {
            Mocker.GetMock<IRadarrV3Proxy>()
                .Setup(v => v.TestConnection(It.IsAny<RadarrIndexer>(), It.IsAny<RadarrSettings>()))
                .Returns((FluentValidation.Results.ValidationFailure)null);

            Subject.Test().IsValid.Should().BeTrue();
        }
    }
}
