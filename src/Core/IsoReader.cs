using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Sona.Installer
{
    /// <summary>
    /// Reads files out of an ISO 9660 image (a CD or DVD image), by their
    /// long names: Joliet's when the image has them, otherwise Rock Ridge's,
    /// otherwise the plain ISO names. Enough for Sona's install disc, which
    /// xorriso makes. A file of 4 GB or more (the disc's store, when it is that big)
    /// is written as several pieces ("extents") one after another in the
    /// directory, each but the last marked "multi-extent"; they are read as
    /// one file. Mounting the image in Windows would do
    /// too, but this needs nothing from Windows and is tested on Linux.
    /// </summary>
    public sealed class IsoReader : IDisposable
    {
        public sealed class Entry
        {
            public string Name;
            public long Lba;
            public long Size;
            public bool IsDirectory;
            /// <summary>More pieces of this file follow (ISO 9660 multi-extent).</summary>
            public bool MultiExtent;
            /// <summary>The pieces, in order: (first sector, bytes). One for most files.</summary>
            public List<KeyValuePair<long, long>> Extents = new List<KeyValuePair<long, long>>();
        }

        const int Sector = 2048;
        readonly Stream stream;
        readonly bool joliet;
        readonly Entry root;

        public IsoReader(Stream stream)
        {
            this.stream = stream;
            Entry primary = null, jolietRoot = null;
            for (int s = 16; s < 64; s++)
            {
                byte[] d = ReadSectors(s, 1);
                if (d[1] != 'C' || d[2] != 'D' || d[3] != '0' || d[4] != '0' || d[5] != '1')
                    throw new InvalidDataException("This file is not a CD or DVD image.");
                byte type = d[0];
                if (type == 255) break;
                if (type == 1 && primary == null) primary = Record(d, 156, false);
                if (type == 2 && d[88] == 0x25 && d[89] == 0x2F && (d[90] == 0x40 || d[90] == 0x43 || d[90] == 0x45))
                    jolietRoot = Record(d, 156, true);
            }
            if (primary == null) throw new InvalidDataException("This image has no ISO 9660 file system.");
            joliet = jolietRoot != null;
            root = jolietRoot ?? primary;
        }

        public static IsoReader Open(string path) =>
            new IsoReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20));

        public void Dispose() => stream.Dispose();

        byte[] ReadSectors(long lba, int count)
        {
            var buffer = new byte[count * Sector];
            stream.Seek(lba * Sector, SeekOrigin.Begin);
            int got = 0;
            while (got < buffer.Length)
            {
                int n = stream.Read(buffer, got, buffer.Length - got);
                if (n <= 0) throw new EndOfStreamException("The image ends too soon: it may not have downloaded whole.");
                got += n;
            }
            return buffer;
        }

        Entry Record(byte[] d, int at, bool isJoliet)
        {
            int length = d[at];
            int nameLength = d[at + 32];
            var e = new Entry
            {
                Lba = BitConverter.ToUInt32(d, at + 2),
                Size = BitConverter.ToUInt32(d, at + 10),
                IsDirectory = (d[at + 25] & 2) != 0,
                MultiExtent = (d[at + 25] & 0x80) != 0,
            };
            e.Extents.Add(new KeyValuePair<long, long>(e.Lba, e.Size));
            if (nameLength == 1 && (d[at + 33] == 0 || d[at + 33] == 1))
            {
                e.Name = d[at + 33] == 0 ? "." : "..";
                return e;
            }
            if (isJoliet)
            {
                var name = new byte[nameLength];
                Array.Copy(d, at + 33, name, 0, nameLength);
                e.Name = Encoding.BigEndianUnicode.GetString(name);
            }
            else
            {
                e.Name = Encoding.ASCII.GetString(d, at + 33, nameLength);
                // Rock Ridge: an "NM" entry in the system use area holds the real name.
                int su = at + 33 + nameLength + ((nameLength % 2 == 0) ? 1 : 0);
                var rr = new StringBuilder();
                while (su + 4 <= at + length)
                {
                    int len = d[su + 2];
                    if (len < 4 || su + len > at + length) break;
                    if (d[su] == 'N' && d[su + 1] == 'M') rr.Append(Encoding.UTF8.GetString(d, su + 5, len - 5));
                    su += len;
                }
                if (rr.Length > 0) e.Name = rr.ToString();
            }
            int semi = e.Name.IndexOf(';');
            if (semi >= 0) e.Name = e.Name.Substring(0, semi);
            if (!e.IsDirectory && e.Name.EndsWith(".") && !joliet) e.Name = e.Name.TrimEnd('.');
            return e;
        }

        public List<Entry> List(Entry dir)
        {
            var result = new List<Entry>();
            int sectors = (int)((dir.Size + Sector - 1) / Sector);
            byte[] data = ReadSectors(dir.Lba, sectors);
            int at = 0;
            while (at < data.Length)
            {
                int length = data[at];
                if (length == 0)
                {
                    // Records never cross a sector: the rest of this one is padding.
                    at = (at / Sector + 1) * Sector;
                    continue;
                }
                var e = Record(data, at, joliet);
                var previous = result.Count > 0 ? result[result.Count - 1] : null;
                if (previous != null && previous.MultiExtent && previous.Name == e.Name)
                {
                    // The next piece of a big file.
                    previous.Extents.Add(new KeyValuePair<long, long>(e.Lba, e.Size));
                    previous.Size += e.Size;
                    previous.MultiExtent = e.MultiExtent;
                }
                else if (e.Name != "." && e.Name != "..") result.Add(e);
                at += length;
            }
            return result;
        }

        /// <summary>The entry at a path such as "/sona-wininst/boot.json", or null.</summary>
        public Entry Find(string path)
        {
            Entry current = root;
            foreach (string part in path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!current.IsDirectory) return null;
                Entry next = null;
                foreach (var e in List(current))
                    if (string.Equals(e.Name, part, StringComparison.OrdinalIgnoreCase)) { next = e; break; }
                if (next == null) return null;
                current = next;
            }
            return current;
        }

        public byte[] ReadAll(string path)
        {
            var e = Find(path) ?? throw new FileNotFoundException($"{path} is not in the image.");
            using (var m = new MemoryStream())
            {
                Copy(e, m, null);
                return m.ToArray();
            }
        }

        /// <summary>Copies a file out; progress gets the bytes copied so far.</summary>
        public void Copy(Entry e, Stream destination, Action<long> progress) =>
            CopyRange(e, 0, e.Size, destination, progress);

        /// <summary>Copies count bytes of a file, from offset on (offset a whole number of sectors).</summary>
        public void CopyRange(Entry e, long offset, long count, Stream destination, Action<long> progress)
        {
            if (offset % Sector != 0) throw new ArgumentException("offset must be a whole number of sectors");
            const int chunkSectors = 512;   // 1 MiB at a time
            long done = 0;
            long skip = offset;
            foreach (var extent in e.Extents)
            {
                if (done >= count) break;
                if (skip >= extent.Value) { skip -= extent.Value; continue; }
                long lba = extent.Key + skip / Sector;
                long left = Math.Min(extent.Value - skip, count - done);
                skip = 0;
                while (left > 0)
                {
                    int sectors = (int)Math.Min(chunkSectors, (left + Sector - 1) / Sector);
                    byte[] data = ReadSectors(lba, sectors);
                    int n = (int)Math.Min(left, data.Length);
                    destination.Write(data, 0, n);
                    left -= n;
                    done += n;
                    lba += sectors;
                    progress?.Invoke(done);
                }
            }
        }
    }
}
