using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Sona.Installer
{
    /// <summary>
    /// The answers left for Sona's installer on the SONAWIN partition, as
    /// sona-answers.json, with its SHA-256 in sona-answers.sha256. Sona's
    /// side reads them in installer/sona_fromwindows.py; the two must agree
    /// (format 1).
    /// </summary>
    public sealed class Answers
    {
        public const int Format = 1;
        public const string FileName = "sona-answers.json";
        public const string SumName = "sona-answers.sha256";

        public InstallMode Mode;
        public string DiskGuid = "";          // the GPT disk GUID, "{...}"
        public string DiskDescription = "";   // for saying: "the 256 GB NVMe disk, Samsung ..."
        public long DiskSize;
        public long FreeStart, FreeEnd;       // next to Windows: Sona's space, in bytes from the disk's start
        public string InstallerGuid = "";
        public string EspGuid = "";
        public int BootEntry = -1;            // the Boot#### number the Windows program made
        public string TimeZone = "", Keymap = "", Locale = "";
        public string HostName = "", UserName = "", FullName = "", PasswordHash = "";
        public string WifiSsid = "", WifiPassword = "";
        public string Voice = "openevv";
        public int CancelSeconds = 30;
        public string Program = "Sona Linux Installer";

        static string Bare(string guid) => (guid ?? "").Trim().Trim('{', '}').ToLowerInvariant();

        public Dictionary<string, object> ToDictionary()
        {
            var disk = new Dictionary<string, object>
            {
                ["gpt_guid"] = Bare(DiskGuid),
                ["description"] = DiskDescription,
                ["size_bytes"] = DiskSize,
            };
            var d = new Dictionary<string, object>
            {
                ["format"] = Format,
                ["created_by"] = Program,
                ["created"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                ["mode"] = Mode == InstallMode.Alongside ? "alongside" : "replace",
                ["disk"] = disk,
                ["free_region"] = Mode == InstallMode.Alongside
                    ? new Dictionary<string, object> { ["start_bytes"] = FreeStart, ["end_bytes"] = FreeEnd }
                    : null,
                ["installer_partition"] = new Dictionary<string, object> { ["guid"] = Bare(InstallerGuid) },
                ["esp"] = new Dictionary<string, object> { ["guid"] = Bare(EspGuid) },
                ["boot_entry"] = BootEntry >= 0 ? BootEntry.ToString("X4") : "",
                ["timezone"] = TimeZone,
                ["keymap"] = Keymap,
                ["locale"] = Locale,
                ["hostname"] = HostName,
                ["username"] = UserName,
                ["full_name"] = FullName,
                ["password_hash"] = PasswordHash,
                ["wifi"] = string.IsNullOrEmpty(WifiSsid) ? null
                    : new Dictionary<string, object> { ["ssid"] = WifiSsid, ["password"] = WifiPassword ?? "" },
                ["voice"] = Voice,
                ["cancel_seconds"] = CancelSeconds,
            };
            return d;
        }

        public byte[] Bytes() => new UTF8Encoding(false).GetBytes(Json.Write(ToDictionary()));

        public static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                var sb = new StringBuilder();
                foreach (byte b in sha.ComputeHash(data)) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        public static string SumFile(byte[] answers) => Sha256Hex(answers) + "  " + FileName + "\n";
    }
}
