using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Applications;
using NzbDrone.Core.Applications.Sonarr;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Newznab;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Profiles;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.ApplicationTests.SonarrTests
{
    [TestFixture]
    public class SonarrMultiLanguagesFixture : CoreTest<Sonarr>
    {
        private const int RemoteIndexerId = 10;

        // Shape of Sonarr's /api/v3/indexer/schema response (trimmed to relevant fields).
        // Sonarr numbers languages differently from Prowlarr/Radarr (e.g. Arabic = 26, Malay = 49).
        private const string SchemaWithMultiLanguages = @"[
          {
            ""implementation"": ""Newznab"", ""configContract"": ""NewznabSettings"",
            ""fields"": [
              { ""name"": ""baseUrl"", ""value"": ""https://api.nzbgeek.info"" },
              { ""name"": ""apiPath"", ""value"": ""/api"" },
              { ""name"": ""apiKey"" },
              { ""name"": ""categories"", ""value"": [5030, 5040] },
              { ""name"": ""animeCategories"", ""value"": [] },
              { ""name"": ""animeStandardFormatSearch"", ""value"": false },
              { ""name"": ""additionalParameters"" },
              { ""name"": ""multiLanguages"", ""value"": [], ""type"": ""select"", ""selectOptions"": [
                  { ""value"": -2, ""name"": ""Original"", ""order"": 0 },
                  { ""value"": 26, ""name"": ""Arabic"", ""order"": 0 },
                  { ""value"": 1, ""name"": ""English"", ""order"": 0 },
                  { ""value"": 2, ""name"": ""French"", ""order"": 0 },
                  { ""value"": 49, ""name"": ""Malay"", ""order"": 0 }
              ] },
              { ""name"": ""failDownloads"", ""value"": [] }
            ]
          },
          {
            ""implementation"": ""Torznab"", ""configContract"": ""TorznabSettings"",
            ""fields"": [
              { ""name"": ""baseUrl"" }, { ""name"": ""apiPath"", ""value"": ""/api"" }, { ""name"": ""apiKey"" },
              { ""name"": ""categories"", ""value"": [] }, { ""name"": ""animeCategories"", ""value"": [] }, { ""name"": ""multiLanguages"", ""value"": [] }
            ]
          }
        ]";

        // Schema of a Sonarr version without Multi Languages support
        private const string SchemaWithoutMultiLanguages = @"[
          { ""implementation"": ""Newznab"", ""configContract"": ""NewznabSettings"", ""fields"": [
              { ""name"": ""baseUrl"" }, { ""name"": ""apiPath"", ""value"": ""/api"" }, { ""name"": ""apiKey"" },
              { ""name"": ""categories"", ""value"": [] }, { ""name"": ""animeCategories"", ""value"": [] } ] },
          { ""implementation"": ""Torznab"", ""configContract"": ""TorznabSettings"", ""fields"": [
              { ""name"": ""baseUrl"" }, { ""name"": ""apiPath"", ""value"": ""/api"" }, { ""name"": ""apiKey"" },
              { ""name"": ""categories"", ""value"": [] }, { ""name"": ""animeCategories"", ""value"": [] } ] }
        ]";

        private IndexerDefinition _indexer;
        private NewznabSettings _indexerSettings;
        private List<SonarrIndexer> _added;
        private List<SonarrIndexer> _updated;

        [SetUp]
        public void Setup()
        {
            Mocker.SetConstant<ICacheManager>(Mocker.Resolve<CacheManager>());

            Subject.Definition = new ApplicationDefinition
            {
                Id = 1,
                Name = "Sonarr",
                Settings = new SonarrSettings { BaseUrl = "http://sonarr:8989", ApiKey = "sonarrkey" }
            };

            _indexerSettings = new NewznabSettings { BaseUrl = "http://indexer.local/" };

            var capabilities = new IndexerCapabilities();
            capabilities.Categories.AddCategoryMapping(5000, NewznabStandardCategory.TV);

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

            _added = new List<SonarrIndexer>();
            _updated = new List<SonarrIndexer>();

            Mocker.GetMock<ISonarrV3Proxy>()
                .Setup(v => v.AddIndexer(It.IsAny<SonarrIndexer>(), It.IsAny<SonarrSettings>()))
                .Callback<SonarrIndexer, SonarrSettings>((i, _) => _added.Add(RoundTrip(i)))
                .Returns<SonarrIndexer, SonarrSettings>((i, _) =>
                {
                    var remote = RoundTrip(i);
                    remote.Id = RemoteIndexerId;
                    return remote;
                });

            Mocker.GetMock<ISonarrV3Proxy>()
                .Setup(v => v.UpdateIndexer(It.IsAny<SonarrIndexer>(), It.IsAny<SonarrSettings>()))
                .Callback<SonarrIndexer, SonarrSettings>((i, _) => _updated.Add(RoundTrip(i)))
                .Returns<SonarrIndexer, SonarrSettings>((i, _) => i);

            GivenSchema(SchemaWithMultiLanguages);
        }

        private static SonarrIndexer RoundTrip(SonarrIndexer indexer)
        {
            return Json.Deserialize<SonarrIndexer>(indexer.ToJson());
        }

        private void GivenSchema(string schemaJson)
        {
            Mocker.GetMock<ISonarrV3Proxy>()
                .Setup(v => v.GetIndexerSchema(It.IsAny<SonarrSettings>()))
                .Returns(() => Json.Deserialize<List<SonarrIndexer>>(schemaJson));
        }

        private void GivenProwlarrLanguages(params Language[] languages)
        {
            _indexerSettings.BaseSettings.MultiLanguages = languages.Select(l => l.Id).ToArray();
        }

        // What Sonarr returns for the already synced indexer
        private void GivenRemoteIndexer(params int[] remoteLanguages)
        {
            var remote = Json.Deserialize<SonarrIndexer>(@"{
              ""id"": 10, ""name"": ""Indexer (Prowlarr)"", ""enableRss"": true, ""enableAutomaticSearch"": true, ""enableInteractiveSearch"": true,
              ""priority"": 25, ""implementation"": ""Newznab"", ""configContract"": ""NewznabSettings"", ""downloadClientId"": 0, ""tags"": [],
              ""fields"": [
                { ""name"": ""baseUrl"", ""value"": ""http://localhost:9696/1/"" },
                { ""name"": ""apiPath"", ""value"": ""/api"" },
                { ""name"": ""apiKey"", ""value"": ""********"" },
                { ""name"": ""categories"", ""value"": [5000] },
                { ""name"": ""animeCategories"", ""value"": [] },
                { ""name"": ""animeStandardFormatSearch"", ""value"": true },
                { ""name"": ""additionalParameters"" },
                { ""name"": ""multiLanguages"", ""value"": " + new JArray(remoteLanguages).ToString(Newtonsoft.Json.Formatting.None) + @" },
                { ""name"": ""failDownloads"", ""value"": [0] }
              ]
            }");

            Mocker.GetMock<ISonarrV3Proxy>()
                .Setup(v => v.GetIndexer(RemoteIndexerId, It.IsAny<SonarrSettings>()))
                .Returns(remote);
        }

        private static int[] MultiLanguagesOf(SonarrIndexer indexer)
        {
            var field = indexer.Fields.SingleOrDefault(f => f.Name == "multiLanguages");

            return field == null ? null : ((JArray)field.Value).Select(t => t.Value<int>()).ToArray();
        }

        [Test]
        public void add_should_map_prowlarr_languages_to_sonarr_ids_by_name()
        {
            GivenProwlarrLanguages(Language.French, Language.Original, Language.Arabic, Language.Malay);

            Subject.AddIndexer(_indexer);

            MultiLanguagesOf(_added.Single()).Should().BeEquivalentTo(new[] { -2, 2, 26, 49 });
        }

        [Test]
        public void add_should_skip_languages_sonarr_does_not_have()
        {
            GivenProwlarrLanguages(Language.French, Language.Afrikaans);

            Subject.AddIndexer(_indexer);

            MultiLanguagesOf(_added.Single()).Should().BeEquivalentTo(new[] { 2 });
        }

        [Test]
        public void add_should_not_send_multi_languages_when_nothing_chosen_in_prowlarr()
        {
            Subject.AddIndexer(_indexer);

            MultiLanguagesOf(_added.Single()).Should().BeNull();
        }

        [Test]
        public void add_should_not_send_select_options_back_to_sonarr()
        {
            GivenProwlarrLanguages(Language.French);

            Subject.AddIndexer(_indexer);

            Mocker.GetMock<ISonarrV3Proxy>()
                .Verify(v => v.AddIndexer(It.Is<SonarrIndexer>(i => !i.ToJson().Contains("selectOptions")), It.IsAny<SonarrSettings>()), Times.Once());
        }

        [Test]
        public void add_should_not_send_multi_languages_to_sonarr_without_support()
        {
            GivenSchema(SchemaWithoutMultiLanguages);
            GivenProwlarrLanguages(Language.French);

            Subject.AddIndexer(_indexer);

            MultiLanguagesOf(_added.Single()).Should().BeNull();
        }

        [Test]
        public void update_should_not_touch_sonarr_value_when_nothing_chosen_in_prowlarr()
        {
            GivenRemoteIndexer(4);

            Subject.UpdateIndexer(_indexer);

            Mocker.GetMock<ISonarrV3Proxy>().Verify(v => v.UpdateIndexer(It.IsAny<SonarrIndexer>(), It.IsAny<SonarrSettings>()), Times.Never());
        }

        [Test]
        public void forced_update_should_keep_sonarr_value_when_nothing_chosen_in_prowlarr()
        {
            GivenRemoteIndexer(4);

            Subject.UpdateIndexer(_indexer, true);

            MultiLanguagesOf(_updated.Single()).Should().BeEquivalentTo(new[] { 4 });
        }

        [Test]
        public void update_should_push_languages_when_they_differ()
        {
            GivenRemoteIndexer(4);
            GivenProwlarrLanguages(Language.Arabic, Language.Original);

            Subject.UpdateIndexer(_indexer);

            MultiLanguagesOf(_updated.Single()).Should().BeEquivalentTo(new[] { -2, 26 });
        }

        [Test]
        public void update_should_not_push_when_languages_match_in_another_order()
        {
            GivenRemoteIndexer(26, -2);
            GivenProwlarrLanguages(Language.Original, Language.Arabic);

            Subject.UpdateIndexer(_indexer);

            Mocker.GetMock<ISonarrV3Proxy>().Verify(v => v.UpdateIndexer(It.IsAny<SonarrIndexer>(), It.IsAny<SonarrSettings>()), Times.Never());
        }

        [Test]
        public void update_should_keep_other_sonarr_fields_when_pushing_languages()
        {
            GivenRemoteIndexer(4);
            GivenProwlarrLanguages(Language.French);

            Subject.UpdateIndexer(_indexer);

            ((JArray)_updated.Single().Fields.Single(f => f.Name == "failDownloads").Value).Should().HaveCount(1);
        }

        [Test]
        public void test_connection_should_work_without_indexer_settings()
        {
            Mocker.GetMock<ISonarrV3Proxy>()
                .Setup(v => v.TestConnection(It.IsAny<SonarrIndexer>(), It.IsAny<SonarrSettings>()))
                .Returns((FluentValidation.Results.ValidationFailure)null);

            Subject.Test().IsValid.Should().BeTrue();
        }
    }
}
