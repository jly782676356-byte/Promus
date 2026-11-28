// Promus-Setup.exe:安装 / 卸载程序。安装本身不需要管理员权限,装在当前用户目录下,卸载干净。
//
//   安装:双击;或  Promus-Setup.exe /S [/D=安装目录] [/nostartmenu] [/desktop] [/nolaunch]   (/S = 静默安装)
//   卸载:「设置 → 应用」里卸载;或  Promus-Setup.exe /uninstall [/S] [/purge]   (/purge = 同时删掉配置和日志)
//
// 安装包里带着 Promus.exe 和说明文件(作为资源编译进这个 exe),所以只有一个文件。
// 只编译 Installer.cs 和 AppInfo.cs(见 build.ps1),不包含主程序的代码。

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
        const string TaskName = "Promus-Autostart";      // 程序设置里「开机自动启动」建的计划任务(和 Program.cs 里的 Startup 一致)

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
                    // /D= 之后的所有参数都算路径(路径里有空格又没加引号时,命令行会把它拆成好几段)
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

        // ------------------------------------------------------------ 安装
        public static void Install(SetupOptions o, Action<string> log)
        {
            string dir = Path.GetFullPath(o.Dir);
            string exe = Path.Combine(dir, "Promus.exe");
            // 不往别人的文件夹里装:里面已经有别的东西、又不是以前装的 Promus,就停下(同名的 LICENSE / README 会被覆盖,卸载时还会被删掉)
            if (Directory.Exists(dir) && !File.Exists(exe) && Directory.GetFileSystemEntries(dir).Length > 0)
                throw new IOException("安装目录 " + dir + " 里已经有别的文件。请换一个空文件夹,或者在路径最后加上 \\Promus。");

            log("正在关闭这个位置上正在运行的 Promus…");
            StopRunning(dir);

            log("复制文件到 " + dir);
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
                    // 多半是 Promus 正以管理员身份运行:普通权限的安装程序关不掉它,文件被占用
                    throw new IOException("Promus 还在运行(可能是以管理员身份运行的),文件被占用。请在托盘图标上右键 → 退出,然后再安装一次。");
                }
            }
            string setupCopy = Path.Combine(dir, "Promus-Setup.exe");
            if (!string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(setupCopy), StringComparison.OrdinalIgnoreCase))
                File.Copy(Application.ExecutablePath, setupCopy, true);

            log("登记到「设置 → 应用」…");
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
                log("创建开始菜单快捷方式…");
                MakeShortcut(Path.Combine(StartMenuDir(), "Promus.lnk"), exe, dir);
            }
            if (o.Desktop)
            {
                log("创建桌面快捷方式…");
                MakeShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Promus.lnk"), exe, dir);
            }

            if (o.Launch)
            {
                log("启动 Promus(它会请求管理员权限;选「否」也能用,只是系统级清理不可用)…");
                try { Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir }); } catch (Exception) { }
            }
            log("完成。");
        }

        // ------------------------------------------------------------ 卸载
        public static bool Uninstall(bool silent, bool purge)
        {
            string dir = null;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                if (k != null) dir = k.GetValue("InstallLocation") as string;
            if (string.IsNullOrEmpty(dir)) dir = Path.GetDirectoryName(Application.ExecutablePath);
            if (!silent)
            {
                if (MessageBox.Show("要卸载 Promus 吗?\n\n安装目录:" + dir
                    + "\n\nPromus 在「显卡」页改过的显卡偏好是 Windows 自己的设置,卸载后会保留;想恢复的话,请先在「显卡」页点「把所有已设节能的恢复系统默认」,或到 Windows 设置 → 系统 → 屏幕 → 显示卡 里改。",
                    "卸载 Promus", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return false;
                if (Directory.Exists(DataDir(dir)) && !purge)
                {
                    purge = MessageBox.Show("同时删除 Promus 的配置、日志和显卡偏好的撤销文件吗?\n\n" + DataDir(dir) + "\n\n选「否」会保留,以后重装还能接着用。",
                        "卸载 Promus", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                }
            }

            StopRunning(dir);
            // 以管理员身份运行的 Promus 普通权限关不掉:先什么都别删,不然登记没了、文件和进程却还在
            if (InUse(Path.Combine(Path.GetFullPath(dir), "Promus.exe")))
            {
                string busy = "Promus 还在运行(可能是以管理员身份运行的),文件被占用,没有卸载。请在托盘图标上右键 → 退出,然后再卸载一次。";
                if (!silent) MessageBox.Show(busy, "卸载 Promus", MessageBoxButtons.OK, MessageBoxIcon.Warning); else Console.Error.WriteLine(busy);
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

            // 只删安装时放进去的文件(安装目录里如果还有别的东西,原样留着),最后目录空了才删目录。
            // 自己正在运行,删不了自己:交给一个延迟执行的 cmd(只删 Promus-Setup.exe 和空目录,不用 /s)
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
                    // 路径经环境变量传进去:cmd 只展开一次,路径里的 % 不会再被当成变量;/d = 不跑注册表里的 AutoRun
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
                try { Directory.Delete(full, false); } catch (Exception) { }      // 不是空的就留着
            }
            if (!silent)
                MessageBox.Show("Promus 已卸载。" + (taskNote.Length > 0 ? "\n\n" + taskNote : ""), "卸载 Promus", MessageBoxButtons.OK,
                    taskNote.Length > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            else if (taskNote.Length > 0)
                Console.Error.WriteLine(taskNote);
            return true;
        }

        // 程序设置里开过「开机自动启动」的话,会有一个计划任务。它是以管理员身份建的,普通权限可能删不掉:
        // 交互卸载时请求一次管理员权限去删(留着它,别人往原来的位置放一个同名文件,下次登录就能借它拿到管理员权限);还删不掉就告诉用户怎么办
        static string RemoveAutostartTask(bool silent)
        {
            string o, schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            if (RunQuiet(schtasks, "/Query /TN \"" + TaskName + "\"", out o) != 0) return "";      // 没有这个任务(或看不到)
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
            return "开机自启的计划任务「" + TaskName + "」需要管理员权限才能删除,没有删掉。请用管理员身份打开命令提示符运行:\n  schtasks /Delete /TN " + TaskName + " /F\n或在「任务计划程序」里删除它。";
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

        // ------------------------------------------------------------ 小工具
        // 安装时放进安装目录的文件(相对路径):就是安装包里 res/ 下的资源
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

        // 卸载时要清的数据文件夹:安装版是 %APPDATA%\Promus;安装目录里有 portable.txt 时是旁边的 data\。
        // 故意不看环境变量 PROMUS_HOME(那是测试用的,可能指向任何地方)
        static string DataDir(string installDir)
        {
            try { if (File.Exists(Path.Combine(installDir, "portable.txt"))) return Path.Combine(installDir, "data"); } catch (Exception) { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.Name);
        }

        // 只删 Promus 自己写的文件,文件夹空了才删;不做递归删除
        static void PurgeData(string home)
        {
            foreach (string f in new string[] { AppInfo.Name + ".ini", "update.txt", "selftest.txt", @"logs\" + AppInfo.Name + ".log", @"logs\" + AppInfo.Name + ".log.old" })
                TryDelete(Path.Combine(home, f));
            try { foreach (string f in Directory.GetFiles(Path.Combine(home, "gpu-pref-backups"), "*.reg")) TryDelete(f); } catch (Exception) { }
            foreach (string d in new string[] { "logs", "gpu-pref-backups", "" })
                try { Directory.Delete(Path.Combine(home, d), false); } catch (Exception) { }
        }

        // 正在运行的 exe 不能以写的方式打开(共享冲突);只读属性之类的权限问题不算"在运行"
        static bool InUse(string f)
        {
            if (!File.Exists(f)) return false;
            try { using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)) { } return false; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // 只关掉装在这个目录里的 Promus,不碰别的位置的(便携版、开发版)。以管理员身份运行的关不掉(没有权限),复制文件时会提示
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

        // 创建快捷方式:用系统自带的 WScript.Shell(晚绑定,不需要引用任何东西)
        static void MakeShortcut(string lnkPath, string target, string workDir)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnkPath));
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnkPath });
            Type lt = lnk.GetType();
            lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
            lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { workDir });
            lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "Promus:Windows 内存监控与分级清理" });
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
            Text = "安装 Promus " + AppInfo.Version;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            // 下面的坐标都是按 96 DPI 写的像素值。只设 AutoScaleMode 不设 AutoScaleDimensions 时什么也不缩放:
            // 字体(磅值)跟着 DPI 变大,框却不变,125% / 150% 下文字会被切。整段建完(ResumeLayout)时一起按 DPI 放大
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(560, 420);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            Label title = new Label();
            title.Text = "Promus " + AppInfo.Version + " · Windows 内存监控与分级清理";
            title.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
            title.Location = new Point(16, 14); title.AutoSize = true;
            Controls.Add(title);

            Label disc = new Label();
            disc.Text = "独立的个人开源项目(MIT),与 Microsoft、NVIDIA、ASUS 等公司无关。程序本身不联网;检查更新默认关闭。";
            disc.ForeColor = Color.DimGray;
            disc.Location = new Point(16, 44); disc.Size = new Size(528, 36);
            Controls.Add(disc);

            Label l1 = new Label();
            l1.Text = "安装位置(安装不需要管理员权限):";
            l1.Location = new Point(16, 86); l1.AutoSize = true;
            Controls.Add(l1);
            dir = new TextBox();
            dir.Text = o.Dir;
            dir.Location = new Point(16, 106); dir.Size = new Size(446, 24);
            Controls.Add(dir);
            Button browse = new Button();
            browse.Text = "浏览…";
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

            cStart = Check("创建开始菜单快捷方式", o.StartMenu, 144);
            cDesk = Check("创建桌面快捷方式", o.Desktop, 168);
            cLaunch = Check("安装完成后启动", o.Launch, 192);

            Label sub = new Label();
            sub.Text = "Promus 启动时会请求管理员权限:清理系统内存列表、修剪别的进程等系统级操作需要它。在 Windows 的提示里选「否」也能用,只是这些功能不可用(受限模式)。可以在设置里关掉「启动时自动请求管理员权限」。";
            sub.ForeColor = Color.DimGray;
            sub.Location = new Point(16, 222); sub.Size = new Size(528, 54);
            Controls.Add(sub);

            log = new TextBox();
            log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical;
            log.Location = new Point(16, 284); log.Size = new Size(528, 80);
            log.Text = "配置和日志保存在 " + AppPaths.Home + "。";
            Controls.Add(log);

            install = new Button();
            install.Text = "安装";
            install.Location = new Point(376, 376); install.Size = new Size(80, 30);
            install.Click += delegate { if (done) Close(); else DoInstall(); };
            Controls.Add(install);
            cancel = new Button();
            cancel.Text = "取消";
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
                install.Text = "完成"; install.Enabled = true; cancel.Visible = false;
            }
            catch (Exception ex)
            {
                log.AppendText("安装失败:" + ex.Message + "\r\n");
                install.Enabled = true; cancel.Enabled = true;
            }
        }
    }
}
