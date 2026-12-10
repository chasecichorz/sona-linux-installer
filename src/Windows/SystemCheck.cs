using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Sona.Installer
{
    public enum CheckState { Good, Warning, Blocker }

    /// <summary>One thing that was checked, said in plain words.</summary>
    public sealed class Check
    {
        public string Name;
        public CheckState State;
        public string Text;
        public override string ToString() =>
            (State == CheckState.Good ? "Good: " : State == CheckState.Warning ? "Note: " : "Problem: ") + Text;
    }

    public enum BitLockerState { Off, On, Converting, Unknown }

    /// <summary>What was found on this computer. Looking changes nothing.</summary>
    public sealed class Computer
    {
        public bool Uefi;
        public int DiskNumber = -1;
        public string DiskGuid = "", PartitionStyle = "", DiskModel = "", BusType = "";
        public long DiskSize;
        public int SectorSize = 512;
        public PartitionInfo C;
        public long CSizeMin = -1;
        public string CSizeMinError = "";
        public List<PartitionInfo> Partitions = new List<PartitionInfo>();
        public PartitionInfo Esp;
        public PartitionInfo Leftover;          // a SONAWIN partition from an earlier run
        public BitLockerState BitLocker = BitLockerState.Unknown;
        public int BitLockerPercent;
        public bool SecureBoot;
        public bool FastStartup;
        public bool HasBattery, OnBattery;
        public int BatteryPercent = -1;
        public long MemoryBytes;
        public long CFreeBytes = -1;             // free on drive C, for the download
        public bool ImageDownloaded;            // a whole download is there from before
        public bool Online;
        public string WifiSsid = "";
        public string TimeZoneId = "", Keyboard = "", Culture = "";
        public string Problem = "";            // when the disk could not be looked at

        public string DiskDescription
        {
            get
            {
                string kind = BusType == "NVMe" ? "NVMe drive" : BusType == "SATA" ? "SATA drive" :
                    BusType == "USB" ? "USB drive" : "disk";
                string model = string.IsNullOrWhiteSpace(DiskModel) ? "" : ", " + DiskModel.Trim();
                return $"the {DiskSize / DiskPlan.GB} GB {kind}{model} (disk {DiskNumber}, where Windows is)";
            }
        }

        public long MaxSonaBytes =>
            C == null || CSizeMin < 0 ? 0 : DiskPlan.MaxSonaBytes(C, CSizeMin, Partitions, DiskSize);
    }

    public static class SystemCheck
    {
        const string DiskScript = @"
$letter = $env:SystemDrive.TrimEnd(':')
$c = Get-Partition -DriveLetter $letter
$disk = Get-Disk -Number $c.DiskNumber
function Letter($p) { if ($p.DriveLetter -and [int][char]$p.DriveLetter -ne 0) { [string]$p.DriveLetter } else { '' } }
$parts = @(Get-Partition -DiskNumber $disk.Number | ForEach-Object {
  [pscustomobject]@{ Number = $_.PartitionNumber; Offset = [int64]$_.Offset; Size = [int64]$_.Size;
    GptType = [string]$_.GptType; Guid = [string]$_.Guid; DriveLetter = (Letter $_);
    IsSystem = [bool]$_.IsSystem; IsBoot = [bool]$_.IsBoot } })
$min = -1; $minError = ''
try {
  $job = Start-Job -ScriptBlock { param($d, $p) (Get-PartitionSupportedSize -DiskNumber $d -PartitionNumber $p).SizeMin } -ArgumentList $disk.Number, $c.PartitionNumber
  if (Wait-Job $job -Timeout 240) { $min = [int64](Receive-Job $job) } else { $minError = 'Windows took too long to work out how far drive C can shrink.' }
  Remove-Job $job -Force
} catch { $minError = $_.Exception.Message }
$sonawin = @(Get-Volume -ErrorAction SilentlyContinue | Where-Object { $_.FileSystemLabel -eq 'SONAWIN' } | ForEach-Object { $_.Path })
[pscustomobject]@{
  Number = $disk.Number; Guid = [string]$disk.Guid; PartitionStyle = [string]$disk.PartitionStyle;
  Size = [int64]$disk.Size; Model = [string]$disk.FriendlyName; BusType = [string]$disk.BusType;
  SectorSize = [int]$disk.LogicalSectorSize; CNumber = $c.PartitionNumber; CSizeMin = $min; CSizeMinError = $minError;
  Partitions = $parts
} | ConvertTo-Json -Depth 4 -Compress
";

        const string BitLockerScript = @"
$v = Get-CimInstance -Namespace root\CIMV2\Security\MicrosoftVolumeEncryption -ClassName Win32_EncryptableVolume -Filter ""DriveLetter='$env:SystemDrive'"" -ErrorAction SilentlyContinue
if (-not $v) { '{""Conversion"":0,""Percent"":0,""Protection"":0}'; return }
$s = Invoke-CimMethod -InputObject $v -MethodName GetConversionStatus
[pscustomobject]@{ Conversion = [int]$s.ConversionStatus; Percent = [int]$s.EncryptionPercentage; Protection = [int]$v.ProtectionStatus } | ConvertTo-Json -Compress
";

        public static Computer Look(Action<string> say)
        {
            var pc = new Computer();
            pc.Uefi = SafeBool(() => Firmware.IsUefi());
            say?.Invoke("Looking at the disk.");
            try
            {
                var d = Tools.PowerShellJson(DiskScript, 360);
                pc.DiskNumber = (int)Json.Long(d, "Number", -1);
                pc.DiskGuid = (Json.Str(d, "Guid") ?? "").ToLowerInvariant();
                pc.PartitionStyle = Json.Str(d, "PartitionStyle") ?? "";
                pc.DiskSize = Json.Long(d, "Size");
                pc.DiskModel = Json.Str(d, "Model") ?? "";
                pc.BusType = Json.Str(d, "BusType") ?? "";
                pc.SectorSize = (int)Json.Long(d, "SectorSize", 512);
                pc.CSizeMin = Json.Long(d, "CSizeMin", -1);
                pc.CSizeMinError = Json.Str(d, "CSizeMinError") ?? "";
                int cNumber = (int)Json.Long(d, "CNumber", -1);
                foreach (var o in Json.List(Json.Get(d, "Partitions")))
                {
                    var p = new PartitionInfo
                    {
                        Number = (int)Json.Long(o, "Number"),
                        Offset = Json.Long(o, "Offset"),
                        Size = Json.Long(o, "Size"),
                        GptType = (Json.Str(o, "GptType") ?? "").ToLowerInvariant(),
                        Guid = (Json.Str(o, "Guid") ?? "").ToLowerInvariant(),
                        DriveLetter = Json.Str(o, "DriveLetter") ?? "",
                        IsSystem = Json.Bool(o, "IsSystem"),
                        IsBoot = Json.Bool(o, "IsBoot"),
                    };
                    pc.Partitions.Add(p);
                    if (p.Number == cNumber) pc.C = p;
                }
                var esps = pc.Partitions.Where(p => p.GptType == DiskPlan.EspType).ToList();
                if (esps.Count == 1) pc.Esp = esps[0];
                pc.Leftover = State.FindInstallerPartition(pc);
            }
            catch (Exception e)
            {
                pc.Problem = "Windows could not say how its disk is laid out: " + e.Message;
            }
            say?.Invoke("Looking at BitLocker, Secure Boot and the power settings.");
            try
            {
                var b = Tools.PowerShellJson(BitLockerScript, 60);
                int conversion = (int)Json.Long(b, "Conversion");
                pc.BitLockerPercent = (int)Json.Long(b, "Percent");
                pc.BitLocker = conversion == 0 ? BitLockerState.Off : conversion == 1 ? BitLockerState.On : BitLockerState.Converting;
            }
            catch (Exception) { pc.BitLocker = BitLockerState.Unknown; }
            pc.SecureBoot = RegistryDword(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") == 1;
            pc.FastStartup = RegistryDword(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled") == 1
                             && File.Exists(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory), "hiberfil.sys"));
            var power = new SystemPowerStatus();
            if (GetSystemPowerStatus(ref power))
            {
                pc.HasBattery = power.BatteryFlag != 128 && power.BatteryFlag != 255;
                pc.OnBattery = pc.HasBattery && power.ACLineStatus == 0;
                pc.BatteryPercent = power.BatteryLifePercent == 255 ? -1 : power.BatteryLifePercent;
            }
            var memory = new MemoryStatusEx();
            if (GlobalMemoryStatusEx(memory)) pc.MemoryBytes = (long)memory.TotalPhys;
            say?.Invoke("Looking for the internet.");
            pc.Online = Online();
            try { pc.CFreeBytes = new DriveInfo(Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").AvailableFreeSpace; }
            catch (Exception) { pc.CFreeBytes = -1; }
            try
            {
                var have = new FileInfo(Path.Combine(State.Folder, "sona.iso"));
                pc.ImageDownloaded = have.Exists && have.Length > 1_000_000_000;
            }
            catch (Exception) { }
            pc.WifiSsid = Wifi.ConnectedSsid();
            pc.TimeZoneId = TimeZoneInfo.Local.Id;
            pc.Culture = CultureInfo.CurrentCulture.Name;
            pc.Keyboard = KeyboardLayout();
            return pc;
        }

        public static List<Check> Judge(Computer pc)
        {
            var list = new List<Check>();
            void Add(string name, CheckState state, string text) => list.Add(new Check { Name = name, State = state, Text = text });

            if (!pc.Uefi)
                Add("uefi", CheckState.Blocker, "This computer started Windows the old way (legacy BIOS, not UEFI). " +
                    "The Sona Linux Installer only works on UEFI computers, which nearly every computer from the last ten years is. " +
                    "Sona itself can still be installed from a USB stick.");
            else
                Add("uefi", CheckState.Good, "This is a UEFI computer.");

            if (pc.Problem.Length > 0)
                Add("disk", CheckState.Blocker, pc.Problem);
            else if (pc.PartitionStyle != "GPT")
                Add("disk", CheckState.Blocker, $"Windows' disk uses the old MBR partition table, not GPT, so it can't be done from Windows. " +
                    "Sona can still be installed from a USB stick.");
            else if (pc.Esp == null)
                Add("disk", CheckState.Blocker, "Windows' EFI system partition was not found on the disk Windows is on, or there is more than one.");
            else
                Add("disk", CheckState.Good, $"Windows is on {pc.DiskDescription}, which uses GPT.");

            if (pc.Problem.Length == 0 && pc.C != null)
            {
                if (pc.CSizeMin < 0)
                    Add("space", CheckState.Warning, "Windows could not work out how far drive C can shrink. " + pc.CSizeMinError +
                        " Sona can still replace Windows, but not go next to it.");
                else
                {
                    long max = pc.MaxSonaBytes / DiskPlan.GB;
                    if (max >= DiskPlan.MinSonaGB)
                        Add("space", CheckState.Good, $"There is room for Sona next to Windows: up to {max} GB. Sona needs at least {DiskPlan.MinSonaGB}, and {DiskPlan.SuggestedSonaGB} or more is better.");
                    else
                        Add("space", CheckState.Warning, $"Windows can make only {max} GB of room, and Sona needs at least {DiskPlan.MinSonaGB} next to Windows. " +
                            "Free some space on drive C (or empty the Recycle Bin) and check again. Replacing Windows needs no extra room.");
                }
            }

            switch (pc.BitLocker)
            {
                case BitLockerState.Off:
                    Add("bitlocker", CheckState.Good, "Drive C is not encrypted with BitLocker.");
                    break;
                case BitLockerState.Converting:
                    Add("bitlocker", CheckState.Blocker, $"BitLocker is still encrypting or decrypting drive C ({pc.BitLockerPercent} percent encrypted now). " +
                        "Wait until it has finished, then check again.");
                    break;
                case BitLockerState.On:
                    Add("bitlocker", CheckState.Warning, "Drive C is encrypted with BitLocker (or Device Encryption). " +
                        "The installer will pause BitLocker for the next restarts, so Windows doesn't ask for its recovery key. " +
                        "Next to Windows: when Windows is started from Sona's boot menu, Windows may ask for the recovery key, so either turn BitLocker off " +
                        "(the Turn off BitLocker button; decrypting takes a while), or save your recovery key first (the Save recovery key button).");
                    break;
                default:
                    Add("bitlocker", CheckState.Warning, "Whether drive C is encrypted could not be found out.");
                    break;
            }

            if (pc.SecureBoot)
                Add("secureboot", CheckState.Blocker, "Secure Boot is on. Sona can't start with Secure Boot on yet. " +
                    "It has to be switched off in this computer's firmware settings (often called the BIOS or UEFI setup), whose screens do not talk, so a sighted helper is needed. " +
                    (pc.BitLocker == BitLockerState.On ? "Because BitLocker is on, pause it first (the Pause BitLocker button), or Windows will ask for its recovery key afterwards. " : "") +
                    "The Firmware settings button restarts this computer straight into those settings. Switch Secure Boot off there, save, start Windows, and run this program again.");
            else
                Add("secureboot", CheckState.Good, "Secure Boot is off, so Sona can start.");

            Add("faststartup", pc.FastStartup ? CheckState.Warning : CheckState.Good, pc.FastStartup
                ? "Windows' Fast Startup is on. It will be switched off when you install, because Windows would otherwise leave its drive half shut down, and that can damage files."
                : "Windows' Fast Startup is off.");

            if (pc.HasBattery)
                Add("power", pc.OnBattery ? CheckState.Blocker : CheckState.Good, pc.OnBattery
                    ? $"This computer is running on its battery ({pc.BatteryPercent} percent). Plug in the charger, then check again: an install must not stop half way."
                    : "The charger is plugged in.");

            long gb = (pc.MemoryBytes + 512L * 1024 * 1024) / DiskPlan.GiB;
            if (pc.MemoryBytes > 0 && pc.MemoryBytes < 3_500_000_000)
                Add("memory", CheckState.Blocker, $"This computer has {gb} GB of memory. Sona's install disc runs its desktop while it installs, and needs at least 4 GB.");
            else if (pc.MemoryBytes > 0 && pc.MemoryBytes < 6_000_000_000)
                Add("memory", CheckState.Warning, $"This computer has {gb} GB of memory. That is enough, but installing will be slow.");
            else if (pc.MemoryBytes > 0)
                Add("memory", CheckState.Good, $"This computer has {gb} GB of memory.");

            Add("internet", pc.Online ? CheckState.Good : CheckState.Blocker, pc.Online
                ? "The internet is reachable."
                : "The internet can't be reached. Sona's install disc (about 8 GB) is downloaded first, and installing it needs the internet too for a few small pieces, so connect, then check again.");
            if (pc.CFreeBytes >= 0 && !pc.ImageDownloaded)
                Add("download", pc.CFreeBytes >= DiskPlan.ImageReserve + DiskPlan.GB ? CheckState.Good : CheckState.Blocker,
                    pc.CFreeBytes >= DiskPlan.ImageReserve + DiskPlan.GB
                    ? $"Drive C has room for the download ({pc.CFreeBytes / DiskPlan.GB} GB free; the disc needs about 8, and is deleted again once it is on its own partition)."
                    : $"Drive C has only {pc.CFreeBytes / DiskPlan.GB} GB free. Sona's install disc needs about 9 GB there while it is downloaded. Free some space (or empty the Recycle Bin) and check again.");

            if (pc.BusType == "RAID")
                Add("raid", CheckState.Warning, "Windows' disk is behind a RAID controller (Intel RST, often). Linux may not see the disk in that mode. " +
                    "If Sona's installer says it can't find the disk, the storage mode must be changed to AHCI in the firmware settings, which Windows has to be prepared for first.");

            if (pc.Leftover != null)
                Add("leftover", CheckState.Warning, "Sona's installer partition from an earlier run is still on this disk. You can start it again, or remove it.");
            return list;
        }

        public static bool Online()
        {
            foreach (string url in new[] { "https://sonalinux.com/", "https://sourceforge.net/", "https://github.com/" })
            {
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create(url);
                    request.Method = "HEAD";
                    request.Timeout = 10000;
                    using (request.GetResponse()) return true;
                }
                catch (WebException e) when (e.Response != null) { return true; }
                catch (Exception) { }
            }
            return false;
        }

        static string KeyboardLayout()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Preload"))
                    return key?.GetValue("1") as string ?? "";
            }
            catch (Exception) { return ""; }
        }

        static int RegistryDword(string path, string name)
        {
            try
            {
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(path))
                    return key?.GetValue(name) is int v ? v : -1;
            }
            catch (Exception) { return -1; }
        }

        static bool SafeBool(Func<bool> f)
        {
            try { return f(); } catch (Exception) { return false; }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SystemPowerStatus
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        class MemoryStatusEx
        {
            public uint Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx));
            public uint MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(ref SystemPowerStatus status);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx buffer);
    }
}
