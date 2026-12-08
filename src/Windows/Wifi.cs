using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;

namespace Sona.Installer
{
    /// <summary>
    /// The Wi-Fi network Windows is on, and its password, read with
    /// Windows' own netsh, only when the person has said yes to carrying it
    /// over to Sona.
    /// </summary>
    public static class Wifi
    {
        static string Netsh => Path.Combine(Tools.System32, "netsh.exe");

        /// <summary>The name of the Wi-Fi network this computer is connected to, or "".</summary>
        public static string ConnectedSsid()
        {
            try
            {
                var r = Tools.Run(Netsh, "wlan show interfaces", null, 20);
                if (r.ExitCode != 0) return "";
                // "    SSID                   : Home" (not "BSSID"). Only when connected.
                bool connected = Regex.IsMatch(r.Output, @"^\s*State\s*:\s*connected", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                var m = Regex.Match(r.Output, @"^\s*SSID\s*:\s*(.+?)\s*$", RegexOptions.Multiline);
                return connected && m.Success ? m.Groups[1].Value : "";
            }
            catch (Exception) { return ""; }
        }

        /// <summary>
        /// The password of a saved Wi-Fi network, or null if there is none
        /// (an open network) or it can't be carried over (a work network that
        /// signs in with a user name). The exported file is deleted at once.
        /// </summary>
        public static string Password(string ssid, out string why)
        {
            why = "";
            string folder = Path.Combine(Path.GetTempPath(), "sona-wifi-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var r = Tools.Run(Netsh, $"wlan export profile name=\"{ssid.Replace("\"", "")}\" key=clear folder=\"{folder}\"", null, 30);
                string[] files = Directory.GetFiles(folder, "*.xml");
                if (r.ExitCode != 0 || files.Length == 0)
                {
                    why = "Windows did not hand over the Wi-Fi settings.";
                    return null;
                }
                var doc = new XmlDocument();
                doc.Load(files[0]);
                var ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("w", "http://www.microsoft.com/networking/WLAN/profile/v1");
                string auth = doc.SelectSingleNode("//w:authentication", ns)?.InnerText ?? "";
                if (auth.IndexOf("open", StringComparison.OrdinalIgnoreCase) >= 0) return "";
                if (auth.IndexOf("WPA2PSK", StringComparison.OrdinalIgnoreCase) < 0 &&
                    auth.IndexOf("WPA3SAE", StringComparison.OrdinalIgnoreCase) < 0 &&
                    auth.IndexOf("WPAPSK", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    why = "This Wi-Fi network signs in with a user name (a work or school network), which can't be carried over.";
                    return null;
                }
                string key = doc.SelectSingleNode("//w:keyMaterial", ns)?.InnerText;
                if (string.IsNullOrEmpty(key)) why = "Windows did not hand over the Wi-Fi password.";
                return string.IsNullOrEmpty(key) ? null : key;
            }
            catch (Exception e)
            {
                why = "The Wi-Fi settings could not be read: " + e.Message;
                return null;
            }
            finally
            {
                try { Directory.Delete(folder, true); } catch (Exception) { }
            }
        }
    }
}
