using System;
using System.IO;
using System.Reflection;

[assembly: AssemblyTitle("Promus")]
[assembly: AssemblyDescription("实时监控 + 按压力分级清理的 Windows 内存工具。独立的个人开源项目。")]
[assembly: AssemblyProduct("Promus")]
[assembly: AssemblyCompany("Promus contributors")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace Promus
{
    // 程序的名字、版本号和仓库地址:只在这里写一次(build.ps1 也从这里读版本号)
    internal static class AppInfo
    {
        public const string Name = "Promus";
        public const string Version = "0.1.0";
        public const string RepoOwner = "jly782676356-byte";
        public const string RepoName = "Promus";

        public static string RepoUrl { get { return "https://github.com/" + RepoOwner + "/" + RepoName; } }
        public static string ReleasesUrl { get { return RepoUrl + "/releases/latest"; } }
        public static string DonateUrl { get { return RepoUrl + "#donate"; } }
        public static string LatestApi { get { return "https://api.github.com/repos/" + RepoOwner + "/" + RepoName + "/releases/latest"; } }
    }

    // 数据放哪:配置(Promus.ini)、日志(logs\)、显卡偏好的撤销文件(gpu-pref-backups\)、更新检查的记录(update.txt)
    internal static class AppPaths
    {
        static string home;

        public static string ExeDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); }
        }

        // 1) 环境变量 PROMUS_HOME(测试 / 演示用)  2) exe 旁边有 portable.txt = 便携模式,放 exe 旁的 data\  3) %APPDATA%\Promus
        public static string Home
        {
            get
            {
                if (home == null) home = Resolve();
                return home;
            }
        }

        static string Resolve()
        {
            string env = Environment.GetEnvironmentVariable("PROMUS_HOME");
            // 演示模式永远用单独的 Promus-demo 子文件夹:PROMUS_HOME 可能就是真实的数据文件夹,演示里的示例规则和设置不能存进去
            if (Demo) return Path.Combine(string.IsNullOrEmpty(env) ? Path.GetTempPath() : env, "Promus-demo");
            if (!string.IsNullOrEmpty(env)) return env;
            try { if (File.Exists(Path.Combine(ExeDir, "portable.txt"))) return Path.Combine(ExeDir, "data"); } catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.Name);
        }

        // 演示模式:--demo / --demo-hw=… 或环境变量 PROMUS_DEMO=1。假数据、不动真实系统(见 Demo.cs)。
        // 直接看命令行,不依赖 Main 里设环境变量的时机:Config.Dir 这类静态字段可能在 Main 第一行之前就取了 Home
        static int demo = -1;
        public static bool Demo
        {
            get
            {
                if (demo < 0)
                {
                    bool on = Environment.GetEnvironmentVariable("PROMUS_DEMO") == "1";
                    foreach (string a in Args()) if (a == "--demo" || a.StartsWith("--demo-hw=", StringComparison.Ordinal)) on = true;
                    demo = on ? 1 : 0;
                }
                return demo == 1;
            }
        }

        // 演示模式下假装是哪种硬件(--demo-hw=…):full(默认)/ noasus / nonvidia / nogpu / desktop,用来检查"没有这种硬件时界面怎么样"
        public static string DemoHw
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("PROMUS_DEMO_HW");
                foreach (string a in Args()) if (a.StartsWith("--demo-hw=", StringComparison.Ordinal)) v = a.Substring(10);
                return string.IsNullOrEmpty(v) ? "full" : v.ToLowerInvariant();
            }
        }

        static string[] Args()
        {
            try { return Environment.GetCommandLineArgs(); } catch { return new string[0]; }
        }

        public static bool Portable
        {
            get { try { return File.Exists(Path.Combine(ExeDir, "portable.txt")); } catch { return false; } }
        }

        // 以管理员身份运行时,数据文件夹(普通权限可写)到目标子文件夹之间不能有联接点 / 符号链接:
        // 否则别的程序能把我们的写入、删除、改名引到系统文件上
        public static bool SafeToWrite(string dir)
        {
            try
            {
                string root = Home.TrimEnd('\\');
                for (DirectoryInfo d = new DirectoryInfo(dir); d != null; d = d.Parent)
                {
                    if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                    if (string.Equals(d.FullName.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase)) break;
                }
                return true;
            }
            catch { return false; }
        }
    }
}
