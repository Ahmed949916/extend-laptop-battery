using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PowerDial
{
    static class Program
    {
        /// <summary>
        /// Passed by a copy that is replacing this one - Run as admin, or the reset.
        /// Without it the new process races the old one for the single-instance mutex,
        /// loses, and exits silently, which looks exactly like the app failing to
        /// restart. With it, it waits for the old one to let go.
        /// </summary>
        const string WaitFlag = "--wait";

        internal static void StartElevated()
        {
            // Agreed to once already, while turning the charge limit on: start through the
            // task, no prompt. Otherwise, or if the task will not run, ask Windows.
            if (ElevatedLaunch.IsCurrent() && ElevatedLaunch.TryStart()) return;
            using Process process = Process.Start(new ProcessStartInfo(Application.ExecutablePath)
            {
                Arguments = WaitFlag,
                UseShellExecute = true,
                Verb = "runas"
            });
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool waitForTheOldCopy = false, fromTask = false;
            if (args != null)
                foreach (string a in args)
                {
                    if (string.Equals(a, WaitFlag, StringComparison.OrdinalIgnoreCase))
                        waitForTheOldCopy = true;
                    if (string.Equals(a, ElevatedLaunch.FromTaskFlag, StringComparison.OrdinalIgnoreCase))
                        fromTask = true;
                }

            // A tray app that dies silently is a tray app you cannot debug. Anything
            // unhandled gets written next to the settings snapshot and shown once.
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Report(e.ExceptionObject as Exception, "domain");
            Application.ThreadException += (s, e) => Report(e.Exception, "ui");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            // single instance, so the tray does not fill up with duplicates
            bool created;
            using (Mutex mtx = new Mutex(true, "PowerDial.SingleInstance", out created))
            {
                if (!created && waitForTheOldCopy)
                {
                    // Fifteen seconds is far longer than an orderly exit takes, and the
                    // alternative to waiting is a restart that silently does nothing.
                    try { created = mtx.WaitOne(TimeSpan.FromSeconds(15)); }
                    catch (AbandonedMutexException) { created = true; }   // it died holding it
                    catch (Exception) { }
                }

                if (!created)
                {
                    // Hand the running copy the job of showing itself, rather than telling
                    // the user to go hunting. Closing the window only hides it, so the
                    // shortcut is how most people expect to get back - and if the tray icon
                    // has been tucked into the overflow, being told to look there is a dead
                    // end. Launching again now simply raises the window that already exists.
                    try
                    {
                        using (EventWaitHandle wake = EventWaitHandle.OpenExisting(MainForm.WakeEvent))
                            wake.Set();
                    }
                    catch (WaitHandleCannotBeOpenedException)
                    {
                        // running, but too early to listen yet, or a copy from before this
                        // existed - fall back to saying where it is
                        MessageBox.Show("PowerDial is already running. Look for it in the notification area.",
                                        "PowerDial", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception) { }
                    return;
                }

                // A charge limit that is on is only held by an elevated copy. If the user
                // already agreed to that once, the task registered then starts one without a
                // prompt, and this copy steps aside. Never from the task's own copy: if that
                // is somehow not elevated, handing over again would loop.
                if (!fromTask && HandOverToElevated())
                {
                    mtx.ReleaseMutex();
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                try
                {
                    // No elevation at launch, even with a charge limit switched on. It used to
                    // relaunch elevated here, which put a UAC prompt in front of every start
                    // and every sign-in. Elevation is asked for when someone changes the
                    // limit, and until then Overview says plainly that it is not being held.
                    StartupScreen.Run();
                }
                catch (Exception ex)
                {
                    Report(ex, "startup");
                }
            }
        }

        static bool HandOverToElevated()
        {
            try
            {
                return !PowerCfg.IsElevated() && OmenChargeControl.NeedsControl(Config.Current) &&
                       OmenChargeControl.IsSupported() && ElevatedLaunch.IsCurrent() && ElevatedLaunch.TryStart();
            }
            catch { return false; }
        }

        static void Report(Exception ex, string where)
        {
            if (ex == null) return;
            string path = "";
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerDial");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, "crash.log");
                File.AppendAllText(path,
                    "---- " + DateTime.Now.ToString("u") + "  (" + where + ")" + Environment.NewLine +
                    ex.ToString() + Environment.NewLine + Environment.NewLine);
            }
            catch { }

            try
            {
                MessageBox.Show(
                    ex.GetType().Name + ": " + ex.Message +
                    (path.Length > 0 ? Environment.NewLine + Environment.NewLine + "Written to " + path : ""),
                    "PowerDial stopped", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }
    }
}
