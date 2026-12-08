using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Sona.Installer
{
    /// <summary>One place the installer image can be downloaded from.</summary>
    public sealed class Source
    {
        public string Name;   // said aloud: "SourceForge"
        public string Url;
        public override string ToString() => Name;
    }

    /// <summary>What to download: the file's name, its SHA-256 and where from.</summary>
    public sealed class Release
    {
        public string FileName;
        public string Sha256;
        public string SumFrom;          // where the checksum came from, said aloud
        public List<Source> Sources = new List<Source>();
    }

    /// <summary>
    /// Finds and downloads Sona's network installer image, checks its
    /// SHA-256, and carries on where it left off after an interruption.
    ///
    /// The checksum comes from SourceForge, over HTTPS. If SourceForge can't
    /// be reached, from 95alive.net, also over HTTPS. paralleledition.xyz is
    /// plain HTTP, so it is used only to download from, never for the
    /// checksum: a download that doesn't match the checksum is never used.
    /// </summary>
    public sealed class Downloader
    {
        public const string SourceForgeRss = "https://sourceforge.net/projects/sona-linux/rss?path=/";
        public const string SourceForgeFiles = "https://sourceforge.net/projects/sona-linux/files/";
        public static readonly Source[] Mirrors =
        {
            new Source { Name = "95alive.net", Url = "https://95alive.net/sona-netinst.iso" },
            new Source { Name = "paralleledition.xyz", Url = "http://paralleledition.xyz/sona-netinst.iso" },
        };

        readonly HttpClient http;
        public Action<string> Log = _ => { };

        public Downloader(HttpClient client = null)
        {
            http = client ?? MakeClient();
        }

        public static HttpClient MakeClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (NotSupportedException) { }
            var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 10 };
            var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SonaLinuxInstaller/1.0");
            return client;
        }

        async Task<string> GetText(string url, int seconds = 30)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)))
            using (var reply = await http.GetAsync(url, cts.Token).ConfigureAwait(false))
            {
                reply.EnsureSuccessStatusCode();
                return await reply.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        /// <summary>The first 64 hexadecimal digits of a .sha256 file, or null if it isn't one (a web page, say).</summary>
        public static string ParseSum(string text)
        {
            if (text == null) return null;
            var m = Regex.Match(text.Trim(), "^([0-9a-fA-F]{64})(\\s|$)");
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
        }

        /// <summary>The newest network installer image in SourceForge's file list (RSS), or null.</summary>
        public static string NewestNetinst(string rss)
        {
            string best = null;
            DateTime bestDate = DateTime.MinValue;
            foreach (Match item in Regex.Matches(rss ?? "", "<item>(.*?)</item>", RegexOptions.Singleline))
            {
                var link = Regex.Match(item.Groups[1].Value, "<link>[^<]*/files/(sona-netinst-[^/<]+\\.iso)/download</link>");
                if (!link.Success) continue;
                var date = Regex.Match(item.Groups[1].Value, "<pubDate>([^<]+)</pubDate>");
                DateTime when = DateTime.MinValue;
                if (date.Success)
                    DateTime.TryParse(date.Groups[1].Value.Replace(" UT", " GMT"), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal, out when);
                if (best == null || when > bestDate) { best = link.Groups[1].Value; bestDate = when; }
            }
            return best;
        }

        /// <summary>Works out what to download. Throws with a sentence when nothing can be trusted.</summary>
        public async Task<Release> FindRelease()
        {
            var release = new Release();
            try
            {
                string name = NewestNetinst(await GetText(SourceForgeRss).ConfigureAwait(false));
                if (name != null)
                {
                    string sum = ParseSum(await GetText(SourceForgeFiles + name + ".sha256/download").ConfigureAwait(false));
                    if (sum != null)
                    {
                        release.FileName = name;
                        release.Sha256 = sum;
                        release.SumFrom = "SourceForge";
                        release.Sources.Add(new Source { Name = "SourceForge", Url = SourceForgeFiles + name + "/download" });
                    }
                }
            }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is OperationCanceledException)
            {
                Log("SourceForge could not be reached: " + e.Message);
            }
            if (release.Sha256 == null)
            {
                try
                {
                    string sum = ParseSum(await GetText(Mirrors[0].Url + ".sha256").ConfigureAwait(false));
                    if (sum != null)
                    {
                        release.Sha256 = sum;
                        release.SumFrom = Mirrors[0].Name;
                        release.FileName = "sona-netinst.iso";
                    }
                }
                catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is OperationCanceledException)
                {
                    Log("95alive.net could not be reached: " + e.Message);
                }
            }
            if (release.Sha256 == null)
                throw new InvalidOperationException("The fingerprint (SHA-256) of Sona's installer could not be found, " +
                    "so nothing was downloaded. Check that this computer is on the internet, and try again.");
            release.Sources.AddRange(Mirrors);
            return release;
        }

        /// <summary>
        /// Downloads into path, trying each source in turn, carrying on from a
        /// partial file, and checking the SHA-256. Returns the source used.
        /// progress gets (bytes so far, total or -1, source).
        /// </summary>
        public async Task<Source> Download(Release release, string path, Action<long, long, Source> progress,
            CancellationToken cancel)
        {
            if (File.Exists(path) && await Matches(path, release.Sha256, cancel).ConfigureAwait(false))
                return null;    // already here, whole
            string part = path + ".part";
            Exception last = null;
            foreach (var source in release.Sources)
            {
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        await Fetch(source, part, progress, cancel).ConfigureAwait(false);
                        if (await Matches(part, release.Sha256, cancel).ConfigureAwait(false))
                        {
                            if (File.Exists(path)) File.Delete(path);
                            File.Move(part, path);
                            return source;
                        }
                        Log($"The copy from {source.Name} did not match the fingerprint. It was thrown away.");
                        File.Delete(part);
                        last = new InvalidDataException($"The copy from {source.Name} was damaged or not the right file.");
                        break;      // the next source
                    }
                    catch (Exception e) when (e is HttpRequestException || e is IOException || e is TaskCanceledException && !cancel.IsCancellationRequested)
                    {
                        last = e;
                        Log($"Downloading from {source.Name} stopped ({e.Message}). Trying again.");
                        await Task.Delay(TimeSpan.FromSeconds(3 * (attempt + 1)), cancel).ConfigureAwait(false);
                    }
                }
            }
            throw new InvalidOperationException("Sona's installer could not be downloaded from any of its places. " +
                (last != null ? "The last problem was: " + last.Message : ""));
        }

        async Task Fetch(Source source, string part, Action<long, long, Source> progress, CancellationToken cancel)
        {
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
            if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            using (var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
            {
                if (have > 0 && reply.StatusCode == (HttpStatusCode)416)
                    return;     // the file is complete already
                reply.EnsureSuccessStatusCode();
                bool resumed = have > 0 && reply.StatusCode == HttpStatusCode.PartialContent;
                if (!resumed) have = 0;
                long? length = reply.Content.Headers.ContentLength;
                long total = length.HasValue ? length.Value + have : -1;
                string type = reply.Content.Headers.ContentType?.MediaType ?? "";
                if (type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                    throw new HttpRequestException($"{source.Name} sent a web page instead of the file.");
                using (var body = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var file = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    var buffer = new byte[1 << 20];
                    long done = have;
                    var lastTell = DateTime.MinValue;
                    while (true)
                    {
                        // A stalled connection is given up after a minute, and tried again.
                        var read = body.ReadAsync(buffer, 0, buffer.Length, cancel);
                        if (await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(60), cancel)).ConfigureAwait(false) != read)
                            throw new IOException("Nothing arrived for a minute.");
                        int n = await read.ConfigureAwait(false);
                        if (n <= 0) break;
                        await file.WriteAsync(buffer, 0, n, cancel).ConfigureAwait(false);
                        done += n;
                        if ((DateTime.UtcNow - lastTell).TotalMilliseconds > 500)
                        {
                            progress?.Invoke(done, total, source);
                            lastTell = DateTime.UtcNow;
                        }
                    }
                    progress?.Invoke(done, total, source);
                    if (total > 0 && done < total) throw new IOException("The connection ended early.");
                }
            }
        }

        public static async Task<bool> Matches(string path, string sha256, CancellationToken cancel) =>
            string.Equals(await Task.Run(() => Sha256File(path, cancel), cancel).ConfigureAwait(false), sha256,
                StringComparison.OrdinalIgnoreCase);

        public static string Sha256File(string path, CancellationToken cancel = default(CancellationToken))
        {
            using (var sha = SHA256.Create())
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            {
                var buffer = new byte[1 << 20];
                int n;
                while ((n = file.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, null, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                var sb = new StringBuilder();
                foreach (byte b in sha.Hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
