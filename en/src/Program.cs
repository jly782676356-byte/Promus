using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Promus
{
    internal static class Program
    {
        static MainForm form;
        static string[] startArgs = new string[0];

        static bool Has(string[] a, string k) { return Array.IndexOf(a, k) >= 0; }

        // Single-instance lock and the "bring the window up" event: their names include the data folder, so the installed, portable and demo-mode copies don't interfere
        static string HomeKey() { return (AppPaths.Home.ToLowerInvariant().GetHashCode() & 0x7fffffff).ToString("x"); }
        public static string SingleName() { return "Local\\Promus_Single_" + HomeKey(); }
        public static string ShowName() { return "Local\\Promus_Show_" + HomeKey(); }

        static string ArgVal(string[] a, string prefix)
        {
            foreach (string s in a) if (s.StartsWith(prefix, StringComparison.Ordinal)) return s.Substring(prefix.Length);
            return null;
        }

        // Restart itself (optionally elevated). Returns true if it started; false if the user clicked "No" in UAC
        public static bool Relaunch(bool elevated)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath);
                psi.Arguments = "--wait-pid=" + Sys.SelfPid + (Has(startArgs, "--tray") ? " --tray" : "");
                psi.UseShellExecute = true;
                if (elevated) psi.Verb = "runas";
                Process.Start(psi);
                return true;
            }
            catch (Win32Exception) { return false; }
            catch (Exception ex) { Log.Err("Restart failed: " + ex.Message); return false; }
        }

        [STAThread]
        static int Main(string[] args)
        {
            startArgs = args;
            // Demo mode (--demo): all data in the UI is fake, no real cleaning / process operations are done, the config lives in a temp folder, and administrator rights are not requested.
            // The environment variable must be set before Config / Log are first used (that is when the data folder is decided)
            foreach (string a0 in args)
            {
                if (a0 == "--demo" || a0.StartsWith("--demo-hw=", StringComparison.Ordinal))
                {
                    Environment.SetEnvironmentVariable("PROMUS_DEMO", "1");
                    if (a0.Length > 10) Environment.SetEnvironmentVariable("PROMUS_DEMO_HW", a0.Substring(10));
                }
            }
            if (Has(args, "--selftest") || ArgVal(args, "--shots=") != null || ArgVal(args, "--perf=") != null || ArgVal(args, "--guitest=") != null) Log.Quiet = true;
            Sys.Init();
            Config.Load();
            if (Has(args, "--selftest")) return SelfTest.Run(args);

            string wait = ArgVal(args, "--wait-pid=");
            int wp;
            if (wait != null && int.TryParse(wait, out wp))
            {
                try { using (Process p = Process.GetProcessById(wp)) p.WaitForExit(10000); } catch { }
            }

            if (!Sys.IsAdmin && Config.Cur.AutoElevate && !Has(args, "--no-elevate") && !AppPaths.Demo)
            {
                if (Relaunch(true)) return 0;   // The elevated instance has started; the current restricted instance exits
                // The user declined UAC: keep running in restricted mode
            }

            // Single instance: only one per data folder
            bool created = false;
            Mutex mutex = null;
            try { mutex = new Mutex(true, SingleName(), out created); }
            catch (UnauthorizedAccessException) { created = false; }   // Held by another instance with higher privileges
            if (!created)
            {
                try
                {
                    EventWaitHandle ev;
                    if (EventWaitHandle.TryOpenExisting(ShowName(), out ev)) { ev.Set(); ev.Close(); }
                }
                catch { }
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Ui.Init();
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Err("UI exception: " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Err("Unhandled exception: " + e.ExceptionObject); };

            string shots = ArgVal(args, "--shots=");
            string perf = ArgVal(args, "--perf=");
            string guitest = ArgVal(args, "--guitest=");
            if (shots != null || perf != null || guitest != null) Config.NoSave = true;   // The screenshot / performance self-tests switch themes and toggle the mini window; that must not be written to the user's config
            form = new MainForm(Has(args, "--tray") && shots == null);

            EventWaitHandle showEv = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName());
            Thread st = new Thread(delegate()
            {
                while (true)
                {
                    showEv.WaitOne();
                    try { if (form.IsHandleCreated) form.BeginInvoke(new Action(form.ShowFromTray)); } catch { }
                }
            });
            st.IsBackground = true; st.Name = "Promus.ShowListener"; st.Start();

            if (shots != null) form.Shown += delegate { form.RunShots(shots); };
            if (perf != null) form.Shown += delegate { form.RunPerf(perf); };
            if (guitest != null) form.Shown += delegate { form.RunGuiTest(guitest); };
            string fc = ArgVal(args, "--focus=");
            if (fc != null) MainForm.ForceFocus = fc == "1" ? 1 : 0;
            string pg = ArgVal(args, "--page=");
            int pgi;
            if (pg != null && int.TryParse(pg, out pgi)) form.Shown += delegate { form.GoPage(pgi); };
            Log.Info("Promus " + AppInfo.Version + " started. " + (Sys.IsAdmin ? "Administrator rights" : "Restricted mode") + ", logical cores: " + Sys.Cores);
            Application.Run(form);
            try { mutex.ReleaseMutex(); } catch { }
            return 0;
        }
    }

    // Start with Windows: uses a scheduled task (logon trigger + highest privileges), so there is no UAC prompt and no on-battery restriction
    internal static class Startup
    {
        const string TaskName = "Promus-Autostart";

        static int Run(string exe, string args, out string output)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.Default; psi.StandardErrorEncoding = Encoding.Default;
            using (Process p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(20000);
                output = o.Trim();
                return p.ExitCode;
            }
        }

        static string Esc(string s) { return System.Security.SecurityElement.Escape(s); }

        // Can a non-elevated program modify this file / folder: being able to write, delete, rename or change permissions, or the owner being the current user, all count as modifiable.
        // If so, "run with highest privileges at sign-in" amounts to handing administrator rights to any program running as you. If the permissions can't be read, assume "modifiable"
        static bool UserWritable(string path)
        {
            try
            {
                FileSystemSecurity sec = Directory.Exists(path) ? (FileSystemSecurity)Directory.GetAccessControl(path) : File.GetAccessControl(path);
                SecurityIdentifier me = WindowsIdentity.GetCurrent().User;
                if (me.Equals(sec.GetOwner(typeof(SecurityIdentifier)))) return true;
                List<SecurityIdentifier> who = new List<SecurityIdentifier>();
                who.Add(me);
                who.Add(new SecurityIdentifier(WellKnownSidType.WorldSid, null));
                who.Add(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null));
                who.Add(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null));
                who.Add(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null));
                const FileSystemRights w = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
                    | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
                foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                    if (r.AccessControlType == AccessControlType.Allow && (r.FileSystemRights & w) != 0 && who.Contains((SecurityIdentifier)r.IdentityReference)) return true;
                return false;
            }
            catch (Exception) { return true; }
        }

        public static bool Set(bool on, out string msg)
        {
            // Demo mode pretends to have administrator rights, but must never really create / delete the scheduled task
            if (AppPaths.Demo) { msg = "Demo mode: the startup task is not actually created or deleted."; return true; }
            if (!Sys.IsAdmin) { msg = "Creating or deleting the startup task requires administrator rights. Click '● Restricted mode · click to elevate' at the top right first."; return false; }
            try
            {
                string o;
                if (on)
                {
                    string user = WindowsIdentity.GetCurrent().Name;
                    string exe = Application.ExecutablePath, exeDir = Path.GetDirectoryName(exe), parent = Path.GetDirectoryName(exeDir);
                    // When Promus lives somewhere modifiable without elevation (the default install location %LOCALAPPDATA%\Programs\Promus, a portable copy in the Downloads folder…),
                    // the startup task starts it without elevation only: otherwise another program could replace Promus.exe or drop a DLL next to it and get administrator rights at the next sign-in without a UAC prompt
                    bool exposed = UserWritable(exe) || UserWritable(exeDir) || (parent != null && UserWritable(parent));
                    string xml =
                        "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                        "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                        "  <RegistrationInfo><Description>Promus - runs in the tray automatically after sign-in</Description></RegistrationInfo>\r\n" +
                        "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Esc(user) + "</UserId></LogonTrigger></Triggers>\r\n" +
                        "  <Principals><Principal id=\"Author\"><UserId>" + Esc(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>" + (exposed ? "LeastPrivilege" : "HighestAvailable") + "</RunLevel></Principal></Principals>\r\n" +
                        "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                        "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Enabled>true</Enabled></Settings>\r\n" +
                        "  <Actions Context=\"Author\"><Exec><Command>" + Esc(exe) + "</Command><Arguments>" + (exposed ? "--tray --no-elevate" : "--tray") + "</Arguments></Exec></Actions>\r\n" +
                        "</Task>";
                    // The temporary XML goes in C:\Windows\Temp: files created there by an administrator process can't be modified or deleted by non-elevated programs (in %TEMP% it could be swapped before schtasks reads it)
                    string tmp = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), "promus_task_" + Guid.NewGuid().ToString("N") + ".xml");
                    using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] pre = Encoding.Unicode.GetPreamble(), body = Encoding.Unicode.GetBytes(xml);
                        fs.Write(pre, 0, pre.Length); fs.Write(body, 0, body.Length);
                    }
                    int code = Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F", out o);
                    try { File.Delete(tmp); } catch { }
                    if (code == 0 && exposed) { msg = "Startup task created: after you sign in, Promus starts in the tray without administrator rights (restricted mode; elevate from the top bar when needed). Promus's folder can be modified without administrator rights, so starting it with highest privileges would let other programs use it to bypass UAC. For administrator rights at sign-in, install Promus under C:\\Program Files and tick this option again."; Log.Info(msg); return true; }
                    if (code == 0) { msg = "Startup task created: Promus will start in the tray with administrator rights after you sign in."; Log.Info(msg); return true; }
                    msg = "Failed to create the startup task: " + o; Log.Warn(msg); return false;
                }
                else
                {
                    int code = Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Delete /TN \"" + TaskName + "\" /F", out o);
                    if (code == 0) { msg = "Startup task deleted."; Log.Info(msg); return true; }
                    msg = "Failed to delete the startup task (it may not exist): " + o; Log.Warn(msg); return true;
                }
            }
            catch (Exception ex) { msg = "Error while changing the startup task: " + ex.Message; Log.Warn(msg); return false; }
        }
    }
}
