using System;
using System.Collections.Generic;
using System.Linq;

namespace NzbDrone.Core.Languages
{
    // Languages Prowlarr can pass on to applications (e.g. an indexer's Multi Languages).
    // Applications number their languages independently (Sonarr and Radarr IDs differ), so these IDs are
    // Prowlarr's own and are mapped to each application by name when syncing.
    // IDs are persisted in indexer settings: never change or reuse an existing ID.
    public class Language : IEquatable<Language>
    {
        private Language(int id, string name)
        {
            Id = id;
            Name = name;
        }

        public int Id { get; }
        public string Name { get; }

        public static Language Original => new(-2, "Original");
        public static Language English => new(1, "English");
        public static Language French => new(2, "French");
        public static Language Spanish => new(3, "Spanish");
        public static Language German => new(4, "German");
        public static Language Italian => new(5, "Italian");
        public static Language Danish => new(6, "Danish");
        public static Language Dutch => new(7, "Dutch");
        public static Language Japanese => new(8, "Japanese");
        public static Language Icelandic => new(9, "Icelandic");
        public static Language Chinese => new(10, "Chinese");
        public static Language Russian => new(11, "Russian");
        public static Language Polish => new(12, "Polish");
        public static Language Vietnamese => new(13, "Vietnamese");
        public static Language Swedish => new(14, "Swedish");
        public static Language Norwegian => new(15, "Norwegian");
        public static Language Finnish => new(16, "Finnish");
        public static Language Turkish => new(17, "Turkish");
        public static Language Portuguese => new(18, "Portuguese");
        public static Language Flemish => new(19, "Flemish");
        public static Language Greek => new(20, "Greek");
        public static Language Korean => new(21, "Korean");
        public static Language Hungarian => new(22, "Hungarian");
        public static Language Hebrew => new(23, "Hebrew");
        public static Language Lithuanian => new(24, "Lithuanian");
        public static Language Czech => new(25, "Czech");
        public static Language Hindi => new(26, "Hindi");
        public static Language Romanian => new(27, "Romanian");
        public static Language Thai => new(28, "Thai");
        public static Language Bulgarian => new(29, "Bulgarian");
        public static Language PortugueseBR => new(30, "Portuguese (Brazil)");
        public static Language Arabic => new(31, "Arabic");
        public static Language Ukrainian => new(32, "Ukrainian");
        public static Language Persian => new(33, "Persian");
        public static Language Bengali => new(34, "Bengali");
        public static Language Slovak => new(35, "Slovak");
        public static Language Latvian => new(36, "Latvian");
        public static Language SpanishLatino => new(37, "Spanish (Latino)");
        public static Language Catalan => new(38, "Catalan");
        public static Language Croatian => new(39, "Croatian");
        public static Language Serbian => new(40, "Serbian");
        public static Language Bosnian => new(41, "Bosnian");
        public static Language Estonian => new(42, "Estonian");
        public static Language Tamil => new(43, "Tamil");
        public static Language Indonesian => new(44, "Indonesian");
        public static Language Telugu => new(45, "Telugu");
        public static Language Macedonian => new(46, "Macedonian");
        public static Language Slovenian => new(47, "Slovenian");
        public static Language Malayalam => new(48, "Malayalam");
        public static Language Kannada => new(49, "Kannada");
        public static Language Albanian => new(50, "Albanian");
        public static Language Afrikaans => new(51, "Afrikaans");
        public static Language Marathi => new(52, "Marathi");
        public static Language Tagalog => new(53, "Tagalog");
        public static Language Urdu => new(54, "Urdu");
        public static Language Romansh => new(55, "Romansh");
        public static Language Mongolian => new(56, "Mongolian");
        public static Language Georgian => new(57, "Georgian");
        public static Language Irish => new(58, "Irish");
        public static Language Azerbaijani => new(59, "Azerbaijani");
        public static Language Uzbek => new(60, "Uzbek");
        public static Language Malay => new(61, "Malay");

        public static List<Language> All => new()
        {
            Original,
            English,
            French,
            Spanish,
            German,
            Italian,
            Danish,
            Dutch,
            Japanese,
            Icelandic,
            Chinese,
            Russian,
            Polish,
            Vietnamese,
            Swedish,
            Norwegian,
            Finnish,
            Turkish,
            Portuguese,
            Flemish,
            Greek,
            Korean,
            Hungarian,
            Hebrew,
            Lithuanian,
            Czech,
            Hindi,
            Romanian,
            Thai,
            Bulgarian,
            PortugueseBR,
            Arabic,
            Ukrainian,
            Persian,
            Bengali,
            Slovak,
            Latvian,
            SpanishLatino,
            Catalan,
            Croatian,
            Serbian,
            Bosnian,
            Estonian,
            Tamil,
            Indonesian,
            Telugu,
            Macedonian,
            Slovenian,
            Malayalam,
            Kannada,
            Albanian,
            Afrikaans,
            Marathi,
            Tagalog,
            Urdu,
            Romansh,
            Mongolian,
            Georgian,
            Irish,
            Azerbaijani,
            Uzbek,
            Malay
        };

        public static Language FindById(int id)
        {
            return All.FirstOrDefault(l => l.Id == id);
        }

        public bool Equals(Language other)
        {
            return other is not null && Id == other.Id;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as Language);
        }

        public override int GetHashCode()
        {
            return Id.GetHashCode();
        }

        public override string ToString()
        {
            return Name;
        }
    }
}
