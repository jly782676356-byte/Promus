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

        // 单实例锁和"把窗口叫出来"的事件:名字里带上数据文件夹,所以安装版、便携版、演示模式互不干扰
        static string HomeKey() { return (AppPaths.Home.ToLowerInvariant().GetHashCode() & 0x7fffffff).ToString("x"); }
        public static string SingleName() { return "Local\\Promus_Single_" + HomeKey(); }
        public static string ShowName() { return "Local\\Promus_Show_" + HomeKey(); }

        static string ArgVal(string[] a, string prefix)
        {
            foreach (string s in a) if (s.StartsWith(prefix, StringComparison.Ordinal)) return s.Substring(prefix.Length);
            return null;
        }

        // 重新启动自身(可选提权)。成功启动返回 true;用户在 UAC 里点了"否"返回 false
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
            catch (Exception ex) { Log.Err("重启失败: " + ex.Message); return false; }
        }

        [STAThread]
        static int Main(string[] args)
        {
            startArgs = args;
            // 演示模式(--demo):界面上的数据全部是假的,不做任何真实的清理 / 进程操作,配置放在临时文件夹里,不请求管理员权限。
            // 必须在第一次用到 Config / Log 之前设好环境变量(数据文件夹在那时确定)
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
                if (Relaunch(true)) return 0;   // 提权实例已启动,当前受限实例退出
                // 用户拒绝了 UAC:继续以受限模式运行
            }

            // 单实例:同一个数据文件夹只开一个
            bool created = false;
            Mutex mutex = null;
            try { mutex = new Mutex(true, SingleName(), out created); }
            catch (UnauthorizedAccessException) { created = false; }   // 被另一个更高权限的实例持有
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
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Err("界面异常: " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Err("未处理异常: " + e.ExceptionObject); };

            string shots = ArgVal(args, "--shots=");
            string perf = ArgVal(args, "--perf=");
            string guitest = ArgVal(args, "--guitest=");
            if (shots != null || perf != null || guitest != null) Config.NoSave = true;   // 截图/性能自检会切换主题、开关悬浮窗,不能写进用户的配置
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
            Log.Info("Promus " + AppInfo.Version + " 启动。" + (Sys.IsAdmin ? "管理员权限" : "受限模式") + ",逻辑核心 " + Sys.Cores);
            Application.Run(form);
            try { mutex.ReleaseMutex(); } catch { }
            return 0;
        }
    }

    // 开机自启:用计划任务(登录触发 + 最高权限),这样既不弹 UAC,也不受电池供电限制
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

        // 不提权的程序能不能改写这个文件 / 文件夹:能写入、删除、改名、改权限,或者所有者就是当前用户,都算能改写。
        // 能改写的话,"登录时以最高权限运行"就等于把管理员权限交给任何以你身份运行的程序。读不到权限时按"能改写"算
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
            // 演示模式假装有管理员权限,但绝不能真的去建 / 删计划任务
            if (AppPaths.Demo) { msg = "演示模式:不会真的创建或删除开机任务。"; return true; }
            if (!Sys.IsAdmin) { msg = "创建/删除开机任务需要管理员权限,请先点右上角「受限模式 · 点击提权」。"; return false; }
            try
            {
                string o;
                if (on)
                {
                    string user = WindowsIdentity.GetCurrent().Name;
                    string exe = Application.ExecutablePath, exeDir = Path.GetDirectoryName(exe), parent = Path.GetDirectoryName(exeDir);
                    // Promus 放在普通权限就能改写的地方(默认安装位置 %LOCALAPPDATA%\Programs\Promus、下载文件夹里的免安装版……)时,
                    // 开机任务只以普通权限启动:否则别的程序换掉 Promus.exe 或在旁边放一个 DLL,下次登录不弹 UAC 就拿到管理员权限
                    bool exposed = UserWritable(exe) || UserWritable(exeDir) || (parent != null && UserWritable(parent));
                    string xml =
                        "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                        "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                        "  <RegistrationInfo><Description>Promus - 登录后自动在托盘运行</Description></RegistrationInfo>\r\n" +
                        "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Esc(user) + "</UserId></LogonTrigger></Triggers>\r\n" +
                        "  <Principals><Principal id=\"Author\"><UserId>" + Esc(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>" + (exposed ? "LeastPrivilege" : "HighestAvailable") + "</RunLevel></Principal></Principals>\r\n" +
                        "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                        "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Enabled>true</Enabled></Settings>\r\n" +
                        "  <Actions Context=\"Author\"><Exec><Command>" + Esc(exe) + "</Command><Arguments>" + (exposed ? "--tray --no-elevate" : "--tray") + "</Arguments></Exec></Actions>\r\n" +
                        "</Task>";
                    // 临时 XML 放 C:\Windows\Temp:管理员进程在那里建的文件,普通权限的程序改不了也删不了(放 %TEMP% 的话,schtasks 读它之前可能被换掉)
                    string tmp = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), "promus_task_" + Guid.NewGuid().ToString("N") + ".xml");
                    using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] pre = Encoding.Unicode.GetPreamble(), body = Encoding.Unicode.GetBytes(xml);
                        fs.Write(pre, 0, pre.Length); fs.Write(body, 0, body.Length);
                    }
                    int code = Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F", out o);
                    try { File.Delete(tmp); } catch { }
                    if (code == 0 && exposed) { msg = "已创建开机任务:登录后以普通权限在托盘启动(需要时点顶栏提权)。Promus 所在的文件夹普通权限就能改写,以最高权限自启会让别的程序借它绕过 UAC;想登录就有管理员权限,请把 Promus 装到 C:\\Program Files 下再勾选。"; Log.Info(msg); return true; }
                    if (code == 0) { msg = "已创建开机任务:登录后自动以管理员权限在托盘启动。"; Log.Info(msg); return true; }
                    msg = "创建开机任务失败:" + o; Log.Warn(msg); return false;
                }
                else
                {
                    int code = Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Delete /TN \"" + TaskName + "\" /F", out o);
                    if (code == 0) { msg = "已删除开机任务。"; Log.Info(msg); return true; }
                    msg = "删除开机任务失败(可能本来就不存在):" + o; Log.Warn(msg); return true;
                }
            }
            catch (Exception ex) { msg = "操作开机任务出错:" + ex.Message; Log.Warn(msg); return false; }
        }
    }
}
