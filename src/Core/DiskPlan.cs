using System;
using System.Collections.Generic;
using System.Linq;

namespace Sona.Installer
{
    /// <summary>A partition as Windows' Get-Partition reports it.</summary>
    public sealed class PartitionInfo
    {
        public int Number;
        public long Offset;
        public long Size;
        public string GptType = "";   // "{...}", lower case
        public string Guid = "";      // "{...}", lower case
        public string DriveLetter = "";
        public bool IsSystem;
        public bool IsBoot;
        public long End => Offset + Size;
    }

    public enum InstallMode { Alongside, Replace }

    /// <summary>
    /// Where everything goes on the disk Windows is on.
    ///
    /// Next to Windows:
    ///   before  [EFI][MSR][ C: Windows                      ][Recovery]
    ///   after   [EFI][MSR][ C: Windows    ][ Sona ][SONAWIN][Recovery]
    /// SONAWIN (Sona's install disc, about 9 GB) sits straight after Sona's
    /// space, so that once Sona is installed it can grow into it.
    ///
    /// Replacing Windows:
    ///   after   [EFI][MSR][ C: Windows                ][SONAWIN][Recovery]
    /// and Sona's installer then erases everything but SONAWIN.
    /// </summary>
    public sealed class DiskPlan
    {
        public const long MiB = 1024L * 1024;
        public const long GiB = 1024L * MiB;
        public const long GB = 1000L * 1000 * 1000;
        /// <summary>
        /// The size of SONAWIN: the big install disc's files (about 7.5 GB)
        /// and room to spare. A disc that needs more gets more (BytesFor).
        /// </summary>
        public const long InstallerBytes = 9 * GiB;
        /// <summary>
        /// The downloaded disc sits on drive C until it is copied onto
        /// SONAWIN (and is deleted then), so drive C must keep room for it
        /// while it shrinks.
        /// </summary>
        public const long ImageReserve = 8 * GB;

        /// <summary>An XBOOTLDR partition this big or bigger is SONAWIN (Sona's own boot partition is 1 GiB).</summary>
        public const long LeftoverMinBytes = 2 * GiB;

        /// <summary>SONAWIN's size for a disc whose files take this many bytes.</summary>
        public static long BytesFor(long imageBytes) =>
            Math.Max(InstallerBytes, AlignUp(imageBytes + 512 * MiB));
        /// <summary>Sona's smallest and suggested sizes, in GB.</summary>
        public const int MinSonaGB = 40, SuggestedSonaGB = 60;
        /// <summary>What Windows keeps free on C: beyond what it can't move.</summary>
        public const long WindowsReserve = 15 * GB;

        public static readonly string EspType = "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}";
        public static readonly string MsrType = "{e3c9e316-0b5c-4db8-817d-f92df00215ae}";
        public static readonly string BasicType = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}";
        public static readonly string RecoveryType = "{de94bba4-06d1-4d40-a16a-bfd50179d6ac}";
        public static readonly string XbootldrType = "{bc13c2ff-59e6-4262-a352-b275fd6f7172}";

        public InstallMode Mode;
        public bool Shrink;
        public long OriginalCSize;
        public long NewCSize;
        /// <summary>Sona's space (next to Windows only): [FreeStart, FreeEnd).</summary>
        public long FreeStart, FreeEnd;
        public long InstallerOffset, InstallerSize = InstallerBytes;
        public string Problem;     // a sentence, when it can't be done

        public static long AlignUp(long value) => (value + MiB - 1) / MiB * MiB;
        public static long AlignDown(long value) => value / MiB * MiB;

        /// <summary>The free space straight after a partition, up to the next one or the end of the disk.</summary>
        public static long FreeAfter(PartitionInfo c, IEnumerable<PartitionInfo> partitions, long diskSize)
        {
            long next = AlignDown(diskSize - MiB);   // the backup partition table lives at the end
            foreach (var p in partitions)
                if (p.Offset >= c.End && p.Offset < next) next = p.Offset;
            return Math.Max(0, next - AlignUp(c.End));
        }

        /// <summary>How big Sona's space can be, in bytes, next to Windows.</summary>
        public static long MaxSonaBytes(PartitionInfo c, long cSizeMin, IEnumerable<PartitionInfo> partitions, long diskSize,
            long installerBytes = InstallerBytes)
        {
            long shrinkable = Math.Max(0, AlignDown(c.Size - (cSizeMin + WindowsReserve + ImageReserve)));
            long room = shrinkable + FreeAfter(c, partitions, diskSize) - installerBytes - MiB;
            return Math.Max(0, AlignDown(room));
        }

        public static DiskPlan Make(InstallMode mode, PartitionInfo c, long cSizeMin,
            IList<PartitionInfo> partitions, long diskSize, long sonaBytes, long installerBytes = InstallerBytes)
        {
            var plan = new DiskPlan { Mode = mode, OriginalCSize = c.Size, NewCSize = c.Size, InstallerSize = installerBytes };
            if (mode == InstallMode.Replace) sonaBytes = 0;
            sonaBytes = AlignUp(sonaBytes);
            long tail = FreeAfter(c, partitions, diskSize);
            long need = sonaBytes + installerBytes + MiB;
            long shrinkBy = need > tail ? AlignUp(need - tail) : 0;
            if (shrinkBy > 0)
            {
                long newSize = AlignDown(c.Size - shrinkBy);
                if (newSize < cSizeMin + ImageReserve + (mode == InstallMode.Replace ? 0 : WindowsReserve))
                {
                    plan.Problem = mode == InstallMode.Replace
                        ? $"Windows cannot make {installerBytes / GiB} GB of room on its drive for Sona's install disc, and keep room for the download. Free some space on drive C and try again."
                        : $"Windows can only make room for {MaxSonaBytes(c, cSizeMin, partitions, diskSize, installerBytes) / GB} GB. Choose a smaller size, or free some space on drive C.";
                    return plan;
                }
                plan.Shrink = true;
                plan.NewCSize = newSize;
            }
            long start = AlignUp(c.Offset + plan.NewCSize);
            if (mode == InstallMode.Alongside)
            {
                plan.FreeStart = start;
                plan.FreeEnd = AlignUp(start + sonaBytes);
                plan.InstallerOffset = plan.FreeEnd;
            }
            else
            {
                plan.InstallerOffset = start;
            }
            // Never onto the partition after (Windows' recovery partition, often).
            long limit = AlignUp(c.End) + tail;
            if (plan.Shrink) limit = AlignUp(c.Offset + c.Size) + tail;
            if (plan.InstallerOffset + plan.InstallerSize > limit)
                plan.Problem = "The space works out too small after lining it up. Choose a slightly smaller size.";
            foreach (var p in partitions)
            {
                if (p.Number == c.Number) continue;
                bool overlaps = p.Offset < plan.InstallerOffset + plan.InstallerSize && p.End > (mode == InstallMode.Alongside ? plan.FreeStart : plan.InstallerOffset);
                if (overlaps) plan.Problem = "The plan would overlap another partition, so nothing will be changed.";
            }
            return plan;
        }
    }
}
