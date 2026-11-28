// Promus-Setup.exe: installer / uninstaller. Installing needs no administrator rights; it installs into the current user's folder and uninstalls cleanly.
//
//   Install: double-click; or  Promus-Setup.exe /S [/D=install folder] [/nostartmenu] [/desktop] [/nolaunch]   (/S = silent install)
//   Uninstall: from "Settings → Apps"; or  Promus-Setup.exe /uninstall [/S] [/purge]   (/purge = also delete the settings and logs)
//
// The installer carries Promus.exe and the readme files (compiled into this exe as resources), so it is a single file.
// Only Installer.cs and AppInfo.cs are compiled (see build.ps1); none of the main program's code is included.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Promus
{
    internal sealed class SetupOptions
    {
        public string Dir;
        public bool StartMenu = true;
        public bool Desktop;
        public bool Launch = true;
    }

    internal static class SetupProgram
    {
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Promus";
        const string TaskName = "Promus-Autostart";      // Scheduled task created by "start automatically at sign-in" in the program's settings (same as Startup in Program.cs)

        public static string DefaultDir()
        {
            return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), "Promus");
        }

        [STAThread]
        static int Main(string[] args)
        {
            SetupOptions o = new SetupOptions();
            o.Dir = DefaultDir();
            bool silent = false, uninstall = false, purge = false;
            for (int ai = 0; ai < args.Length; ai++)
            {
                string a = args[ai];
                string l = a.ToLowerInvariant();
                if (l == "/s" || l == "/silent") silent = true;
                else if (l == "/uninstall") uninstall = true;
                else if (l == "/purge") purge = true;
                else if (l == "/nostartmenu") o.StartMenu = false;
                else if (l == "/desktop") o.Desktop = true;
                else if (l == "/nolaunch") o.Launch = false;
                else if (l.StartsWith("/d="))
                {
                    // Every argument after /D= belongs to the path (an unquoted path with spaces is split into several arguments by the command line)
                    StringBuilder pb = new StringBuilder(a.Substring(3));
                    while (ai + 1 < args.Length && !args[ai + 1].StartsWith("/")) pb.Append(' ').Append(args[++ai]);
                    o.Dir = pb.ToString().Trim('"');
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (uninstall) return Uninstall(silent, purge) ? 0 : 1;
            if (silent)
            {
                try { Install(o, delegate(string s) { }); return 0; }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
            }
            Application.Run(new SetupForm(o));
            return 0;
        }

        // ------------------------------------------------------------ Install
        public static void Install(SetupOptions o, Action<string> log)
        {
            string dir = Path.GetFullPath(o.Dir);
            string exe = Path.Combine(dir, "Promus.exe");
            // Don't install into someone else's folder: if it already holds other things and is not an earlier Promus install, stop (same-named LICENSE / README files would be overwritten, and deleted again on uninstall)
            if (Directory.Exists(dir) && !File.Exists(exe) && Directory.GetFileSystemEntries(dir).Length > 0)
                throw new IOException("The install folder " + dir + " already contains other files. Choose an empty folder, or add \\Promus to the end of the path.");

            log("Closing Promus if it is running from this folder…");
            StopRunning(dir);

            log("Copying files to " + dir);
            Directory.CreateDirectory(dir);
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string name in asm.GetManifestResourceNames())
            {
                if (!name.StartsWith("res/", StringComparison.Ordinal)) continue;
                string rel = name.Substring(4).Replace('/', '\\');
                string target = Path.Combine(dir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                try
                {
                    using (Stream src = asm.GetManifestResourceStream(name))
                    using (FileStream dst = new FileStream(target, FileMode.Create, FileAccess.Write))
                        src.CopyTo(dst);
                }
                catch (IOException)
                {
                    // Most likely Promus is running as administrator: a non-elevated installer can't close it, so its files are locked
                    throw new IOException("Promus is still running (possibly as administrator), so its files are locked. Right-click the tray icon → Exit, then run the installer again.");
                }
            }
            string setupCopy = Path.Combine(dir, "Promus-Setup.exe");
            if (!string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(setupCopy), StringComparison.OrdinalIgnoreCase))
                File.Copy(Application.ExecutablePath, setupCopy, true);

            log("Registering in Settings → Apps…");
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "Promus");
                k.SetValue("DisplayVersion", AppInfo.Version);
                k.SetValue("Publisher", "Promus contributors");
                k.SetValue("InstallLocation", dir);
                k.SetValue("DisplayIcon", exe);
                k.SetValue("URLInfoAbout", AppInfo.RepoUrl);
                k.SetValue("UninstallString", "\"" + setupCopy + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + setupCopy + "\" /uninstall /S");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", 1200, RegistryValueKind.DWord);
            }

            if (o.StartMenu)
            {
                log("Creating Start menu shortcut…");
                MakeShortcut(Path.Combine(StartMenuDir(), "Promus.lnk"), exe, dir);
            }
            if (o.Desktop)
            {
                log("Creating desktop shortcut…");
                MakeShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Promus.lnk"), exe, dir);
            }

            if (o.Launch)
            {
                log("Starting Promus (it will ask for administrator rights; if you choose 'No' it still works, just without system-level cleaning)…");
                try { Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir }); } catch (Exception) { }
            }
            log("Done.");
        }

        // ------------------------------------------------------------ Uninstall
        public static bool Uninstall(bool silent, bool purge)
        {
            string dir = null;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                if (k != null) dir = k.GetValue("InstallLocation") as string;
            if (string.IsNullOrEmpty(dir)) dir = Path.GetDirectoryName(Application.ExecutablePath);
            if (!silent)
            {
                if (MessageBox.Show("Uninstall Promus?\n\nInstall folder: " + dir
                    + "\n\nGPU preferences changed on Promus's GPU page are Windows' own settings and are kept after uninstalling. To undo them, first click 'Reset all Power saving apps to default' on the GPU page, or change them in Windows Settings → System → Display → Graphics.",
                    "Uninstall Promus", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return false;
                if (Directory.Exists(DataDir(dir)) && !purge)
                {
                    purge = MessageBox.Show("Also delete Promus's settings, logs and GPU-preference undo files?\n\n" + DataDir(dir) + "\n\nChoose 'No' to keep them, so a later reinstall can pick up where you left off.",
                        "Uninstall Promus", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                }
            }

            StopRunning(dir);
            // A Promus running as administrator can't be closed by a non-elevated uninstaller: delete nothing yet, otherwise the registration would be gone while the files and the process remain
            if (InUse(Path.Combine(Path.GetFullPath(dir), "Promus.exe")))
            {
                string busy = "Promus is still running (possibly as administrator), so its files are locked; nothing was uninstalled. Right-click the tray icon → Exit, then run the uninstaller again.";
                if (!silent) MessageBox.Show(busy, "Uninstall Promus", MessageBoxButtons.OK, MessageBoxIcon.Warning); else Console.Error.WriteLine(busy);
                return false;
            }
            string taskNote = RemoveAutostartTask(silent);
            foreach (string lnk in new string[]
            {
                Path.Combine(StartMenuDir(), "Promus.lnk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Promus.lnk")
            })
                TryDelete(lnk);
            try { Directory.Delete(StartMenuDir(), false); } catch (Exception) { }
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            if (purge) PurgeData(DataDir(dir));

            // Delete only the files the installer put there (anything else in the install folder is left alone); remove the folder only once it is empty.
            // It is running and can't delete itself: hand that to a delayed cmd (deletes only Promus-Setup.exe and the empty folder, no /s)
            string self = Path.GetFullPath(Application.ExecutablePath);
            string full = Path.GetFullPath(dir);
            string setupCopy = Path.Combine(full, "Promus-Setup.exe");
            foreach (string rel in InstalledFiles())
            {
                string f = Path.Combine(full, rel);
                if (!string.Equals(f, self, StringComparison.OrdinalIgnoreCase)) TryDelete(f);
            }
            if (string.Equals(self, setupCopy, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    // Paths are passed through environment variables: cmd expands them only once, so a % in a path is not treated as a variable again; /d = don't run the AutoRun from the registry
                    ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                        "/d /c ping 127.0.0.1 -n 3 >nul & del /f /q \"%PROMUS_UNINST_FILE%\" & rmdir \"%PROMUS_UNINST_DIR%\"");
                    psi.CreateNoWindow = true; psi.UseShellExecute = false;
                    psi.WorkingDirectory = Environment.SystemDirectory;
                    psi.EnvironmentVariables["PROMUS_UNINST_FILE"] = setupCopy;
                    psi.EnvironmentVariables["PROMUS_UNINST_DIR"] = full;
                    Process.Start(psi);
                }
                catch (Exception) { }
            }
            else
            {
                TryDelete(setupCopy);
                try { Directory.Delete(full, false); } catch (Exception) { }      // Keep it if it isn't empty
            }
            if (!silent)
                MessageBox.Show("Promus has been uninstalled." + (taskNote.Length > 0 ? "\n\n" + taskNote : ""), "Uninstall Promus", MessageBoxButtons.OK,
                    taskNote.Length > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            else if (taskNote.Length > 0)
                Console.Error.WriteLine(taskNote);
            return true;
        }

        // If "start automatically at sign-in" was turned on in the program's settings, there is a scheduled task. It was created as administrator, so a non-elevated uninstaller may be unable to delete it:
        // for an interactive uninstall, ask for administrator rights once to delete it (if it stayed, someone could put a same-named file at the old location and get administrator rights through it at the next sign-in); if it still can't be deleted, tell the user what to do
        static string RemoveAutostartTask(bool silent)
        {
            string o, schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            if (RunQuiet(schtasks, "/Query /TN \"" + TaskName + "\"", out o) != 0) return "";      // No such task (or it isn't visible)
            if (RunQuiet(schtasks, "/Delete /TN \"" + TaskName + "\" /F", out o) == 0) return "";
            if (!silent)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(schtasks, "/Delete /TN \"" + TaskName + "\" /F");
                    psi.UseShellExecute = true; psi.Verb = "runas"; psi.WindowStyle = ProcessWindowStyle.Hidden;
                    using (Process p = Process.Start(psi)) { if (p != null && p.WaitForExit(20000) && p.ExitCode == 0) return ""; }
                }
                catch (Exception) { }
            }
            return "The startup scheduled task '" + TaskName + "' needs administrator rights to delete and was not removed. Open a Command Prompt as administrator and run:\n  schtasks /Delete /TN " + TaskName + " /F\nor delete it in Task Scheduler.";
        }

        static int RunQuiet(string exe, string args, out string output)
        {
            output = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    output = (p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd()).Trim();
                    p.WaitForExit(20000);
                    return p.ExitCode;
                }
            }
            catch (Exception) { return -1; }
        }

        // ------------------------------------------------------------ Helpers
        // Files the installer puts into the install folder (relative paths): the resources under res/ in the installer
        static List<string> InstalledFiles()
        {
            List<string> l = new List<string>();
            foreach (string name in Assembly.GetExecutingAssembly().GetManifestResourceNames())
                if (name.StartsWith("res/", StringComparison.Ordinal)) l.Add(name.Substring(4).Replace('/', '\\'));
            return l;
        }

        static string StartMenuDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Promus");
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
        }

        // Data folder to clean on uninstall: %APPDATA%\Promus for the installed version; the data\ next to it when the install folder has portable.txt.
        // The PROMUS_HOME environment variable is ignored on purpose (it is for testing and may point anywhere)
        static string DataDir(string installDir)
        {
            try { if (File.Exists(Path.Combine(installDir, "portable.txt"))) return Path.Combine(installDir, "data"); } catch (Exception) { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.Name);
        }

        // Delete only the files Promus itself wrote, and a folder only once it is empty; no recursive delete
        static void PurgeData(string home)
        {
            foreach (string f in new string[] { AppInfo.Name + ".ini", "update.txt", "selftest.txt", @"logs\" + AppInfo.Name + ".log", @"logs\" + AppInfo.Name + ".log.old" })
                TryDelete(Path.Combine(home, f));
            try { foreach (string f in Directory.GetFiles(Path.Combine(home, "gpu-pref-backups"), "*.reg")) TryDelete(f); } catch (Exception) { }
            foreach (string d in new string[] { "logs", "gpu-pref-backups", "" })
                try { Directory.Delete(Path.Combine(home, d), false); } catch (Exception) { }
        }

        // A running exe can't be opened for writing (sharing violation); permission problems such as the read-only attribute don't count as "running"
        static bool InUse(string f)
        {
            if (!File.Exists(f)) return false;
            try { using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)) { } return false; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // Close only the Promus installed in this folder, never copies elsewhere (portable, dev builds). One running as administrator can't be closed (no permission); copying the files will report it
        static void StopRunning(string dir)
        {
            string want = Path.Combine(Path.GetFullPath(dir), "Promus.exe");
            foreach (Process p in Process.GetProcessesByName("Promus"))
            {
                try
                {
                    if (string.Equals(p.MainModule.FileName, want, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch (Exception) { }
            }
        }

        // Create a shortcut with the built-in WScript.Shell (late-bound, no references needed)
        static void MakeShortcut(string lnkPath, string target, string workDir)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnkPath));
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnkPath });
            Type lt = lnk.GetType();
            lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
            lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { workDir });
            lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "Promus: Windows memory monitor with pressure-based cleanup" });
            lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { target + ",0" });
            lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
        }
    }

    internal sealed class SetupForm : Form
    {
        readonly SetupOptions o;
        TextBox dir, log;
        CheckBox cStart, cDesk, cLaunch;
        Button install, cancel;
        bool done;

        public SetupForm(SetupOptions options)
        {
            o = options;
            Text = "Promus Setup " + AppInfo.Version;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            // All coordinates below are pixel values written for 96 DPI. Setting AutoScaleMode without AutoScaleDimensions scales nothing:
            // fonts (in points) grow with DPI but the boxes don't, so text gets cut off at 125% / 150%. Scale everything by DPI at once when the whole block is built (ResumeLayout)
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(560, 420);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            Label title = new Label();
            title.Text = "Promus " + AppInfo.Version + " · Windows memory monitor & cleaner";
            title.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            title.Location = new Point(16, 14); title.AutoSize = true; title.UseMnemonic = false;      // "monitor & cleaner": "&" is text
            Controls.Add(title);

            Label disc = new Label();
            disc.Text = "Independent open-source project (MIT), not affiliated with Microsoft, NVIDIA, ASUS or any other company. Works offline; the update check is off by default.";
            disc.ForeColor = Color.DimGray;
            disc.Location = new Point(16, 44); disc.Size = new Size(528, 36);
            Controls.Add(disc);

            Label l1 = new Label();
            l1.Text = "Install location (no administrator rights needed):";
            l1.Location = new Point(16, 86); l1.AutoSize = true;
            Controls.Add(l1);
            dir = new TextBox();
            dir.Text = o.Dir;
            dir.Location = new Point(16, 106); dir.Size = new Size(446, 24);
            Controls.Add(dir);
            Button browse = new Button();
            browse.Text = "Browse…";
            browse.Location = new Point(470, 104); browse.Size = new Size(74, 27);
            browse.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.SelectedPath = dir.Text;
                    if (d.ShowDialog(this) == DialogResult.OK) dir.Text = Path.Combine(d.SelectedPath, "Promus");
                }
            };
            Controls.Add(browse);

            cStart = Check("Create a Start menu shortcut", o.StartMenu, 144);
            cDesk = Check("Create a desktop shortcut", o.Desktop, 168);
            cLaunch = Check("Launch Promus when setup finishes", o.Launch, 192);

            Label sub = new Label();
            sub.Text = "Promus asks for administrator rights when it starts: clearing the system memory lists and trimming other processes need them. If you choose 'No', it runs in restricted mode without those actions. The prompt can be turned off in Settings.";
            sub.ForeColor = Color.DimGray;
            sub.Location = new Point(16, 222); sub.Size = new Size(528, 54);
            Controls.Add(sub);

            log = new TextBox();
            log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical;
            log.Location = new Point(16, 284); log.Size = new Size(528, 80);
            log.Text = "Settings and logs are stored in " + AppPaths.Home + ". ";
            Controls.Add(log);

            install = new Button();
            install.Text = "Install";
            install.Location = new Point(376, 376); install.Size = new Size(80, 30);
            install.Click += delegate { if (done) Close(); else DoInstall(); };
            Controls.Add(install);
            cancel = new Button();
            cancel.Text = "Cancel";
            cancel.Location = new Point(464, 376); cancel.Size = new Size(80, 30);
            cancel.Click += delegate { Close(); };
            Controls.Add(cancel);
            AcceptButton = install;
            ResumeLayout(false); PerformLayout();
        }

        CheckBox Check(string text, bool on, int y)
        {
            CheckBox c = new CheckBox();
            c.Text = text; c.Checked = on;
            c.Location = new Point(18, y); c.Size = new Size(526, 22);
            Controls.Add(c);
            return c;
        }

        void DoInstall()
        {
            o.Dir = dir.Text.Trim();
            o.StartMenu = cStart.Checked; o.Desktop = cDesk.Checked; o.Launch = cLaunch.Checked;
            install.Enabled = false; cancel.Enabled = false;
            log.Text = "";
            try
            {
                SetupProgram.Install(o, delegate(string s) { log.AppendText(s + "\r\n"); Application.DoEvents(); });
                done = true;
                install.Text = "Done"; install.Enabled = true; cancel.Visible = false;
            }
            catch (Exception ex)
            {
                log.AppendText("Installation failed: " + ex.Message + "\r\n");
                install.Enabled = true; cancel.Enabled = true;
            }
        }
    }
}
