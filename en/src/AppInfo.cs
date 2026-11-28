using System;
using System.IO;
using System.Reflection;

[assembly: AssemblyTitle("Promus")]
[assembly: AssemblyDescription("Windows memory tool: real-time monitoring plus cleanup graded by memory pressure. An independent personal open-source project.")]
[assembly: AssemblyProduct("Promus")]
[assembly: AssemblyCompany("Promus contributors")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace Promus
{
    // The program's name, version and repository URL: written here once only (build.ps1 also reads the version from here)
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

    // Where data goes: settings (Promus.ini), logs (logs\), GPU-preference undo files (gpu-pref-backups\), update-check record (update.txt)
    internal static class AppPaths
    {
        static string home;

        public static string ExeDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); }
        }

        // 1) environment variable PROMUS_HOME (testing / demo)  2) portable.txt next to the exe = portable mode, data\ next to the exe  3) %APPDATA%\Promus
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
            // Demo mode always uses a separate Promus-demo subfolder: PROMUS_HOME may be the real data folder, and the demo's sample rules and settings must not be saved there
            if (Demo) return Path.Combine(string.IsNullOrEmpty(env) ? Path.GetTempPath() : env, "Promus-demo");
            if (!string.IsNullOrEmpty(env)) return env;
            try { if (File.Exists(Path.Combine(ExeDir, "portable.txt"))) return Path.Combine(ExeDir, "data"); } catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.Name);
        }

        // Demo mode: --demo / --demo-hw=… or environment variable PROMUS_DEMO=1. Fake data, never touches the real system (see Demo.cs).
        // Read the command line directly instead of relying on when Main sets the environment variable: static fields such as Config.Dir may read Home before the first line of Main runs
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

        // Which hardware demo mode pretends to have (--demo-hw=…): full (default) / noasus / nonvidia / nogpu / desktop, to check "what the UI looks like without that hardware"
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

        // When running as administrator, there must be no junction / symbolic link between the data folder (writable without elevation) and the target subfolder:
        // otherwise another program could redirect our writes, deletes and renames to system files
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
