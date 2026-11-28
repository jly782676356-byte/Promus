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
    // Logic self-tests for the public-release additions (run by both --selftest and --demo --selftest, after the original self-tests):
    //   update check: parsing and comparing version numbers, the allowlist for opening links, the small JSON parser, timing of the 30-day reminder / daily auto-check, status text, reading and writing update.txt,
    //            full requests against a local fake server (listening on 127.0.0.1 only): newer / same / older version, drafts and pre-releases, 404 / 403 / 429 / 500, bad JSON, oversized content, suspicious links, timeouts;
    //   data folder selection order (PROMUS_HOME → demo mode → portable.txt → %APPDATA%): paths only, no folders created;
    //   settings: Save creates the data folder, NoSave writes nothing to disk, every setting reads back the same after saving;
    //   startup task: demo mode returns right away without starting any process.
    // Safety: all reads and writes happen in a temp folder; no internet access (the fake server is local); before the startup-task tests, the self-test process is put into a job object that "may not create more processes",
    // so even if the demo-mode check were ever broken, schtasks.exe couldn't start and no scheduled task would really be created.
    internal static partial class SelfTest
    {
        static string r3Tmp = "";
        static int r3DemoFlag;
        static string r3EnvHome, r3EnvDemo;

        static void PublicRelease()
        {
            P(""); P("== Public release additions: update check / data folder / settings / startup task ==");
            bool demoRun = Demo.On;          // Let Demo's static constructor finish first: temporarily switching AppPaths' demo flag later then won't affect the demo data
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
                R3Step("Version numbers", R3Versions);
                R3Step("Link allowlist", R3SafeUrl);
                R3Step("JSON", R3Json);
                R3Step("Reminder timing", R3Due);
                R3Step("Status text", R3Status);
                R3Step("update.txt", R3File);
                R3Step("Update check requests", delegate { R3Http(demoRun); });
                R3Step("Data folder", delegate { R3Home(demoRun); });
                R3Step("Settings", R3Config);
                R3Step("Startup task", delegate { R3Startup(demoRun); });     // Last: it temporarily forbids this process from creating child processes
            }
            catch (Exception ex) { Check(false, "Public release additions: unexpected exception " + R3Scrub(ex)); }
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

        // Every test group starts and ends at the same clean state: temp data folder, no test environment variables, demo flag restored, update-check state cleared
        static void R3Step(string name, Action body)
        {
            R3Fresh();
            try { body(); }
            catch (Exception ex) { Check(false, name + ": unexpected exception " + R3Scrub(ex)); }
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

        // Temporarily switch AppPaths.Demo (only the field it caches; Demo.On and the demo data are not affected)
        static void R3SetDemo(int v)
        {
            FieldInfo f = typeof(AppPaths).GetField("demo", BindingFlags.NonPublic | BindingFlags.Static);
            if (f == null) throw new InvalidOperationException("AppPaths.demo field not found (the self-test needs updating)");
            f.SetValue(null, v);
        }

        // Exception messages may contain paths (with the user name): replace them with placeholders before printing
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

        // One line per group of similar cases: all correct = pass; otherwise list the wrong cases
        static void R3Group(string what, int n, List<string> bad)
        {
            string tail = "";
            if (bad.Count > 0)
            {
                List<string> shown = bad.Count > 8 ? bad.GetRange(0, 8) : bad;
                tail = ", " + bad.Count + " wrong: " + string.Join(";", shown.ToArray()) + (bad.Count > 8 ? ";…" : "");
            }
            Check(bad.Count == 0, what + "(" + n + " cases" + tail + ")");
        }

        // All update-check state: saved before the tests and put back afterwards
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

        // ================= Version numbers =================
        static void R3Versions()
        {
            P("-- Version numbers --");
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
            R3Group("CleanVersion: v prefix, pre-release / build suffixes, whitespace, leading zeros, different lengths, garbage input, numbers beyond int", clean.GetLength(0), bad);

            int[] p1 = UpdateChecker.Parse("v1.2.3"), p2 = UpdateChecker.Parse("1.2");
            Check(p1 != null && p1.Length == 3 && p1[0] == 1 && p1[1] == 2 && p1[2] == 3 && p2 != null && p2.Length == 2 && p2[1] == 2
                && UpdateChecker.Parse("x") == null && UpdateChecker.Parse(null) == null && UpdateChecker.Parse("2147483648") == null,
                "Parse: 'v1.2.3' → [1,2,3], '1.2' → [1,2]; unrecognized / null / overflow → null");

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
                if (got != (newer[i, 2] == "1")) bad.Add(R3Q(newer[i, 0]) + " newer than " + R3Q(newer[i, 1]) + "? " + (got ? "yes" : "no"));
            }
            R3Group("IsNewer: compares segment by segment as numbers, pads the shorter one with 0, a pre-release suffix doesn't count as newer, anything unrecognized is 'not newer'", newer.GetLength(0), bad);

            // Random cross-check: a deliberately naive comparison written here must agree on 3000 random version pairs; and two versions can never both be "newer than the other"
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
            R3Group("IsNewer / CleanVersion random cross-check (agrees with an independent implementation, never both newer, never newer than itself)", 3000, bad);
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

        // ================= Allowlist for opening links / request URL for tests =================
        static void R3SafeUrl()
        {
            P("-- Link allowlist --");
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
            R3Group("Allows this project's pages on GitHub (repo home / releases page / donate anchor / default port, case-insensitive)", ok.Length, bad);
            bad = new List<string>();
            foreach (string u in no) if (UpdateChecker.SafeUrl(u)) bad.Add(R3Q(u));
            R3Group("Rejects: other repos / repo names with the same prefix, .. and %2e, backslashes, non-default ports, http, user-info, look-alike domains, javascript: / file: / local paths / UNC, quotes, whitespace, line breaks; local addresses too while PROMUS_UPDATE_URL is not set", no.Length, bad);

            Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", "http://127.0.0.1:9/");
            string[] okT = { "http://127.0.0.1:8080/a", "http://localhost:8080/a", "HTTP://LOCALHOST:1/", "http://localhost/a" };
            string[] noT = {
                "http://127.0.0.2:8080/a", "http://localhost.evil.example:80/a", "http://127.0.0.1.evil.example/", "https://evil.example/", "http://[::1]:8080/",
                "https://127.0.0.1:8080/a", "javascript:alert(1)", "http://localhost:80@evil.example/", "http://127.0.0.1:1@evil.example/x", "http://127.0.0.1:@evil.example/",
                "http://localhost:8080/../x", "http://localhost:8080/a b", "file://localhost/C:/x.exe"
            };
            bad = new List<string>();
            foreach (string u in okT) if (!UpdateChecker.SafeUrl(u)) bad.Add("should allow " + R3Q(u));
            foreach (string u in noT) if (UpdateChecker.SafeUrl(u)) bad.Add("should reject " + R3Q(u));
            Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", null);
            R3Group("With PROMUS_UPDATE_URL set (for tests), only http on 127.0.0.1 / localhost is additionally allowed ('local' written in user-info form is still rejected)", okT.Length + noT.Length, bad);

            // Request URL: PROMUS_UPDATE_URL only takes effect when it points to local http; otherwise the GitHub API is used as before (only the URL is computed, no request is sent)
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
            R3Group("Request URL: PROMUS_UPDATE_URL only accepts local http (127.0.0.1 / localhost); a leftover external URL is ignored and only GitHub is asked", api.GetLength(0), bad);
        }

        // UpdateChecker.ApiUrl() (private): where this update check will go
        static string R3ApiUrl()
        {
            MethodInfo m = typeof(UpdateChecker).GetMethod("ApiUrl", BindingFlags.NonPublic | BindingFlags.Static);
            if (m == null) throw new InvalidOperationException("UpdateChecker.ApiUrl not found (the self-test needs updating)");
            return (string)m.Invoke(null, null);
        }

        // Safety net: a real request is only allowed when the request URL really is the local fake server (= the current PROMUS_UPDATE_URL, and 127.0.0.1); the real GitHub is never touched
        static void R3MustBeLocal()
        {
            string env = Environment.GetEnvironmentVariable("PROMUS_UPDATE_URL"), target = R3ApiUrl();
            if (string.IsNullOrEmpty(env) || target != env || !target.StartsWith("http://127.0.0.1:", StringComparison.Ordinal))
                throw new InvalidOperationException("The update-check URL is not the local fake server; no request is sent, so the real GitHub is never contacted");
        }

        // ================= Small JSON parser =================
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

        // Expects a FormatException: returns null if it was thrown, otherwise what actually happened
        static string R3JsonErr(string s)
        {
            try { MiniJson.Parse(s); return "no exception thrown"; }
            catch (FormatException) { return null; }
            catch (Exception ex) { return ex.GetType().Name; }
        }

        static void R3Json()
        {
            P("-- Small JSON parser --");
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
            try { root = MiniJson.Parse(json); } catch (Exception ex) { bad.Add("whole parse failed " + ex.GetType().Name); }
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
                if (assets == null || assets.Count != 2 || empty == null || empty.Count != 0 || eo == null || eo.Count != 0 || a1 == null || a1.Count != 0) bad.Add("array / empty array / empty object");
            }
            object s1 = null, s2 = null, s3 = null, s4 = R3None;
            try { s1 = MiniJson.Parse(" \"x\" "); s2 = MiniJson.Parse("42"); s3 = MiniJson.Parse("true"); s4 = MiniJson.Parse("null"); } catch { }
            if (!"x".Equals(s1) || !(42.0).Equals(s2) || !true.Equals(s3) || s4 != null) bad.Add("single value at top level");
            R3Group("Parses GitHub-Release-like JSON: nested objects / arrays, \\\" \\\\ \\/ \\b \\f \\n \\r \\t, \\u (with surrogate pairs), negative / decimal / exponent numbers, true / false / null", 20, bad);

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
            if (ms > 2000) bad.Add("too slow " + ms + "ms");
            R3Group("Bad JSON always throws FormatException (unterminated string, truncated \\u, extra comma, trailing garbage, unknown value, overflowing number…)", badJson.Length, bad);

            // 10000 levels of nesting: run on a thread with a big stack. With the depth limit in place, FormatException is thrown quickly;
            // if the limit were ever broken, this shows up as "no exception thrown" (test fails) rather than a stack overflow of the whole self-test process
            string e1 = "did not finish", e2 = "did not finish"; long deepMs = -1;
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
                "Arrays / objects nested 10000 levels deep: FormatException thrown quickly, no stack overflow (32 levels parse normally)" + (e1 != null || e2 != null ? " (array: " + e1 + "; object: " + e2 + ")" : ""));

            StringBuilder wide = new StringBuilder("[");
            for (int i = 0; i < 100000; i++) wide.Append("0,");
            wide.Append("0]");
            sw = Stopwatch.StartNew();
            List<object> wl = null; string ls = null;
            try { wl = MiniJson.Parse(wide.ToString()) as List<object>; ls = MiniJson.Parse("\"" + new string('a', 1000000) + "\"") as string; } catch { }
            ms = sw.ElapsedMilliseconds;
            Check(wl != null && wl.Count == 100001 && ls != null && ls.Length == 1000000 && ms < 5000, "Array of 100,000 items, string of 1,000,000 characters: parsed normally (" + ms + " ms)");
        }

        // ================= 30-day reminder / daily auto-check =================
        static void R3Due()
        {
            P("-- 30-day reminder / daily auto-check --");
            R3SetDemo(0);       // Pure time logic, unrelated to demo mode (demo mode itself is tested separately below)
            DateTime T = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
            UpdateState.PromptUtc = T;
            Check(UpdateState.PromptDays == 30 && UpdateState.PromptDue(T.AddDays(30)) && UpdateState.PromptDue(T.AddDays(400)), "Reminder: exactly 30 days after the last reminder → ask (same for longer)");
            Check(!UpdateState.PromptDue(T.AddDays(29.99)) && !UpdateState.PromptDue(T.AddDays(30).AddSeconds(-1)) && !UpdateState.PromptDue(T), "Reminder: 29.99 days, 1 second short of 30 days, just reminded → don't ask");
            Check(!UpdateState.PromptDue(T.AddDays(-1)) && !UpdateState.PromptDue(T.AddYears(-3)), "Reminder: system clock set back (now is earlier than the last reminder) → don't ask");
            UpdateState.Auto = true;
            bool a1 = !UpdateState.PromptDue(T.AddDays(365));
            UpdateState.Auto = false; UpdateState.NoPrompt = true;
            bool a2 = !UpdateState.PromptDue(T.AddDays(365));
            UpdateState.NoPrompt = false;
            Check(a1 && a2, "Reminder: auto-check on, or 'Don't remind me' chosen → don't ask");
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "1");
            bool envOff = !UpdateChecker.Enabled() && !UpdateState.PromptDue(T.AddDays(365));
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "0");
            bool envZero = UpdateChecker.Enabled() && UpdateState.PromptDue(T.AddDays(365));
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", null);
            R3SetDemo(1);
            bool demoOff = !UpdateChecker.Enabled() && !UpdateState.PromptDue(T.AddDays(365));
            R3SetDemo(0);
            Check(envOff && envZero && demoOff, "Reminder: PROMUS_NO_UPDATE_CHECK=1 or demo mode → don't ask (=0 doesn't count as off)");

            R3Upd.Reset();
            UpdateState.Auto = true; UpdateState.CheckedUtc = T;
            Check(UpdateState.AutoDue(T.AddHours(24)) && UpdateState.AutoDue(T.AddDays(10)), "Auto-check: 24 hours since the last check → check");
            Check(!UpdateState.AutoDue(T.AddHours(23.99)) && !UpdateState.AutoDue(T), "Auto-check: less than 24 hours → don't check");
            Check(UpdateState.AutoDue(T.AddDays(-2)) && !UpdateState.AutoDue(T.AddHours(-12)), "Auto-check: clock set back by more than 1 day → check again; set back only a dozen hours or so → wait");
            UpdateState.CheckedUtc = DateTime.MinValue;
            bool never = UpdateState.AutoDue(T);
            UpdateState.Checking = true;
            bool busy = !UpdateState.AutoDue(T.AddDays(10));
            UpdateState.Checking = false;
            Check(never && busy, "Auto-check: never checked → check; check in progress → don't send another");
            UpdateState.Auto = false;
            bool off = !UpdateState.AutoDue(T.AddDays(10));
            UpdateState.Auto = true;
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "1");
            bool env2 = !UpdateState.AutoDue(T.AddDays(10));
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", null);
            R3SetDemo(1);
            bool demo2 = !UpdateState.AutoDue(T.AddDays(10));
            R3SetDemo(0);
            Check(off && env2 && demo2, "Auto-check: not turned on, PROMUS_NO_UPDATE_CHECK=1, demo mode → no check in any of these");
        }

        // ================= Status text =================
        static void R3Status()
        {
            P("-- Status text --");
            R3SetDemo(0);
            string v = AppInfo.Version;
            int[] cur = UpdateChecker.Parse(v);
            string newer = (cur[0] + 1) + ".0.0";
            DateTime when = new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            string stamp = "(last checked " + when.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ")";
            List<string> bad = new List<string>();
            int n = 0;

            R3Upd.Reset(); n++;
            R3Expect(bad, "never checked", UpdateState.StatusText(), "Not checked yet.");
            R3Upd.Reset(); UpdateState.CheckedUtc = when; n++;
            R3Expect(bad, "checked (no result)", UpdateState.StatusText(), "Up to date (" + v + "). " + stamp);
            R3Upd.Reset(); UpdateState.Last = UpdateResult.UpToDate; UpdateState.CheckedUtc = when; UpdateState.Latest = v; n++;
            R3Expect(bad, "up to date", UpdateState.StatusText(), "Up to date (" + v + "). " + stamp);
            R3Upd.Reset(); UpdateState.Last = UpdateResult.Newer; UpdateState.Latest = newer; UpdateState.CheckedUtc = when; n++;
            R3Expect(bad, "new version", UpdateState.StatusText(), "New version available: " + newer + ", current " + v + ". " + stamp);
            UpdateState.Last = UpdateResult.Failed; UpdateState.Detail = "network"; n++;
            R3Expect(bad, "new version + later failure", UpdateState.StatusText(), "New version available: " + newer + ", current " + v + ". " + stamp);
            string[] codes = { "network", "rate-limit", "bad-response", "http-503", "", "weird" };
            foreach (string c in codes)
            {
                R3Upd.Reset(); UpdateState.Last = UpdateResult.Failed; UpdateState.Detail = c; n++;
                R3Expect(bad, "failed " + c, UpdateState.StatusText(), "Check failed: " + UpdateState.FailText(c) + ". ");
            }
            R3Upd.Reset(); UpdateState.Checking = true; n++;
            R3Expect(bad, "checking", UpdateState.StatusText(), "Checking…");
            UpdateState.Checking = false;
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "1"); n++;
            R3Expect(bad, "off by environment variable", UpdateState.StatusText(), "Update checking is turned off by an environment variable.");
            Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", null);
            R3SetDemo(1); n++;
            R3Expect(bad, "Demo mode", UpdateState.StatusText(), "Demo mode stays offline and does not check for updates.");
            R3SetDemo(0);
            R3Group("StatusText: never checked / up to date / new version (still shown after a later failure) / each kind of failure / checking / off by environment variable / demo mode", n, bad);

            // FailText: each known reason has its own wording, anything unrecognized becomes "unknown reason"; HTTP error codes must be shown
            string net = UpdateState.FailText("network"), rl = UpdateState.FailText("rate-limit"), br = UpdateState.FailText("bad-response"), unk = UpdateState.FailText("weird");
            Check(net != rl && rl != br && net != br && net != unk && rl != unk && br != unk && UpdateState.FailText("") == unk && UpdateState.FailText("no-release") == unk
                && UpdateState.FailText("http-500").Contains("500") && UpdateState.FailText("http-500") != unk,
                "FailText: offline / rate-limited / unreadable response / HTTP error code all differ, everything else is unknown reason");
        }

        static void R3Expect(List<string> bad, string label, string got, string want)
        {
            if (got != want) bad.Add(label + " = " + R3Q(got));
        }

        // ================= update.txt =================
        static void R3File()
        {
            P("-- update.txt read/write (in a temp folder) --");
            R3SetDemo(0);       // In demo mode Save writes nothing; the normal case is tested here (demo mode is tested separately at the end)
            string dir = Path.Combine(r3Tmp, "upd1"), file = Path.Combine(dir, "update.txt");
            Config.Dir = dir;
            DateTime a = DateTime.UtcNow;
            UpdateState.Load();
            DateTime b = DateTime.UtcNow;
            Check(UpdateState.PromptUtc >= a && UpdateState.PromptUtc <= b && File.Exists(file) && !UpdateState.Auto && !UpdateState.NoPrompt
                && !UpdateState.PromptDue(b) && UpdateState.PromptDue(b.AddDays(30)),
                "First start (no update.txt): the 30 days count from now (no nagging on first launch), and the record file is created");

            DateTime p = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234567), c = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc).AddTicks(7654321);
            string page = AppInfo.RepoUrl + "/releases/tag/v0.3.1";
            UpdateState.Auto = true; UpdateState.NoPrompt = true; UpdateState.PromptUtc = p; UpdateState.Latest = "0.3.1"; UpdateState.Url = page; UpdateState.Notified = "0.3.0"; UpdateState.CheckedUtc = c;
            UpdateState.Save();
            R3Upd.Reset();
            UpdateState.Load();
            Check(UpdateState.Auto && UpdateState.NoPrompt && UpdateState.PromptUtc == p && UpdateState.Latest == "0.3.1" && UpdateState.Url == page && UpdateState.Notified == "0.3.0" && UpdateState.CheckedUtc == c,
                "Round trip: auto-check, don't remind, reminder time, latest version, update page, version already announced in a balloon, check time all read back unchanged");

            File.WriteAllText(file, "garbage line\r\n=novalue\r\nauto\r\nnoprompt=yes\r\nprompted=abc\r\nprompted=-5\r\nlatest=v0.3.0-beta.2\r\n"
                + "url=javascript:alert(1)\r\nurl=https://evil.example/x\r\nurl=http://127.0.0.1:1/x\r\nurl=https://github.com/o/r/releases\r\nurl=" + AppInfo.RepoUrl + "/../x\r\nnotified=<script>\r\n"
                + "checked=99999999999999999999\r\nchecked=3155378975999999999\r\nunknown=1\r\n   auto  =  1  \r\n\0\0\0\r\n", new UTF8Encoding(false));
            R3Upd.Reset();
            a = DateTime.UtcNow;
            UpdateState.Load();
            Check(UpdateState.Auto && !UpdateState.NoPrompt && UpdateState.Latest == "0.3.0" && UpdateState.Url == "" && UpdateState.Notified == "" && UpdateState.CheckedUtc == DateTime.MinValue
                && UpdateState.PromptUtc >= a && UpdateState.PromptUtc <= DateTime.UtcNow,
                "Bad lines ignored: no equals sign, unrecognized values, out-of-range times and unsafe links are not taken; no valid reminder time → count from now");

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
            Check(bom && UpdateState.PromptUtc >= a && !UpdateState.Auto, "UTF-8 with BOM (saved by Notepad) can be read; a completely garbled file causes no error and counts as no record");

            DateTime now = DateTime.UtcNow;
            File.WriteAllText(file, "prompted=" + now.AddDays(10).Ticks + "\r\n");
            R3Upd.Reset();
            UpdateState.Load();
            bool clamped = UpdateState.PromptUtc >= now && UpdateState.PromptUtc <= DateTime.UtcNow;
            File.WriteAllText(file, "prompted=" + now.AddHours(12).Ticks + "\r\n");
            R3Upd.Reset();
            UpdateState.Load();
            Check(clamped && UpdateState.PromptUtc == now.AddHours(12), "Reminder time in the record 10 days in the future (clock was set back) → reset to now; only 12 hours ahead → kept");

            // The file can't be read for now (held exclusively by antivirus / sync software): must not be treated as "never reminded" and pop up the reminder right at startup (the Save after that would also wipe the user's "Don't remind me")
            File.WriteAllText(file, "auto=0\r\nnoprompt=1\r\nprompted=" + DateTime.UtcNow.Ticks + "\r\n");
            R3Upd.Reset();
            a = DateTime.UtcNow;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) UpdateState.Load();
            Check(UpdateState.PromptUtc >= a && !UpdateState.PromptDue(DateTime.UtcNow), "update.txt temporarily unreadable (held exclusively by another program): not treated as never reminded, no reminder right at startup");

            // Config.NoSave (screenshots / UI self-test) and demo mode: reading is fine, but not a single byte is written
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
            Check(noFirst && noSave, "Config.NoSave: no file created even on first start, Save doesn't change an existing update.txt");
            R3SetDemo(1);
            UpdateState.Save();
            bool demoSave = File.ReadAllText(file) == "auto=0\r\n";
            string dir3 = Path.Combine(r3Tmp, "upd3");
            Config.Dir = dir3;
            R3Upd.Reset();
            UpdateState.Load();
            R3SetDemo(0);
            Check(demoSave && !Directory.Exists(dir3), "Demo mode: Save doesn't change an existing update.txt, no file created on first start either");
        }

        // ================= Update check: full requests against a local fake server =================
        // A minimal HTTP server (TcpListener, listening on 127.0.0.1 only; needs no administrator rights, no URL ACL, and triggers no firewall prompt)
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
                        c.Client.Shutdown(SocketShutdown.Send);         // Wait for the other side to finish reading before closing, so unread data isn't discarded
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
            P("-- Update check: full requests against a local fake server --");
            using (R3Server srv = new R3Server())
            {
                Environment.SetEnvironmentVariable("PROMUS_UPDATE_URL", srv.Url);
                WebRequest.DefaultWebProxy = null;      // Bypass the system proxy: only Promus's own logic is tested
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
                        "Demo mode: the update check returns 'disabled' right away, no background check starts, and the fake server receives no request at all");
                    P("  [skip] Demo mode stays offline: the full requests against the fake server run only in the non-demo self-test");
                    return;
                }

                string dir = Path.Combine(r3Tmp, "http"), file = Path.Combine(dir, "update.txt");
                Config.Dir = dir;

                // 1. New version
                DateTime t0 = DateTime.UtcNow;
                r = R3Get(srv, 200, R3Release("v" + newer, page, false, false), R3Server.Normal, out ms);
                DateTime t1 = DateTime.UtcNow;
                string saved = File.Exists(file) ? File.ReadAllText(file) : "";
                Check(r == UpdateResult.Newer && UpdateState.Last == UpdateResult.Newer && UpdateState.Latest == newer && UpdateState.Available && UpdateState.Url == page && UpdateState.PageUrl == page
                    && UpdateState.Detail.Length == 0 && UpdateState.CheckedUtc >= t0 && UpdateState.CheckedUtc <= t1 && !UpdateState.Checking,
                    "New version v" + newer + ": result is 'new version', version number, GitHub page and check time recorded, red-dot condition met");
                Check(saved.Contains("latest=" + newer) && saved.Contains("url=" + page), "Written to update.txt after the check (temp data folder)");
                string head = srv.Head;
                List<string> extra = R3ExtraHeaders(head);
                Check(srv.Hits == 1 && head.StartsWith("GET /repos/o/r/releases/latest HTTP/1.1\r\n", StringComparison.Ordinal)
                    && R3Header(head, "user-agent") == "Promus/" + AppInfo.Version && R3Header(head, "accept") == "application/vnd.github+json" && extra.Count == 0,
                    "Sends a single GET; headers are only Host / User-Agent (Promus/" + AppInfo.Version + ") / Accept / Connection, no other data" + (extra.Count > 0 ? " (extra: " + string.Join(",", extra.ToArray()) + ")" : ""));

                // 2. A failure doesn't erase an already known new version
                r = R3Get(srv, 500, "{\"message\":\"boom\"}", R3Server.Normal, out ms);
                Check(r == UpdateResult.Failed && UpdateState.Detail == "http-500" && UpdateState.Latest == newer && UpdateState.Available, "A later failure (500): the known new version is not erased, the red dot stays");

                // 3. Same version / older version
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v" + AppInfo.Version, page, false, false), R3Server.Normal, out ms);
                bool same = r == UpdateResult.UpToDate && UpdateState.Latest == AppInfo.Version && !UpdateState.Available;
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v0.0.0", page, false, false), R3Server.Normal, out ms);
                Check(same && r == UpdateResult.UpToDate && UpdateState.Latest == "0.0.0" && !UpdateState.Available, "Same version / older version: up to date, no red dot");

                // 4. Draft / pre-release
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v" + newer, page, true, false), R3Server.Normal, out ms);
                bool draft = r == UpdateResult.UpToDate && UpdateState.Latest == "" && UpdateState.Url == "" && !UpdateState.Available && UpdateState.CheckedUtc != DateTime.MinValue;
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v" + newer, page, false, true), R3Server.Normal, out ms);
                Check(draft && r == UpdateResult.UpToDate && UpdateState.Latest == "" && !UpdateState.Available, "Draft / pre-release new version: no notice (treated as up to date, version not recorded)");

                // 5. 404 / 403 / 429 / 500 / 502
                R3Upd.Reset();
                r = R3Get(srv, 404, "{\"message\":\"Not Found\"}", R3Server.Normal, out ms);
                Check(r == UpdateResult.UpToDate && UpdateState.Detail == "no-release" && UpdateState.CheckedUtc != DateTime.MinValue && File.Exists(file),
                    "404 (the repo has no release yet): not an error, treated as up to date");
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
                R3Group("403 / 429 → rate-limited, 500 / 502 → failure with error code; a failure doesn't update the check time", codes.Length, bad);

                // 6. Wrong response content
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
                if (bigMs > 15000) bad.Add("oversized content took " + bigMs + "ms");
                R3Group("Response is not a release (HTML, empty, no tag_name, array, tag not a string / unrecognized, truncated JSON, over 256K characters): failure (unreadable response), no version recorded", junk.Length, bad);
                string fine = "{\"tag_name\":\"v" + newer + "\",\"html_url\":\"" + page + "\",\"body\":\"" + new string('y', 200 * 1024) + "\"}";
                R3Upd.Reset();
                r = R3Get(srv, 200, fine, R3Server.Normal, out ms);
                Check(r == UpdateResult.Newer && UpdateState.Latest == newer, "Release notes of 200K characters (within 256K): read through normally");

                // 7. Links that are not this project's GitHub pages must not be recorded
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
                if (r != UpdateResult.Newer || UpdateState.Url != "" || UpdateState.PageUrl != AppInfo.ReleasesUrl) bad.Add("no html_url");
                R3Group("html_url is not this project's page on GitHub (other domain, look-alike domain, other repo, .., javascript:, http, file:, not a string, missing): not recorded, 'Open release page' uses the program's own releases page", unsafeUrls.Length + 1, bad);

                // 8. Can't connect / server says nothing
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
                    "Server disconnects without a word, nobody listening on the port: failure (can't connect), no hang (" + refusedMs + " ms)");
                R3Upd.Reset();
                r = R3Get(srv, 200, "", R3Server.StallHead, out ms);
                Check(r == UpdateResult.Failed && UpdateState.Detail == "network" && ms >= 8000 && ms <= 20000 && !UpdateState.Checking,
                    "Server accepts the connection but never answers: times out after about 10 s, failure (can't connect) (" + ms + " ms)");
                R3Upd.Reset();
                r = R3Get(srv, 200, "{\"tag_name\":", R3Server.StallBody, out ms);
                string stallDetail = UpdateState.Detail;
                Check(r == UpdateResult.Failed && (stallDetail == "network" || stallDetail == "bad-response") && ms <= 20000 && !UpdateState.Checking && UpdateState.Latest == "",
                    "Server stops halfway through the response: read timeout, failure (" + stallDetail + ", took " + ms + " ms)");

                // 9. Turned off by environment variable
                Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", "1");
                R3Upd.Reset();
                r = R3Get(srv, 200, R3Release("v" + newer, page, false, false), R3Server.Normal, out ms);
                bool started2 = UpdateChecker.CheckAsync(0, null);
                Thread.Sleep(300);
                Check(r == UpdateResult.Disabled && !started2 && srv.Hits == 0 && UpdateState.CheckedUtc == DateTime.MinValue, "PROMUS_NO_UPDATE_CHECK=1: returns 'disabled' right away, no background check starts, not a single request is sent");
                Environment.SetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK", null);

                // 10. Background check: the callback gets the result; a second call while checking is ignored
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
                    "Background check (CheckAsync): the callback gets 'new version'; clicking again while checking is ignored, only one request is sent");
                done.Close();
            }
        }

        // ================= Data folder selection order =================
        // Compute AppPaths.Home in a new AppDomain: its exe folder is a temp folder we choose (holding a copy of the exe, optionally with portable.txt),
        // and its static fields are fresh too, so the portable.txt and %APPDATA% levels can be tested; paths only, no folder is created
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
            P("-- Data folder selection order --");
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
            bool appDataBefore = Directory.Exists(appData);      // Only check whether it exists; don't create it or read anything inside

            string envDemo = Path.Combine(fromEnv, "Promus-demo");
            Environment.SetEnvironmentVariable("PROMUS_HOME", fromEnv);
            Environment.SetEnvironmentVariable("PROMUS_DEMO", null);
            string h1 = R3HomeIn(dirP);
            if (!demoRun)
            {
                Check(h1 == fromEnv + "|1", "① PROMUS_HOME set → it is used (even with portable.txt next to the exe)");
                Environment.SetEnvironmentVariable("PROMUS_DEMO", "1");
                string h1d = R3HomeIn(dirP);
                Environment.SetEnvironmentVariable("PROMUS_HOME", null);
                string h2 = R3HomeIn(dirP), h2n = R3HomeIn(dirN);
                Environment.SetEnvironmentVariable("PROMUS_DEMO", null);
                Check(h1d == envDemo + "|1" && h2 == demoHome + "|1" && h2n == demoHome + "|0",
                    "② Demo mode (PROMUS_DEMO=1) always uses a separate Promus-demo subfolder: under PROMUS_HOME, or under the temp folder if that is not set; ranks before portable.txt and %APPDATA%");
                string h3 = R3HomeIn(dirP);
                Check(h3 == Path.Combine(dirP, "data") + "|1", "③ portable.txt next to the exe: data\\ next to the exe is used (portable mode)");
                string h4 = R3HomeIn(dirN);
                Check(h4 == appData + "|0", "④ none of these: %APPDATA%\\" + AppInfo.Name + " (only the computed paths are compared)");
            }
            else
            {
                Environment.SetEnvironmentVariable("PROMUS_HOME", null);
                string h2 = R3HomeIn(dirP), h4 = R3HomeIn(dirN);
                Check(h1 == envDemo + "|1" && h2 == demoHome + "|1" && h4 == demoHome + "|0",
                    "① ② Demo mode (--demo on the command line): always a separate Promus-demo subfolder (under PROMUS_HOME if set, otherwise under the temp folder), never PROMUS_HOME itself, the portable data\\ or %APPDATA%");
                P("  [skip] the three non-demo levels PROMUS_HOME / portable.txt / %APPDATA% are tested in the non-demo self-test (--demo is on the command line and can't be changed in-process)");
            }
            Check(!Directory.Exists(Path.Combine(dirP, "data")) && Directory.Exists(appData) == appDataBefore,
                "Paths only, no folders created: the portable data\\ was not created, %APPDATA%\\" + AppInfo.Name + " is the same before and after");
        }

        // ================= Settings: Promus.ini =================
        static void R3Config()
        {
            P("-- Settings: Promus.ini (in a temp folder) --");
            string d1 = Path.Combine(r3Tmp, "cfg\\a\\b");
            Config.Dir = d1;
            new Config().Save();
            Check(File.Exists(Path.Combine(d1, Config.AppName + ".ini")), "Save first creates a missing data folder (several levels deep)");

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
            Check(noDir && same, "Config.NoSave: Save writes nothing (no folder created, existing Promus.ini unchanged)");

            // Every setting changed to a non-default value must read back the same after saving (a new setting forgotten in Load / Save shows up here)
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
            if (!l.ProtectSet.Contains("OTHER.EXE") || !l.GameSet.Contains("game.exe") || !l.OvHideSet.Contains("gpu")) diff.Add("sets after reload");
            Check(l != c && diff.Count == 0, "Round trip: all " + fields.Count + " settings (each changed to a non-default value) and the 9 fields of one rule read back the same after saving"
                + (diff.Count > 0 ? " (mismatched: " + string.Join(",", diff.ToArray()) + ")" : ""));
            if (guessed.Count > 0) P("  Note: these settings have no dedicated test value; 'default + 1' or a test text was used: " + string.Join(",", guessed.ToArray()));

            string d4 = Path.Combine(r3Tmp, "cfg4");
            Config.Dir = d4;
            Config.Load();
            l = Config.Cur;
            diff = new List<string>();
            foreach (FieldInfo f in fields) if (!object.Equals(f.GetValue(def), f.GetValue(l))) diff.Add(f.Name);
            Check(diff.Count == 0 && l.Rules.Count == 0 && !Directory.Exists(d4), "No Promus.ini: everything uses defaults, and reading creates no folder" + (diff.Count > 0 ? " (not default: " + string.Join(",", diff.ToArray()) + ")" : ""));

            string d5 = Path.Combine(r3Tmp, "cfg5");
            Directory.CreateDirectory(d5);
            Config.Dir = d5;
            File.WriteAllText(Config.FilePath, "# comment=1\r\nSAMPLEMS=2000\r\nvramms=10\r\nprocms=999999\r\nhiddenms=1\r\nminiopacity=5\r\nminitier=9\r\ncardstyle=7\r\nminiw=-5\r\nthermalms=abc\r\nunknownkey=1\r\n=x\r\nnoequals\r\n", new UTF8Encoding(true));
            Config.Load();
            l = Config.Cur;
            Check(l.SampleMs == 2000 && l.VramMs == 1000 && l.ProcMs == 120000 && l.HiddenMs == 3000 && l.MiniOpacity == 30 && l.MiniTier == 3 && l.CardStyle == 1 && l.MiniW == 0 && l.ThermalMs == 1000,
                "Reading settings: key names are case-insensitive, comments / bad lines skipped, out-of-range values clamped to the valid range, unparseable numbers use the default");

            // Rules: fields that are wrong in a hand-edited config = 0 (no change); limit / trim threshold above 256 GB clamped to 256 GB; boundary values kept as they are
            File.WriteAllText(Config.FilePath, "rule=clamp.exe|9|-1|999999|1|7|-5|4|5\r\nrule=edge.exe|5|5|262144|0|3|262144|3|4\r\nrule=low.exe|0|0|0|0|0|0|0|0\r\nrule=old.exe|1|1|1|1|1|1\r\nrule=bad.exe|x|y|z|w|v|u|t|s\r\n", new UTF8Encoding(true));
            Config.Load();
            l = Config.Cur;
            ProcRule rc = l.FindRule("clamp.exe"), re = l.FindRule("edge.exe"), rl = l.FindRule("low.exe"), ro = l.FindRule("old.exe"), rb = l.FindRule("bad.exe");
            Check(rc != null && rc.ToLine() == "clamp.exe|0|0|262144|1|0|0|0|0" && re != null && re.ToLine() == "edge.exe|5|5|262144|0|3|262144|3|4"
                && rl != null && rl.ToLine() == "low.exe|0|0|0|0|0|0|0|0" && ro != null && ro.ToLine() == "old.exe|1|1|1|1|1|1|0|0" && rb != null && rb.ToLine() == "bad.exe|0|0|0|0|0|0|0|0",
                "Reading rules: out-of-range fields become 'No change' (0), limit / trim threshold clamped to 262144 MB, boundary values kept, old 7-field format padded with 'No change', unparseable numbers become 0"
                + (rc == null ? "" : "(" + rc.ToLine() + ")"));
        }

        // ================= Startup task =================
        // Job object: put the self-test process into a job that allows "at most 1 active process"; meanwhile every CreateProcess fails.
        // Lift the limit afterwards (the process stays in a job without any limits, same as before)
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
                if (job == IntPtr.Zero) { err = "CreateJobObject error " + Marshal.GetLastWin32Error(); return IntPtr.Zero; }
                Limits l = new Limits();
                l.LimitFlags = LimitActiveProcess; l.ActiveProcessLimit = 1;
                if (!SetInformationJobObject(job, ClassLimits, ref l, Marshal.SizeOf(typeof(Limits)))) { err = "SetInformationJobObject error " + Marshal.GetLastWin32Error(); CloseHandle(job); return IntPtr.Zero; }
                if (!AssignProcessToJobObject(job, GetCurrentProcess())) { err = "AssignProcessToJobObject error " + Marshal.GetLastWin32Error(); CloseHandle(job); return IntPtr.Zero; }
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

            // Number of processes ever seen in this job (including those blocked by the limit)
            public static long Seen(IntPtr job)
            {
                Acct a;
                if (!QueryInformationJobObject(job, ClassAccounting, out a, Marshal.SizeOf(typeof(Acct)), IntPtr.Zero)) return -1;
                return (long)a.TotalProcesses + a.TotalTerminatedProcesses;
            }
        }

        // Start a child process that does nothing (cmd /c exit 0): confirms that the job object's limit is in effect / has been lifted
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
            P("-- Startup task (scheduled task) --");
            string err;
            IntPtr job = R3Job.Lock(out err);
            if (job == IntPtr.Zero)
            {
                P("  [skip] could not put the self-test process into a job object (" + err + "): to avoid any risk of really creating a scheduled task, Startup.Set is not called");
                return;
            }
            bool unlocked = false;
            try
            {
                if (R3CanStartProcess())
                {
                    P("  [skip] the job object did not block a new process: to avoid any risk of really creating a scheduled task, Startup.Set is not called");
                    return;
                }
                long n0 = R3Job.Seen(job);
                R3SetDemo(1);       // Non-demo self-test: temporarily turn the demo flag on (only AppPaths.Demo)
                string m1, m2;
                Stopwatch sw = Stopwatch.StartNew();
                bool on = Startup.Set(true, out m1);
                bool off = Startup.Set(false, out m2);
                long ms = sw.ElapsedMilliseconds;
                long n1 = R3Job.Seen(job);
                R3SetDemo(r3DemoFlag);
                Check(on && off && m1.Contains("Demo mode") && m2.Contains("Demo mode"), "Demo mode: creating / deleting the startup task both return right away and say it is demo mode" + (on && off ? "" : " (actual: " + m1 + " / " + m2 + ")"));
                Check(n1 == n0 && n0 >= 0 && ms < 2000, "Demo mode: no process was started (the job object's process count is " + n0 + " before and after; schtasks.exe can't even start during this time)");
                if (!demoRun && !Sys.IsAdmin)
                {
                    R3SetDemo(0);
                    string m3;
                    bool r3 = Startup.Set(true, out m3);
                    long n2 = R3Job.Seen(job);
                    R3SetDemo(r3DemoFlag);
                    Check(!r3 && m3.Contains("administrator") && n2 == n1, "Restricted mode (no administrator rights): the scheduled task is not touched, the message says to elevate first, and no process is started");
                }
            }
            finally
            {
                R3SetDemo(r3DemoFlag);
                unlocked = R3Job.Unlock(job);
            }
            Check(unlocked && R3CanStartProcess(), "After the test the job object's limit is lifted: child processes start normally again");
        }
    }
}
