using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Languages
{
    [TestFixture]
    public class LanguageFixture : CoreTest
    {
        // Snapshot of the language names offered for Multi Languages by Radarr and Sonarr (develop, 2026-11-30),
        // excluding the Unknown/Any placeholders.
        private static readonly string[] RadarrLanguageNames =
        {
            "Original", "English", "French", "Spanish", "German", "Italian", "Danish", "Dutch", "Japanese", "Icelandic",
            "Chinese", "Russian", "Polish", "Vietnamese", "Swedish", "Norwegian", "Finnish", "Turkish", "Portuguese",
            "Flemish", "Greek", "Korean", "Hungarian", "Hebrew", "Lithuanian", "Czech", "Hindi", "Romanian", "Thai",
            "Bulgarian", "Portuguese (Brazil)", "Arabic", "Ukrainian", "Persian", "Bengali", "Slovak", "Latvian",
            "Spanish (Latino)", "Catalan", "Croatian", "Serbian", "Bosnian", "Estonian", "Tamil", "Indonesian", "Telugu",
            "Macedonian", "Slovenian", "Malayalam", "Kannada", "Albanian", "Afrikaans", "Marathi", "Tagalog", "Urdu",
            "Romansh", "Mongolian", "Georgian", "Irish"
        };

        private static readonly string[] SonarrLanguageNames =
        {
            "Original", "English", "French", "Spanish", "German", "Italian", "Danish", "Dutch", "Japanese", "Icelandic",
            "Chinese", "Russian", "Polish", "Vietnamese", "Swedish", "Norwegian", "Finnish", "Turkish", "Portuguese",
            "Flemish", "Greek", "Korean", "Hungarian", "Hebrew", "Lithuanian", "Czech", "Arabic", "Hindi", "Bulgarian",
            "Malayalam", "Ukrainian", "Slovak", "Thai", "Portuguese (Brazil)", "Spanish (Latino)", "Romanian", "Latvian",
            "Persian", "Catalan", "Croatian", "Serbian", "Bosnian", "Estonian", "Tamil", "Indonesian", "Macedonian",
            "Slovenian", "Azerbaijani", "Uzbek", "Malay", "Urdu", "Romansh", "Georgian", "Irish"
        };

        [Test]
        public void should_have_unique_ids()
        {
            Language.All.Select(l => l.Id).Should().OnlyHaveUniqueItems();
        }

        [Test]
        public void should_have_unique_names()
        {
            Language.All.Select(l => l.Name).Should().OnlyHaveUniqueItems();
        }

        [Test]
        public void should_cover_every_language_offered_by_radarr_and_sonarr()
        {
            var expected = RadarrLanguageNames.Union(SonarrLanguageNames);

            Language.All.Select(l => l.Name).Should().BeEquivalentTo(expected);
        }

        [TestCase(-2, "Original")]
        [TestCase(1, "English")]
        [TestCase(2, "French")]
        [TestCase(31, "Arabic")]
        [TestCase(61, "Malay")]
        public void should_keep_persisted_ids_stable(int id, string name)
        {
            Language.FindById(id).Name.Should().Be(name);
        }

        [Test]
        public void should_return_null_for_unknown_id()
        {
            Language.FindById(9999).Should().BeNull();
        }

        [Test]
        public void select_options_should_list_original_first_then_languages_alphabetically()
        {
            var options = new RealLanguageFieldConverter().GetSelectOptions();

            options.Should().HaveCount(Language.All.Count);
            options.First().Name.Should().Be("Original");
            options.First().Value.Should().Be(-2);
            options.Skip(1).Select(o => o.Name).Should().BeInAscendingOrder();
        }
    }
}
