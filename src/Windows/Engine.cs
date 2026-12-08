using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Sona.Installer
{
    /// <summary>The person's choices.</summary>
    public sealed class Choices
    {
        public InstallMode Mode = InstallMode.Alongside;
        public int SonaGB = DiskPlan.SuggestedSonaGB;
        public string UserName = "", FullName = "", Password = "", HostName = "";
        public bool CarryWifi;
        public string WifiSsid = "", WifiPassword = "";
        /// <summary>The installer image: downloaded here, or a file the person (or a test) gave.</summary>
        public string IsoPath = "";
        public string IsoSha256 = "";
    }

    /// <summary>
    /// Makes the changes: shrinks drive C, makes the SONAWIN partition, copies
    /// the installer onto it, puts the boot loader on the EFI partition and
    /// adds a startup entry. Every change is written down first (State), and
    /// if anything fails before the restart, everything is put back.
    /// </summary>
    public sealed class Engine
    {
        public const string InstallerLabel = "SONAWIN";
        public const string EntryName = "Sona installer";
        public const string LoaderFolder = @"EFI\sona-installer";
        public const string LoaderEntryId = "sona-installer.conf";

        public Action<string> Log = _ => { };
        public Action<string> Say = _ => { };
        public Action<int> Progress = _ => { };

        // ----- the installer image -----

        /// <summary>What the Windows program needs from Sona's network installer image.</summary>
        public sealed class Image
        {
            public string Options;          // the kernel's command line
            public string Version;
        }

        public static Image CheckImage(string isoPath)
        {
            using (var iso = IsoReader.Open(isoPath))
            {
                var boot = iso.Find("/sona-wininst/boot.json");
                if (boot == null)
                    throw new InvalidOperationException("This Sona installer image is too old to be started from Windows: it has no sona-wininst folder.");
                var o = Json.Parse(Encoding.UTF8.GetString(iso.ReadAll("/sona-wininst/boot.json")));
                if (Json.Long(o, "format") != 1 || Json.Str(o, "label") != InstallerLabel)
                    throw new InvalidOperationException("This Sona installer image was made for a different version of this program.");
                foreach (string f in new[] { "/sona-wininst/bzImage", "/sona-wininst/initrd", "/sona-wininst/systemd-bootx64.efi", "/nix-store.squashfs" })
                {
                    var e = iso.Find(f) ?? throw new InvalidOperationException($"The Sona installer image has no {f}.");
                    if (e.Size >= 4L * 1024 * 1024 * 1024 - 1)
                        throw new InvalidOperationException($"{f} is too big for a FAT32 partition.");
                }
                return new Image { Options = Json.Str(o, "options") ?? "", Version = Json.Str(o, "version") ?? "" };
            }
        }

        // ----- making the changes -----

        public State Install(Computer pc, Choices c, Answers answers, CancellationToken cancel)
        {
            if (pc.Leftover != null)
                throw new InvalidOperationException("Sona's installer partition from an earlier run is still on this disk. Restart into it, or remove it first.");
            var plan = DiskPlan.Make(c.Mode, pc.C, Math.Max(0, pc.CSizeMin), pc.Partitions, pc.DiskSize, c.SonaGB * DiskPlan.GB);
            if (plan.Problem != null) throw new InvalidOperationException(plan.Problem);
            var image = CheckImage(c.IsoPath);
            Firmware.CheckAccess();

            var s = new State
            {
                Mode = c.Mode == InstallMode.Alongside ? "alongside" : "replace",
                DiskNumber = pc.DiskNumber, DiskGuid = pc.DiskGuid, CNumber = pc.C.Number, COffset = pc.C.Offset,
                InstallerOffset = plan.InstallerOffset, InstallerSize = plan.InstallerSize,
            };
            s.Save();
            try
            {
                Step(5, "Getting Windows ready.");
                if (pc.BitLocker == BitLockerState.On)
                {
                    s.BitLockerPaused = true; s.Save();
                    Check(Tools.Run(Path.Combine(Tools.System32, "manage-bde.exe"), $"-protectors -disable {Environment.GetEnvironmentVariable("SystemDrive")} -RebootCount 3"),
                        "BitLocker could not be paused.");
                    Log("BitLocker is paused for the next three restarts.");
                }
                s.HibernateWasOn = File.Exists(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory), "hiberfil.sys"));
                s.HibernateOff = true; s.Save();
                Check(Tools.Run(Path.Combine(Tools.System32, "powercfg.exe"), "/hibernate off"), "Fast Startup could not be switched off.");
                Log("Fast Startup and hibernation are off.");
                cancel.ThrowIfCancellationRequested();

                if (plan.Shrink)
                {
                    Step(10, $"Shrinking drive C by {(plan.OriginalCSize - plan.NewCSize) / DiskPlan.GB} GB. This can take a few minutes.");
                    s.COriginalSize = plan.OriginalCSize; s.Save();
                    Tools.PowerShell($"Resize-Partition -DiskNumber {pc.DiskNumber} -PartitionNumber {pc.C.Number} -Size {plan.NewCSize}", 3600);
                    s.CShrunk = true; s.Save();
                }
                cancel.ThrowIfCancellationRequested();

                Step(20, "Making the installer's partition.");
                s.InstallerMade = true; s.Save();
                var made = Tools.PowerShellJson($@"
$p = New-Partition -DiskNumber {pc.DiskNumber} -Offset {plan.InstallerOffset} -Size {plan.InstallerSize} -GptType '{DiskPlan.BasicType}'
if ($p.IsOffline) {{ Set-Partition -DiskNumber {pc.DiskNumber} -PartitionNumber $p.PartitionNumber -IsOffline $false }}
Format-Volume -Partition $p -FileSystem FAT32 -NewFileSystemLabel '{InstallerLabel}' -Confirm:$false -Force | Out-Null
$p = Get-Partition -DiskNumber {pc.DiskNumber} -PartitionNumber $p.PartitionNumber
if (-not $p.DriveLetter -or [int][char]$p.DriveLetter -eq 0) {{
  Add-PartitionAccessPath -DiskNumber {pc.DiskNumber} -PartitionNumber $p.PartitionNumber -AssignDriveLetter
  $p = Get-Partition -DiskNumber {pc.DiskNumber} -PartitionNumber $p.PartitionNumber
}}
[pscustomobject]@{{ Number = $p.PartitionNumber; Offset = [int64]$p.Offset; Size = [int64]$p.Size; Guid = [string]$p.Guid; Letter = [string]$p.DriveLetter }} | ConvertTo-Json -Compress", 900);
                int number = (int)Json.Long(made, "Number");
                s.InstallerOffset = Json.Long(made, "Offset");
                s.InstallerSize = Json.Long(made, "Size");
                s.InstallerGuid = (Json.Str(made, "Guid") ?? "").ToLowerInvariant();
                string letter = Json.Str(made, "Letter") ?? "";
                s.Save();
                if (letter.Length != 1) throw new InvalidOperationException("The installer's partition got no drive letter, so nothing could be copied to it.");

                Step(25, "Putting the boot loader on the EFI partition.");
                var loaderBytes = ReadFromIso(c.IsoPath, "/sona-wininst/systemd-bootx64.efi");
                s.EspLoader = true; s.Save();
                WithEsp(root =>
                {
                    string folder = Path.Combine(root, LoaderFolder);
                    Directory.CreateDirectory(folder);
                    File.WriteAllBytes(Path.Combine(folder, "BOOTX64.EFI"), loaderBytes);
                });

                Step(28, "Adding a startup entry for the installer.");
                long sector = pc.Esp != null && pc.SectorSize > 0 ? pc.SectorSize : 512;
                s.BootEntry = Firmware.CreateBootEntry(EntryName, pc.Esp.Number, pc.Esp.Offset / sector, pc.Esp.Size / sector,
                    new Guid(pc.Esp.Guid), "\\" + LoaderFolder + "\\BOOTX64.EFI");
                s.Save();
                Log($"Startup entry Boot{s.BootEntry:X4} added.");

                Step(30, "Copying Sona's installer onto its partition.");
                string target = letter + ":\\";
                CopyFromIso(c.IsoPath, target, cancel);
                string entry = "title Sona installer\nsort-key 0-sona-installer\nlinux /sona-wininst/bzImage\n" +
                               "initrd /sona-wininst/initrd\noptions " + image.Options + "\n";
                Directory.CreateDirectory(Path.Combine(target, @"loader\entries"));
                File.WriteAllText(Path.Combine(target, @"loader\entries\" + LoaderEntryId), entry, new UTF8Encoding(false));

                answers.InstallerGuid = s.InstallerGuid;
                answers.BootEntry = s.BootEntry;
                if (c.Mode == InstallMode.Alongside)
                {
                    answers.FreeStart = plan.FreeStart;
                    answers.FreeEnd = s.InstallerOffset;
                }
                byte[] answerBytes = answers.Bytes();
                File.WriteAllBytes(Path.Combine(target, Answers.FileName), answerBytes);
                File.WriteAllText(Path.Combine(target, Answers.SumName), Answers.SumFile(answerBytes), new UTF8Encoding(false));
                if (Answers.Sha256Hex(File.ReadAllBytes(Path.Combine(target, Answers.FileName))) != Answers.Sha256Hex(answerBytes))
                    throw new IOException("The answers file did not read back the same.");

                Step(95, "Hiding the installer's partition from Windows, and marking it as a boot partition.");
                Tools.PowerShell($"Remove-PartitionAccessPath -DiskNumber {pc.DiskNumber} -PartitionNumber {number} -AccessPath '{letter}:\\'", 120);
                var r = Tools.Diskpart($"select disk {pc.DiskNumber}\nselect partition {number}\nset id={DiskPlan.XbootldrType.Trim('{', '}')} override\nexit\n");
                if (r.ExitCode != 0 || r.Output.IndexOf("successfully", StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidOperationException("diskpart could not mark the installer's partition: " + r.Output.Trim());

                s.Ready = true; s.Save();
                Step(100, "Everything is ready.");
                return s;
            }
            catch (Exception)
            {
                Say("Something went wrong, so everything is being put back as it was.");
                PutBack(s, pc);
                throw;
            }
        }

        /// <summary>For testing only (the answers file's "test_fail_at"): fail on reaching this step, to test putting things back.</summary>
        public int FailAtPercent = -1;

        void Step(int percent, string text)
        {
            if (percent == FailAtPercent) throw new InvalidOperationException($"Failing at step {percent} on purpose, for a test.");
            Progress(percent);
            Say(text);
            Log(text);
        }

        static void Check(Tools.Result r, string what)
        {
            if (r.ExitCode != 0) throw new InvalidOperationException(what + " " + (r.Error + r.Output).Trim());
        }

        static byte[] ReadFromIso(string isoPath, string path)
        {
            using (var iso = IsoReader.Open(isoPath)) return iso.ReadAll(path);
        }

        /// <summary>Copies the installer's files, and checks each copy against the image.</summary>
        void CopyFromIso(string isoPath, string target, CancellationToken cancel)
        {
            string[] files = { "/sona-wininst/bzImage", "/sona-wininst/initrd", "/sona-wininst/boot.json", "/nix-store.squashfs" };
            using (var iso = IsoReader.Open(isoPath))
            {
                long total = files.Sum(f => iso.Find(f).Size), before = 0;
                int lastPercent = -1;
                foreach (string f in files)
                {
                    var e = iso.Find(f);
                    string path = Path.Combine(target, f.TrimStart('/').Replace('/', '\\'));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string wanted;
                    using (var sha = SHA256.Create())
                    using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    using (var hashing = new CryptoStream(output, sha, CryptoStreamMode.Write))
                    {
                        long start = before;
                        iso.Copy(e, hashing, done =>
                        {
                            cancel.ThrowIfCancellationRequested();
                            int percent = 30 + (int)(60 * (start + done) / Math.Max(1, total));
                            if (percent != lastPercent) { lastPercent = percent; Progress(percent); }
                        });
                        hashing.FlushFinalBlock();
                        wanted = Hex(sha.Hash);
                    }
                    before += e.Size;
                    string got = Downloader.Sha256File(path, cancel);
                    if (got != wanted) throw new IOException($"The copy of {f} on the installer's partition is not the same as in the image.");
                    Log($"Copied and checked {f} ({e.Size / (1024 * 1024)} MB).");
                }
            }
        }

        static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder();
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Opens Windows' EFI system partition for a moment with mountvol.</summary>
        void WithEsp(Action<string> action)
        {
            var taken = new HashSet<char>(DriveInfoNames());
            char letter = "ZYXWVUTSRQPONMLKJIHGFED".FirstOrDefault(l => !taken.Contains(l));
            if (letter == default(char)) throw new InvalidOperationException("Every drive letter is in use, so the EFI partition can't be opened.");
            var mountvol = Path.Combine(Tools.System32, "mountvol.exe");
            var r = Tools.Run(mountvol, $"{letter}: /s", null, 60);
            if (r.ExitCode != 0 || !Directory.Exists($"{letter}:\\EFI"))
            {
                Tools.Run(mountvol, $"{letter}: /d", null, 60);
                throw new InvalidOperationException("The EFI system partition could not be opened. Security software may be blocking it.");
            }
            try { action($"{letter}:\\"); }
            finally { Tools.Run(mountvol, $"{letter}: /d", null, 60); }
        }

        static IEnumerable<char> DriveInfoNames()
        {
            foreach (var d in DriveInfo.GetDrives()) yield return char.ToUpperInvariant(d.Name[0]);
        }

        /// <summary>Starts the installer at the next restart only, then restarts.</summary>
        public void RestartIntoInstaller(State s, bool restartNow = true)
        {
            Firmware.SetBootNext(s.BootEntry);
            try { Firmware.SetLoaderOneShot(LoaderEntryId); } catch (Exception e) { Log("The boot loader's one-time entry could not be set (not needed): " + e.Message); }
            Log($"BootNext is Boot{s.BootEntry:X4}.");
            if (restartNow)
                Tools.Run(Path.Combine(Tools.System32, "shutdown.exe"), "/r /t 5 /c \"Restarting into the Sona installer.\"", null, 30);
        }

        // ----- putting things back -----

        /// <summary>Undoes what the state says was done. Each part is tried even if another fails.</summary>
        public List<string> PutBack(State s, Computer pc)
        {
            var problems = new List<string>();
            void Try(string what, Action a)
            {
                try { a(); Log("Put back: " + what); }
                catch (Exception e) { problems.Add($"{what}: {e.Message}"); Log($"Could not put back {what}: {e.Message}"); }
            }
            if (s.BootEntry >= 0)
                Try("the startup entry", () => Firmware.DeleteBootEntry(s.BootEntry));
            foreach (int n in SafeFind()) Try($"the startup entry Boot{n:X4}", () => Firmware.DeleteBootEntry(n));
            try { Firmware.ClearLoaderOneShot(); } catch (Exception) { }
            if (s.EspLoader)
                Try("the boot loader on the EFI partition", () => WithEsp(root =>
                {
                    string folder = Path.Combine(root, LoaderFolder);
                    if (Directory.Exists(folder)) Directory.Delete(folder, true);
                }));
            if (s.InstallerMade)
                Try("the installer's partition", () => Tools.PowerShell($@"
$p = Get-Partition -DiskNumber {s.DiskNumber} -ErrorAction SilentlyContinue | Where-Object {{ [int64]$_.Offset -eq {s.InstallerOffset} }}
if ($p) {{
  if ($p.IsSystem -or $p.IsBoot) {{ throw 'Refusing: Windows needs that partition to start.' }}
  Remove-Partition -DiskNumber {s.DiskNumber} -PartitionNumber $p.PartitionNumber -Confirm:$false
}}", 300));
            if (s.CShrunk && s.COriginalSize > 0)
                Try("the size of drive C", () => Tools.PowerShell($@"
$max = (Get-PartitionSupportedSize -DiskNumber {s.DiskNumber} -PartitionNumber {s.CNumber}).SizeMax
$size = [math]::Min([int64]{s.COriginalSize}, [int64]$max)
$now = (Get-Partition -DiskNumber {s.DiskNumber} -PartitionNumber {s.CNumber}).Size
if ($size -gt $now) {{ Resize-Partition -DiskNumber {s.DiskNumber} -PartitionNumber {s.CNumber} -Size $size }}", 3600));
            if (s.HibernateOff && s.HibernateWasOn)
                Try("Fast Startup", () => Check(Tools.Run(Path.Combine(Tools.System32, "powercfg.exe"), "/hibernate on"), "powercfg failed."));
            if (s.BitLockerPaused)
                Try("BitLocker", () => Check(Tools.Run(Path.Combine(Tools.System32, "manage-bde.exe"),
                    $"-protectors -enable {Environment.GetEnvironmentVariable("SystemDrive")}"), "manage-bde failed."));
            if (problems.Count == 0) State.Delete();
            return problems;
        }

        static List<int> SafeFind()
        {
            try { return Firmware.FindEntries(EntryName); } catch (Exception) { return new List<int>(); }
        }
    }
}
