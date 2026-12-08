using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Sona.Installer
{
    /// <summary>The log: %ProgramData%\SonaLinuxInstaller\log.txt, and a serial port when testing.</summary>
    public static class Logging
    {
        static readonly object Lock = new object();
        public static SerialPort Serial;
        public static bool Console;

        public static void Write(string line)
        {
            string stamped = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}";
            lock (Lock)
            {
                try
                {
                    State.EnsureFolder();
                    File.AppendAllText(State.LogPath, stamped + Environment.NewLine, Encoding.UTF8);
                }
                catch (Exception) { }
                try { Serial?.WriteLine("SONA-INSTALLER: " + line); } catch (Exception) { }
                if (Console) System.Console.WriteLine(stamped);
            }
        }
    }

    public static class Program
    {
        const string Usage = @"Sona Linux Installer

  SonaLinuxInstaller.exe                 the window
  SonaLinuxInstaller.exe --check         check this computer, print what was found, change nothing
  SonaLinuxInstaller.exe --answers FILE --yes
                                         install with no window and no questions (for testing):
                                         FILE is JSON, see README.md
  SonaLinuxInstaller.exe --undo --yes    remove what an earlier run left
  Other options: --serial COM1 (also write the log there)";

        [STAThread]
        static int Main(string[] args)
        {
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (!a.StartsWith("--")) continue;
                bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--");
                options[a.Substring(2)] = hasValue ? args[++i] : "";
            }
            if (options.ContainsKey("serial"))
            {
                try
                {
                    Logging.Serial = new SerialPort(options["serial"], 115200) { NewLine = "\r\n" };
                    Logging.Serial.Open();
                }
                catch (Exception) { Logging.Serial = null; }
            }
            Logging.Write($"Sona Linux Installer {Session.Version} started: {string.Join(" ", args)}");
            var session = new Session();
            try
            {
                if (options.ContainsKey("help") || options.ContainsKey("?"))
                {
                    MessageBox.Show(Usage, "Sona Linux Installer");
                    return 0;
                }
                if (options.ContainsKey("check")) return Unattended.Check(session);
                if (options.ContainsKey("undo") && options.ContainsKey("yes")) return Unattended.Undo(session);
                if (options.ContainsKey("answers") && options.ContainsKey("yes")) return Unattended.Install(session, options["answers"]);
            }
            catch (Exception e)
            {
                Logging.Write("Failed: " + e);
                return 1;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(session));
            return 0;
        }
    }

    /// <summary>
    /// The same steps as the window, with no window and no questions, for
    /// testing in a virtual machine. Everything goes to the log (and the
    /// serial port, with --serial).
    /// </summary>
    static class Unattended
    {
        static void Wire(Session s)
        {
            s.Log = Logging.Write;
            s.Say = line => Logging.Write("say: " + line);
            int last = -1;
            s.Progress = p => { if (p / 10 != last) { last = p / 10; Logging.Write($"progress {p}%"); } };
        }

        public static int Check(Session s)
        {
            Wire(s);
            s.Look();
            Logging.Write($"Disk {s.Pc.DiskNumber} {s.Pc.DiskGuid} {s.Pc.PartitionStyle} {s.Pc.DiskSize}; C {s.Pc.C?.Size} min {s.Pc.CSizeMin}; " +
                          $"max for Sona {s.MaxSonaGB} GB; ESP {s.Pc.Esp?.Guid}; time zone {s.Pc.TimeZoneId} -> {WindowsMaps.TimeZone(s.Pc.TimeZoneId)}; " +
                          $"keyboard {s.Pc.Keyboard} -> {WindowsMaps.Keymap(s.Pc.Keyboard)}; culture {s.Pc.Culture}");
            return s.Blocked ? 2 : 0;
        }

        public static int Undo(Session s)
        {
            Wire(s);
            s.Look();
            var state = State.Load() ?? new State();
            if (State.Load() == null && s.Pc.Leftover != null)
            {
                state.DiskNumber = s.Pc.DiskNumber; state.InstallerMade = true; state.InstallerOffset = s.Pc.Leftover.Offset;
                state.EspLoader = true; state.CNumber = s.Pc.C.Number; state.CShrunk = true; state.COriginalSize = long.MaxValue;
            }
            var problems = new Engine { Log = Logging.Write }.PutBack(state, s.Pc);
            foreach (var p in problems) Logging.Write("Problem: " + p);
            return problems.Count == 0 ? 0 : 1;
        }

        /// <summary>
        /// The answers file for testing: {"mode": "alongside" or "replace", "sona_gb": 45,
        /// "username", "password", "full_name", "hostname", "iso" (a local image) or
        /// "source_url" with "sha256", "carry_wifi": false, "allow": ["secureboot", ...]
        /// (checks to let through), "restart": true, "test_fail_at": 95 (fail on purpose
        /// on reaching that step, to test that everything is put back)}.
        /// </summary>
        public static int Install(Session s, string file)
        {
            Wire(s);
            var o = Json.Parse(File.ReadAllText(file));
            var c = s.Choices;
            c.Mode = Json.Str(o, "mode") == "replace" ? InstallMode.Replace : InstallMode.Alongside;
            c.SonaGB = (int)Json.Long(o, "sona_gb", DiskPlan.SuggestedSonaGB);
            c.UserName = Json.Str(o, "username") ?? WindowsMaps.UserName(Environment.UserName);
            c.Password = Json.Str(o, "password") ?? "";
            c.FullName = Json.Str(o, "full_name") ?? "";
            c.HostName = Json.Str(o, "hostname") ?? WindowsMaps.HostName(Environment.MachineName);
            c.IsoPath = Json.Str(o, "iso") ?? "";
            c.IsoSha256 = Json.Str(o, "sha256") ?? "";
            s.DownloadUrl = Json.Str(o, "source_url") ?? "";
            s.DownloadSha256 = Json.Str(o, "sha256") ?? "";
            var allow = new HashSet<string>();
            foreach (var a in Json.List(Json.Get(o, "allow"))) allow.Add(a as string ?? "");

            s.Look();
            foreach (var check in s.Checks)
                if (check.State == CheckState.Blocker && !allow.Contains(check.Name))
                {
                    Logging.Write("Stopped by a check: " + check.Text);
                    return 2;
                }
            if (Json.Bool(o, "carry_wifi") && s.Pc.WifiSsid.Length > 0)
            {
                string key = Wifi.Password(s.Pc.WifiSsid, out string why);
                if (key != null) { c.CarryWifi = true; c.WifiSsid = s.Pc.WifiSsid; c.WifiPassword = key; }
                else Logging.Write("Wi-Fi not carried over: " + why);
            }
            if (!WindowsMaps.ValidUserName(c.UserName) || !WindowsMaps.ValidHostName(c.HostName) || c.Password.Length == 0)
            {
                Logging.Write("The user name, password or computer name in the answers can't be used.");
                return 3;
            }
            s.Download(CancellationToken.None).GetAwaiter().GetResult();
            foreach (var line in s.Summary()) Logging.Write("summary: " + line);
            var answers = s.MakeAnswers();
            answers.CancelSeconds = (int)Json.Long(o, "cancel_seconds", 30);
            var engine = new Engine { Log = Logging.Write, Say = s.Say, Progress = s.Progress,
                                      FailAtPercent = (int)Json.Long(o, "test_fail_at", -1) };
            var state = engine.Install(s.Pc, c, answers, CancellationToken.None);
            Logging.Write("READY");
            if (Json.Bool(o, "restart", true)) engine.RestartIntoInstaller(state);
            return 0;
        }
    }
}
