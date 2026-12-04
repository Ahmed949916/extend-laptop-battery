using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace PowerDial
{
    /// <summary>
    /// Starts PowerDial as administrator without a UAC prompt, once the user has agreed
    /// to it once.
    ///
    /// HP's charge control only answers an elevated caller, so a charge limit that is
    /// switched on is only held while PowerDial runs as administrator. Asking for that at
    /// every launch was the old behaviour and put a UAC prompt in front of every sign-in;
    /// not asking left the limit silently unheld. The middle way is the standard one: while
    /// elevated, with the limit on, register a scheduled task that runs PowerDial with
    /// highest privileges for this user and nothing else - no trigger, it only starts when
    /// asked. An unelevated launch then hands over to that task instead of prompting again.
    ///
    /// The task never points at the copy the user launched. That file sits somewhere the
    /// user (and anything running as the user) can overwrite, so a task that ran it would
    /// be a standing way for any unelevated program to get administrator rights. The
    /// payload is copied to Program Files, which only an administrator can write, and the
    /// task runs that copy. When the user's copy changes - an update - the two no longer
    /// match and the launch falls back to an ordinary UAC prompt, which refreshes the copy.
    ///
    /// The task exists only while the charge limit needs holding: the elevated copy
    /// removes it once the limit is off and charging has been handed back.
    /// </summary>
    internal static class ElevatedLaunch
    {
        /// <summary>Passed by the task, so the copy it starts never hands over again: if it
        /// somehow is not elevated, handing over would start itself in a loop.</summary>
        internal const string FromTaskFlag = "--from-task";

        static string Schtasks => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");

        static string InstallDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerDial");

        static string UserSid
        {
            get { using (WindowsIdentity id = WindowsIdentity.GetCurrent()) return id.User.Value; }
        }

        // One task per Windows user: the task runs as the user who registered it.
        static string TaskName => "PowerDial elevated start " + UserSid;

        /// <summary>The files the app is made of, by name within its folder. The portable
        /// build is the exe alone, and it may sit on a Desktop full of other things, so
        /// nothing else is taken. The framework-dependent build is recognised by
        /// PowerDial.dll and brings its two json files and its dependency dlls.</summary>
        static string[] Payload(string dir)
        {
            var files = new System.Collections.Generic.List<string>();
            if (!File.Exists(Path.Combine(dir, "PowerDial.exe"))) return files.ToArray();
            files.Add("PowerDial.exe");
            if (File.Exists(Path.Combine(dir, "PowerDial.dll")))
            {
                foreach (string name in new[] { "PowerDial.deps.json", "PowerDial.runtimeconfig.json" })
                    if (File.Exists(Path.Combine(dir, name))) files.Add(name);
                foreach (string dll in Directory.GetFiles(dir, "*.dll"))
                    files.Add(Path.GetFileName(dll));
            }
            return files.ToArray();
        }

        static string AppDir => Path.GetDirectoryName(Environment.ProcessPath);

        static bool RunningFromInstall =>
            string.Equals(Path.GetFullPath(AppDir).TrimEnd('\\'), Path.GetFullPath(InstallDir).TrimEnd('\\'),
                          StringComparison.OrdinalIgnoreCase);

        /// <summary>True when the task exists and runs exactly the files this copy is made
        /// of. Read-only and safe unelevated.</summary>
        internal static bool IsCurrent()
        {
            try
            {
                if (RunSchtasks("/query /tn \"" + TaskName + "\"") != 0) return false;
                if (RunningFromInstall) return true;
                string[] payload = Payload(AppDir);
                if (payload.Length == 0) return false;
                foreach (string name in payload)
                    if (!SameFile(Path.Combine(AppDir, name), Path.Combine(InstallDir, name))) return false;
                return true;
            }
            catch { return false; }
        }

        /// <summary>Start the elevated copy through the task. False if the task could not be
        /// run, in which case the caller falls back to a UAC prompt.</summary>
        internal static bool TryStart()
        {
            try { return RunSchtasks("/run /tn \"" + TaskName + "\"") == 0; }
            catch { return false; }
        }

        /// <summary>
        /// Copy the payload to Program Files and register the task. Must run elevated.
        /// Returns null on success, or the reason it did not happen.
        /// </summary>
        internal static string Register()
        {
            try
            {
                if (!RunningFromInstall)
                {
                    string[] payload = Payload(AppDir);
                    if (payload.Length == 0) return "could not find the app's files to copy";
                    Directory.CreateDirectory(InstallDir);
                    foreach (string name in payload)
                    {
                        string target = Path.Combine(InstallDir, name);
                        if (!SameFile(Path.Combine(AppDir, name), target))
                            File.Copy(Path.Combine(AppDir, name), target, true);
                    }
                    // A copy left over from an older layout must not be mixed with this one.
                    foreach (string old in Directory.GetFiles(InstallDir))
                        if (Array.IndexOf(payload, Path.GetFileName(old)) < 0) TryDelete(old);
                }

                string xml = TaskXml(Path.Combine(InstallDir, "PowerDial.exe"));
                string file = Path.Combine(Path.GetTempPath(), "PowerDial-task-" + Guid.NewGuid().ToString("N") + ".xml");
                try
                {
                    File.WriteAllText(file, xml, Encoding.Unicode);
                    int code = RunSchtasks("/create /f /tn \"" + TaskName + "\" /xml \"" + file + "\"");
                    return code == 0 ? null : "Task Scheduler refused the task (exit code " + code + ")";
                }
                finally { TryDelete(file); }
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>Remove the task and, where nothing is running from it, the protected
        /// copy. Must run elevated. Returns null on success, or the reason.</summary>
        internal static string Remove()
        {
            try
            {
                int code = RunSchtasks("/delete /f /tn \"" + TaskName + "\"");
                // Running from that copy, its files are in use; the next registration
                // overwrites them, and without the task nothing starts them elevated.
                if (!RunningFromInstall && Directory.Exists(InstallDir))
                    try { Directory.Delete(InstallDir, true); } catch { }
                return code == 0 ? null : "Task Scheduler did not remove the task (exit code " + code + ")";
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>True when the task is registered at all, current or not.</summary>
        internal static bool Exists()
        {
            try { return RunSchtasks("/query /tn \"" + TaskName + "\"") == 0; }
            catch { return false; }
        }

        static string TaskXml(string exe)
        {
            // No trigger: it starts only when PowerDial asks for it. Highest privileges for
            // this one user, in their interactive session, so the window and the tray icon
            // appear on their desktop. The defaults that would hurt a tray app are turned
            // off: a 72-hour run limit, refusing to start on battery, stopping when the
            // laptop unplugs, and a below-normal priority.
            return
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>Starts PowerDial as administrator so an enabled charge limit is held without a UAC prompt. PowerDial removes this task when the charge limit is turned off.</Description></RegistrationInfo>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + Escape(UserSid) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
"    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>4</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>\"" + Escape(exe) + "\"</Command><Arguments>--wait " + FromTaskFlag + "</Arguments></Exec></Actions>\r\n" +
"</Task>\r\n";
        }

        static string Escape(string s) => System.Security.SecurityElement.Escape(s);

        static bool SameFile(string a, string b)
        {
            if (!File.Exists(a) || !File.Exists(b)) return false;
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            return Hash(a).AsSpan().SequenceEqual(Hash(b));
        }

        static byte[] Hash(string path)
        {
            using (FileStream s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return SHA256.HashData(s);
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        static int RunSchtasks(string arguments)
        {
            using (Process p = Process.Start(new ProcessStartInfo(Schtasks, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
        }
    }
}
