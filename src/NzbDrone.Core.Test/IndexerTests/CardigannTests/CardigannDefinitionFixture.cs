using System.IO;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Indexers.Definitions.Cardigann;
using NzbDrone.Core.IndexerVersions;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerTests.CardigannTests
{
    public class CardigannDefinitionFixture : CoreTest<IndexerDefinitionUpdateService>
    {
        private CardigannDefinition LoadDefinition(string yaml)
        {
            WithTempAsAppPath();
            var folder = Directory.CreateDirectory(Path.Combine(TestFolderInfo.AppDataFolder, "Definitions"));
            File.WriteAllText(Path.Combine(folder.FullName, "test.yml"), "search: {}\n" + yaml);

            return Subject.GetCachedDefinition("test");
        }

        [Test]
        public void should_disable_torrent_link_test_when_false()
        {
            LoadDefinition("testlinktorrent: false").Testlinktorrent.Should().BeFalse();
        }

        [Test]
        public void should_test_torrent_link_by_default()
        {
            LoadDefinition(string.Empty).Testlinktorrent.Should().BeTrue();
        }
    }
}
