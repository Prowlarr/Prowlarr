using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Languages;

namespace NzbDrone.Core.Applications
{
    public static class ApplicationLanguageMapper
    {
        // Maps Prowlarr language IDs to an application's own IDs by matching names against the select options
        // the application itself returns in its indexer schema. Each app numbers languages independently
        // (e.g. Arabic is 31 in Radarr but 26 in Sonarr), so Prowlarr IDs are never sent as-is: only IDs the
        // target app listed can be returned.
        //
        // Returns null ("don't manage the field", the app keeps its own value) when:
        //  - nothing is chosen in Prowlarr, or only IDs Prowlarr no longer knows
        //  - the app doesn't expose a language list (older versions without the field / without options)
        //
        // Otherwise returns the app's IDs for the chosen languages:
        //  - a language the app doesn't have (older version, or one app has it and the other doesn't) is skipped
        //  - if none of the chosen languages exist in the app, the result is empty, so the app's value is cleared
        //    to match what Prowlarr asks for
        //  - names match case-insensitively; duplicates are removed; output is sorted for stable comparisons
        public static List<int> MapToApplication(IEnumerable<int> prowlarrLanguageIds, IEnumerable<SelectOption> applicationOptions)
        {
            var languages = (prowlarrLanguageIds ?? Enumerable.Empty<int>())
                .Select(Language.FindById)
                .Where(l => l != null)
                .Distinct()
                .ToList();

            if (languages.Count == 0 || applicationOptions == null)
            {
                return null;
            }

            var optionsByName = applicationOptions
                .Where(o => o.Name != null)
                .GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);

            if (optionsByName.Count == 0)
            {
                return null;
            }

            return languages
                .Where(l => optionsByName.ContainsKey(l.Name))
                .Select(l => optionsByName[l.Name])
                .Distinct()
                .OrderBy(id => id)
                .ToList();
        }

        // Order-insensitive comparison of field values (JArray from the app's API or our own list); null equals empty
        public static bool LanguageIdsEqual(object value, object otherValue)
        {
            return ToIdSet(value).SetEquals(ToIdSet(otherValue));
        }

        private static HashSet<int> ToIdSet(object value)
        {
            return value switch
            {
                null => new HashSet<int>(),
                JArray array => array.Where(t => t.Type != JTokenType.Null).Select(t => t.Value<int>()).ToHashSet(),
                IEnumerable<int> ids => ids.ToHashSet(),
                _ => new HashSet<int>()
            };
        }
    }
}
