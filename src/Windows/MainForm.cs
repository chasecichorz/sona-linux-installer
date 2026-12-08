using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.Automation;

namespace Sona.Installer
{
    /// <summary>
    /// The window. Only standard Windows controls, each with a name a screen
    /// reader can say, an access key (Alt + the underlined letter), and a Tab
    /// order that follows the page from top to bottom. Every page starts with
    /// a read-only text box holding what the page says, which gets the focus,
    /// so NVDA and Narrator read it and it can be gone through line by line.
    /// Status changes are announced (a live region) and, when "Speak each
    /// step" is on, spoken by the program itself.
    /// </summary>
    public sealed class MainForm : Form
    {
        readonly Session session;
        readonly Speaker speaker = new Speaker();
        readonly Label heading = new Label();
        readonly FlowLayoutPanel page = new FlowLayoutPanel();
        readonly Label status = new Label();
        readonly CheckBox speak = new CheckBox();
        readonly Button back = new Button(), next = new Button(), quit = new Button();
        readonly TextBox messages = new TextBox();
        readonly ProgressBar bar = new ProgressBar();
        Action onNext, onBack;
        bool busy;
        CancellationTokenSource cancel;
        State readyState;

        // The choice and account pages' controls (kept between pages).
        RadioButton alongside, replace;
        TextBox size;
        TextBox fullName, userName, password, password2, hostName;
        CheckBox wifi;
        CheckBox understand;
        ComboBox usbDrives;

        public MainForm(Session session)
        {
            this.session = session;
            Text = "Sona Linux Installer";
            AccessibleName = "Sona Linux Installer";
            Font = new Font("Segoe UI", 11f);
            ClientSize = new Size(860, 640);
            MinimumSize = new Size(640, 480);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            heading.AutoSize = true;
            heading.Font = new Font(Font.FontFamily, 16f, FontStyle.Bold);
            heading.AccessibleRole = AccessibleRole.StaticText;
            heading.TabIndex = 0;
            layout.Controls.Add(heading, 0, 0);

            page.Dock = DockStyle.Fill;
            page.FlowDirection = FlowDirection.TopDown;
            page.WrapContents = false;
            page.AutoScroll = true;
            page.TabIndex = 1;
            layout.Controls.Add(page, 0, 1);

            status.AutoSize = true;
            status.MaximumSize = new Size(820, 0);
            // No AccessibleName: a screen reader reads a live region's name when it
            // changes, and the name of a label is its text.
            status.LiveSetting = AutomationLiveSetting.Assertive;
            status.TabIndex = 2;
            layout.Controls.Add(status, 0, 2);

            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, TabIndex = 3 };
            back.Text = "&Back"; back.AutoSize = true; back.Click += (s, e) => onBack?.Invoke();
            next.Text = "&Next"; next.AutoSize = true; next.Click += (s, e) => onNext?.Invoke();
            quit.Text = "&Quit"; quit.AutoSize = true; quit.Click += (s, e) => Close();
            speak.Text = "&Speak each step"; speak.AutoSize = true;
            speak.Checked = speaker.Enabled && speaker.Available;
            speak.Enabled = speaker.Available;
            speak.CheckedChanged += (s, e) => { speaker.Enabled = speak.Checked; if (!speak.Checked) speaker.Stop(); };
            buttons.Controls.AddRange(new Control[] { back, next, quit, speak });
            layout.Controls.Add(buttons, 0, 3);

            messages.Multiline = true;
            messages.ReadOnly = true;
            messages.ScrollBars = ScrollBars.Vertical;
            messages.Size = new Size(800, 260);
            messages.AccessibleName = "Messages";
            bar.Size = new Size(800, 24);
            bar.AccessibleName = "Progress";

            session.Log = line => Ui(() => { messages.AppendText(line + Environment.NewLine); Logging.Write(line); });
            session.Say = line => Ui(() => Announce(line));
            session.Progress = percent => Ui(() => bar.Value = Math.Max(0, Math.Min(100, percent)));

            FormClosing += (s, e) =>
            {
                if (busy && cancel == null)
                {
                    e.Cancel = true;
                    Announce("Please wait: the computer is being changed right now, and stopping half way could do harm.");
                }
                else cancel?.Cancel();
            };
            Shown += (s, e) => { Activate(); Start(); };
        }

        void Ui(Action a)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(a); else a();
        }

        /// <summary>Says something: to a screen reader (live region) and, if on, aloud.</summary>
        void Announce(string text)
        {
            status.Text = text;
            try { status.AccessibilityObject.RaiseLiveRegionChanged(); } catch (Exception) { }
            speaker.Say(text);
            Logging.Write("said: " + text);
        }

        // ----- building pages -----

        void NewPage(string title, string text, string nextText = "&Next", Action nextAction = null, Action backAction = null)
        {
            page.Controls.Clear();
            status.Text = "";
            heading.Text = title;
            Text = "Sona Linux Installer - " + title;
            var info = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Size = new Size(800, 200),
                Text = text.Replace("\n", Environment.NewLine), AccessibleName = title, TabStop = true, BackColor = SystemColors.Window,
            };
            page.Controls.Add(info);
            onNext = nextAction;
            onBack = backAction;
            next.Text = nextText;
            next.Visible = nextAction != null;
            back.Visible = backAction != null;
            AcceptButton = nextAction != null ? next : null;
            info.Select();
            info.SelectionStart = 0;
            info.SelectionLength = 0;
            speaker.Say(title + ". " + text.Replace("\n", " "));
        }

        Label AddLabel(string text)
        {
            var l = new Label { Text = text, AutoSize = true, MaximumSize = new Size(800, 0), Margin = new Padding(3, 10, 3, 0) };
            page.Controls.Add(l);
            return l;
        }

        Button AddButton(string text, Action action)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += (s, e) => action();
            page.Controls.Add(b);
            return b;
        }

        TextBox AddField(string label, string value, bool secret = false)
        {
            AddLabel(label);
            var t = new TextBox { Text = value, Width = 400, UseSystemPasswordChar = secret, AccessibleName = label.Replace("&", "") };
            page.Controls.Add(t);
            return t;
        }

        // ----- the pages -----

        void Start()
        {
            var state = State.Load();
            if (state != null && state.InstallerMade && !InstallerStillThere(state))
            {
                // Sona's installer did its work and removed its partition (or
                // someone else did): nothing is left to restart into or remove.
                Logging.Write("The installer's partition is gone; the state file is old and was removed.");
                State.Delete();
                state = null;
            }
            if (state != null || Leftover())
                ShowLeftover(state);
            else
                ShowWelcome();
        }

        static bool InstallerStillThere(State s)
        {
            try
            {
                return Tools.PowerShell($"@(Get-Partition -DiskNumber {s.DiskNumber} -ErrorAction SilentlyContinue | Where-Object {{ [int64]$_.Offset -eq {s.InstallerOffset} -and [int64]$_.Size -eq {s.InstallerSize} }}).Count", 60).Trim() != "0";
            }
            catch (Exception) { return true; }
        }

        bool Leftover()
        {
            try
            {
                var p = Tools.PowerShell("@(Get-Partition | Where-Object { $_.GptType -eq '" + DiskPlan.XbootldrType + "' -and $_.Size -ge " + DiskPlan.LeftoverMinBytes + " }).Count", 60).Trim();
                return p != "0";
            }
            catch (Exception) { return false; }
        }

        void ShowWelcome()
        {
            NewPage("Welcome",
                "The Sona Linux Installer puts Sona, the Linux made for blind people, on this computer, with no USB stick. " +
                "Sona can go next to Windows, so that you choose between them each time the computer starts, or it can replace Windows.\n\n" +
                "First this program checks the computer. Then you choose, and it downloads Sona's installer. " +
                "Nothing on this computer is changed until you have heard a summary of everything that will happen, and said yes.\n\n" +
                "Press Next (Alt+N) to check this computer. Quit is Alt+Q. The Speak each step check box (Alt+S) switches this program's own voice on or off.",
                "&Next: check this computer", ShowChecks);
        }

        void ShowLeftover(State state)
        {
            NewPage("Sona's installer is already here",
                "Sona's installer partition, from an earlier run of this program, is still on this computer. " +
                "Either restart into it and install Sona, or remove it and give its space back to Windows.\n\n" +
                "If Sona's installer stopped because something went wrong, Windows was left as it was, and you can try again or remove it.",
                null, null);
            if (state != null && state.Ready && state.BootEntry >= 0)
                AddButton("&Restart into Sona's installer", () =>
                {
                    if (Confirm("Restart now, into Sona's installer?"))
                        Work("Restarting", () => new Engine { Log = session.Log }.RestartIntoInstaller(state), () => Announce("Restarting."));
                });
            AddButton("Re&move it, and give the space back to Windows", () =>
            {
                if (!Confirm("Remove Sona's installer partition, its startup entry and its boot loader, and give the space back to drive C?")) return;
                Work("Removing", () =>
                {
                    session.Look();
                    var s = state ?? new State();
                    if (state == null && session.Pc.Leftover != null)
                    {
                        s.DiskNumber = session.Pc.DiskNumber; s.DiskGuid = session.Pc.DiskGuid;
                        s.InstallerMade = true; s.InstallerOffset = session.Pc.Leftover.Offset; s.EspLoader = true;
                        s.CNumber = session.Pc.C.Number; s.CShrunk = true; s.COriginalSize = long.MaxValue;
                    }
                    var problems = new Engine { Log = session.Log }.PutBack(s, session.Pc);
                    if (problems.Count > 0) throw new InvalidOperationException(string.Join(" ", problems));
                }, () => NewPage("Removed", "Sona's installer has been removed, and the space given back to Windows.", null, null));
            });
        }

        void ShowChecks()
        {
            NewPage("Checking this computer", "Checking this computer. This takes up to a minute.", null, null, ShowWelcome);
            Work("Checking", session.Look, ShowCheckResults);
        }

        void ShowCheckResults()
        {
            var lines = session.Checks.Select(c => c.ToString()).ToList();
            bool blocked = session.Blocked;
            string intro = blocked
                ? "Something has to be put right before Sona can be installed. The problems come first in this list.\n\n"
                : "This computer is ready for Sona.\n\n";
            var ordered = session.Checks.OrderBy(c => c.State == CheckState.Blocker ? 0 : c.State == CheckState.Warning ? 1 : 2).Select(c => c.ToString());
            NewPage("What was found", intro + string.Join("\n\n", ordered), "&Next: choose", blocked ? (Action)null : ShowChoice, ShowWelcome);
            AddButton("&Check again", ShowChecks);
            var pc = session.Pc;
            if (pc.BitLocker == BitLockerState.On)
            {
                AddButton("Save BitLocker recovery &key to a file", SaveRecoveryKey);
                if (pc.SecureBoot)
                    AddButton("&Pause BitLocker for three restarts", () => Work("Pausing BitLocker", () =>
                        CheckRun("manage-bde.exe", $"-protectors -disable {Environment.GetEnvironmentVariable("SystemDrive")} -RebootCount 3"),
                        () => Announce("BitLocker is paused for the next three restarts. You can switch Secure Boot off now.")));
                AddButton("Turn &off BitLocker (decrypt drive C)", () =>
                {
                    if (!Confirm("Turn off BitLocker? Windows decrypts drive C in the background; this can take an hour or more. Check again when it has finished.")) return;
                    Work("Turning off BitLocker", () => CheckRun("manage-bde.exe", $"-off {Environment.GetEnvironmentVariable("SystemDrive")}"),
                        () => Announce("Windows is decrypting drive C now. Press Check again later to see how far it is."));
                });
            }
            if (pc.SecureBoot)
                AddButton("Restart into the &firmware settings", () =>
                {
                    if (Confirm("Restart now, straight into this computer's firmware settings? Their screens do not talk, so a sighted helper is needed there to switch Secure Boot off."))
                        CheckRun("shutdown.exe", "/r /fw /t 5");
                });
            Announce(blocked ? "Something must be put right first." : "This computer is ready. Press Next to choose.");
        }

        void SaveRecoveryKey()
        {
            Work("Saving the recovery key", () =>
            {
                var r = Tools.Run(Path.Combine(Tools.System32, "manage-bde.exe"), $"-protectors -get {Environment.GetEnvironmentVariable("SystemDrive")} -Type RecoveryPassword");
                string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "BitLocker recovery key.txt");
                File.WriteAllText(file, "BitLocker recovery key for drive C of " + Environment.MachineName + ", saved by the Sona Linux Installer.\r\n" +
                    "Keep it somewhere other than this computer (print it, or copy it to a USB drive or your phone).\r\n\r\n" + r.Output);
                session.Log("Saved to " + file);
            }, () => Announce("The recovery key is saved in the file BitLocker recovery key, on your Desktop. Copy it somewhere other than this computer."));
        }

        void ShowChoice()
        {
            bool canAlongside = session.CanGoAlongside;
            NewPage("Next to Windows, or instead of it?",
                (canAlongside
                    ? "Next to Windows: Windows and your files stay. Each time the computer starts, a boot menu beeps and starts Sona after a few seconds; Windows is in that menu too. " +
                      $"Choose how much space Sona gets: at least {DiskPlan.MinSonaGB} GB, at most {session.MaxSonaGB} GB.\n\n"
                    : $"Sona can't go next to Windows here: there is not enough free space on drive C (Sona needs {DiskPlan.MinSonaGB} GB).\n\n") +
                "Replace Windows: everything on Windows' disk is erased, Windows, programs and files, and Sona gets the whole disk. " +
                "You can copy your Documents, Desktop, Music, Pictures, Videos and Downloads folders to a USB drive first.",
                "&Next: your account", ChoiceDone, ShowCheckResults);
            alongside = new RadioButton { Text = "Next to &Windows", AutoSize = true, Enabled = canAlongside, Checked = canAlongside && session.Choices.Mode == InstallMode.Alongside };
            replace = new RadioButton { Text = "&Replace Windows (erase the disk)", AutoSize = true, Checked = !alongside.Checked };
            page.Controls.Add(alongside);
            page.Controls.Add(replace);
            var sizeLabel = AddLabel($"S&pace for Sona, in GB ({DiskPlan.MinSonaGB} to {Math.Max(DiskPlan.MinSonaGB, session.MaxSonaGB)}):");
            // A plain text box, not a spin box: every screen reader reads and edits it the same way.
            size = new TextBox
            {
                Text = Math.Max(DiskPlan.MinSonaGB, Math.Min(session.Choices.SonaGB, Math.Max(DiskPlan.MinSonaGB, session.MaxSonaGB))).ToString(),
                Width = 120, AccessibleName = $"Space for Sona, in gigabytes, {DiskPlan.MinSonaGB} to {Math.Max(DiskPlan.MinSonaGB, session.MaxSonaGB)}",
                Enabled = alongside.Checked,
            };
            page.Controls.Add(size);
            var usbLabel = AddLabel("USB &drive for a copy of your files:");
            usbDrives = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 500, AccessibleName = "USB drive for a copy of your files" };
            page.Controls.Add(usbDrives);
            var refresh = AddButton("&Look for USB drives again", FillUsbDrives);
            var copy = AddButton("&Copy my files to the USB drive", CopyFiles);
            void Update()
            {
                size.Enabled = alongside.Checked;
                usbDrives.Enabled = refresh.Enabled = copy.Enabled = replace.Checked;
            }
            alongside.CheckedChanged += (s, e) => Update();
            replace.CheckedChanged += (s, e) => Update();
            Update();
            FillUsbDrives();
        }

        void FillUsbDrives()
        {
            usbDrives.Items.Clear();
            foreach (var d in Backup.UsbDrives()) usbDrives.Items.Add(d);
            if (usbDrives.Items.Count > 0) usbDrives.SelectedIndex = 0;
            else usbDrives.Items.Add("No USB drive found. Plug one in, then press Look for USB drives again.");
        }

        void CopyFiles()
        {
            if (!(usbDrives.SelectedItem is Backup.Drive drive)) { Announce("Plug in a USB drive first, then press Look for USB drives again."); return; }
            long need = Backup.Size();
            if (need > drive.Free)
            {
                Announce($"Your folders hold {need / DiskPlan.GB} GB, but the USB drive has only {drive.Free / DiskPlan.GB} GB free.");
                return;
            }
            Work("Copying your files", () => Backup.Copy(drive, session.Log, session.Say), () => Announce("Your files are copied to the USB drive."));
        }

        void ChoiceDone()
        {
            session.Choices.Mode = alongside.Checked ? InstallMode.Alongside : InstallMode.Replace;
            if (alongside.Checked)
            {
                if (!int.TryParse(size.Text.Trim(), out int gb) || gb < DiskPlan.MinSonaGB || gb > session.MaxSonaGB)
                {
                    Announce($"Type a number of gigabytes from {DiskPlan.MinSonaGB} to {session.MaxSonaGB}.");
                    size.Select();
                    return;
                }
                session.Choices.SonaGB = gb;
            }
            if (session.Choices.Mode == InstallMode.Alongside)
            {
                var plan = DiskPlan.Make(InstallMode.Alongside, session.Pc.C, session.Pc.CSizeMin, session.Pc.Partitions, session.Pc.DiskSize, (long)session.Choices.SonaGB * DiskPlan.GB);
                if (plan.Problem != null) { Announce(plan.Problem); size.Select(); return; }
            }
            ShowAccount();
        }

        void ShowAccount()
        {
            var c = session.Choices;
            if (string.IsNullOrEmpty(c.UserName)) c.UserName = WindowsMaps.UserName(Environment.UserName);
            if (string.IsNullOrEmpty(c.HostName)) c.HostName = WindowsMaps.HostName(Environment.MachineName);
            NewPage("Your Sona account",
                "Sona's installer asks nothing it is told here. The user name is in lower case, without spaces. " +
                "The password is only ever written down in a scrambled form (a hash), never as you type it. You will need it for Sona's administrator tasks.",
                "&Next", AccountDone, ShowChoice);
            fullName = AddField("&Full name (optional):", c.FullName);
            userName = AddField("&User name:", c.UserName);
            password = AddField("&Password:", "", true);
            password2 = AddField("Password &again:", "", true);
            hostName = AddField("&Computer name:", c.HostName);
            wifi = null;
            if (!string.IsNullOrEmpty(session.Pc.WifiSsid))
            {
                wifi = new CheckBox
                {
                    Text = $"Carry the W&i-Fi network {session.Pc.WifiSsid} and its password over to Sona's installer, so it can connect by itself",
                    AutoSize = true, MaximumSize = new Size(800, 0), Checked = true,
                };
                page.Controls.Add(wifi);
                AddLabel("The password is read from Windows, and kept on the installer's partition only until Sona is installed; the partition is then removed.");
            }
        }

        void AccountDone()
        {
            var c = session.Choices;
            c.FullName = fullName.Text.Trim();
            c.UserName = userName.Text.Trim().ToLowerInvariant();
            c.HostName = hostName.Text.Trim().ToLowerInvariant();
            if (!WindowsMaps.ValidUserName(c.UserName)) { Announce("The user name must start with a letter, and have only lower case letters, digits, dashes and underscores."); userName.Select(); return; }
            if (password.Text.Length == 0) { Announce("Please type a password."); password.Select(); return; }
            if (password.Text != password2.Text) { Announce("The two passwords are not the same. Please type them again."); password.Text = password2.Text = ""; password.Select(); return; }
            if (!WindowsMaps.ValidHostName(c.HostName)) { Announce("The computer name may have only lower case letters, digits and dashes."); hostName.Select(); return; }
            c.Password = password.Text;
            c.CarryWifi = false;
            if (wifi != null && wifi.Checked)
            {
                string key = Wifi.Password(session.Pc.WifiSsid, out string why);
                if (key == null) Announce(why + " Sona installs without it; connect to your network in Sona afterwards.");
                else { c.CarryWifi = true; c.WifiSsid = session.Pc.WifiSsid; c.WifiPassword = key; }
            }
            ShowDownload();
        }

        void ShowDownload()
        {
            NewPage("Downloading Sona's install disc",
                "Sona's install disc (about 7.5 GB) is being downloaded from SourceForge, or if that fails from paralleledition.xyz. " +
                "Its fingerprint (SHA-256) comes from SourceForge and is checked, so a damaged or changed download is never used. " +
                "If the download stops, it carries on where it left off. On a slow connection this takes a long time.",
                null, null, ShowAccount);
            page.Controls.Add(bar);
            page.Controls.Add(messages);
            cancel = new CancellationTokenSource();
            var stop = AddButton("S&top downloading", () => cancel?.Cancel());
            var token = cancel.Token;
            Work("Downloading", () => session.Download(token).GetAwaiter().GetResult(), () => { cancel = null; ShowSummary(); },
                failed: () => cancel = null, allowClose: true);
        }

        void ShowSummary()
        {
            var lines = session.Summary();
            bool erase = session.Choices.Mode == InstallMode.Replace;
            NewPage("Summary: what will happen", string.Join("\n\n", lines) + "\n\nPress Install (Alt+I) to begin. Nothing has been changed yet.",
                "&Install", Install, ShowAccount);
            understand = null;
            if (erase)
            {
                understand = new CheckBox { Text = $"I understand that everything on {session.Pc.DiskDescription} will be &erased", AutoSize = true, MaximumSize = new Size(800, 0) };
                page.Controls.Add(understand);
            }
        }

        void Install()
        {
            bool erase = session.Choices.Mode == InstallMode.Replace;
            if (erase)
            {
                if (understand == null || !understand.Checked) { Announce("Tick the check box that says you understand the disk will be erased (Alt+E) first."); understand?.Select(); return; }
                if (!Confirm($"Last question: erase {session.Pc.DiskDescription}, with Windows and every file on it, and install Sona there? This can't be undone once Sona's installer has started.", true)) return;
            }
            else if (!Confirm("Make these changes now, and get ready to restart into Sona's installer?")) return;

            NewPage("Getting ready", "The computer is being changed now. Please wait; this takes a few minutes. The program says each step.", null, null);
            page.Controls.Add(bar);
            page.Controls.Add(messages);
            messages.Select();
            var answers = session.MakeAnswers();
            Work("Installing", () =>
            {
                readyState = new Engine { Log = session.Log, Say = session.Say, Progress = session.Progress }
                    .Install(session.Pc, session.Choices, answers, CancellationToken.None);
            }, ShowReady, failed: () =>
            {
                NewPage("Nothing was changed", "Something went wrong, and everything was put back as it was. The messages below say what happened. " +
                    "A log is in " + State.LogPath + ".", null, null, ShowSummary);
                page.Controls.Add(messages);
            });
        }

        void ShowReady()
        {
            NewPage("Ready to restart",
                "Everything is ready. When the computer restarts, Sona's installer starts by itself and talks. " +
                "It says what it will do, and gives you 30 seconds to press Escape and stop before it changes anything.\n\n" +
                "Press Restart now (Alt+R). If you restart later instead, the next restart starts Windows as usual; run this program again to restart into the installer.",
                "&Restart now", () => Work("Restarting", () => new Engine { Log = session.Log }.RestartIntoInstaller(readyState), () => Announce("Restarting into Sona's installer.")));
            AddButton("Restart &later", Close);
        }

        // ----- helpers -----

        bool Confirm(string question, bool defaultNo = false)
        {
            speaker.Say(question);
            var r = MessageBox.Show(this, question, "Sona Linux Installer", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                defaultNo ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1);
            return r == DialogResult.Yes;
        }

        void CheckRun(string exe, string args)
        {
            var r = Tools.Run(Path.Combine(Tools.System32, exe), args);
            if (r.ExitCode != 0) throw new InvalidOperationException((r.Error + r.Output).Trim());
        }

        /// <summary>Does work in the background with the buttons off, then calls done (or says what failed).</summary>
        void Work(string what, Action work, Action done, Action failed = null, bool allowClose = false)
        {
            busy = true;
            if (!allowClose) cancel = null;
            foreach (Control c in new Control[] { back, next }) c.Enabled = false;
            foreach (Control c in page.Controls) if (c is Button && !c.Text.Contains("S&top")) c.Enabled = false;
            UseWaitCursor = true;
            Task.Run(() =>
            {
                try
                {
                    work();
                    Ui(() => { Finish(); done(); });
                }
                catch (Exception e)
                {
                    var inner = e is AggregateException a && a.InnerException != null ? a.InnerException : e;
                    string message = inner is OperationCanceledException ? "Stopped." : inner.Message;
                    Logging.Write(what + " failed: " + inner);
                    Ui(() =>
                    {
                        Finish();
                        failed?.Invoke();
                        messages.AppendText(message + Environment.NewLine);
                        Announce(message);
                    });
                }
            });

            void Finish()
            {
                busy = false;
                UseWaitCursor = false;
                foreach (Control c in new Control[] { back, next }) c.Enabled = true;
                foreach (Control c in page.Controls) c.Enabled = true;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) speaker.Dispose();
            base.Dispose(disposing);
        }
    }
}
