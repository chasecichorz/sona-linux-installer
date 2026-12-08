using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Sona.Installer
{
    /// <summary>
    /// What the Windows program needs from Sona's install disc (the big
    /// live disc, about 7.5 GB), and copying it onto the SONAWIN partition.
    ///
    /// The disc's folder sona-wininst holds the kernel, an initrd, the boot
    /// loader and boot.json (format 2), which Sona's side of this repository
    /// puts there (nixos/sona-from-windows.nix). The disc's store,
    /// nix-store.squashfs, is about 7 GB: more than one FAT32 file can hold
    /// (4 GiB less one byte). So it is written onto SONAWIN in parts of 2 GiB
    /// (nix-store.squashfs.000, .001, ...), as boot.json says, and Sona's
    /// start joins them again without copying anything into memory.
    /// </summary>
    public sealed class DiscImage
    {
        public string Options = "";        // the kernel's command line
        public string Version = "";
        public long Bytes;                 // what the files take on SONAWIN
        public string PartsPrefix = "/nix-store.squashfs.";
        public int PartsDigits = 3;
        public long PartBytes = 2L * 1024 * 1024 * 1024;
        public long StoreBytes;

        public const string BootJson = "/sona-wininst/boot.json";
        public const string Store = "/nix-store.squashfs";
        public const string Label = "SONAWIN";
        /// <summary>Copied as they are.</summary>
        public static readonly string[] WholeFiles = { "/sona-wininst/bzImage", "/sona-wininst/initrd", BootJson };
        public const string Loader = "/sona-wininst/systemd-bootx64.efi";
        /// <summary>FAT32's limit for one file: 4 GiB less one byte.</summary>
        public const long Fat32MaxFile = 4L * 1024 * 1024 * 1024 - 1;

        public static DiscImage Check(string isoPath)
        {
            using (var iso = IsoReader.Open(isoPath)) return Check(iso);
        }

        public static DiscImage Check(IsoReader iso)
        {
            if (iso.Find(BootJson) == null)
                throw new InvalidOperationException("This Sona install disc is too old to be started from Windows: it has no sona-wininst folder.");
            var o = Json.Parse(Encoding.UTF8.GetString(iso.ReadAll(BootJson)));
            if (Json.Long(o, "format") != 2 || Json.Str(o, "label") != Label)
                throw new InvalidOperationException("This Sona install disc was made for a different version of this program.");
            var image = new DiscImage { Options = Json.Str(o, "options") ?? "", Version = Json.Str(o, "version") ?? "" };
            var parts = Json.Get(o, "squashfs_parts");
            if (parts != null)
            {
                image.PartsPrefix = Json.Str(parts, "prefix") ?? image.PartsPrefix;
                image.PartsDigits = (int)Json.Long(parts, "digits", image.PartsDigits);
                image.PartBytes = Json.Long(parts, "bytes", image.PartBytes);
            }
            if (image.PartBytes <= 0 || image.PartBytes > Fat32MaxFile || image.PartBytes % 4096 != 0 ||
                image.PartsDigits < 1 || image.PartsDigits > 4 || image.PartsPrefix != "/nix-store.squashfs.")
                throw new InvalidOperationException("This Sona install disc asks for its store to be split in a way this program does not know.");
            foreach (string f in WholeFiles.Concat(new[] { Loader }))
            {
                var e = iso.Find(f) ?? throw new InvalidOperationException($"The Sona install disc has no {f}.");
                if (e.Size > Fat32MaxFile)
                    throw new InvalidOperationException($"{f} is too big for a FAT32 partition.");
                if (f != Loader) image.Bytes += e.Size;
            }
            var store = iso.Find(Store) ?? throw new InvalidOperationException($"The Sona install disc has no {Store}.");
            image.StoreBytes = store.Size;
            if (image.PartCount >= (long)Math.Pow(10, image.PartsDigits))
                throw new InvalidOperationException("The Sona install disc's store is too big for this program.");
            image.Bytes += store.Size + 4096;
            return image;
        }

        public long PartCount => (StoreBytes + PartBytes - 1) / PartBytes;

        /// <summary>The name of part number n of the store on SONAWIN: /nix-store.squashfs.000 and so on.</summary>
        public string PartName(long n) => PartsPrefix + n.ToString(new string('0', PartsDigits));

        /// <summary>
        /// Copies the files into target (SONAWIN's root), checking each copy
        /// against the disc. The last part of the store is filled up to a
        /// whole 4 KiB block with zeros, which its file system ignores (the
        /// device that joins the parts counts in 512-byte sectors).
        /// progress gets (bytes so far, all bytes).
        /// </summary>
        public void CopyTo(string isoPath, string target, Action<long, long> progress, Action<string> log, CancellationToken cancel)
        {
            using (var iso = IsoReader.Open(isoPath))
            {
                var store = iso.Find(Store);
                var pieces = new List<Tuple<string, IsoReader.Entry, long, long>>();
                foreach (string f in WholeFiles)
                {
                    var e = iso.Find(f);
                    pieces.Add(Tuple.Create(f, e, 0L, e.Size));
                }
                for (long n = 0; n < PartCount; n++)
                {
                    long offset = n * PartBytes;
                    pieces.Add(Tuple.Create(PartName(n), store, offset, Math.Min(PartBytes, store.Size - offset)));
                }
                long total = pieces.Sum(x => x.Item4), before = 0;
                foreach (var piece in pieces)
                {
                    string path = Path.Combine(target, piece.Item1.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    bool last = piece.Item2 == store && piece.Item3 + piece.Item4 >= store.Size;
                    long pad = last ? (4096 - piece.Item4 % 4096) % 4096 : 0;
                    string wanted;
                    using (var sha = SHA256.Create())
                    using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    using (var hashing = new CryptoStream(output, sha, CryptoStreamMode.Write))
                    {
                        long start = before;
                        iso.CopyRange(piece.Item2, piece.Item3, piece.Item4, hashing, done =>
                        {
                            cancel.ThrowIfCancellationRequested();
                            progress?.Invoke(start + done, total);
                        });
                        if (pad > 0) hashing.Write(new byte[pad], 0, (int)pad);
                        hashing.FlushFinalBlock();
                        wanted = Hex(sha.Hash);
                    }
                    before += piece.Item4;
                    string got = Downloader.Sha256File(path, cancel);
                    if (got != wanted) throw new IOException($"The copy of {piece.Item1} on the installer's partition is not the same as on the disc.");
                    log?.Invoke($"Copied and checked {piece.Item1} ({(piece.Item4 + pad) / (1024 * 1024)} MB).");
                }
            }
        }

        static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder();
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
