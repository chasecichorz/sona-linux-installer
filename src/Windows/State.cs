using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Sona.Installer
{
    /// <summary>
    /// What this program changed on the computer, written down as it goes
    /// (before each change, and again after it), so that the changes can be
    /// put back after a failure, a crash or a power cut, and by Undo later.
    /// Kept in %ProgramData%\SonaLinuxInstaller\state.json, which only
    /// administrators can change.
    /// </summary>
    public sealed class State
    {
        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SonaLinuxInstaller");
        public static string FilePath => Path.Combine(Folder, "state.json");
        public static string LogPath => Path.Combine(Folder, "log.txt");

        public string Mode = "";
        public int DiskNumber = -1;
        public string DiskGuid = "";
        public int CNumber = -1;
        public long COffset;
        public long COriginalSize;       // > 0 once C: is being shrunk
        public bool CShrunk;
        public long InstallerOffset;
        public long InstallerSize;
        public string InstallerGuid = "";
        public bool InstallerMade;
        public bool EspLoader;            // \EFI\sona-installer on the EFI partition
        public int BootEntry = -1;
        public bool HibernateWasOn;
        public bool HibernateOff;
        public bool BitLockerPaused;
        public bool Ready;                // everything is in place: a restart starts the installer

        public static State Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                var o = Json.Parse(File.ReadAllText(FilePath, Encoding.UTF8));
                return new State
                {
                    Mode = Json.Str(o, "mode") ?? "",
                    DiskNumber = (int)Json.Long(o, "disk_number", -1),
                    DiskGuid = Json.Str(o, "disk_guid") ?? "",
                    CNumber = (int)Json.Long(o, "c_number", -1),
                    COffset = Json.Long(o, "c_offset"),
                    COriginalSize = Json.Long(o, "c_original_size"),
                    CShrunk = Json.Bool(o, "c_shrunk"),
                    InstallerOffset = Json.Long(o, "installer_offset"),
                    InstallerSize = Json.Long(o, "installer_size"),
                    InstallerGuid = Json.Str(o, "installer_guid") ?? "",
                    InstallerMade = Json.Bool(o, "installer_made"),
                    EspLoader = Json.Bool(o, "esp_loader"),
                    BootEntry = (int)Json.Long(o, "boot_entry", -1),
                    HibernateWasOn = Json.Bool(o, "hibernate_was_on"),
                    HibernateOff = Json.Bool(o, "hibernate_off"),
                    BitLockerPaused = Json.Bool(o, "bitlocker_paused"),
                    Ready = Json.Bool(o, "ready"),
                };
            }
            catch (Exception) { return null; }
        }

        public void Save()
        {
            EnsureFolder();
            var d = new Dictionary<string, object>
            {
                ["mode"] = Mode, ["disk_number"] = DiskNumber, ["disk_guid"] = DiskGuid,
                ["c_number"] = CNumber, ["c_offset"] = COffset, ["c_original_size"] = COriginalSize, ["c_shrunk"] = CShrunk,
                ["installer_offset"] = InstallerOffset, ["installer_size"] = InstallerSize,
                ["installer_guid"] = InstallerGuid, ["installer_made"] = InstallerMade,
                ["esp_loader"] = EspLoader, ["boot_entry"] = BootEntry,
                ["hibernate_was_on"] = HibernateWasOn, ["hibernate_off"] = HibernateOff,
                ["bitlocker_paused"] = BitLockerPaused, ["ready"] = Ready,
            };
            string temp = FilePath + ".new";
            File.WriteAllText(temp, Json.Write(d), new UTF8Encoding(false));
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
            else File.Move(temp, FilePath);
        }

        public static void Delete()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch (IOException) { }
        }

        /// <summary>The folder, readable by everyone and changeable only by administrators and the system.</summary>
        public static void EnsureFolder()
        {
            if (Directory.Exists(Folder)) return;
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(Folder, security);
        }

        /// <summary>
        /// The installer partition left from an earlier run: the one the state
        /// file names, or else an XBOOTLDR partition of 2 GB or more (no
        /// other program makes one on a Windows computer; Sona's own boot
        /// partition next to Windows is 1 GB, and must never be taken for it).
        /// </summary>
        public static PartitionInfo FindInstallerPartition(Computer pc)
        {
            var state = Load();
            if (state != null && state.InstallerMade && string.Equals(state.DiskGuid, pc.DiskGuid, StringComparison.OrdinalIgnoreCase))
            {
                var p = pc.Partitions.FirstOrDefault(x => x.Offset == state.InstallerOffset);
                if (p != null) return p;
            }
            return pc.Partitions.FirstOrDefault(x => x.GptType == DiskPlan.XbootldrType && x.Size >= DiskPlan.LeftoverMinBytes);
        }
    }
}
