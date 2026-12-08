using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Sona.Installer.Tests
{
    /// <summary>
    /// Tests for the parts that need no Windows. No test framework, so it
    /// builds offline: dotnet run --project tests [path to Sona's install disc]
    /// Some tests use tools from Linux to compare against (mkpasswd, python3,
    /// efibootmgr is not needed); they are skipped when the tool is missing.
    /// </summary>
    static class Program
    {
        static int failed, passed;

        static void Ok(bool condition, string what)
        {
            if (condition) { passed++; Console.WriteLine("ok   " + what); }
            else { failed++; Console.WriteLine("FAIL " + what); }
        }

        static int Main(string[] args)
        {
            JsonTests();
            ShaCryptTests();
            LoadOptionTests();
            DiskPlanTests();
            MapsTests();
            // Sona's side is in this repository (../nixos); another folder can be given.
            string sonaSide = args.Length > 1 ? args[1] : Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "nixos"));
            AnswersTests(File.Exists(Path.Combine(sonaSide, "sona_fromwindows.py")) ? sonaSide : null);
            DownloaderTests().GetAwaiter().GetResult();
            if (args.Length > 0 && File.Exists(args[0])) IsoTests(args[0]);
            else Console.WriteLine("skip ISO tests (give the path of Sona's install disc)");
            Console.WriteLine($"{passed} passed, {failed} failed");
            return failed == 0 ? 0 : 1;
        }

        static string Tool(string name, string args, string input = null)
        {
            try
            {
                var info = new ProcessStartInfo(name, args) { RedirectStandardOutput = true, RedirectStandardInput = input != null, RedirectStandardError = true, UseShellExecute = false };
                using (var p = Process.Start(info))
                {
                    if (input != null) { p.StandardInput.Write(input); p.StandardInput.Close(); }
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    return p.ExitCode == 0 ? output : null;
                }
            }
            catch (Exception) { return null; }
        }

        static void JsonTests()
        {
            var o = Json.Parse("{\"a\": [1, 2.5, \"x\\n\\u00e9\"], \"b\": null, \"c\": true, \"d\": {\"e\": -3}}");
            Ok(Json.Long(Json.Get(o, "d"), "e") == -3, "json: nested number");
            Ok((Json.Get(o, "a") as List<object>)[2] as string == "x\né", "json: escapes");
            string text = Json.Write(o);
            Ok(Json.Write(Json.Parse(text)) == text, "json: writes what it reads");
            Ok(Json.List(Json.Parse("{\"x\": 1}")).Count == 1, "json: one item read as a list (PowerShell)");
        }

        static void ShaCryptTests()
        {
            // The examples from Drepper's specification.
            Ok(ShaCrypt.Hash("Hello world!", "saltstring") ==
               "$6$saltstring$svn8UoSVapNtMuq1ukKS4tPQd8iKwSMHWjl/O817G3uBnIFNjnQJuesI68u4OTLiBFdcbYEdFCoEOfaS35inz1",
               "sha512-crypt: specification example 1");
            Ok(ShaCrypt.Hash("Hello world!", "saltstringsaltstring", 10000) ==
               "$6$rounds=10000$saltstringsaltst$OW1/O6BYHV6BcXZu8QVeXbDWra3Oeqh0sbHbbMCVNSnCM/UrjmM0Dp8vOuZeHBy/YTBmSK6H9qs/y3RnOaw5v.",
               "sha512-crypt: specification example 2 (rounds, long salt)");
            string mine = ShaCrypt.Hash("pässword with spaces");
            Ok(System.Text.RegularExpressions.Regex.IsMatch(mine, "^\\$6\\$[./0-9A-Za-z]{12}\\$[./0-9A-Za-z]{86}$"), "sha512-crypt: shape of a new hash");
            string salt = mine.Split('$')[2];
            string other = Tool("mkpasswd", $"-m sha-512 -S {salt} --stdin", "pässword with spaces\n");
            if (other == null) Console.WriteLine("skip mkpasswd comparison (no mkpasswd)");
            else Ok(other.Trim() == mine, "sha512-crypt: the same as mkpasswd, UTF-8 password");
        }

        static void LoadOptionTests()
        {
            var g = new Guid("{0f5c1a2b-3c4d-4e5f-8a9b-0c1d2e3f4a5b}");
            byte[] b = LoadOption.Build("Sona installer", 1, 2048, 204800, g, @"\EFI\sona-installer\BOOTX64.EFI");
            Ok(BitConverter.ToUInt32(b, 0) == 1, "load option: active");
            Ok(LoadOption.Description(b) == "Sona installer", "load option: description");
            LoadOption.Target(b, out var part, out var path);
            Ok(part == g && path == @"\EFI\sona-installer\BOOTX64.EFI", "load option: partition and file read back");
            int dpLen = BitConverter.ToUInt16(b, 4);
            int dp = 6 + ("Sona installer".Length + 1) * 2;
            Ok(b[dp] == 4 && b[dp + 1] == 1 && BitConverter.ToUInt16(b, dp + 2) == 42, "load option: hard drive node first");
            Ok(b[dp + dpLen - 4] == 0x7F && b[dp + dpLen - 3] == 0xFF, "load option: ends with the end node");
            // The GUID's bytes as GPT and EFI store them (mixed endian).
            Ok(b[dp + 24] == 0x2b && b[dp + 27] == 0x0f && b[dp + 28] == 0x4d && b[dp + 32] == 0x8a, "load option: GUID byte order");
        }

        static PartitionInfo P(int n, long offsetMiB, long sizeMiB, string type) => new PartitionInfo
        {
            Number = n, Offset = offsetMiB * DiskPlan.MiB, Size = sizeMiB * DiskPlan.MiB, GptType = type,
        };

        static void DiskPlanTests()
        {
            long disk = 256L * 1000 * 1000 * 1000;
            var esp = P(1, 1, 100, DiskPlan.EspType);
            var msr = P(2, 101, 16, DiskPlan.MsrType);
            long cMiB = (disk / DiskPlan.MiB) - 117 - 1024 - 2;
            var c = P(3, 117, cMiB, DiskPlan.BasicType);
            var rec = P(4, 117 + cMiB, 1024, DiskPlan.RecoveryType);
            var parts = new List<PartitionInfo> { esp, msr, c, rec };
            long cMin = 60 * DiskPlan.GB;
            var plan = DiskPlan.Make(InstallMode.Alongside, c, cMin, parts, disk, 80 * DiskPlan.GB);
            Ok(plan.Problem == null, "plan: 80 GB next to Windows fits on 256 GB");
            Ok(plan.Shrink && plan.NewCSize < c.Size, "plan: C shrinks");
            Ok(plan.FreeStart >= c.Offset + plan.NewCSize && plan.FreeEnd - plan.FreeStart >= 80 * DiskPlan.GB, "plan: Sona's space is after C and big enough");
            Ok(plan.InstallerOffset == plan.FreeEnd && plan.InstallerOffset + plan.InstallerSize <= rec.Offset, "plan: installer after Sona, before recovery");
            Ok(plan.FreeStart % DiskPlan.MiB == 0 && plan.InstallerOffset % DiskPlan.MiB == 0, "plan: lined up to 1 MiB");
            long max = DiskPlan.MaxSonaBytes(c, cMin, parts, disk);
            var tooBig = DiskPlan.Make(InstallMode.Alongside, c, cMin, parts, disk, max + 2 * DiskPlan.GB);
            Ok(tooBig.Problem != null, "plan: more than the most is refused");
            var most = DiskPlan.Make(InstallMode.Alongside, c, cMin, parts, disk, max);
            Ok(most.Problem == null, "plan: the most offered fits");
            Ok(most.NewCSize >= cMin + DiskPlan.WindowsReserve + DiskPlan.ImageReserve, "plan: Windows keeps its reserve, and room for the download");
            var replace = DiskPlan.Make(InstallMode.Replace, c, cMin, parts, disk, 0);
            Ok(replace.Problem == null && replace.InstallerOffset + replace.InstallerSize <= rec.Offset, "plan: replace puts the installer before recovery");
            Ok(c.Size - replace.NewCSize <= DiskPlan.InstallerBytes + 2 * DiskPlan.MiB, "plan: replace shrinks C by about 9 GB only");
            Ok(DiskPlan.BytesFor(8_300_000_000) == DiskPlan.InstallerBytes, "plan: an 8.3 GB disc fits the usual 9 GiB");
            long bigger = DiskPlan.BytesFor(10L * DiskPlan.GiB);
            Ok(bigger >= 10L * DiskPlan.GiB + 512 * DiskPlan.MiB && bigger % DiskPlan.MiB == 0, "plan: a bigger disc gets a bigger partition");
            var big = DiskPlan.Make(InstallMode.Alongside, c, cMin, parts, disk, 80 * DiskPlan.GB, bigger);
            Ok(big.Problem == null && big.InstallerSize == bigger, "plan: the partition's size follows the disc");
            Ok(DiskPlan.LeftoverMinBytes > DiskPlan.GiB, "leftover: Sona's own 1 GiB boot partition is never taken for the installer's");
            // Free space already after C: no shrink needed.
            var c2 = P(3, 117, 100 * 1024, DiskPlan.BasicType);
            var parts2 = new List<PartitionInfo> { esp, msr, c2, rec };
            var plan2 = DiskPlan.Make(InstallMode.Alongside, c2, cMin, parts2, disk, 50 * DiskPlan.GB);
            Ok(plan2.Problem == null && !plan2.Shrink, "plan: uses free space after C without shrinking");
        }

        static void MapsTests()
        {
            Ok(WindowsMaps.TimeZone("Central Standard Time") == "America/Chicago", "maps: time zone");
            Ok(WindowsMaps.TimeZone("W. Europe Standard Time") == "Europe/Berlin", "maps: time zone, Europe");
            Ok(WindowsMaps.Keymap("00000409") == "us" && WindowsMaps.Keymap("00000407") == "de", "maps: keyboard");
            Ok(WindowsMaps.Locale("en-US") == "en_US.UTF-8" && WindowsMaps.Locale("zh-Hans-CN") == "zh_CN.UTF-8", "maps: locale");
            Ok(WindowsMaps.UserName("Chase Cichorz") == "chase-cichorz" && WindowsMaps.UserName("José") == "jose", "maps: user name");
            Ok(WindowsMaps.HostName("DESKTOP-AB12CD") == "desktop-ab12cd", "maps: computer name");
            Ok(!WindowsMaps.ValidUserName("root") && WindowsMaps.ValidUserName("chase"), "maps: user name check");
        }

        /// <summary>Answers written here must be accepted by Sona's side (sona_fromwindows.py), when it is given.</summary>
        static void AnswersTests(string sonaInstallerDir)
        {
            var a = new Answers
            {
                Mode = InstallMode.Alongside, DiskGuid = "{0F5C1A2B-3C4D-4E5F-8A9B-0C1D2E3F4A5B}", DiskDescription = "the 256 GB NVMe drive",
                FreeStart = 100L * DiskPlan.GiB, FreeEnd = 160L * DiskPlan.GiB, InstallerGuid = "{11111111-2222-3333-4444-555555555555}",
                EspGuid = "{66666666-7777-8888-9999-000000000000}", BootEntry = 7, TimeZone = "America/Chicago", Keymap = "us",
                Locale = "en_US.UTF-8", HostName = "sona", UserName = "chase", FullName = "Chase \"Q\" Test",
                PasswordHash = ShaCrypt.Hash("x"), WifiSsid = "Home: 5G", WifiPassword = "p\"w",
            };
            byte[] bytes = a.Bytes();
            var back = Json.Parse(Encoding.UTF8.GetString(bytes));
            Ok(Json.Str(back, "boot_entry") == "0007" && Json.Str(Json.Get(back, "disk"), "gpt_guid") == "0f5c1a2b-3c4d-4e5f-8a9b-0c1d2e3f4a5b", "answers: entry number and bare lower-case GUID");
            Ok(Answers.SumFile(bytes).StartsWith(Answers.Sha256Hex(bytes) + "  sona-answers.json"), "answers: checksum file");
            if (sonaInstallerDir == null) { Console.WriteLine("skip Sona-side answers check (no ../nixos/sona_fromwindows.py)"); return; }
            string dir = Path.Combine(Path.GetTempPath(), "sona-answers-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllBytes(Path.Combine(dir, Answers.FileName), bytes);
                File.WriteAllText(Path.Combine(dir, Answers.SumName), Answers.SumFile(bytes));
                string script = $"import sys; sys.path.insert(0, {Quote(sonaInstallerDir)}); import sona_fromwindows as f; a = f.read_answers({Quote(dir)}); " +
                                "print(a['mode'], a['disk']['gpt_guid'], a['username'], a['wifi']['ssid'], a['free_region']['end_bytes'])";
                string got = Tool("python3", "-I -c \"" + script.Replace("\"", "\\\"") + "\"");
                Ok(got != null && got.Trim() == $"alongside 0f5c1a2b-3c4d-4e5f-8a9b-0c1d2e3f4a5b chase Home: 5G {160L * DiskPlan.GiB}",
                    "answers: read and accepted by Sona's installer (" + (got ?? "python failed").Trim() + ")");
                File.WriteAllBytes(Path.Combine(dir, Answers.FileName), bytes.Concat(new byte[] { 32 }).ToArray());
                got = Tool("python3", "-I -c \"" + ($"import sys; sys.path.insert(0, {Quote(sonaInstallerDir)}); import sona_fromwindows as f\ntry:\n  f.read_answers({Quote(dir)})\nexcept f.Bad as e:\n  print('refused', e)").Replace("\"", "\\\"") + "\"");
                Ok(got != null && got.StartsWith("refused"), "answers: a changed file is refused by Sona's installer");
            }
            finally { Directory.Delete(dir, true); }
        }

        static string Quote(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

        static async Task DownloaderTests()
        {
            Ok(Downloader.ParseSum("<!DOCTYPE html><html>") == null, "download: a web page is not a checksum");
            Ok(Downloader.ParseSum(new string('a', 64) + "  sona-26.11.20261203.dd3cfca-x86_64-linux.iso\n") == new string('a', 64), "download: checksum file read");
            string rss = "<rss><item><link>https://sourceforge.net/projects/sona-linux/files/sona-26.11.20261203.dd3cfca-x86_64-linux.iso/download</link><pubDate>Sun, 06 Dec 2026 11:04:32 UT</pubDate></item>" +
                         "<item><link>https://sourceforge.net/projects/sona-linux/files/sona-26.11.20261201.aaaaaaa-x86_64-linux.iso/download</link><pubDate>Tue, 01 Dec 2026 11:04:32 UT</pubDate></item>" +
                         "<item><link>https://sourceforge.net/projects/sona-linux/files/sona-kids-26.11.20261208.bbbbbbb-x86_64-linux.iso/download</link><pubDate>Tue, 08 Dec 2026 11:04:32 UT</pubDate></item>" +
                         "<item><link>https://sourceforge.net/projects/sona-linux/files/sona-netinst-26.11.20261208.ccccccc-x86_64-linux.iso/download</link><pubDate>Tue, 08 Dec 2026 11:04:32 UT</pubDate></item>" +
                         "<item><link>https://sourceforge.net/projects/sona-linux/files/sona-26.11.20261203.dd3cfca-x86_64-linux.iso.sha256/download</link><pubDate>Mon, 07 Dec 2026 11:04:32 UT</pubDate></item></rss>";
            Ok(Downloader.NewestImage(rss) == "sona-26.11.20261203.dd3cfca-x86_64-linux.iso", "download: newest install disc in SourceForge's list, not its .sha256, Sona Kids or a network installer");
            Ok(Downloader.Mirrors.Length == 1 && Downloader.Mirrors[0].Url == "http://paralleledition.xyz/sona.iso", "download: the one mirror is paralleledition.xyz");

            // A small web server that breaks the connection half way the first time, to test carrying on.
            var data = new byte[3 * 1024 * 1024 + 17];
            new Random(5).NextBytes(data);
            string sha = Answers.Sha256Hex(data);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            int requests = 0;
            var ranges = new List<string>();
            var server = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                    using (client)
                    using (var stream = client.GetStream())
                    {
                        var reader = new StreamReader(stream, Encoding.ASCII);
                        string line; long from = 0;
                        while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                            if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                            { from = long.Parse(line.Substring(13).TrimEnd('-')); ranges.Add(line); }
                        requests++;
                        long length = data.Length - from;
                        string head = from > 0
                            ? $"HTTP/1.1 206 Partial Content\r\nContent-Length: {length}\r\nContent-Range: bytes {from}-{data.Length - 1}/{data.Length}\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n\r\n"
                            : $"HTTP/1.1 200 OK\r\nContent-Length: {length}\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n\r\n";
                        byte[] h = Encoding.ASCII.GetBytes(head);
                        await stream.WriteAsync(h, 0, h.Length);
                        int send = requests == 1 ? data.Length / 2 : (int)length;    // the first one stops half way
                        await stream.WriteAsync(data, (int)from, send);
                    }
                }
            });
            string dir = Path.Combine(Path.GetTempPath(), "sona-download-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var release = new Release { FileName = "x.iso", Sha256 = sha };
                release.Sources.Add(new Source { Name = "test", Url = $"http://127.0.0.1:{port}/x.iso" });
                var d = new Downloader();
                var used = await d.Download(release, Path.Combine(dir, "x.iso"), null, CancellationToken.None);
                Ok(used != null && File.ReadAllBytes(Path.Combine(dir, "x.iso")).SequenceEqual(data), "download: whole after an interruption");
                Ok(ranges.Count >= 1, "download: carried on with a Range request (" + string.Join(", ", ranges) + ")");
                var wrong = new Release { FileName = "y.iso", Sha256 = new string('0', 64) };
                wrong.Sources.Add(new Source { Name = "test", Url = $"http://127.0.0.1:{port}/y.iso" });
                bool refused = false;
                try { await d.Download(wrong, Path.Combine(dir, "y.iso"), null, CancellationToken.None); }
                catch (InvalidOperationException) { refused = true; }
                Ok(refused && !File.Exists(Path.Combine(dir, "y.iso")) && !File.Exists(Path.Combine(dir, "y.iso.part")), "download: a file that doesn't match the fingerprint is thrown away");
            }
            finally
            {
                listener.Stop();
                Directory.Delete(dir, true);
            }
        }

        static void IsoTests(string path)
        {
            DiscImage image;
            using (var iso = IsoReader.Open(path))
            {
                var boot = Json.Parse(Encoding.UTF8.GetString(iso.ReadAll("/sona-wininst/boot.json")));
                string options = Json.Str(boot, "options") ?? "";
                Ok(Json.Str(boot, "label") == "SONAWIN" && options.Contains("sona.wininst=1") && !options.Contains("copytoram"),
                    "iso: boot.json read; started from Windows, not copied into memory");
                var sq = iso.Find("/nix-store.squashfs");
                Ok(sq != null && sq.Size > DiscImage.Fat32MaxFile && sq.Extents.Count > 1,
                    $"iso: nix-store.squashfs found, bigger than a FAT32 file can be, in {sq?.Extents.Count} pieces ({sq?.Size} bytes)");
                foreach (string f in new[] { "/sona-wininst/bzImage", "/sona-wininst/initrd", "/sona-wininst/systemd-bootx64.efi" })
                {
                    byte[] mine = iso.ReadAll(f);
                    string tmp = Path.Combine(Path.GetTempPath(), "sona-iso-test-" + Guid.NewGuid().ToString("N"));
                    Tool("nix", $"shell nixpkgs#xorriso -c osirrox -indev {path} -extract {f} {tmp}");
                    string sum = File.Exists(tmp) ? Answers.Sha256Hex(File.ReadAllBytes(tmp)) : null;
                    if (File.Exists(tmp)) { File.SetAttributes(tmp, FileAttributes.Normal); File.Delete(tmp); }
                    Ok(sum != null && sum.StartsWith(Answers.Sha256Hex(mine)), $"iso: {f} read the same as xorriso reads it");
                }
                image = DiscImage.Check(iso);
                Ok(image.PartCount >= 2 && image.Bytes <= DiskPlan.BytesFor(image.Bytes) - 512 * DiskPlan.MiB, $"iso: the store goes in {image.PartCount} parts, and fits SONAWIN");
            }
            // The whole copy, as onto SONAWIN: every part below FAT32's
            // limit, and joined they are the disc's store, byte for byte,
            // as xorriso reads it (with zeros at the end).
            string dir = Path.Combine(Environment.GetEnvironmentVariable("SONA_TEST_TMP") ?? Path.GetTempPath(), "sona-copy-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                image.CopyTo(path, dir, null, null, CancellationToken.None);
                var parts = Enumerable.Range(0, (int)image.PartCount).Select(n => Path.Combine(dir, image.PartName(n).TrimStart('/'))).ToList();
                Ok(parts.All(File.Exists) && parts.All(p => new FileInfo(p).Length <= DiscImage.Fat32MaxFile), "copy: every part is there, each small enough for FAT32");
                Ok(parts.All(p => new FileInfo(p).Length % 4096 == 0), "copy: every part a whole number of 4 KiB blocks");
                string joined = Path.Combine(dir, "joined");
                string theirs = Path.Combine(dir, "theirs");
                Tool("sh", $"-c \"cat {string.Join(" ", parts)} > {joined}\"");
                Tool("nix", $"shell nixpkgs#xorriso -c osirrox -indev {path} -extract /nix-store.squashfs {theirs}");
                long size = new FileInfo(theirs).Length;
                Tool("sh", $"-c \"truncate -s {new FileInfo(joined).Length} {theirs}; chmod u+w {theirs}\"");
                string a = Tool("sha256sum", joined)?.Split(' ')[0];
                string b = Tool("sha256sum", theirs)?.Split(' ')[0];
                Ok(a != null && a == b && size == image.StoreBytes, "copy: the parts joined are the disc's store");
                Ok(File.Exists(Path.Combine(dir, "sona-wininst", "boot.json")) && File.Exists(Path.Combine(dir, "sona-wininst", "initrd")), "copy: the boot files are there");
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                    Directory.Delete(dir, true);
                }
            }
        }
    }
}
