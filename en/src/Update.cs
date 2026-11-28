// Update check: off by default; the program itself does not go online.
//
//   · Auto-check is off by default. While it is off, every 30 days a small local dialog asks "Check for a new version?"
//     (the reminder itself does not use the network): "Check once", "Always check", "Don't remind me". Closing the dialog = ask again in 30 days.
//   · Only when you choose to check (the reminder dialog, "Check now" in Settings, or auto-check turned on) is a single GET request sent to
//     https://api.github.com/repos/<owner>/<repo>/releases/latest, carrying only the User-Agent "Promus/x.y.z" (the version number); none of your data is sent.
//   · With auto-check on: one check about 20 seconds after startup, then at most once a day while the program keeps running.
//   · New version available: a small red dot appears to the right of PROMUS in the top bar, and a tray balloon tells you once; red dot → "Updates & support" in Settings → "Open release page".
//     Nothing is downloaded or installed automatically.
//   · Demo mode (--demo) or the environment variable PROMUS_NO_UPDATE_CHECK=1: no network access at all, and no reminder.
//   · For testing: the environment variable PROMUS_UPDATE_URL points the request at a fake local server (see CONTRIBUTING.md).
//   · The state is kept in update.txt in the data folder.
//
// The compiler is the csc that ships with Windows (C# 5), so no ?. or string interpolation here; JSON is read with the small parser below, so no extra assembly is referenced.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Promus
{
    internal enum UpdateResult
    {
        None,           // not checked yet
        Newer,          // a newer version exists
        UpToDate,       // up to date
        Disabled,       // demo mode / turned off by an environment variable
        Failed          // offline, rate-limited, unexpected response…
    }

    internal static class UpdateState
    {
        public const int PromptDays = 30;

        public static bool Auto;                    // auto-check (off by default)
        public static bool NoPrompt;                // no more 30-day reminders
        public static DateTime PromptUtc = DateTime.MinValue;   // time of the last reminder (or of the first start)
        public static string Latest = "";           // the latest version number seen most recently, e.g. "0.2.0"
        public static string Url = "";              // release page
        public static string Notified = "";         // the version a tray balloon was already shown for
        public static DateTime CheckedUtc = DateTime.MinValue;
        public static UpdateResult Last = UpdateResult.None;
        public static string Detail = "";           // failure reason
        public static volatile bool Checking;
        static readonly object gate = new object();

        // Newer than the running version? (computed on the fly from the latest known version: once the new version is installed, the red dot goes away by itself)
        public static bool Available
        {
            get { return Latest.Length > 0 && UpdateChecker.IsNewer(Latest, AppInfo.Version); }
        }

        public static string PageUrl
        {
            get { return Url.Length > 0 ? Url : AppInfo.ReleasesUrl; }
        }

        static string FilePath
        {
            get { return Path.Combine(Config.Dir, "update.txt"); }
        }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    // first start: count 30 days from now (don't bother the user on the first launch)
                    PromptUtc = DateTime.UtcNow;
                    Save();
                    return;
                }
                foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    if (k == "auto") Auto = v == "1";
                    else if (k == "noprompt") NoPrompt = v == "1";
                    else if (k == "prompted") PromptUtc = Ticks(v, PromptUtc);
                    else if (k == "latest") Latest = UpdateChecker.CleanVersion(v);
                    else if (k == "url" && UpdateChecker.SafeUrl(v)) Url = v;
                    else if (k == "notified") Notified = UpdateChecker.CleanVersion(v);
                    else if (k == "checked") CheckedUtc = Ticks(v, CheckedUtc);
                }
            }
            catch (Exception)
            {
            }
            // Outside the try: a file that can't be read (held by another program) must not count as "never reminded" either and pop up the reminder right at startup
            if (PromptUtc == DateTime.MinValue) PromptUtc = DateTime.UtcNow;
            if (PromptUtc > DateTime.UtcNow.AddDays(1)) PromptUtc = DateTime.UtcNow;      // the system clock was set back
        }

        static DateTime Ticks(string v, DateTime def)
        {
            long t;
            if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out t) && t > 0 && t < DateTime.MaxValue.Ticks) return new DateTime(t, DateTimeKind.Utc);
            return def;
        }

        public static void Save()
        {
            if (Config.NoSave || AppPaths.Demo) return;     // screenshots / UI self-test / demo mode don't write to disk
            lock (gate)
            {
                try
                {
                    Directory.CreateDirectory(Config.Dir);
                    File.WriteAllLines(FilePath, new string[]
                    {
                        "# Promus update-check record (maintained automatically by the program)",
                        "auto=" + (Auto ? "1" : "0"),
                        "noprompt=" + (NoPrompt ? "1" : "0"),
                        "prompted=" + PromptUtc.Ticks.ToString(CultureInfo.InvariantCulture),
                        "latest=" + Latest,
                        "url=" + Url,
                        "notified=" + Notified,
                        "checked=" + CheckedUtc.Ticks.ToString(CultureInfo.InvariantCulture)
                    }, new UTF8Encoding(false));
                }
                catch (Exception)
                {
                }
            }
        }

        // Is the "check for updates?" reminder due? (a purely local decision, no network)
        public static bool PromptDue(DateTime nowUtc)
        {
            if (Auto || NoPrompt || !UpdateChecker.Enabled()) return false;
            return nowUtc - PromptUtc >= TimeSpan.FromDays(PromptDays);
        }

        // auto-check: has a full day passed since the last check?
        public static bool AutoDue(DateTime nowUtc)
        {
            if (!Auto || Checking || !UpdateChecker.Enabled()) return false;
            return nowUtc - CheckedUtc >= TimeSpan.FromHours(24) || CheckedUtc > nowUtc.AddDays(1);
        }

        // one-line status for the UI
        public static string StatusText()
        {
            if (!UpdateChecker.Enabled()) return AppPaths.Demo ? "Demo mode stays offline and does not check for updates." : "Update checking is turned off by an environment variable.";
            if (Checking) return "Checking…";
            string when = CheckedUtc == DateTime.MinValue ? "" : "(last checked " + CheckedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ")";
            if (Available) return "New version available: " + Latest + ", current " + AppInfo.Version + ". " + when;
            switch (Last)
            {
                case UpdateResult.Failed: return "Check failed: " + FailText(Detail) + ". " + when;
                case UpdateResult.UpToDate: return "Up to date (" + AppInfo.Version + "). " + when;
            }
            if (CheckedUtc != DateTime.MinValue) return "Up to date (" + AppInfo.Version + "). " + when;
            return "Not checked yet.";
        }

        public static string FailText(string d)
        {
            if (d == "network") return "can't reach GitHub (offline or blocked)";
            if (d == "rate-limit") return "GitHub is limiting requests for now; try again later";
            if (d == "bad-response") return "GitHub's response could not be understood";
            if (d.StartsWith("http-")) return "GitHub returned error " + d.Substring(5);
            return "unknown reason";
        }
    }

    internal static class UpdateChecker
    {
        // "v0.2.0", "0.2.0-beta.1" → "0.2.0"; empty if it can't be recognized
        public static string CleanVersion(string tag)
        {
            int[] p = Parse(tag);
            if (p == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < p.Length; i++)
            {
                if (i > 0) sb.Append('.');
                sb.Append(p[i].ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        // take the leading numeric part: "v1.2.3" → [1,2,3]; "1.2" → [1,2]
        public static int[] Parse(string tag)
        {
            if (tag == null) return null;
            string s = tag.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            List<int> parts = new List<int>();
            int i = 0;
            while (i < s.Length)
            {
                int start = i;
                while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
                if (i == start) break;
                int n;
                if (!int.TryParse(s.Substring(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture, out n)) return null;
                parts.Add(n);
                if (i < s.Length && s[i] == '.' && i + 1 < s.Length && s[i + 1] >= '0' && s[i + 1] <= '9') { i++; continue; }
                break;
            }
            return parts.Count > 0 ? parts.ToArray() : null;
        }

        public static bool IsNewer(string remote, string local)
        {
            int[] r = Parse(remote), l = Parse(local);
            if (r == null || l == null) return false;
            int n = Math.Max(r.Length, l.Length);
            for (int i = 0; i < n; i++)
            {
                int a = i < r.Length ? r[i] : 0, b = i < l.Length ? l[i] : 0;
                if (a != b) return a > b;
            }
            return false;
        }

        // Only open GitHub pages (except the local test address): a link returned by the API can't be trusted as is
        public static bool SafeUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            if (url.IndexOfAny(new char[] { '"', ' ', '\r', '\n', '\t', '\\' }) >= 0) return false;
            if (url.IndexOf("..", StringComparison.Ordinal) >= 0 || url.IndexOf("%2e", StringComparison.OrdinalIgnoreCase) >= 0) return false;   // Browsers simplify ../%2e%2e into a different path
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.UserInfo.Length > 0) return false;          // With http://127.0.0.1:@otherhost/ the real host is not the one in the prefix
            // Only this project's pages on GitHub (release page, repo home, #donate)
            string repo = "/" + AppInfo.RepoOwner + "/" + AppInfo.RepoName;
            if (u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(u.AbsolutePath, repo, StringComparison.OrdinalIgnoreCase) || u.AbsolutePath.StartsWith(repo + "/", StringComparison.OrdinalIgnoreCase)))
                return true;
            return Environment.GetEnvironmentVariable("PROMUS_UPDATE_URL") != null && u.Scheme == Uri.UriSchemeHttp
                && (u.Host == "127.0.0.1" || string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase));
        }

        static string ApiUrl()
        {
            string over = Environment.GetEnvironmentVariable("PROMUS_UPDATE_URL");
            // The test override URL only accepts the local machine: a leftover environment variable must not send requests to an outside server
            Uri u;
            if (!string.IsNullOrEmpty(over) && Uri.TryCreate(over, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttp && u.UserInfo.Length == 0
                && (u.Host == "127.0.0.1" || string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase))) return over;
            return AppInfo.LatestApi;
        }

        public static bool Enabled()
        {
            return !AppPaths.Demo && Environment.GetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK") != "1";
        }

        // open in the browser (only addresses that SafeUrl accepts)
        public static bool OpenPage(string url)
        {
            if (!SafeUrl(url)) return false;
            try
            {
                // Running as administrator, Process.Start(url) would make the browser inherit administrator rights; let the (non-elevated) Explorer open it instead
                if (Sys.IsAdmin && !AppPaths.Demo)
                    System.Diagnostics.Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + url + "\"");
                else System.Diagnostics.Process.Start(url);
                return true;
            }
            catch { return false; }
        }

        // One blocking check (call it on a background thread). The result goes into UpdateState; the caller is responsible for refreshing on the UI thread
        public static UpdateResult CheckBlocking()
        {
            if (!Enabled())
            {
                UpdateState.Last = UpdateResult.Disabled;
                UpdateState.Checking = false;       // CheckAsync may already have set it to true
                return UpdateState.Last;
            }
            UpdateState.Checking = true;
            try
            {
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }      // TLS 1.2 (with the old .NET 4.x defaults GitHub can't be reached)
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ApiUrl());
                req.Method = "GET";
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;
                req.UserAgent = "Promus/" + AppInfo.Version;
                req.Accept = "application/vnd.github+json";
                string text;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    char[] buf = new char[256 * 1024];          // read at most 256K characters: a release's JSON is usually only a few K
                    int n = sr.ReadBlock(buf, 0, buf.Length);
                    text = new string(buf, 0, n);
                }
                Dictionary<string, object> root = MiniJson.Parse(text) as Dictionary<string, object>;
                string tag = root != null && root.ContainsKey("tag_name") ? root["tag_name"] as string : null;
                string ver = CleanVersion(tag);
                if (ver.Length == 0)
                {
                    UpdateState.Detail = "bad-response";
                    UpdateState.Last = UpdateResult.Failed;
                    return UpdateState.Last;
                }
                bool draft = root.ContainsKey("draft") && root["draft"] is bool && (bool)root["draft"];
                bool pre = root.ContainsKey("prerelease") && root["prerelease"] is bool && (bool)root["prerelease"];
                if (draft || pre) ver = "";         // no notice for drafts / pre-releases
                string url = root.ContainsKey("html_url") ? root["html_url"] as string : null;
                UpdateState.CheckedUtc = DateTime.UtcNow;
                if (ver.Length > 0)
                {
                    UpdateState.Latest = ver;
                    UpdateState.Url = SafeUrl(url) ? url : "";
                }
                UpdateState.Last = ver.Length > 0 && IsNewer(ver, AppInfo.Version) ? UpdateResult.Newer : UpdateResult.UpToDate;
                UpdateState.Detail = "";
                UpdateState.Save();
                return UpdateState.Last;
            }
            catch (WebException ex)
            {
                HttpWebResponse r = ex.Response as HttpWebResponse;
                int code = r == null ? 0 : (int)r.StatusCode;
                if (code == 404)
                {
                    // the repository has no release yet: not an error, treat it as up to date
                    UpdateState.CheckedUtc = DateTime.UtcNow;
                    UpdateState.Last = UpdateResult.UpToDate;
                    UpdateState.Detail = "no-release";
                    UpdateState.Save();
                    return UpdateState.Last;
                }
                UpdateState.Detail = code == 0 ? "network" : (code == 403 || code == 429 ? "rate-limit" : "http-" + code);
                UpdateState.Last = UpdateResult.Failed;
                return UpdateState.Last;
            }
            catch (Exception)
            {
                UpdateState.Detail = "bad-response";
                UpdateState.Last = UpdateResult.Failed;
                return UpdateState.Last;
            }
            finally
            {
                UpdateState.Checking = false;
            }
        }

        // One check in the background; done is called on the background thread (use BeginInvoke yourself to touch the UI). A call made while a check is running is ignored
        public static bool CheckAsync(int delayMs, Action<UpdateResult> done)
        {
            if (UpdateState.Checking || !Enabled()) return false;
            UpdateState.Checking = true;
            Thread t = new Thread(delegate()
            {
                UpdateResult res = UpdateResult.Failed;
                try
                {
                    if (delayMs > 0) Thread.Sleep(delayMs);
                    res = CheckBlocking();
                }
                catch (Exception) { UpdateState.Checking = false; }
                if (done != null) try { done(res); } catch { }
            });
            t.IsBackground = true; t.Name = "Promus.Update";
            t.Start();
            return true;
        }
    }

    // A small parser just good enough for the JSON GitHub returns: object → Dictionary<string, object>, array → List<object>,
    // string, number (double), true/false, null. Throws FormatException on malformed input
    internal static class MiniJson
    {
        public static object Parse(string s)
        {
            int i = 0;
            object v = Value(s, ref i, 0);
            Ws(s, ref i);
            if (i != s.Length) throw new FormatException("trailing");
            return v;
        }

        static void Ws(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        }

        static object Value(string s, ref int i, int depth)
        {
            if (depth > 64) throw new FormatException("depth");
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("eof");
            char c = s[i];
            if (c == '{')
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                i++; Ws(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i);
                    if (i >= s.Length || s[i] != '"') throw new FormatException("key");
                    string k = Str(s, ref i);
                    Ws(s, ref i);
                    if (i >= s.Length || s[i] != ':') throw new FormatException("colon");
                    i++;
                    d[k] = Value(s, ref i, depth + 1);
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; return d; }
                    throw new FormatException("object");
                }
            }
            if (c == '[')
            {
                List<object> a = new List<object>();
                i++; Ws(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref i, depth + 1));
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == ']') { i++; return a; }
                    throw new FormatException("array");
                }
            }
            if (c == '"') return Str(s, ref i);
            if (Word(s, ref i, "true")) return true;
            if (Word(s, ref i, "false")) return false;
            if (Word(s, ref i, "null")) return null;
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            double num;
            if (i == st || !double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out num)) throw new FormatException("value");
            return num;
        }

        static bool Word(string s, ref int i, string w)
        {
            if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false;
            i += w.Length; return true;
        }

        static string Str(string s, ref int i)
        {
            i++;    // the opening "
            StringBuilder sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("u");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4; break;
                    default: throw new FormatException("escape");
                }
            }
            throw new FormatException("string");
        }
    }

    // The small dialog shown every 30 days: "Check for a new version?" (nothing has gone online yet when it appears)
    internal sealed class UpdatePromptForm : Form
    {
        public int Choice = -1;     // 0 Check once · 1 Always check · 2 Don't remind me · -1 simply closed

        public UpdatePromptForm()
        {
            Text = "Promus · Check for updates";
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Bg; ForeColor = Theme.Main; Font = Theme.Base;
            ClientSize = new Size(Ui.S(600), Ui.S(214));
            KeyPreview = true;

            Label head = Ui.L("Check for a new version?", Theme.Bold, Theme.Main, Theme.Bg);
            head.Location = new Point(Ui.S(22), Ui.S(20));
            Label body = Ui.L("" + UpdateState.PromptDays + " days since the last reminder. A check contacts GitHub once (app name and version only);\nnothing is downloaded or installed automatically. This reminder itself used no network.", Theme.Base, Theme.Main, Theme.Bg);
            body.Location = new Point(Ui.S(22), Ui.S(52));
            Label note = Ui.L("You can change this later in Settings → General → Updates & support.", Theme.Small, Theme.Dim, Theme.Bg);
            note.Location = new Point(Ui.S(22), Ui.S(110));

            InkButton b0 = Ui.Btn("Check once", true, 130, 32);
            InkButton b1 = Ui.Btn("Always check", false, 130, 32);
            InkButton b2 = Ui.Btn("Don't remind me", false, 130, 32);
            b0.Location = new Point(Ui.S(22), Ui.S(156));
            b1.Location = new Point(Ui.S(162), Ui.S(156));
            b2.Location = new Point(ClientSize.Width - Ui.S(22) - b2.Width, Ui.S(156));
            b0.Click += delegate { Choice = 0; Close(); };
            b1.Click += delegate { Choice = 1; Close(); };
            b2.Click += delegate { Choice = 2; Close(); };
            Controls.Add(head); Controls.Add(body); Controls.Add(note);
            Controls.Add(b0); Controls.Add(b1); Controls.Add(b2);
            AcceptButtonless(b0);
        }

        void AcceptButtonless(Control first) { Shown += delegate { first.Focus(); }; }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitle(this); }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
