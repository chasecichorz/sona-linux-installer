using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Sona.Installer
{
    /// <summary>
    /// What the window and the unattended (test) mode share: looking at the
    /// computer, downloading, the summary, installing, undoing. Holds no
    /// window of its own.
    /// </summary>
    public sealed class Session
    {
        public Computer Pc;
        public List<Check> Checks = new List<Check>();
        public Choices Choices = new Choices();
        public string DownloadUrl = "", DownloadSha256 = "";   // given on the command line, for tests
        public Action<string> Log = _ => { };
        public Action<string> Say = _ => { };
        public Action<int> Progress = _ => { };

        public static string Version => typeof(Session).Assembly.GetName().Version.ToString(3);

        public void Look()
        {
            Pc = SystemCheck.Look(Say);
            Checks = SystemCheck.Judge(Pc);
            foreach (var c in Checks) Log(c.ToString());
        }

        public bool Blocked => Checks.Any(c => c.State == CheckState.Blocker);
        public bool CanGoAlongside => Pc?.C != null && Pc.CSizeMin >= 0 && Pc.MaxSonaBytes / DiskPlan.GB >= DiskPlan.MinSonaGB;
        public int MaxSonaGB => Pc == null ? 0 : (int)Math.Min(int.MaxValue, Pc.MaxSonaBytes / DiskPlan.GB);

        /// <summary>Downloads the installer image (or checks the one given). Sets Choices.IsoPath.</summary>
        public async Task Download(CancellationToken cancel)
        {
            if (!string.IsNullOrEmpty(Choices.IsoPath) && File.Exists(Choices.IsoPath))
            {
                if (!string.IsNullOrEmpty(Choices.IsoSha256))
                {
                    Say("Checking the install disc's fingerprint.");
                    if (!await Downloader.Matches(Choices.IsoPath, Choices.IsoSha256, cancel))
                        throw new InvalidOperationException("The install disc given does not match its fingerprint (SHA-256).");
                }
                Engine.CheckImage(Choices.IsoPath);
                return;
            }
            var downloader = new Downloader { Log = Log };
            Release release;
            if (!string.IsNullOrEmpty(DownloadUrl))
            {
                release = new Release { FileName = "sona.iso", Sha256 = DownloadSha256.ToLowerInvariant(), SumFrom = "the command line" };
                release.Sources.Add(new Source { Name = "the address given", Url = DownloadUrl });
            }
            else
            {
                Say("Finding the newest Sona install disc.");
                release = await downloader.FindRelease();
            }
            Log($"Install disc {release.FileName}, SHA-256 {release.Sha256} (from {release.SumFrom}).");
            State.EnsureFolder();
            string path = Path.Combine(State.Folder, "sona.iso");
            int lastTenth = -1;
            var used = await downloader.Download(release, path, (done, total, source) =>
            {
                if (total > 0)
                {
                    int percent = (int)(100 * done / total);
                    Progress(percent);
                    if (percent / 10 != lastTenth)
                    {
                        lastTenth = percent / 10;
                        Say($"Downloaded {percent} percent, from {source.Name}.");
                    }
                }
            }, cancel);
            Say(used == null ? "The install disc was already downloaded, and its fingerprint matches." :
                $"Downloaded from {used.Name}. Its fingerprint matches.");
            Choices.IsoPath = path;
            Choices.IsoSha256 = release.Sha256;
            Engine.CheckImage(path);
        }

        /// <summary>SONAWIN's size: for the downloaded disc when there is one, otherwise the usual size.</summary>
        public long InstallerBytes()
        {
            try
            {
                if (!string.IsNullOrEmpty(Choices.IsoPath) && File.Exists(Choices.IsoPath))
                    return DiskPlan.BytesFor(Engine.CheckImage(Choices.IsoPath).Bytes);
            }
            catch (Exception) { }
            return DiskPlan.InstallerBytes;
        }

        public Answers MakeAnswers()
        {
            var c = Choices;
            return new Answers
            {
                Mode = c.Mode,
                DiskGuid = Pc.DiskGuid,
                DiskDescription = Pc.DiskDescription,
                DiskSize = Pc.DiskSize,
                EspGuid = Pc.Esp?.Guid ?? "",
                TimeZone = WindowsMaps.TimeZone(Pc.TimeZoneId),
                Keymap = WindowsMaps.Keymap(Pc.Keyboard),
                Locale = WindowsMaps.Locale(Pc.Culture),
                HostName = c.HostName,
                UserName = c.UserName,
                FullName = c.FullName,
                PasswordHash = string.IsNullOrEmpty(c.Password) ? "" : ShaCrypt.Hash(c.Password),
                WifiSsid = c.CarryWifi ? c.WifiSsid : "",
                WifiPassword = c.CarryWifi ? c.WifiPassword : "",
                Program = "Sona Linux Installer " + Version,
            };
        }

        /// <summary>Everything that will happen, in sentences, for the last confirmation.</summary>
        public List<string> Summary()
        {
            var c = Choices;
            var lines = new List<string>();
            long installerBytes = InstallerBytes();
            var plan = DiskPlan.Make(c.Mode, Pc.C, Math.Max(0, Pc.CSizeMin), Pc.Partitions, Pc.DiskSize, (long)c.SonaGB * DiskPlan.GB, installerBytes);
            if (c.Mode == InstallMode.Alongside)
            {
                lines.Add($"Sona will be installed next to Windows, on {Pc.DiskDescription}.");
                lines.Add(plan.Shrink
                    ? $"Drive C will shrink from {plan.OriginalCSize / DiskPlan.GB} GB to {plan.NewCSize / DiskPlan.GB} GB, using Windows' own tools. Your files on it stay as they are."
                    : "Drive C keeps its size: there is free space after it already.");
                lines.Add($"Sona gets {c.SonaGB} GB, and a {installerBytes / DiskPlan.GiB} GB partition holds Sona's install disc until Sona is installed; at Sona's first start, Sona gets that space too.");
                lines.Add("Afterwards, each time the computer starts, a boot menu beeps and starts Sona after a few seconds. Windows is in that menu too.");
            }
            else
            {
                lines.Add($"Sona will REPLACE Windows. Everything on {Pc.DiskDescription} will be erased: Windows, your programs and your files on it.");
                lines.Add("Other disks and USB drives are not touched.");
                if (plan.Shrink) lines.Add($"First drive C shrinks by {(plan.OriginalCSize - plan.NewCSize + DiskPlan.GB / 2) / DiskPlan.GB} GB, to make room for Sona's install disc.");
            }
            lines.Add("Fast Startup will be switched off" + (Pc.BitLocker == BitLockerState.On ? ", and BitLocker paused for the next three restarts." : "."));
            lines.Add("Sona's install disc has been downloaded. It will be copied onto its partition, the download on drive C deleted, and the computer will restart into it once.");
            string tz = WindowsMaps.TimeZone(Pc.TimeZoneId);
            lines.Add($"Your Sona account: user name {c.UserName}" + (string.IsNullOrEmpty(c.FullName) ? "" : $" ({c.FullName})") +
                ", with the password you typed. The computer will be called " + c.HostName + ".");
            if (!string.IsNullOrEmpty(tz)) lines.Add($"Time zone, taken from Windows: {tz.Replace('_', ' ')}.");
            if (c.CarryWifi) lines.Add($"Sona's install disc, and Sona afterwards, will connect to the Wi-Fi network {c.WifiSsid} by themselves.");
            lines.Add("Sona's install disc starts with its desktop and the Linda screen reader talking. It says what it will do, connects to the internet (a cable, or the Wi-Fi network carried over), gives you 30 seconds to press Escape and stop before it changes anything, then installs Sona from its own partition, and gets what is newer by then from the internet. That takes from ten minutes to half an hour, longer on a slow connection.");
            lines.Add("If anything goes wrong before the restart, everything is put back as it was.");
            return lines;
        }
    }
}
