using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Sona.Installer
{
    /// <summary>
    /// Copies the person's own folders (Documents, Desktop, Music, Pictures,
    /// Videos, Downloads) to a USB drive before Windows is replaced, with
    /// Windows' robocopy.
    /// </summary>
    public static class Backup
    {
        public sealed class Drive
        {
            public string Letter;
            public string Label;
            public long Free, Size;
            public override string ToString() =>
                $"{Letter} {(string.IsNullOrEmpty(Label) ? "USB drive" : Label)}, {Free / DiskPlan.GB} GB free of {Size / DiskPlan.GB} GB";
        }

        public static readonly string[] FolderNames = { "Documents", "Desktop", "Music", "Pictures", "Videos", "Downloads" };

        static IEnumerable<string> Folders()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var known = new Dictionary<string, string>
            {
                ["Documents"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                ["Desktop"] = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                ["Music"] = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                ["Pictures"] = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                ["Videos"] = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                ["Downloads"] = Path.Combine(home, "Downloads"),
            };
            foreach (string name in FolderNames)
                if (Directory.Exists(known[name])) yield return known[name];
        }

        /// <summary>USB drives with a drive letter, not the one Windows is on.</summary>
        public static List<Drive> UsbDrives()
        {
            var found = new List<Drive>();
            HashSet<string> usbLetters;
            try
            {
                string text = Tools.PowerShell("@(Get-Disk | Where-Object BusType -eq 'USB' | Get-Partition | Where-Object { $_.DriveLetter -and [int][char]$_.DriveLetter -ne 0 } | ForEach-Object { [string]$_.DriveLetter }) -join ','", 60);
                usbLetters = new HashSet<string>(text.Trim().Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception) { usbLetters = new HashSet<string>(); }
            string system = Path.GetPathRoot(Environment.SystemDirectory).Substring(0, 1);
            foreach (var d in DriveInfo.GetDrives())
            {
                string letter = d.Name.Substring(0, 1);
                if (letter.Equals(system, StringComparison.OrdinalIgnoreCase) || !d.IsReady) continue;
                if (d.DriveType != DriveType.Removable && !usbLetters.Contains(letter)) continue;
                found.Add(new Drive { Letter = letter + ":", Label = d.VolumeLabel, Free = d.AvailableFreeSpace, Size = d.TotalSize });
            }
            return found;
        }

        public static long Size()
        {
            long total = 0;
            foreach (string folder in Folders())
            {
                try
                {
                    foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
                        total += f.Length;
                }
                catch (Exception) { }
            }
            return total;
        }

        public static void Copy(Drive drive, Action<string> log, Action<string> say)
        {
            string target = Path.Combine(drive.Letter + "\\", $"Sona backup of {Environment.UserName} {DateTime.Now:yyyy-MM-dd HH-mm}");
            Directory.CreateDirectory(target);
            var robocopy = Path.Combine(Tools.System32, "robocopy.exe");
            var problems = new List<string>();
            foreach (string folder in Folders())
            {
                string name = Path.GetFileName(folder);
                say($"Copying {name}.");
                var r = Tools.Run(robocopy, $"\"{folder}\" \"{Path.Combine(target, name)}\" /E /XJ /R:1 /W:1 /NP /NFL /NDL", null, 24 * 3600);
                // robocopy: 0 to 7 mean it worked; 8 and up that some files failed.
                if (r.ExitCode >= 8) problems.Add(name);
                log($"{name}: robocopy said {r.ExitCode}.");
            }
            if (problems.Count > 0)
                throw new IOException("Some files could not be copied, from: " + string.Join(", ", problems) + ". Check the USB drive before replacing Windows.");
            log("Copied to " + target);
        }
    }
}
