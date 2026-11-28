using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Promus
{
    // 公开版新增部分的逻辑自检(--selftest 和 --demo --selftest 都跑,排在原有自检后面):
    //   检查更新:版本号的解析和比较、打开链接的白名单、JSON 小解析器、30 天提醒 / 每天自动检查的时间判断、状态文字、update.txt 的读写、
    //            对本机假服务器(只监听 127.0.0.1)的完整请求:新 / 同 / 旧版本、草稿和预发布、404 / 403 / 429 / 500、坏 JSON、超长内容、可疑链接、超时;
    //   数据文件夹的选择顺序(PROMUS_HOME → 演示模式 → portable.txt → %APPDATA%):只算路径,不建文件夹;
    //   配置:Save 会建数据文件夹、NoSave 不落盘、每一项设置存了再读回来都一样;
    //   开机任务:演示模式直接返回,不启动任何进程。
    // 安全:读写都在临时文件夹;不访问外网(假服务器在本机);测开机任务之前先把自检进程放进"不许再创建进程"的作业对象,
    // 就算哪天演示模式的判断被改坏了,schtasks.exe 也起不来,不会真的建计划任务。
    internal static partial class SelfTest
    {
        static string r3Tmp = "";
        static int r3DemoFlag;
        static string r3EnvHome, r3EnvDemo;

        static void PublicRelease()
        {
            P(""); P("== 公开版新增:检查更新 / 数据文件夹 / 配置 / 开机任务 ==");
            bool demoRun = Demo.On;          // 先让 Demo 的静态构造跑完:后面临时切换 AppPaths 的演示开关,不会影响假数据那边
            r3DemoFlag = AppPaths.Demo ? 1 : 0;
            r3EnvHome = Environment.GetEnvironmentVariable("PROMUS_HOME");
            r3EnvDemo = Environment.GetEnvironmentVariable("PROMUS_DEMO");
            string envUrl = Environment.GetEnvironmentVariable("PROMUS_UPDATE_URL");
            string envOff = Environment.GetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK");
            string savedDir = Config.Dir; Config savedCur = Config.Cur; bool savedNoSave = Config.NoSave;
            R3Upd savedUpd = R3Upd.Take();
            IWebProxy proxy = WebRequest.DefaultWebProxy;
            r3Tmp = Path.Combine(Path.GetTempPath(), "promus_selftest3_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(r3Tmp);
                R3Step("版本号", R3Versions);
                R3Step("链接白名单", R3SafeUrl);
                R3Step("JSON", R3Json);
                R3Step("提醒时间", R3Due);
                R3Step("状态文字", R3Status);
                R3Step("update.txt", R3File);
                R3Step("检查更新请求", delegate { R3Http(demoRun); });
                R3Step("数据文件夹", delegate { R3Home(demoRun); });
                R3Step("配置", R3Config);
                R3Step("开机任务", delegate { R3Startup(demoRun); });     // 放最后:中途会临时禁止本进程创建子进程
            }
            catch (Exception ex) { Check(false, "公开版新增部分:意外异常 " + R3Scrub(ex)); }
            finally
            {
                try { R3SetDemo(r3DemoFlag); } catch { }
                Environment.SetEnvironmentVariable("PROMUS_HOME", r3EnvHome);
                Environment.SetEnvironmentVariable("PROMUS_DEMO", r3EnvDemo);
                Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", envUrl);
                Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", envOff);
                WebRequest.DefaultWebProxy = proxy;
                savedUpd.Put();
                Config.Dir = savedDir; Config.Cur = savedCur; Config.NoSave = savedNoSave;
                try { Directory.Delete(r3Tmp, true); } catch { }
            }
        }

        // 每一组测试前后都回到同一个干净的起点:临时数据文件夹、没有测试用的环境变量、演示开关复原、检查更新的状态清空
        static void R3Step(string name, Action body)
        {
            R3Fresh();
            try { body(); }
            catch (Exception ex) { Check(false, name + ":意外异常 " + R3Scrub(ex)); }
            finally { R3Fresh(); }
        }

        static void R3Fresh()
        {
            R3SetDemo(r3DemoFlag);
            Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", null);
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", null);
            Environment.SetEnvironmentVariable("PROMUS_HOME", r3EnvHome);
            Environment.SetEnvironmentVariable("PROMUS_DEMO", r3EnvDemo);
            Config.Dir = r3Tmp; Config.NoSave = false;
            R3Upd.Reset();
        }

        // 临时切换 AppPaths.Demo(只改它缓存的那个字段;Demo.On 和假数据不受影响)
        static void R3SetDemo(int v)
        {
            FieldInfo f = typeof(AppPaths).GetField("demo", BindingFlags.NonPublic | BindingFlags.Static);
            if (f == null) throw new InvalidOperationException("找不到 AppPaths.demo 字段(自检要跟着改)");
            f.SetValue(null, v);
        }

        // 异常信息里可能带路径(含用户名):打印前换成占位符
        static string R3Scrub(Exception ex)
        {
            string s = ex.GetType().Name + ": " + ex.Message;
            string t = Path.GetTempPath().TrimEnd('\\'), u = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (t.Length > 0) s = s.Replace(t, "%TEMP%");
            if (u.Length > 0) s = s.Replace(u, "%USERPROFILE%");
            return s;
        }

        static string R3Q(string s)
        {
            if (s == null) return "null";
            if (s.Length > 40) s = s.Substring(0, 40) + "…";
            return "\"" + s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\0", "\\0") + "\"";
        }

        // 一组同类用例打一行:全对 = 通过;有不对的,把不对的用例列出来
        static void R3Group(string what, int n, List<string> bad)
        {
            string tail = "";
            if (bad.Count > 0)
            {
                List<string> shown = bad.Count > 8 ? bad.GetRange(0, 8) : bad;
                tail = ",不对 " + bad.Count + " 例:" + string.Join(";", shown.ToArray()) + (bad.Count > 8 ? ";…" : "");
            }
            Check(bad.Count == 0, what + "(" + n + " 例" + tail + ")");
        }

        // 检查更新的全部状态:测试前存下、测试后放回去
        sealed class R3Upd
        {
            bool auto, noPrompt; DateTime prompt, chk; string latest, url, notified, detail; UpdateResult last;

            public static R3Upd Take()
            {
                R3Upd s = new R3Upd();
                s.auto = UpdateState.Auto; s.noPrompt = UpdateState.NoPrompt; s.prompt = UpdateState.PromptUtc; s.chk = UpdateState.CheckedUtc;
                s.latest = UpdateState.Latest; s.url = UpdateState.Url; s.notified = UpdateState.Notified; s.detail = UpdateState.Detail; s.last = UpdateState.Last;
                return s;
            }

            public void Put()
            {
                UpdateState.Auto = auto; UpdateState.NoPrompt = noPrompt; UpdateState.PromptUtc = prompt; UpdateState.CheckedUtc = chk;
                UpdateState.Latest = latest; UpdateState.Url = url; UpdateState.Notified = notified; UpdateState.Detail = detail; UpdateState.Last = last;
                UpdateState.Checking = false;
            }

            public static void Reset()
            {
                UpdateState.Auto = false; UpdateState.NoPrompt = false; UpdateState.PromptUtc = DateTime.MinValue; UpdateState.CheckedUtc = DateTime.MinValue;
                UpdateState.Latest = ""; UpdateState.Url = ""; UpdateState.Notified = ""; UpdateState.Detail = ""; UpdateState.Last = UpdateResult.None;
                UpdateState.Checking = false;
            }
        }

        // ================= 版本号 =================
        static void R3Versions()
        {
            P("-- 版本号 --");
            string[,] clean = {
                { "v0.2.0", "0.2.0" }, { "V1.2.3", "1.2.3" }, { "0.2.0-beta.1", "0.2.0" }, { "v1.0.0+build.5", "1.0.0" }, { "  v1.4\r\n", "1.4" },
                { "1", "1" }, { "1.2.3.4.5", "1.2.3.4.5" }, { "v01.002.0003", "1.2.3" }, { "1.", "1" }, { "1..2", "1" }, { "1.x", "1" },
                { "2147483647.0", "2147483647.0" }, { "2147483648.0", "" }, { "99999999999999999999", "" }, { "1.99999999999", "" },
                { "", "" }, { null, "" }, { "v", "" }, { "vv1.0", "" }, { "release-1.0", "" }, { "v 1.0", "" }, { ".1", "" }, { "-1", "" },
                { "\uFF11.\uFF12", "" }, { "abc", "" }, { "\"; del *", "" }
            };
            List<string> bad = new List<string>();
            for (int i = 0; i < clean.GetLength(0); i++)
            {
                string got = UpdateChecker.CleanVersion(clean[i, 0]);
                if (got != clean[i, 1]) bad.Add(R3Q(clean[i, 0]) + "→" + R3Q(got));
            }
            R3Group("CleanVersion:v 前缀、预发布 / 构建后缀、空白、前导零、长短不一、垃圾输入、超出 int 的大数", clean.GetLength(0), bad);

            int[] p1 = UpdateChecker.Parse("v1.2.3"), p2 = UpdateChecker.Parse("1.2");
            Check(p1 != null && p1.Length == 3 && p1[0] == 1 && p1[1] == 2 && p1[2] == 3 && p2 != null && p2.Length == 2 && p2[1] == 2
                && UpdateChecker.Parse("x") == null && UpdateChecker.Parse(null) == null && UpdateChecker.Parse("2147483648") == null,
                "Parse:「v1.2.3」→ [1,2,3]、「1.2」→ [1,2];认不出 / null / 溢出 → null");

            string[,] newer = {
                { "0.2.0", "0.1.0", "1" }, { "0.1.0", "0.1.0", "0" }, { "0.1.0", "0.2.0", "0" }, { "v0.1.1", "0.1.0", "1" },
                { "0.1", "0.1.0", "0" }, { "0.1.0", "0.1", "0" }, { "0.1.0.1", "0.1", "1" }, { "0.1", "0.1.0.1", "0" },
                { "1.0", "0.99.99", "1" }, { "0.10.0", "0.9.0", "1" }, { "0.9.0", "0.10.0", "0" }, { "10", "9.9.9", "1" }, { "V2", "v1.9", "1" },
                { "0.2.0-beta.1", "0.2.0", "0" }, { "0.2.0", "0.2.0-rc.1", "0" }, { "0.2.0-beta.1", "0.1.0", "1" },
                { "garbage", "0.1.0", "0" }, { "0.2.0", "garbage", "0" }, { null, "0.1.0", "0" }, { "0.2.0", null, "0" }, { "", "", "0" },
                { "2147483647", "0.1", "1" }, { "99999999999", "0.1", "0" }
            };
            bad = new List<string>();
            for (int i = 0; i < newer.GetLength(0); i++)
            {
                bool got = UpdateChecker.IsNewer(newer[i, 0], newer[i, 1]);
                if (got != (newer[i, 2] == "1")) bad.Add(R3Q(newer[i, 0]) + " 比 " + R3Q(newer[i, 1]) + " 新?" + (got ? "是" : "否"));
            }
            R3Group("IsNewer:逐段按数字比、短的补 0、预发布后缀不算更新、认不出的一律「不新」", newer.GetLength(0), bad);

            // 随机对照:自己写一个最笨的比较,3000 对随机版本号结果必须一致;同时不可能"互相都比对方新"
            Random rnd = new Random(20261128);
            int[] pick = { 0, 1, 2, 9, 10, 11, 99, 100 };
            string[] pre = { "", "v", "V" }, suf = { "", "-beta.1", "+build", "-rc" };
            bad = new List<string>();
            for (int k = 0; k < 3000; k++)
            {
                int[] a = R3RandVer(rnd, pick), b = R3RandVer(rnd, pick);
                string sa = pre[rnd.Next(pre.Length)] + R3Join(a) + suf[rnd.Next(suf.Length)], sb2 = pre[rnd.Next(pre.Length)] + R3Join(b) + suf[rnd.Next(suf.Length)];
                bool ab = UpdateChecker.IsNewer(sa, sb2), ba = UpdateChecker.IsNewer(sb2, sa);
                if (ab != (R3Cmp(a, b) > 0) || (ab && ba) || UpdateChecker.IsNewer(sa, sa) || UpdateChecker.CleanVersion(sa) != R3Join(a))
                    bad.Add(sa + " / " + sb2);
            }
            R3Group("IsNewer / CleanVersion 随机对照(和独立实现的比较一致、不会互相都更新、自己不比自己新)", 3000, bad);
        }

        static int[] R3RandVer(Random r, int[] pick)
        {
            int[] v = new int[1 + r.Next(4)];
            for (int i = 0; i < v.Length; i++) v[i] = pick[r.Next(pick.Length)];
            return v;
        }

        static string R3Join(int[] v)
        {
            string[] s = new string[v.Length];
            for (int i = 0; i < v.Length; i++) s[i] = v[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
            return string.Join(".", s);
        }

        static int R3Cmp(int[] a, int[] b)
        {
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
                if (x != y) return x < y ? -1 : 1;
            }
            return 0;
        }

        // ================= 打开链接的白名单 / 测试用的请求地址 =================
        static void R3SafeUrl()
        {
            P("-- 打开链接的白名单 --");
            string repo = AppInfo.RepoUrl, path = "/" + AppInfo.RepoOwner + "/" + AppInfo.RepoName;
            string[] ok = {
                repo, repo + "/", AppInfo.ReleasesUrl, AppInfo.DonateUrl, repo + "/releases", repo + "/releases/tag/v0.2.0", repo + "/releases/tag/v0.2.0?x=1",
                repo.ToUpperInvariant() + "/RELEASES", "https://github.com:443" + path + "/releases"
            };
            string[] no = {
                null, "", "https://github.com", "https://github.com/", "https://github.com/a/b", "HTTPS://GITHUB.COM/a/b", "https://github.com/" + AppInfo.RepoOwner,
                repo + "Evil", repo + "-fork/releases", "https://github.com/someone/" + AppInfo.RepoName,
                repo + "/../../evil/x", repo + "/%2e%2e/%2E%2E/evil/x", repo + "/.%2e/evil", repo + "\\..\\evil", repo + "\\x",
                "https://github.com:8443" + path, "http://github.com" + path, "https://github.com@evil.example" + path, "https://x:y@github.com" + path,
                "https://evil.example" + path, "https://github.com.evil.example" + path, "https://www.github.com" + path, "https://gist.github.com" + path,
                "https://evil.example/https://github.com" + path, "https://api.github.com/repos" + path, "javascript:alert(1)", "JavaScript:alert(document.cookie)",
                "file:///C:/Windows/System32/calc.exe", "file://server/share/x.exe", "C:\\Windows\\System32\\calc.exe", "\\\\server\\share\\x.exe",
                "mailto:a@b.example", "ftp://github.com" + path, "//github.com" + path, "https:/github.com" + path,
                repo + "/a\"b", repo + "/a\" --x", repo + "/a b", " " + repo, repo + "/a\r\nb", repo + "/a\nb", repo + "/a\tb",
                "http://localhost:8080/a", "http://127.0.0.1:8080/a"
            };
            List<string> bad = new List<string>();
            foreach (string u in ok) if (!UpdateChecker.SafeUrl(u)) bad.Add(R3Q(u));
            R3Group("放行本项目在 GitHub 上的页面(仓库主页 / 发布页 / 捐赠锚点 / 默认端口,不分大小写)", ok.Length, bad);
            bad = new List<string>();
            foreach (string u in no) if (UpdateChecker.SafeUrl(u)) bad.Add(R3Q(u));
            R3Group("拒绝:别的仓库 / 前缀相同的仓库名、.. 和 %2e、反斜杠、非默认端口、http、user-info、仿冒域名、javascript: / file: / 本地路径 / UNC、引号、空白、换行;没设 PROMUS_UPDATE_URL 时本机地址也拒绝", no.Length, bad);

            Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", "http://127.0.0.1:9/");
            string[] okT = { "http://127.0.0.1:8080/a", "http://localhost:8080/a", "HTTP://LOCALHOST:1/", "http://localhost/a" };
            string[] noT = {
                "http://127.0.0.2:8080/a", "http://localhost.evil.example:80/a", "http://127.0.0.1.evil.example/", "https://evil.example/", "http://[::1]:8080/",
                "https://127.0.0.1:8080/a", "javascript:alert(1)", "http://localhost:80@evil.example/", "http://127.0.0.1:1@evil.example/x", "http://127.0.0.1:@evil.example/",
                "http://localhost:8080/../x", "http://localhost:8080/a b", "file://localhost/C:/x.exe"
            };
            bad = new List<string>();
            foreach (string u in okT) if (!UpdateChecker.SafeUrl(u)) bad.Add("该放行 " + R3Q(u));
            foreach (string u in noT) if (UpdateChecker.SafeUrl(u)) bad.Add("该拒绝 " + R3Q(u));
            Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", null);
            R3Group("设了 PROMUS_UPDATE_URL(测试用)时只多放行 http 的 127.0.0.1 / localhost(user-info 写法的「本机」也拒绝)", okT.Length + noT.Length, bad);

            // 请求地址:PROMUS_UPDATE_URL 只有指向本机 http 才生效,否则照旧用 GitHub 的接口(只算地址,不发请求)
            string[,] api = {
                { null, "" }, { "", "" }, { "http://127.0.0.1:1234/x", "=" }, { "http://localhost:1/x", "=" }, { "HTTP://LOCALHOST:2/y", "=" },
                { "https://evil.example/x", "" }, { "http://evil.example/x", "" }, { "http://127.0.0.1.evil.example/x", "" }, { "http://localhost:80@evil.example/", "" },
                { "https://127.0.0.1/x", "" }, { "http://127.0.0.2/x", "" }, { "file:///C:/x", "" }, { "garbage", "" }
            };
            bad = new List<string>();
            for (int i = 0; i < api.GetLength(0); i++)
            {
                Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", api[i, 0]);
                string got = R3ApiUrl(), want = api[i, 1] == "=" ? api[i, 0] : AppInfo.LatestApi;
                if (got != want) bad.Add(R3Q(api[i, 0]) + " → " + R3Q(got));
            }
            Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", null);
            R3Group("请求地址:PROMUS_UPDATE_URL 只认本机 http(127.0.0.1 / localhost),残留的外部地址被忽略、仍然只问 GitHub", api.GetLength(0), bad);
        }

        // UpdateChecker.ApiUrl()(私有):检查更新这次会去哪
        static string R3ApiUrl()
        {
            MethodInfo m = typeof(UpdateChecker).GetMethod("ApiUrl", BindingFlags.NonPublic | BindingFlags.Static);
            if (m == null) throw new InvalidOperationException("找不到 UpdateChecker.ApiUrl(自检要跟着改)");
            return (string)m.Invoke(null, null);
        }

        // 保险:只有请求地址确实是本机假服务器(= 当前的 PROMUS_UPDATE_URL,且是 127.0.0.1)才允许真的发请求,绝不碰真实的 GitHub
        static void R3MustBeLocal()
        {
            string env = Environment.GetEnvironmentVariable("PROMUS_UPDATE_URL"), target = R3ApiUrl();
            if (string.IsNullOrEmpty(env) || target != env || !target.StartsWith("http://127.0.0.1:", StringComparison.Ordinal))
                throw new InvalidOperationException("检查更新的地址不是本机假服务器,为了不访问真实的 GitHub,不发请求");
        }

        // ================= JSON 小解析器 =================
        static readonly object R3None = new object();

        static object R3At(object o, params object[] path)
        {
            foreach (object k in path)
            {
                Dictionary<string, object> d = o as Dictionary<string, object>;
                List<object> l = o as List<object>;
                if (k is string && d != null && d.ContainsKey((string)k)) o = d[(string)k];
                else if (k is int && l != null && (int)k < l.Count) o = l[(int)k];
                else return R3None;
            }
            return o;
        }

        // 期望抛 FormatException:抛了返回 null,否则返回实际情况
        static string R3JsonErr(string s)
        {
            try { MiniJson.Parse(s); return "没抛异常"; }
            catch (FormatException) { return null; }
            catch (Exception ex) { return ex.GetType().Name; }
        }

        static void R3Json()
        {
            P("-- JSON 小解析器 --");
            string json = "{\r\n  \"url\": \"https://api.github.com/repos/o/r/releases/1\",\r\n"
                + "  \"html_url\": \"https:\\/\\/github.com\\/o\\/r\\/releases\\/tag\\/v0.2.0\",\r\n"
                + "  \"id\": 123456789, \"tag_name\": \"v0.2.0\", \"draft\": false, \"prerelease\": false,\r\n"
                + "  \"name\": \"Promus 0.2.0 \\u2014 \\\"quoted\\\" \\\\ back\",\r\n"
                + "  \"author\": {\"login\": \"someone\", \"id\": 1, \"site_admin\": false, \"nested\": {\"deep\": [1, [2, [3, {\"x\": null}]]]}},\r\n"
                + "  \"assets\": [{\"name\": \"Promus.exe\", \"size\": 1048576, \"download_count\": 0}, {}],\r\n"
                + "  \"body\": \"line1\\r\\nline2\\t\\u4e2d\\u6587 \\ud83d\\ude00 \\b\\f\\/\",\r\n"
                + "\t\"reactions\": null, \"num\": -1.5e3, \"frac\": 0.25, \"exp\": 1E+2, \"zero\": 0, \"empty\": [ ], \"emptyObj\": { }\r\n}\r\n";
            List<string> bad = new List<string>();
            object root = null;
            try { root = MiniJson.Parse(json); } catch (Exception ex) { bad.Add("整体解析失败 " + ex.GetType().Name); }
            if (root != null)
            {
                object[][] expect = {
                    new object[] { "v0.2.0", "tag_name" },
                    new object[] { "https://github.com/o/r/releases/tag/v0.2.0", "html_url" },
                    new object[] { false, "draft" }, new object[] { false, "prerelease" },
                    new object[] { 123456789.0, "id" },
                    new object[] { "Promus 0.2.0 \u2014 \"quoted\" \\ back", "name" },
                    new object[] { "someone", "author", "login" }, new object[] { false, "author", "site_admin" },
                    new object[] { 3.0, "author", "nested", "deep", 1, 1, 0 },
                    new object[] { null, "author", "nested", "deep", 1, 1, 1, "x" },
                    new object[] { 1048576.0, "assets", 0, "size" }, new object[] { "Promus.exe", "assets", 0, "name" },
                    new object[] { "line1\r\nline2\t\u4e2d\u6587 \ud83d\ude00 \b\f/", "body" },
                    new object[] { null, "reactions" },
                    new object[] { -1500.0, "num" }, new object[] { 0.25, "frac" }, new object[] { 100.0, "exp" }, new object[] { 0.0, "zero" }
                };
                foreach (object[] e in expect)
                {
                    object[] path = new object[e.Length - 1];
                    Array.Copy(e, 1, path, 0, path.Length);
                    object got = R3At(root, path);
                    if (got == R3None || !object.Equals(got, e[0])) bad.Add(string.Join("/", Array.ConvertAll(path, delegate(object x) { return x.ToString(); })));
                }
                List<object> assets = R3At(root, "assets") as List<object>, empty = R3At(root, "empty") as List<object>;
                Dictionary<string, object> eo = R3At(root, "emptyObj") as Dictionary<string, object>, a1 = R3At(root, "assets", 1) as Dictionary<string, object>;
                if (assets == null || assets.Count != 2 || empty == null || empty.Count != 0 || eo == null || eo.Count != 0 || a1 == null || a1.Count != 0) bad.Add("数组 / 空数组 / 空对象");
            }
            object s1 = null, s2 = null, s3 = null, s4 = R3None;
            try { s1 = MiniJson.Parse(" \"x\" "); s2 = MiniJson.Parse("42"); s3 = MiniJson.Parse("true"); s4 = MiniJson.Parse("null"); } catch { }
            if (!"x".Equals(s1) || !(42.0).Equals(s2) || !true.Equals(s3) || s4 != null) bad.Add("顶层是单个值");
            R3Group("解析类似 GitHub Release 的 JSON:嵌套对象 / 数组、\\\" \\\\ \\/ \\b \\f \\n \\r \\t、\\u(含代理对)、负数 / 小数 / 指数、true / false / null", 20, bad);

            string[] badJson = {
                "", "   ", "{", "}", "[", "]", "[1,2", "[1,]", "[,1]", "[1 2]", "{\"a\":1,}", "{,}", "{\"a\" 1}", "{\"a\":}", "{a:1}", "{'a':1}",
                "{\"a\":1}x", "{\"a\":1}}", "[1]]", "{\"a\":1 \"b\":2}", "{\"a\":[}", "[{]", "[\"a\"\"b\"]",
                "\"abc", "\"abc\\", "\"\\", "\"\\u12\"", "\"\\u12", "\"\\u", "\"\\uZZZZ\"", "\"\\x41\"",
                "tru", "nul", "fals", "True", "NaN", "Infinity", "-", "+", ".", "1.2.3", "1e", "--1", "1e999", "0x10", "\u0000", "/* c */ {}", "{\"a\":1}\u0000"
            };
            bad = new List<string>();
            Stopwatch sw = Stopwatch.StartNew();
            foreach (string s in badJson) { string e = R3JsonErr(s); if (e != null) bad.Add(R3Q(s) + " " + e); }
            long ms = sw.ElapsedMilliseconds;
            if (ms > 2000) bad.Add("太慢 " + ms + "ms");
            R3Group("坏 JSON 一律抛 FormatException(没结束的字符串、截断的 \\u、多余的逗号、结尾的垃圾、认不出的值、溢出的数字……)", badJson.Length, bad);

            // 10000 层嵌套:放在大栈的线程里跑。深度限制在的话很快抛 FormatException;
            // 万一限制被改坏,这里表现为"没抛异常"(测试失败),而不是整个自检进程栈溢出
            string e1 = "没跑完", e2 = "没跑完"; long deepMs = -1;
            object ok32 = null;
            try { ok32 = MiniJson.Parse(new string('[', 32) + new string(']', 32)); } catch { }
            Thread t = new Thread(delegate()
            {
                Stopwatch w = Stopwatch.StartNew();
                e1 = R3JsonErr(new string('[', 10000) + new string(']', 10000));
                StringBuilder o = new StringBuilder();
                for (int i = 0; i < 10000; i++) o.Append("{\"a\":");
                o.Append('1');
                o.Append('}', 10000);
                e2 = R3JsonErr(o.ToString());
                deepMs = w.ElapsedMilliseconds;
            }, 64 * 1024 * 1024);
            t.IsBackground = true;
            t.Start();
            bool joined = t.Join(30000);
            Check(ok32 is List<object> && joined && e1 == null && e2 == null && deepMs >= 0 && deepMs < 2000,
                "嵌套 10000 层的数组 / 对象:很快抛 FormatException,不会栈溢出(32 层的正常解析)" + (e1 != null || e2 != null ? "(数组:" + e1 + ";对象:" + e2 + ")" : ""));

            StringBuilder wide = new StringBuilder("[");
            for (int i = 0; i < 100000; i++) wide.Append("0,");
            wide.Append("0]");
            sw = Stopwatch.StartNew();
            List<object> wl = null; string ls = null;
            try { wl = MiniJson.Parse(wide.ToString()) as List<object>; ls = MiniJson.Parse("\"" + new string('a', 1000000) + "\"") as string; } catch { }
            ms = sw.ElapsedMilliseconds;
            Check(wl != null && wl.Count == 100001 && ls != null && ls.Length == 1000000 && ms < 5000, "10 万项的数组、100 万字符的字符串:正常解析(" + ms + " ms)");
        }

        // ================= 30 天提醒 / 每天自动检查 =================
        static void R3Due()
        {
            P("-- 30 天提醒 / 每天自动检查 --");
            R3SetDemo(0);       // 纯时间判断,和演示模式无关(演示模式本身在下面单独测)
            DateTime T = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
            UpdateState.PromptUtc = T;
            Check(UpdateState.PromptDays == 30 && UpdateState.PromptDue(T.AddDays(30)) && UpdateState.PromptDue(T.AddDays(400)), "提醒:上次提醒后正好 30 天 → 该问了(更久也一样)");
            Check(!UpdateState.PromptDue(T.AddDays(29.99)) && !UpdateState.PromptDue(T.AddDays(30).AddSeconds(-1)) && !UpdateState.PromptDue(T), "提醒:29.99 天、差 1 秒满 30 天、刚提醒过 → 不问");
            Check(!UpdateState.PromptDue(T.AddDays(-1)) && !UpdateState.PromptDue(T.AddYears(-3)), "提醒:系统时间被往回调(现在早于上次提醒)→ 不问");
            UpdateState.Auto = true;
            bool a1 = !UpdateState.PromptDue(T.AddDays(365));
            UpdateState.Auto = false; UpdateState.NoPrompt = true;
            bool a2 = !UpdateState.PromptDue(T.AddDays(365));
            UpdateState.NoPrompt = false;
            Check(a1 && a2, "提醒:开了自动检查、或选了「不再提醒」→ 不问");
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "1");
            bool envOff = !UpdateChecker.Enabled() && !UpdateState.PromptDue(T.AddDays(365));
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "0");
            bool envZero = UpdateChecker.Enabled() && UpdateState.PromptDue(T.AddDays(365));
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", null);
            R3SetDemo(1);
            bool demoOff = !UpdateChecker.Enabled() && !UpdateState.PromptDue(T.AddDays(365));
            R3SetDemo(0);
            Check(envOff && envZero && demoOff, "提醒:PROMUS_NO_UPDATE_CHECK=1 或演示模式 → 不问(=0 不算关闭)");

            R3Upd.Reset();
            UpdateState.Auto = true; UpdateState.CheckedUtc = T;
            Check(UpdateState.AutoDue(T.AddHours(24)) && UpdateState.AutoDue(T.AddDays(10)), "自动检查:离上次检查满 24 小时 → 该查了");
            Check(!UpdateState.AutoDue(T.AddHours(23.99)) && !UpdateState.AutoDue(T), "自动检查:不到 24 小时 → 不查");
            Check(UpdateState.AutoDue(T.AddDays(-2)) && !UpdateState.AutoDue(T.AddHours(-12)), "自动检查:系统时间往回调超过 1 天 → 重新查;只回调十几个小时 → 等着");
            UpdateState.CheckedUtc = DateTime.MinValue;
            bool never = UpdateState.AutoDue(T);
            UpdateState.Checking = true;
            bool busy = !UpdateState.AutoDue(T.AddDays(10));
            UpdateState.Checking = false;
            Check(never && busy, "自动检查:从没查过 → 该查;正在查 → 不重复发");
            UpdateState.Auto = false;
            bool off = !UpdateState.AutoDue(T.AddDays(10));
            UpdateState.Auto = true;
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "1");
            bool env2 = !UpdateState.AutoDue(T.AddDays(10));
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", null);
            R3SetDemo(1);
            bool demo2 = !UpdateState.AutoDue(T.AddDays(10));
            R3SetDemo(0);
            Check(off && env2 && demo2, "自动检查:没打开、PROMUS_NO_UPDATE_CHECK=1、演示模式 → 都不查");
        }

        // ================= 状态文字 =================
        static void R3Status()
        {
            P("-- 状态文字 --");
            R3SetDemo(0);
            string v = AppInfo.Version;
            int[] cur = UpdateChecker.Parse(v);
            string newer = (cur[0] + 1) + ".0.0";
            DateTime when = new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            string stamp = "(上次检查:" + when.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ")";
            List<string> bad = new List<string>();
            int n = 0;

            R3Upd.Reset(); n++;
            R3Expect(bad, "没查过", UpdateState.StatusText(), "还没检查过。");
            R3Upd.Reset(); UpdateState.CheckedUtc = when; n++;
            R3Expect(bad, "查过(没有结果)", UpdateState.StatusText(), "已是最新版本(" + v + ")。" + stamp);
            R3Upd.Reset(); UpdateState.Last = UpdateResult.UpToDate; UpdateState.CheckedUtc = when; UpdateState.Latest = v; n++;
            R3Expect(bad, "已是最新", UpdateState.StatusText(), "已是最新版本(" + v + ")。" + stamp);
            R3Upd.Reset(); UpdateState.Last = UpdateResult.Newer; UpdateState.Latest = newer; UpdateState.CheckedUtc = when; n++;
            R3Expect(bad, "有新版本", UpdateState.StatusText(), "有新版本 " + newer + ",当前 " + v + "。" + stamp);
            UpdateState.Last = UpdateResult.Failed; UpdateState.Detail = "network"; n++;
            R3Expect(bad, "有新版本 + 后来失败", UpdateState.StatusText(), "有新版本 " + newer + ",当前 " + v + "。" + stamp);
            string[] codes = { "network", "rate-limit", "bad-response", "http-503", "", "weird" };
            foreach (string c in codes)
            {
                R3Upd.Reset(); UpdateState.Last = UpdateResult.Failed; UpdateState.Detail = c; n++;
                R3Expect(bad, "失败 " + c, UpdateState.StatusText(), "检查失败:" + UpdateState.FailText(c) + "。");
            }
            R3Upd.Reset(); UpdateState.Checking = true; n++;
            R3Expect(bad, "正在查", UpdateState.StatusText(), "正在检查…");
            UpdateState.Checking = false;
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "1"); n++;
            R3Expect(bad, "环境变量关闭", UpdateState.StatusText(), "已用环境变量关闭检查更新。");
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", null);
            R3SetDemo(1); n++;
            R3Expect(bad, "演示模式", UpdateState.StatusText(), "演示模式不联网,不检查更新。");
            R3SetDemo(0);
            R3Group("StatusText:没查过 / 已是最新 / 有新版本(之后失败也继续显示)/ 各种失败 / 正在查 / 被环境变量关闭 / 演示模式", n, bad);

            // FailText:每种已知原因各有自己的说法,认不出的统一成"未知原因";HTTP 错误码要带出来
            string net = UpdateState.FailText("network"), rl = UpdateState.FailText("rate-limit"), br = UpdateState.FailText("bad-response"), unk = UpdateState.FailText("weird");
            Check(net != rl && rl != br && net != br && net != unk && rl != unk && br != unk && UpdateState.FailText("") == unk && UpdateState.FailText("no-release") == unk
                && UpdateState.FailText("http-500").Contains("500") && UpdateState.FailText("http-500") != unk,
                "FailText:没网 / 限流 / 内容看不懂 / HTTP 错误码各不相同,其余算未知原因");
        }

        static void R3Expect(List<string> bad, string label, string got, string want)
        {
            if (got != want) bad.Add(label + " = " + R3Q(got));
        }

        // ================= update.txt =================
        static void R3File()
        {
            P("-- update.txt 读写(在临时文件夹)--");
            R3SetDemo(0);       // 演示模式下 Save 不落盘;这里测正常情况(演示模式在最后单独测)
            string dir = Path.Combine(r3Tmp, "upd1"), file = Path.Combine(dir, "update.txt");
            Config.Dir = dir;
            DateTime a = DateTime.UtcNow;
            UpdateState.Load();
            DateTime b = DateTime.UtcNow;
            Check(UpdateState.PromptUtc >= a && UpdateState.PromptUtc <= b && File.Exists(file) && !UpdateState.Auto && !UpdateState.NoPrompt
                && !UpdateState.PromptDue(b) && UpdateState.PromptDue(b.AddDays(30)),
                "第一次启动(没有 update.txt):从现在开始数 30 天(第一次打开不打扰),并建好记录文件");

            DateTime p = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234567), c = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc).AddTicks(7654321);
            string page = AppInfo.RepoUrl + "/releases/tag/v0.3.1";
            UpdateState.Auto = true; UpdateState.NoPrompt = true; UpdateState.PromptUtc = p; UpdateState.Latest = "0.3.1"; UpdateState.Url = page; UpdateState.Notified = "0.3.0"; UpdateState.CheckedUtc = c;
            UpdateState.Save();
            R3Upd.Reset();
            UpdateState.Load();
            Check(UpdateState.Auto && UpdateState.NoPrompt && UpdateState.PromptUtc == p && UpdateState.Latest == "0.3.1" && UpdateState.Url == page && UpdateState.Notified == "0.3.0" && UpdateState.CheckedUtc == c,
                "往返:自动检查、不再提醒、提醒时间、最新版本、更新页面、已弹过气泡的版本、检查时间都原样读回");

            File.WriteAllText(file, "garbage line\r\n=novalue\r\nauto\r\nnoprompt=yes\r\nprompted=abc\r\nprompted=-5\r\nlatest=v0.3.0-beta.2\r\n"
                + "url=javascript:alert(1)\r\nurl=https://evil.example/x\r\nurl=http://127.0.0.1:1/x\r\nurl=https://github.com/o/r/releases\r\nurl=" + AppInfo.RepoUrl + "/../x\r\nnotified=<script>\r\n"
                + "checked=99999999999999999999\r\nchecked=3155378975999999999\r\nunknown=1\r\n   auto  =  1  \r\n\0\0\0\r\n", new UTF8Encoding(false));
            R3Upd.Reset();
            a = DateTime.UtcNow;
            UpdateState.Load();
            Check(UpdateState.Auto && !UpdateState.NoPrompt && UpdateState.Latest == "0.3.0" && UpdateState.Url == "" && UpdateState.Notified == "" && UpdateState.CheckedUtc == DateTime.MinValue
                && UpdateState.PromptUtc >= a && UpdateState.PromptUtc <= DateTime.UtcNow,
                "坏行被忽略:没有等号、认不出的值、越界的时间、不安全的链接都不采用;没有有效的提醒时间 → 从现在开始数");

            File.WriteAllText(file, "auto=1\r\nlatest=0.4.0\r\n", new UTF8Encoding(true));
            R3Upd.Reset();
            UpdateState.Load();
            bool bom = UpdateState.Auto && UpdateState.Latest == "0.4.0";
            byte[] junk = new byte[4096];
            new Random(7).NextBytes(junk);
            File.WriteAllBytes(file, junk);
            R3Upd.Reset();
            a = DateTime.UtcNow;
            UpdateState.Load();
            Check(bom && UpdateState.PromptUtc >= a && !UpdateState.Auto, "带 BOM 的 UTF-8(记事本另存)能读;整个文件是乱码也不出错,当作没有记录");

            DateTime now = DateTime.UtcNow;
            File.WriteAllText(file, "prompted=" + now.AddDays(10).Ticks + "\r\n");
            R3Upd.Reset();
            UpdateState.Load();
            bool clamped = UpdateState.PromptUtc >= now && UpdateState.PromptUtc <= DateTime.UtcNow;
            File.WriteAllText(file, "prompted=" + now.AddHours(12).Ticks + "\r\n");
            R3Upd.Reset();
            UpdateState.Load();
            Check(clamped && UpdateState.PromptUtc == now.AddHours(12), "记录里的提醒时间在未来 10 天(系统时间被往回调过)→ 改成现在;只超前 12 小时 → 保留");

            // 文件暂时读不了(被杀毒 / 同步软件独占):不能当成"从没提醒过"一启动就弹提醒(弹完 Save 还会把用户选的「不再提醒」冲掉)
            File.WriteAllText(file, "auto=0\r\nnoprompt=1\r\nprompted=" + DateTime.UtcNow.Ticks + "\r\n");
            R3Upd.Reset();
            a = DateTime.UtcNow;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) UpdateState.Load();
            Check(UpdateState.PromptUtc >= a && !UpdateState.PromptDue(DateTime.UtcNow), "update.txt 暂时读不了(被别的程序独占):不当成从没提醒过,不会一启动就弹提醒");

            // Config.NoSave(截图 / 界面自检)和演示模式:读可以,但一个字节都不写
            string dir2 = Path.Combine(r3Tmp, "upd2");
            Config.Dir = dir2; Config.NoSave = true;
            R3Upd.Reset();
            a = DateTime.UtcNow;
            UpdateState.Load();
            bool noFirst = !Directory.Exists(dir2) && UpdateState.PromptUtc >= a;
            Config.Dir = dir;
            File.WriteAllText(file, "auto=0\r\n");
            UpdateState.Auto = true; UpdateState.Latest = "9.9.9";
            UpdateState.Save();
            bool noSave = File.ReadAllText(file) == "auto=0\r\n";
            Config.NoSave = false;
            Check(noFirst && noSave, "Config.NoSave:第一次启动也不建文件,Save 不改已有的 update.txt");
            R3SetDemo(1);
            UpdateState.Save();
            bool demoSave = File.ReadAllText(file) == "auto=0\r\n";
            string dir3 = Path.Combine(r3Tmp, "upd3");
            Config.Dir = dir3;
            R3Upd.Reset();
            UpdateState.Load();
            R3SetDemo(0);
            Check(demoSave && !Directory.Exists(dir3), "演示模式:Save 不改已有的 update.txt,第一次启动也不建文件");
        }

        // ================= 检查更新:对本机假服务器的完整请求 =================
        // 一个极简的 HTTP 服务器(TcpListener,只听 127.0.0.1,不需要管理员权限、不需要 URL ACL,也不会触发防火墙提示)
        sealed class R3Server : IDisposable
        {
            public const int Normal = 0, CloseNow = 1, StallHead = 2, StallBody = 3;
            readonly TcpListener listener;
            readonly object gate = new object();
            volatile bool stopped;
            int status = 200, mode, hits;
            string body = "", head = "";

            public R3Server()
            {
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                Thread t = new Thread(AcceptLoop);
                t.IsBackground = true; t.Name = "Promus.SelfTest.FakeGitHub";
                t.Start();
            }

            public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
            public string Url { get { return "http://127.0.0.1:" + Port + "/repos/o/r/releases/latest"; } }
            public int Hits { get { lock (gate) return hits; } }
            public string Head { get { lock (gate) return head; } }

            public void Set(int st, string b, int m)
            {
                lock (gate) { status = st; body = b ?? ""; mode = m; hits = 0; head = ""; }
            }

            void AcceptLoop()
            {
                while (!stopped)
                {
                    TcpClient c;
                    try { c = listener.AcceptTcpClient(); }
                    catch { return; }
                    Thread t = new Thread(delegate() { Serve(c); });
                    t.IsBackground = true;
                    t.Start();
                }
            }

            void Serve(TcpClient c)
            {
                try
                {
                    using (c)
                    {
                        c.ReceiveTimeout = 5000; c.SendTimeout = 5000;
                        NetworkStream ns = c.GetStream();
                        string h = ReadHead(ns);
                        int st, m; string b;
                        lock (gate) { hits++; head = h; st = status; m = mode; b = body; }
                        if (m == CloseNow) return;
                        if (m == StallHead) { Hold(15000); return; }
                        byte[] data = Encoding.UTF8.GetBytes(b);
                        byte[] hb = Encoding.ASCII.GetBytes("HTTP/1.1 " + st + " " + Reason(st) + "\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: "
                            + (m == StallBody ? data.Length + 1000 : data.Length) + "\r\nConnection: close\r\n\r\n");
                        ns.Write(hb, 0, hb.Length);
                        ns.Write(data, 0, data.Length);
                        ns.Flush();
                        if (m == StallBody) { Hold(15000); return; }
                        c.Client.Shutdown(SocketShutdown.Send);         // 等对方读完再关,免得没读的数据被冲掉
                        byte[] tmp = new byte[4096];
                        while (ns.Read(tmp, 0, tmp.Length) > 0) { }
                    }
                }
                catch { }
            }

            void Hold(int ms)
            {
                Stopwatch sw = Stopwatch.StartNew();
                while (!stopped && sw.ElapsedMilliseconds < ms) Thread.Sleep(50);
            }

            static string ReadHead(NetworkStream ns)
            {
                StringBuilder s = new StringBuilder();
                byte[] buf = new byte[2048];
                try
                {
                    while (s.Length < 65536)
                    {
                        int n = ns.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        s.Append(Encoding.ASCII.GetString(buf, 0, n));
                        if (s.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0) break;
                    }
                }
                catch { }
                return s.ToString();
            }

            static string Reason(int st)
            {
                switch (st)
                {
                    case 200: return "OK";
                    case 403: return "Forbidden";
                    case 404: return "Not Found";
                    case 429: return "Too Many Requests";
                    case 500: return "Internal Server Error";
                    default: return "Status";
                }
            }

            public void Dispose()
            {
                stopped = true;
                try { listener.Stop(); } catch { }
            }
        }

        static string R3Release(string tag, string html, bool draft, bool pre)
        {
            return "{\"url\":\"https://api.github.com/repos/o/r/releases/1\",\"html_url\":" + (html == null ? "null" : "\"" + html + "\"")
                + ",\"id\":1,\"tag_name\":\"" + tag + "\",\"name\":\"Promus " + tag + "\",\"draft\":" + (draft ? "true" : "false") + ",\"prerelease\":" + (pre ? "true" : "false")
                + ",\"assets\":[{\"name\":\"Promus.exe\",\"size\":525312}],\"body\":\"\\u66f4\\u65b0\\u8bf4\\u660e\"}";
        }

        static UpdateResult R3Get(R3Server srv, int status, string body, int mode, out long ms)
        {
            srv.Set(status, body, mode);
            R3MustBeLocal();
            Stopwatch sw = Stopwatch.StartNew();
            UpdateResult r = UpdateChecker.CheckBlocking();
            ms = sw.ElapsedMilliseconds;
            return r;
        }

        static string R3Header(string head, string name)
        {
            foreach (string line in head.Split(new string[] { "\r\n" }, StringSplitOptions.None))
            {
                int c = line.IndexOf(':');
                if (c > 0 && string.Equals(line.Substring(0, c).Trim(), name, StringComparison.OrdinalIgnoreCase)) return line.Substring(c + 1).Trim();
            }
            return null;
        }

        static List<string> R3ExtraHeaders(string head)
        {
            List<string> r = new List<string>();
            string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                string n = c > 0 ? lines[i].Substring(0, c).Trim().ToLowerInvariant() : lines[i];
                if (n != "host" && n != "user-agent" && n != "accept" && n != "connection") r.Add(n);
            }
            return r;
        }

        static void R3Http(bool demoRun)
        {
            P("-- 检查更新:对本机假服务器的完整请求 --");
            using (R3Server srv = new R3Server())
            {
                Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", srv.Url);
                WebRequest.DefaultWebProxy = null;      // 不走系统代理:只测 Promus 自己的逻辑
                int[] cur = UpdateChecker.Parse(AppInfo.Version);
                string newer = (cur[0] + 1) + ".0.0", page = AppInfo.RepoUrl + "/releases/tag/v" + newer;
                R3MustBeLocal();
                long ms; UpdateResult r;
                if (demoRun)
                {
                    r = R3Get(srv, 200, R3Release("v" + newer, page, false, false), R3Server.Normal, out ms);
                    bool started = UpdateChecker.CheckAsync(0, null);
                    Thread.Sleep(300);
                    Check(r == UpdateResult.Disabled && !started && srv.Hits == 0 && UpdateState.Latest.Length == 0 && UpdateState.CheckedUtc == DateTime.MinValue,
                        "演示模式:检查更新直接返回「已关闭」,后台检查也不启动,假服务器一次请求都没收到");
                    P("  [跳过] 演示模式不联网:对假服务器的完整请求只在非演示模式的自检里跑");
                    return;
                }

                string dir = Path.Combine(r3Tmp, "http"), file = Path.Combine(dir, "update.txt");
                Config.Dir = dir;

                // 1. 有新版本
                DateTime t0 = DateTime.UtcNow;
                r = R3Get(srv, 200, R3Release("v" + newer, page, false, false), R3Server.Normal, out ms);
                DateTime t1 = DateTime.UtcNow;
                string saved = File.Exists(file) ? File.ReadAllText(file) : "";
                Check(r == UpdateResult.Newer && UpdateState.Last == UpdateResult.Newer && UpdateState.Latest == newer && UpdateState.Available && UpdateState.Url == page && UpdateState.PageUrl == page
                    && UpdateState.Detail.Length == 0 && UpdateState.CheckedUtc >= t0 && UpdateState.CheckedUtc <= t1 && !UpdateState.Checking,
                    "有新版本 v" + newer + ":结果是「有新版本」,记下版本号、GitHub 页面和检查时间,小红点的条件成立");
                Check(saved.Contains("latest=" + newer) && saved.Contains("url=" + page), "检查完写进 update.txt(临时数据文件夹)");
                string head = srv.Head;
                List<string> extra = R3ExtraHeaders(head);
                Check(srv.Hits == 1 && head.StartsWith("GET /repos/o/r/releases/latest HTTP/1.1\r\n", StringComparison.Ordinal)
                    && R3Header(head, "user-agent") == "Promus/" + AppInfo.Version && R3Header(head, "accept") == "application/vnd.github+json" && extra.Count == 0,
                    "只发一个 GET;请求头只有 Host / User-Agent(Promus/" + AppInfo.Version + ")/ Accept / Connection,不带别的数据" + (extra.Count > 0 ? "(多了:" + string.Join(",", extra.ToArray()) + ")" : ""));

                // 2. 失败不会抹掉已经知道的新版本
                r = R3Get(srv, 500, "{\"message\":\"boom\"}", R3Server.Normal, out ms);
                Check(r == UpdateResult.Failed && UpdateState.Detail == "http-500" && UpdateState.Latest == newer && UpdateState.Available, "之后一次失败(500):不抹掉已经知道的新版本,小红点还在");

                // 3. 同版本 / 旧版本
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v" + AppInfo.Version, page, false, false), R3Server.Normal, out ms);
                bool same = r == UpdateResult.UpToDate && UpdateState.Latest == AppInfo.Version && !UpdateState.Available;
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v0.0.0", page, false, false), R3Server.Normal, out ms);
                Check(same && r == UpdateResult.UpToDate && UpdateState.Latest == "0.0.0" && !UpdateState.Available, "同版本 / 更旧的版本:已是最新,没有小红点");

                // 4. 草稿 / 预发布
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v" + newer, page, true, false), R3Server.Normal, out ms);
                bool draft = r == UpdateResult.UpToDate && UpdateState.Latest == "" && UpdateState.Url == "" && !UpdateState.Available && UpdateState.CheckedUtc != DateTime.MinValue;
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v" + newer, page, false, true), R3Server.Normal, out ms);
                Check(draft && r == UpdateResult.UpToDate && UpdateState.Latest == "" && !UpdateState.Available, "草稿 / 预发布的新版本:不提醒(当作已是最新,版本号不记)");

                // 5. 404 / 403 / 429 / 500 / 502
                R3Upd.Reset();
                r = R3Get(srv, 404, "{\"message\":\"Not Found\"}", R3Server.Normal, out ms);
                Check(r == UpdateResult.UpToDate && UpdateState.Detail == "no-release" && UpdateState.CheckedUtc != DateTime.MinValue && File.Exists(file),
                    "404(仓库还没发过 Release):不算出错,当作已是最新");
                List<string> bad = new List<string>();
                int[] codes = { 403, 429, 500, 502 };
                string[] want = { "rate-limit", "rate-limit", "http-500", "http-502" };
                for (int i = 0; i < codes.Length; i++)
                {
                    R3Upd.Reset();
                    r = R3Get(srv, codes[i], "{\"message\":\"x\"}", R3Server.Normal, out ms);
                    if (r != UpdateResult.Failed || UpdateState.Detail != want[i] || UpdateState.CheckedUtc != DateTime.MinValue || UpdateState.Latest != "")
                        bad.Add(codes[i] + " → " + r + "/" + UpdateState.Detail);
                }
                R3Group("403 / 429 → 限流,500 / 502 → 带错误码的失败;失败不更新检查时间", codes.Length, bad);

                // 6. 返回内容不对
                string big = "{\"tag_name\":\"v" + newer + "\",\"html_url\":\"" + page + "\",\"body\":\"" + new string('x', 300 * 1024) + "\"}";
                string[] junk = { "<html>rate limited</html>", "", "{\"name\":\"no tag\"}", "[{\"tag_name\":\"v" + newer + "\"}]", "{\"tag_name\":12}", "{\"tag_name\":\"nightly\"}",
                    "{\"tag_name\":\"v" + newer + "\"", big };
                bad = new List<string>();
                long bigMs = 0;
                for (int i = 0; i < junk.Length; i++)
                {
                    R3Upd.Reset();
                    r = R3Get(srv, 200, junk[i], R3Server.Normal, out ms);
                    if (junk[i] == big) bigMs = ms;
                    if (r != UpdateResult.Failed || UpdateState.Detail != "bad-response" || UpdateState.Latest != "" || UpdateState.CheckedUtc != DateTime.MinValue)
                        bad.Add("#" + i + " → " + r + "/" + UpdateState.Detail);
                }
                if (bigMs > 15000) bad.Add("超长内容用了 " + bigMs + "ms");
                R3Group("返回的不是 Release(HTML、空、没有 tag_name、数组、tag 不是字符串 / 认不出、JSON 截断、超过 256K 字符):失败(内容看不懂),不记版本", junk.Length, bad);
                string fine = "{\"tag_name\":\"v" + newer + "\",\"html_url\":\"" + page + "\",\"body\":\"" + new string('y', 200 * 1024) + "\"}";
                R3Upd.Reset();
                r = R3Get(srv, 200, fine, R3Server.Normal, out ms);
                Check(r == UpdateResult.Newer && UpdateState.Latest == newer, "200K 字符的 Release 说明(256K 以内):照常读完");

                // 7. 不是本项目 GitHub 页面的链接不能记
                string[] unsafeUrls = { "\"https://evil.example/promus.exe\"", "\"javascript:alert(1)\"", "\"https://github.com.evil.example/x\"", "\"http://github.com/x\"", "\"file:///C:/x.exe\"",
                    "\"https://github.com/o/r/releases/tag/v" + newer + "\"", "\"" + AppInfo.RepoUrl + "Evil/releases\"", "\"" + AppInfo.RepoUrl + "/../../evil\"", "12345", "null" };
                bad = new List<string>();
                foreach (string u in unsafeUrls)
                {
                    R3Upd.Reset();
                    UpdateState.Url = "https://github.com/old/page";
                    string body = "{\"tag_name\":\"v" + newer + "\",\"html_url\":" + u + ",\"draft\":false,\"prerelease\":false}";
                    r = R3Get(srv, 200, body, R3Server.Normal, out ms);
                    if (r != UpdateResult.Newer || UpdateState.Url != "" || UpdateState.PageUrl != AppInfo.ReleasesUrl) bad.Add(u + " → " + R3Q(UpdateState.Url));
                }
                R3Upd.Reset();
                r = R3Get(srv, 200, "{\"tag_name\":\"v" + newer + "\"}", R3Server.Normal, out ms);
                if (r != UpdateResult.Newer || UpdateState.Url != "" || UpdateState.PageUrl != AppInfo.ReleasesUrl) bad.Add("没有 html_url");
                R3Group("html_url 不是本项目在 GitHub 上的页面(别的域名、仿冒域名、别的仓库、..、javascript:、http、file:、不是字符串、没有):不记,「前往更新页面」用程序自己的发布页", unsafeUrls.Length + 1, bad);

                // 8. 连不上 / 服务器不说话
                R3Upd.Reset();
                r = R3Get(srv, 200, "", R3Server.CloseNow, out ms);
                bool closed = r == UpdateResult.Failed && UpdateState.Detail == "network";
                TcpListener tl = new TcpListener(IPAddress.Loopback, 0);
                tl.Start();
                int dead = ((IPEndPoint)tl.LocalEndpoint).Port;
                tl.Stop();
                Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", "http://127.0.0.1:" + dead + "/x");
                R3Upd.Reset();
                R3MustBeLocal();
                Stopwatch sw = Stopwatch.StartNew();
                r = UpdateChecker.CheckBlocking();
                long refusedMs = sw.ElapsedMilliseconds;
                Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", srv.Url);
                Check(closed && r == UpdateResult.Failed && UpdateState.Detail == "network" && refusedMs < 15000 && !UpdateState.Checking,
                    "服务器一句话不说就断开、端口没人听:失败(连不上),不卡住(" + refusedMs + " ms)");
                R3Upd.Reset();
                r = R3Get(srv, 200, "", R3Server.StallHead, out ms);
                Check(r == UpdateResult.Failed && UpdateState.Detail == "network" && ms >= 8000 && ms <= 20000 && !UpdateState.Checking,
                    "服务器接了连接一直不回:约 10 秒超时,失败(连不上)(" + ms + " ms)");
                R3Upd.Reset();
                r = R3Get(srv, 200, "{\"tag_name\":", R3Server.StallBody, out ms);
                string stallDetail = UpdateState.Detail;
                Check(r == UpdateResult.Failed && (stallDetail == "network" || stallDetail == "bad-response") && ms <= 20000 && !UpdateState.Checking && UpdateState.Latest == "",
                    "服务器回了一半就不动了:读超时,失败(" + stallDetail + ",用了 " + ms + " ms)");

                // 9. 被环境变量关掉
                Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "1");
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v" + newer, page, false, false), R3Server.Normal, out ms);
                bool started2 = UpdateChecker.CheckAsync(0, null);
                Thread.Sleep(300);
                Check(r == UpdateResult.Disabled && !started2 && srv.Hits == 0 && UpdateState.CheckedUtc == DateTime.MinValue, "PROMUS_NO_UPDATE_CHECK=1:直接返回「已关闭」,后台检查不启动,一次请求都不发");
                Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", null);

                // 10. 后台检查:回调拿到结果;正在查的时候再叫一次会被忽略
                R3Upd.Reset();
                srv.Set(200, R3Release("v" + newer, page, false, false), R3Server.Normal);
                UpdateResult got = UpdateResult.None;
                ManualResetEvent done = new ManualResetEvent(false);
                R3MustBeLocal();
                bool first = UpdateChecker.CheckAsync(0, delegate(UpdateResult x) { got = x; done.Set(); });
                bool second = UpdateChecker.CheckAsync(0, null);
                bool finished = done.WaitOne(15000);
                Thread.Sleep(50);
                Check(first && !second && finished && got == UpdateResult.Newer && !UpdateState.Checking && srv.Hits == 1,
                    "后台检查(CheckAsync):回调拿到「有新版本」;正在查时再点一次被忽略,只发一个请求");
                done.Close();
            }
        }

        // ================= 数据文件夹的选择顺序 =================
        // 在新的 AppDomain 里算 AppPaths.Home:那边的 exe 目录是我们指定的临时文件夹(放一份 exe 副本,可以带 portable.txt),
        // 静态字段也是新的,所以能测到 portable.txt 和 %APPDATA% 这两档;只算路径,不建任何文件夹
        static class R3Probe
        {
            public static void Home()
            {
                AppDomain.CurrentDomain.SetData("promus.home", AppPaths.Home + "|" + (AppPaths.Portable ? "1" : "0"));
            }
        }

        static string R3HomeIn(string dir)
        {
            AppDomainSetup setup = new AppDomainSetup();
            setup.ApplicationBase = dir;
            AppDomain d = AppDomain.CreateDomain("promus-home-probe", null, setup);
            try
            {
                d.DoCallBack(R3Probe.Home);
                return d.GetData("promus.home") as string;
            }
            finally { AppDomain.Unload(d); }
        }

        static void R3Home(bool demoRun)
        {
            P("-- 数据文件夹的选择顺序 --");
            Assembly me = Assembly.GetExecutingAssembly();
            string exeName = me.GetName().Name + ".exe";
            string dirP = Path.Combine(r3Tmp, "home-portable"), dirN = Path.Combine(r3Tmp, "home-installed");
            Directory.CreateDirectory(dirP); Directory.CreateDirectory(dirN);
            File.Copy(me.Location, Path.Combine(dirP, exeName), true);
            File.Copy(me.Location, Path.Combine(dirN, exeName), true);
            File.WriteAllText(Path.Combine(dirP, "portable.txt"), "");
            string fromEnv = Path.Combine(r3Tmp, "home-from-env");
            string demoHome = Path.Combine(Path.GetTempPath(), "Promus-demo");
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.Name);
            bool appDataBefore = Directory.Exists(appData);      // 只看在不在,不建、不读里面的东西

            string envDemo = Path.Combine(fromEnv, "Promus-demo");
            Environment.SetEnvironmentVariable("PROMUS_HOME", fromEnv);
            Environment.SetEnvironmentVariable("PROMUS_DEMO", null);
            string h1 = R3HomeIn(dirP);
            if (!demoRun)
            {
                Check(h1 == fromEnv + "|1", "① 设了 PROMUS_HOME 就用它(哪怕 exe 旁边有 portable.txt)");
                Environment.SetEnvironmentVariable("PROMUS_DEMO", "1");
                string h1d = R3HomeIn(dirP);
                Environment.SetEnvironmentVariable("PROMUS_HOME", null);
                string h2 = R3HomeIn(dirP), h2n = R3HomeIn(dirN);
                Environment.SetEnvironmentVariable("PROMUS_DEMO", null);
                Check(h1d == envDemo + "|1" && h2 == demoHome + "|1" && h2n == demoHome + "|0",
                    "② 演示模式(PROMUS_DEMO=1)永远用单独的 Promus-demo 子文件夹:在 PROMUS_HOME 下面,没设就在临时文件夹下面;排在 portable.txt 和 %APPDATA% 前面");
                string h3 = R3HomeIn(dirP);
                Check(h3 == Path.Combine(dirP, "data") + "|1", "③ exe 旁边有 portable.txt:用 exe 旁边的 data\\(便携模式)");
                string h4 = R3HomeIn(dirN);
                Check(h4 == appData + "|0", "④ 都没有:%APPDATA%\\" + AppInfo.Name + "(只比较算出来的路径)");
            }
            else
            {
                Environment.SetEnvironmentVariable("PROMUS_HOME", null);
                string h2 = R3HomeIn(dirP), h4 = R3HomeIn(dirN);
                Check(h1 == envDemo + "|1" && h2 == demoHome + "|1" && h4 == demoHome + "|0",
                    "① ② 演示模式(命令行 --demo):永远用单独的 Promus-demo 子文件夹(设了 PROMUS_HOME 就在它下面,没设在临时文件夹下面),不写进 PROMUS_HOME 本身、portable 的 data\\ 或 %APPDATA%");
                P("  [跳过] 非演示模式下 PROMUS_HOME / portable.txt / %APPDATA% 这三档在非演示模式的自检里测(--demo 在命令行上,进程里改不掉)");
            }
            Check(!Directory.Exists(Path.Combine(dirP, "data")) && Directory.Exists(appData) == appDataBefore,
                "只算路径不建文件夹:便携模式的 data\\ 没有被建出来,%APPDATA%\\" + AppInfo.Name + " 前后一样");
        }

        // ================= 配置 Promus.ini =================
        static void R3Config()
        {
            P("-- 配置 Promus.ini(在临时文件夹)--");
            string d1 = Path.Combine(r3Tmp, "cfg\\a\\b");
            Config.Dir = d1;
            new Config().Save();
            Check(File.Exists(Path.Combine(d1, Config.AppName + ".ini")), "Save 会先建好还不存在的数据文件夹(多级)");

            string d2 = Path.Combine(r3Tmp, "cfg2");
            Config.Dir = d2; Config.NoSave = true;
            Config c0 = new Config(); c0.SampleMs = 2000;
            c0.Save();
            bool noDir = !Directory.Exists(d2);
            Config.Dir = d1;
            string before = File.ReadAllText(Config.FilePath);
            c0.Save();
            bool same = File.ReadAllText(Config.FilePath) == before;
            Config.NoSave = false;
            Check(noDir && same, "Config.NoSave:Save 什么都不写(不建文件夹,也不改已有的 Promus.ini)");

            // 每一项设置都改成非默认值,存了再读回来必须一样(新加的设置忘了写进 Load / Save 会在这里露出来)
            Dictionary<string, int> ints = new Dictionary<string, int> {
                { "SampleMs", 2000 }, { "CardStyle", 0 }, { "MiniOpacity", 55 }, { "MiniX", -1234 }, { "MiniY", 567 }, { "RunawayMin", 45 },
                { "VramMs", 5000 }, { "PowerMs", 4000 }, { "NvmlMs", 6000 }, { "ProcMs", 15000 }, { "HiddenMs", 9000 }, { "ThermalMs", 7000 },
                { "FanMs", 8000 }, { "IoMs", 3000 }, { "MiniTier", 2 }, { "MiniW", 640 }, { "MiniH", 480 }, { "AutoAvailPct", 17 },
                { "AutoCommitPct", 77 }, { "AutoHoldSec", 33 }, { "AutoCooldownSec", 900 }, { "AutoProfile", 2 }, { "TrimMinMB", 333 },
                { "TrimBudgetMB", 3000 }, { "LeakMBPerMin", 9 }
            };
            Dictionary<string, string> strs = new Dictionary<string, string> {
                { "OvHideText", "io,gpu" }, { "OvOrderText", "gpu,mem,cpu" }, { "OvSizeText", "gpu:2:300,mem:1:0" }, { "MiniOrderText", "gpu,pf,cpu" },
                { "ProtectText", "keep.exe,other.exe" }, { "GamesText", "game.exe" }, { "KeepGpuText", "llm.exe,python.exe" }
            };
            Config def = new Config(), c = new Config();
            List<string> guessed = new List<string>();
            List<FieldInfo> fields = new List<FieldInfo>();
            foreach (FieldInfo f in typeof(Config).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (f.IsInitOnly) continue;
                if (f.FieldType == typeof(bool)) f.SetValue(c, !(bool)f.GetValue(def));
                else if (f.FieldType == typeof(int))
                {
                    int v;
                    if (!ints.TryGetValue(f.Name, out v)) { v = (int)f.GetValue(def) + 1; guessed.Add(f.Name); }
                    f.SetValue(c, v);
                }
                else if (f.FieldType == typeof(string))
                {
                    string v;
                    if (!strs.TryGetValue(f.Name, out v)) { v = "r3-" + f.Name.ToLowerInvariant(); guessed.Add(f.Name); }
                    f.SetValue(c, v);
                }
                else continue;
                fields.Add(f);
            }
            ProcRule rule = new ProcRule();
            rule.Name = "r3test.exe"; rule.MemPrio = 2; rule.PriClass = 4; rule.WsMaxMB = 777; rule.WsHard = true; rule.Eco = 3; rule.TrimOverMB = 555; rule.IoPrio = 1; rule.Affinity = 4;
            c.Rules.Add(rule);
            c.RebuildSets();
            Config.Dir = Path.Combine(r3Tmp, "cfg3");
            Config.Cur = c;
            c.Save();
            Config.Load();
            Config l = Config.Cur;
            List<string> diff = new List<string>();
            foreach (FieldInfo f in fields) if (!object.Equals(f.GetValue(c), f.GetValue(l))) diff.Add(f.Name + "=" + f.GetValue(l));
            ProcRule lr = l.FindRule("r3test.exe");
            if (lr == null || lr.ToLine() != rule.ToLine()) diff.Add("rule");
            if (!l.ProtectSet.Contains("OTHER.EXE") || !l.GameSet.Contains("game.exe") || !l.OvHideSet.Contains("gpu")) diff.Add("读回后的集合");
            Check(l != c && diff.Count == 0, "往返:全部 " + fields.Count + " 项设置(每项都改成非默认值)和一条规则的 9 个字段,存了再读回来都一样"
                + (diff.Count > 0 ? "(不一致:" + string.Join(",", diff.ToArray()) + ")" : ""));
            if (guessed.Count > 0) P("  提示:这些设置没有专门的测试值,用的是「默认值 + 1」或一段测试文字:" + string.Join(",", guessed.ToArray()));

            string d4 = Path.Combine(r3Tmp, "cfg4");
            Config.Dir = d4;
            Config.Load();
            l = Config.Cur;
            diff = new List<string>();
            foreach (FieldInfo f in fields) if (!object.Equals(f.GetValue(def), f.GetValue(l))) diff.Add(f.Name);
            Check(diff.Count == 0 && l.Rules.Count == 0 && !Directory.Exists(d4), "没有 Promus.ini:全部用默认值,读的时候也不建文件夹" + (diff.Count > 0 ? "(不是默认:" + string.Join(",", diff.ToArray()) + ")" : ""));

            string d5 = Path.Combine(r3Tmp, "cfg5");
            Directory.CreateDirectory(d5);
            Config.Dir = d5;
            File.WriteAllText(Config.FilePath, "# comment=1\r\nSAMPLEMS=2000\r\nvramms=10\r\nprocms=999999\r\nhiddenms=1\r\nminiopacity=5\r\nminitier=9\r\ncardstyle=7\r\nminiw=-5\r\nthermalms=abc\r\nunknownkey=1\r\n=x\r\nnoequals\r\n", new UTF8Encoding(true));
            Config.Load();
            l = Config.Cur;
            Check(l.SampleMs == 2000 && l.VramMs == 1000 && l.ProcMs == 120000 && l.HiddenMs == 3000 && l.MiniOpacity == 30 && l.MiniTier == 3 && l.CardStyle == 1 && l.MiniW == 0 && l.ThermalMs == 1000,
                "读配置:键名不分大小写,注释 / 坏行跳过,越界值钳回合法范围,认不出的数字用默认值");

            // 规则:手改配置写错的字段 = 0(不改);上限 / 修剪阈值超过 256 GB 钳到 256 GB;边界值原样保留
            File.WriteAllText(Config.FilePath, "rule=clamp.exe|9|-1|999999|1|7|-5|4|5\r\nrule=edge.exe|5|5|262144|0|3|262144|3|4\r\nrule=low.exe|0|0|0|0|0|0|0|0\r\nrule=old.exe|1|1|1|1|1|1\r\nrule=bad.exe|x|y|z|w|v|u|t|s\r\n", new UTF8Encoding(true));
            Config.Load();
            l = Config.Cur;
            ProcRule rc = l.FindRule("clamp.exe"), re = l.FindRule("edge.exe"), rl = l.FindRule("low.exe"), ro = l.FindRule("old.exe"), rb = l.FindRule("bad.exe");
            Check(rc != null && rc.ToLine() == "clamp.exe|0|0|262144|1|0|0|0|0" && re != null && re.ToLine() == "edge.exe|5|5|262144|0|3|262144|3|4"
                && rl != null && rl.ToLine() == "low.exe|0|0|0|0|0|0|0|0" && ro != null && ro.ToLine() == "old.exe|1|1|1|1|1|1|0|0" && rb != null && rb.ToLine() == "bad.exe|0|0|0|0|0|0|0|0",
                "读规则:越界字段当「不改」(0),上限 / 修剪阈值钳到 262144 MB,边界值保留,旧的 7 段格式补「不改」,认不出的数字当 0"
                + (rc == null ? "" : "(" + rc.ToLine() + ")"));
        }

        // ================= 开机任务 =================
        // 作业对象:把自检进程放进一个"最多 1 个活动进程"的作业里,这段时间里任何 CreateProcess 都会失败。
        // 测完把限制取消(进程留在一个没有任何限制的作业里,和原来一样)
        static class R3Job
        {
            [StructLayout(LayoutKind.Sequential)]
            struct Limits
            {
                public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass, SchedulingClass;
            }

            [StructLayout(LayoutKind.Sequential)]
            struct Acct
            {
                public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
                public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObjectW(IntPtr attrs, string name);
            [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr proc);
            [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int cls, ref Limits info, int len);
            [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryInformationJobObject(IntPtr job, int cls, out Acct info, int len, IntPtr ret);
            [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
            [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);

            const int ClassAccounting = 1, ClassLimits = 2;
            const uint LimitActiveProcess = 0x8;

            public static IntPtr Lock(out string err)
            {
                err = "";
                IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
                if (job == IntPtr.Zero) { err = "CreateJobObject 错误 " + Marshal.GetLastWin32Error(); return IntPtr.Zero; }
                Limits l = new Limits();
                l.LimitFlags = LimitActiveProcess; l.ActiveProcessLimit = 1;
                if (!SetInformationJobObject(job, ClassLimits, ref l, Marshal.SizeOf(typeof(Limits)))) { err = "SetInformationJobObject 错误 " + Marshal.GetLastWin32Error(); CloseHandle(job); return IntPtr.Zero; }
                if (!AssignProcessToJobObject(job, GetCurrentProcess())) { err = "AssignProcessToJobObject 错误 " + Marshal.GetLastWin32Error(); CloseHandle(job); return IntPtr.Zero; }
                return job;
            }

            public static bool Unlock(IntPtr job)
            {
                if (job == IntPtr.Zero) return true;
                Limits l = new Limits();
                bool ok = SetInformationJobObject(job, ClassLimits, ref l, Marshal.SizeOf(typeof(Limits)));
                CloseHandle(job);
                return ok;
            }

            // 这个作业里出现过的进程数(含因为超限被拦下的)
            public static long Seen(IntPtr job)
            {
                Acct a;
                if (!QueryInformationJobObject(job, ClassAccounting, out a, Marshal.SizeOf(typeof(Acct)), IntPtr.Zero)) return -1;
                return (long)a.TotalProcesses + a.TotalTerminatedProcesses;
            }
        }

        // 起一个什么都不做的子进程(cmd /c exit 0):用来确认作业对象的限制生效 / 已经取消
        static bool R3CanStartProcess()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit 0");
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi)) { if (p != null) p.WaitForExit(5000); }
                return true;
            }
            catch (Win32Exception) { return false; }
        }

        static void R3Startup(bool demoRun)
        {
            P("-- 开机任务(计划任务)--");
            string err;
            IntPtr job = R3Job.Lock(out err);
            if (job == IntPtr.Zero)
            {
                P("  [跳过] 没能把自检进程放进作业对象(" + err + "):为了不冒真的建计划任务的风险,不调用 Startup.Set");
                return;
            }
            bool unlocked = false;
            try
            {
                if (R3CanStartProcess())
                {
                    P("  [跳过] 作业对象没拦住新进程:为了不冒真的建计划任务的风险,不调用 Startup.Set");
                    return;
                }
                long n0 = R3Job.Seen(job);
                R3SetDemo(1);       // 非演示模式的自检:临时打开演示开关(只改 AppPaths.Demo)
                string m1, m2;
                Stopwatch sw = Stopwatch.StartNew();
                bool on = Startup.Set(true, out m1);
                bool off = Startup.Set(false, out m2);
                long ms = sw.ElapsedMilliseconds;
                long n1 = R3Job.Seen(job);
                R3SetDemo(r3DemoFlag);
                Check(on && off && m1.Contains("演示模式") && m2.Contains("演示模式"), "演示模式:创建 / 删除开机任务都直接返回,说明是演示模式" + (on && off ? "" : "(实际:" + m1 + " / " + m2 + ")"));
                Check(n1 == n0 && n0 >= 0 && ms < 2000, "演示模式:没有启动任何进程(作业对象里的进程数前后都是 " + n0 + ";这段时间 schtasks.exe 也根本起不来)");
                if (!demoRun && !Sys.IsAdmin)
                {
                    R3SetDemo(0);
                    string m3;
                    bool r3 = Startup.Set(true, out m3);
                    long n2 = R3Job.Seen(job);
                    R3SetDemo(r3DemoFlag);
                    Check(!r3 && m3.Contains("管理员") && n2 == n1, "受限模式(没有管理员权限):不碰计划任务,直接说要先提权,也不启动进程");
                }
            }
            finally
            {
                R3SetDemo(r3DemoFlag);
                unlocked = R3Job.Unlock(job);
            }
            Check(unlocked && R3CanStartProcess(), "测完取消作业对象的限制:又能正常启动子进程");
        }
    }
}
