using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Definitions.Cardigann;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerTests.CardigannTests
{
    public class CardigannRequestGeneratorFixture : CoreTest<CardigannRequestGenerator>
    {
        [SetUp]
        public void SetUp()
        {
            Mocker.SetConstant(new CardigannDefinition
            {
                Encoding = "UTF-8",
                Links = new List<string> { "https://somesite.com/" },
                Settings = new List<SettingsField>(),
                Caps = new CapabilitiesBlock
                {
                    Modes = new Dictionary<string, List<string>>
                    {
                        { "search", new List<string> { "q" } }
                    }
                },
                Search = new SearchBlock
                {
                    Paths = new List<SearchPathBlock>
                    {
                        new() { Path = "search/{{ if .Keywords }}{{ .Keywords }}{{ else }}{{ .Today.Year }}{{ end }}" },
                        new() { Path = "browse/{{ .Today.Year }}" }
                    }
                }
            });
            Mocker.SetConstant(TimeSpan.Zero);

            Subject.Definition = new IndexerDefinition { Name = "Test" };
            Subject.Settings = new CardigannSettings();
        }

        [Test]
        public void should_search_previous_year_in_january_and_parse_with_current_year()
        {
            var expected = DateTime.Today.Month == 1 ? DateTime.Today.Year - 1 : DateTime.Today.Year;
            var urls = new List<string>();

            foreach (var request in Subject.GetSearchRequests(new BasicSearchCriteria { Categories = Array.Empty<int>() }).GetAllTiers().First().Cast<CardigannRequest>())
            {
                urls.Add(request.Url.FullUri);
                request.Variables[".Today.Year"].Should().Be(DateTime.Today.Year.ToString());
            }

            urls.Should().Equal($"https://somesite.com/search/{expected}", $"https://somesite.com/browse/{expected}");
        }
    }
}
