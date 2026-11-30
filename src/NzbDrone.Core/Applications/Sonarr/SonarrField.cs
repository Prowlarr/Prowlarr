using System.Collections.Generic;
using NzbDrone.Core.Annotations;

namespace NzbDrone.Core.Applications.Sonarr
{
    public class SonarrField
    {
        public string Name { get; set; }
        public object Value { get; set; }
        public string Type { get; set; }
        public bool Advanced { get; set; }
        public string Section { get; set; }
        public string Hidden { get; set; }

        // Read from Sonarr's schema; never sent back.
        public List<SelectOption> SelectOptions { get; set; }

        public bool ShouldSerializeSelectOptions() => false;

        public SonarrField Clone()
        {
            return (SonarrField)MemberwiseClone();
        }
    }
}
