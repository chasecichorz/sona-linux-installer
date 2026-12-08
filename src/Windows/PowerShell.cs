using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Sona.Installer
{
    /// <summary>
    /// Runs Windows' own tools: Windows PowerShell 5.1 for the Storage
    /// cmdlets (the supported way to shrink and make partitions), and
    /// programs such as powercfg, diskpart and manage-bde.
    /// </summary>
    public static class Tools
    {
        public static Action<string> Log = _ => { };

        public static string System32 => Environment.SystemDirectory;
        public static string PowerShellExe => Path.Combine(System32, @"WindowsPowerShell\v1.0\powershell.exe");

        public sealed class Result
        {
            public int ExitCode;
            public string Output = "";
            public string Error = "";
        }

        public static Result Run(string exe, string arguments, string input = null, int timeoutSeconds = 600)
        {
            var info = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = input != null,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            Log($"$ {Path.GetFileName(exe)} {(arguments.StartsWith("-NoProfile") ? "(script)" : arguments)}");
            using (var p = Process.Start(info))
            {
                var output = new StringBuilder();
                var error = new StringBuilder();
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (error) error.AppendLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (input != null)
                {
                    p.StandardInput.Write(input);
                    p.StandardInput.Close();
                }
                if (!p.WaitForExit(timeoutSeconds * 1000))
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    throw new TimeoutException($"{Path.GetFileName(exe)} took longer than {timeoutSeconds} seconds and was stopped.");
                }
                p.WaitForExit();
                var r = new Result { ExitCode = p.ExitCode, Output = output.ToString(), Error = error.ToString() };
                if (r.ExitCode != 0) Log($"  exit {r.ExitCode}: {Short(r.Error + r.Output)}");
                return r;
            }
        }

        static string Short(string text)
        {
            text = (text ?? "").Trim();
            return text.Length > 600 ? text.Substring(0, 600) + "..." : text;
        }

        /// <summary>
        /// Runs a PowerShell script and returns what it printed. A script that
        /// fails throws, with PowerShell's own message.
        /// </summary>
        public static string PowerShell(string script, int timeoutSeconds = 600)
        {
            string full = "$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n" +
                          "[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" + script;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
            var r = Run(PowerShellExe, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
                null, timeoutSeconds);
            if (r.ExitCode != 0)
                throw new InvalidOperationException(Clean(r.Error) is string e && e.Length > 0 ? e : Clean(r.Output));
            return r.Output;
        }

        public static object PowerShellJson(string script, int timeoutSeconds = 600)
        {
            string text = PowerShell(script, timeoutSeconds).Trim();
            return text.Length == 0 ? null : Json.Parse(text);
        }

        /// <summary>PowerShell's error text without its CLIXML wrapping and position lines.</summary>
        static string Clean(string text)
        {
            text = text ?? "";
            if (text.Contains("#< CLIXML"))
            {
                var sb = new StringBuilder();
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "<S S=\"Error\">(.*?)</S>"))
                    sb.Append(m.Groups[1].Value.Replace("_x000D__x000A_", " "));
                text = sb.ToString();
            }
            var lines = new StringBuilder();
            foreach (string line in text.Split('\n'))
            {
                string l = line.Trim();
                if (l.StartsWith("At line:") || l.StartsWith("+ ") || l.StartsWith("+") || l.Length == 0) continue;
                lines.Append(l).Append(' ');
            }
            return Short(lines.ToString());
        }

        /// <summary>A string made safe for a single-quoted PowerShell string.</summary>
        public static string Quote(string s) => "'" + (s ?? "").Replace("'", "''") + "'";

        public static Result Diskpart(string script) =>
            Run(Path.Combine(System32, "diskpart.exe"), "", script, 300);
    }
}
