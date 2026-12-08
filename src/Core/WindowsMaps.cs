using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Sona.Installer
{
    /// <summary>
    /// Windows' names for the time zone, keyboard and language, turned into
    /// the names Sona (NixOS) uses, so the person is not asked again.
    /// </summary>
    public static class WindowsMaps
    {
        /// <summary>
        /// Windows time zone IDs to IANA names (the "001" territory of the
        /// Unicode CLDR table windowsZones.xml, as ICU has it). Generated
        /// with .NET's TimeZoneInfo.TryConvertWindowsIdToIanaId.
        /// </summary>
        static readonly Dictionary<string, string> TimeZones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Afghanistan Standard Time", "Asia/Kabul" },
            { "Alaskan Standard Time", "America/Anchorage" },
            { "Aleutian Standard Time", "America/Adak" },
            { "Altai Standard Time", "Asia/Barnaul" },
            { "Arab Standard Time", "Asia/Riyadh" },
            { "Arabian Standard Time", "Asia/Dubai" },
            { "Arabic Standard Time", "Asia/Baghdad" },
            { "Argentina Standard Time", "America/Buenos_Aires" },
            { "Astrakhan Standard Time", "Europe/Astrakhan" },
            { "Atlantic Standard Time", "America/Halifax" },
            { "AUS Central Standard Time", "Australia/Darwin" },
            { "Aus Central W. Standard Time", "Australia/Eucla" },
            { "AUS Eastern Standard Time", "Australia/Sydney" },
            { "Azerbaijan Standard Time", "Asia/Baku" },
            { "Azores Standard Time", "Atlantic/Azores" },
            { "Bahia Standard Time", "America/Bahia" },
            { "Bangladesh Standard Time", "Asia/Dhaka" },
            { "Belarus Standard Time", "Europe/Minsk" },
            { "Bougainville Standard Time", "Pacific/Bougainville" },
            { "Canada Central Standard Time", "America/Regina" },
            { "Cape Verde Standard Time", "Atlantic/Cape_Verde" },
            { "Caucasus Standard Time", "Asia/Yerevan" },
            { "Cen. Australia Standard Time", "Australia/Adelaide" },
            { "Central America Standard Time", "America/Guatemala" },
            { "Central Asia Standard Time", "Asia/Bishkek" },
            { "Central Brazilian Standard Time", "America/Cuiaba" },
            { "Central Europe Standard Time", "Europe/Budapest" },
            { "Central European Standard Time", "Europe/Warsaw" },
            { "Central Pacific Standard Time", "Pacific/Guadalcanal" },
            { "Central Standard Time", "America/Chicago" },
            { "Central Standard Time (Mexico)", "America/Mexico_City" },
            { "Chatham Islands Standard Time", "Pacific/Chatham" },
            { "China Standard Time", "Asia/Shanghai" },
            { "Cuba Standard Time", "America/Havana" },
            { "E. Africa Standard Time", "Africa/Nairobi" },
            { "E. Australia Standard Time", "Australia/Brisbane" },
            { "E. Europe Standard Time", "Europe/Chisinau" },
            { "E. South America Standard Time", "America/Sao_Paulo" },
            { "Easter Island Standard Time", "Pacific/Easter" },
            { "Eastern Standard Time", "America/New_York" },
            { "Eastern Standard Time (Mexico)", "America/Cancun" },
            { "Egypt Standard Time", "Africa/Cairo" },
            { "Ekaterinburg Standard Time", "Asia/Yekaterinburg" },
            { "Fiji Standard Time", "Pacific/Fiji" },
            { "FLE Standard Time", "Europe/Kiev" },
            { "Georgian Standard Time", "Asia/Tbilisi" },
            { "GMT Standard Time", "Europe/London" },
            { "Greenland Standard Time", "America/Godthab" },
            { "Greenwich Standard Time", "Atlantic/Reykjavik" },
            { "GTB Standard Time", "Europe/Bucharest" },
            { "Haiti Standard Time", "America/Port-au-Prince" },
            { "Hawaiian Standard Time", "Pacific/Honolulu" },
            { "India Standard Time", "Asia/Calcutta" },
            { "Iran Standard Time", "Asia/Tehran" },
            { "Israel Standard Time", "Asia/Jerusalem" },
            { "Jordan Standard Time", "Asia/Amman" },
            { "Kaliningrad Standard Time", "Europe/Kaliningrad" },
            { "Korea Standard Time", "Asia/Seoul" },
            { "Libya Standard Time", "Africa/Tripoli" },
            { "Line Islands Standard Time", "Pacific/Kiritimati" },
            { "Lord Howe Standard Time", "Australia/Lord_Howe" },
            { "Magadan Standard Time", "Asia/Magadan" },
            { "Magallanes Standard Time", "America/Punta_Arenas" },
            { "Marquesas Standard Time", "Pacific/Marquesas" },
            { "Mauritius Standard Time", "Indian/Mauritius" },
            { "Middle East Standard Time", "Asia/Beirut" },
            { "Montevideo Standard Time", "America/Montevideo" },
            { "Morocco Standard Time", "Africa/Casablanca" },
            { "Mountain Standard Time", "America/Denver" },
            { "Mountain Standard Time (Mexico)", "America/Mazatlan" },
            { "Myanmar Standard Time", "Asia/Rangoon" },
            { "N. Central Asia Standard Time", "Asia/Novosibirsk" },
            { "Namibia Standard Time", "Africa/Windhoek" },
            { "Nepal Standard Time", "Asia/Katmandu" },
            { "New Zealand Standard Time", "Pacific/Auckland" },
            { "Newfoundland Standard Time", "America/St_Johns" },
            { "Norfolk Standard Time", "Pacific/Norfolk" },
            { "North Asia East Standard Time", "Asia/Irkutsk" },
            { "North Asia Standard Time", "Asia/Krasnoyarsk" },
            { "North Korea Standard Time", "Asia/Pyongyang" },
            { "Omsk Standard Time", "Asia/Omsk" },
            { "Pacific SA Standard Time", "America/Santiago" },
            { "Pacific Standard Time", "America/Los_Angeles" },
            { "Pacific Standard Time (Mexico)", "America/Tijuana" },
            { "Pakistan Standard Time", "Asia/Karachi" },
            { "Paraguay Standard Time", "America/Asuncion" },
            { "Qyzylorda Standard Time", "Asia/Qyzylorda" },
            { "Romance Standard Time", "Europe/Paris" },
            { "Russia Time Zone 10", "Asia/Srednekolymsk" },
            { "Russia Time Zone 11", "Asia/Kamchatka" },
            { "Russia Time Zone 3", "Europe/Samara" },
            { "Russian Standard Time", "Europe/Moscow" },
            { "SA Eastern Standard Time", "America/Cayenne" },
            { "SA Pacific Standard Time", "America/Bogota" },
            { "SA Western Standard Time", "America/La_Paz" },
            { "Saint Pierre Standard Time", "America/Miquelon" },
            { "Sakhalin Standard Time", "Asia/Sakhalin" },
            { "Samoa Standard Time", "Pacific/Apia" },
            { "Sao Tome Standard Time", "Africa/Sao_Tome" },
            { "Saratov Standard Time", "Europe/Saratov" },
            { "SE Asia Standard Time", "Asia/Bangkok" },
            { "Singapore Standard Time", "Asia/Singapore" },
            { "South Africa Standard Time", "Africa/Johannesburg" },
            { "South Sudan Standard Time", "Africa/Juba" },
            { "Sri Lanka Standard Time", "Asia/Colombo" },
            { "Sudan Standard Time", "Africa/Khartoum" },
            { "Syria Standard Time", "Asia/Damascus" },
            { "Taipei Standard Time", "Asia/Taipei" },
            { "Tasmania Standard Time", "Australia/Hobart" },
            { "Tocantins Standard Time", "America/Araguaina" },
            { "Tokyo Standard Time", "Asia/Tokyo" },
            { "Tomsk Standard Time", "Asia/Tomsk" },
            { "Tonga Standard Time", "Pacific/Tongatapu" },
            { "Transbaikal Standard Time", "Asia/Chita" },
            { "Turkey Standard Time", "Europe/Istanbul" },
            { "Turks And Caicos Standard Time", "America/Grand_Turk" },
            { "Ulaanbaatar Standard Time", "Asia/Ulaanbaatar" },
            { "US Eastern Standard Time", "America/Indianapolis" },
            { "US Mountain Standard Time", "America/Phoenix" },
            { "UTC", "Etc/UTC" },
            { "UTC-02", "Etc/GMT+2" },
            { "UTC-08", "Etc/GMT+8" },
            { "UTC-09", "Etc/GMT+9" },
            { "UTC-11", "Etc/GMT+11" },
            { "UTC+12", "Etc/GMT-12" },
            { "UTC+13", "Etc/GMT-13" },
            { "Venezuela Standard Time", "America/Caracas" },
            { "Vladivostok Standard Time", "Asia/Vladivostok" },
            { "Volgograd Standard Time", "Europe/Volgograd" },
            { "W. Australia Standard Time", "Australia/Perth" },
            { "W. Central Africa Standard Time", "Africa/Lagos" },
            { "W. Europe Standard Time", "Europe/Berlin" },
            { "W. Mongolia Standard Time", "Asia/Hovd" },
            { "West Asia Standard Time", "Asia/Tashkent" },
            { "West Bank Standard Time", "Asia/Hebron" },
            { "West Pacific Standard Time", "Pacific/Port_Moresby" },
            { "Yakutsk Standard Time", "Asia/Yakutsk" },
            { "Yukon Standard Time", "America/Whitehorse" },
        };

        public static string TimeZone(string windowsId) =>
            windowsId != null && TimeZones.TryGetValue(windowsId, out var iana) ? iana : "";

        /// <summary>
        /// Keyboard layouts (KLID, as in HKCU\Keyboard Layout\Preload) to the
        /// console keymaps the Sona network installer offers. Anything else
        /// is left for the installer to ask.
        /// </summary>
        static readonly Dictionary<string, string> Keymaps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "00000409", "us" },       // US
            { "00020409", "us" },       // US International
            { "00010409", "dvorak" },   // US Dvorak
            { "00000809", "uk" },       // United Kingdom
            { "00000407", "de" },       // German
            { "0000040C", "fr" },       // French
            { "0000040A", "es" },       // Spanish (traditional sort)
            { "0000080A", "la-latin1" }, // Latin American
            { "00000410", "it" },       // Italian
        };

        public static string Keymap(string klid)
        {
            if (string.IsNullOrEmpty(klid)) return "";
            if (klid.Length < 8) klid = klid.PadLeft(8, '0');
            return Keymaps.TryGetValue(klid, out var keymap) ? keymap : "";
        }

        /// <summary>"en-US" to "en_US.UTF-8"; "" when Windows' name doesn't fit.</summary>
        public static string Locale(string cultureName)
        {
            if (string.IsNullOrEmpty(cultureName)) return "";
            string[] parts = cultureName.Split('-');
            if (parts.Length < 2) return "";
            string lang = parts[0].ToLowerInvariant();
            string region = parts[parts.Length - 1].ToUpperInvariant();
            if (lang.Length < 2 || lang.Length > 3 || region.Length != 2) return "";
            foreach (char c in lang + region) if (c < 'A' || (c > 'Z' && c < 'a') || c > 'z') return "";
            return $"{lang}_{region}.UTF-8";
        }

        /// <summary>A Linux user name from Windows' (lower case, letters, digits, dash, underscore).</summary>
        public static string UserName(string windowsName)
        {
            var sb = new StringBuilder();
            foreach (char ch in (windowsName ?? "").Normalize(NormalizationForm.FormD).ToLowerInvariant())
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '_' || ch == '-') sb.Append(ch);
                else if (ch == ' ' || ch == '.') sb.Append('-');
            }
            string name = sb.ToString().Trim('-');
            if (name.Length > 0 && char.IsDigit(name[0])) name = "u" + name;
            if (name.Length > 32) name = name.Substring(0, 32);
            if (name == "root" || name == "nixos" || name == "administrator") name = "";
            return name;
        }

        /// <summary>A computer name Linux accepts, from Windows' (DESKTOP-AB12 to desktop-ab12).</summary>
        public static string HostName(string windowsName)
        {
            var sb = new StringBuilder();
            foreach (char ch in (windowsName ?? "").ToLowerInvariant())
            {
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')) sb.Append(ch);
                else if (ch == '-' || ch == '_' || ch == ' ' || ch == '.') sb.Append('-');
            }
            string name = sb.ToString().Trim('-');
            if (name.Length > 63) name = name.Substring(0, 63).Trim('-');
            return name.Length == 0 ? "sona" : name;
        }

        public static bool ValidUserName(string name) =>
            System.Text.RegularExpressions.Regex.IsMatch(name ?? "", "^[a-z_][a-z0-9_-]{0,31}$")
            && name != "root" && name != "nixos";

        public static bool ValidHostName(string name) =>
            System.Text.RegularExpressions.Regex.IsMatch(name ?? "", "^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$");
    }
}
