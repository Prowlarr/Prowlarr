using System;
using System.Collections.Generic;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Applications;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.ApplicationTests
{
    [TestFixture]
    public class ApplicationLanguageMapperFixture : CoreTest
    {
        // IDs deliberately different from Prowlarr's, as in Sonarr
        private static readonly List<SelectOption> AppOptions = new()
        {
            new SelectOption { Value = -2, Name = "Original" },
            new SelectOption { Value = 1, Name = "English" },
            new SelectOption { Value = 2, Name = "French" },
            new SelectOption { Value = 26, Name = "Arabic" },
            new SelectOption { Value = 49, Name = "Malay" }
        };

        [Test]
        public void should_map_languages_by_name()
        {
            var result = ApplicationLanguageMapper.MapToApplication(new[] { Language.Arabic.Id, Language.Malay.Id, Language.Original.Id }, AppOptions);

            result.Should().Equal(-2, 26, 49);
        }

        [Test]
        public void should_match_names_case_insensitively()
        {
            var options = new List<SelectOption> { new() { Value = 7, Name = "FRENCH" } };

            ApplicationLanguageMapper.MapToApplication(new[] { Language.French.Id }, options).Should().Equal(7);
        }

        [Test]
        public void should_skip_languages_unknown_to_the_application()
        {
            var result = ApplicationLanguageMapper.MapToApplication(new[] { Language.French.Id, Language.Afrikaans.Id }, AppOptions);

            result.Should().Equal(2);
        }

        [Test]
        public void should_return_empty_list_when_no_chosen_language_exists_in_the_application()
        {
            var result = ApplicationLanguageMapper.MapToApplication(new[] { Language.Afrikaans.Id }, AppOptions);

            result.Should().NotBeNull();
            result.Should().BeEmpty();
        }

        [Test]
        public void should_ignore_unknown_prowlarr_ids_and_duplicates()
        {
            var result = ApplicationLanguageMapper.MapToApplication(new[] { 9999, Language.French.Id, Language.French.Id }, AppOptions);

            result.Should().Equal(2);
        }

        [Test]
        public void should_return_null_when_nothing_is_chosen()
        {
            ApplicationLanguageMapper.MapToApplication(null, AppOptions).Should().BeNull();
            ApplicationLanguageMapper.MapToApplication(Array.Empty<int>(), AppOptions).Should().BeNull();
            ApplicationLanguageMapper.MapToApplication(new[] { 9999 }, AppOptions).Should().BeNull();
        }

        [Test]
        public void should_return_null_when_application_does_not_expose_languages()
        {
            ApplicationLanguageMapper.MapToApplication(new[] { Language.French.Id }, null).Should().BeNull();
            ApplicationLanguageMapper.MapToApplication(new[] { Language.French.Id }, new List<SelectOption>()).Should().BeNull();
        }

        [Test]
        public void should_compare_language_ids_ignoring_order()
        {
            ApplicationLanguageMapper.LanguageIdsEqual(new JArray(2, -2), new JArray(-2, 2)).Should().BeTrue();
            ApplicationLanguageMapper.LanguageIdsEqual(new JArray(2), new[] { 2 }).Should().BeTrue();
        }

        [Test]
        public void should_detect_language_id_differences()
        {
            ApplicationLanguageMapper.LanguageIdsEqual(new JArray(2), new JArray(2, 3)).Should().BeFalse();
            ApplicationLanguageMapper.LanguageIdsEqual(new JArray(2), null).Should().BeFalse();
        }

        [Test]
        public void should_treat_null_and_empty_as_equal()
        {
            ApplicationLanguageMapper.LanguageIdsEqual(null, new JArray()).Should().BeTrue();
        }
    }
}
