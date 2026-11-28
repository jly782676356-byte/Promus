// 检查更新:默认关闭,程序本身不联网。
//
//   · 自动检查默认是关的。关着的时候,每 30 天在本机弹一次小窗口问"要不要检查一下有没有新版本?"
//     (这个提醒本身不联网):「检查一次」「以后自动检查」「不再提醒」。关掉小窗口 = 30 天后再问。
//   · 只有你选了检查(提醒窗口、设置里的「立即检查」、或打开了自动检查)才会发一个 GET 请求到
//     https://api.github.com/repos/<owner>/<repo>/releases/latest,只带 User-Agent「Promus/版本号」,不发送你的任何数据。
//   · 打开自动检查后:启动后约 20 秒查一次,之后一直开着的话每天最多查一次。
//   · 有新版本:顶栏 PROMUS 右边出现一个小红点,托盘气泡提醒一次;点小红点 → 设置里的「更新与支持」→「前往更新页面」。
//     不会自动下载、不会自动安装。
//   · 演示模式(--demo)、环境变量 PROMUS_NO_UPDATE_CHECK=1:完全不联网,也不弹提醒。
//   · 测试用:环境变量 PROMUS_UPDATE_URL 把请求地址换成本机的假服务器(见 CONTRIBUTING.md)。
//   · 记录保存在数据文件夹的 update.txt。
//
// 编译器是系统自带的 csc(C# 5),所以这里不用 ?. 和字符串插值;JSON 用下面的小解析器,不引用额外的程序集。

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
        None,           // 还没检查过
        Newer,          // 有新版本
        UpToDate,       // 已是最新
        Disabled,       // 演示模式 / 被环境变量关掉
        Failed          // 没网、被限流、返回内容不对……
    }

    internal static class UpdateState
    {
        public const int PromptDays = 30;

        public static bool Auto;                    // 自动检查(默认关)
        public static bool NoPrompt;                // 不再每 30 天提醒
        public static DateTime PromptUtc = DateTime.MinValue;   // 上次提醒(或第一次启动)的时间
        public static string Latest = "";           // 最近一次知道的最新版本号,如 "0.2.0"
        public static string Url = "";              // 更新页面
        public static string Notified = "";         // 已经弹过托盘气泡的版本
        public static DateTime CheckedUtc = DateTime.MinValue;
        public static UpdateResult Last = UpdateResult.None;
        public static string Detail = "";           // 失败原因
        public static volatile bool Checking;
        static readonly object gate = new object();

        // 比当前版本新吗(用最近一次知道的最新版本现算:装了新版之后,红点自己就没了)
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
                    // 第一次启动:从现在开始数 30 天(第一次打开不打扰)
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
            // 放在 try 外面:文件读不了(被别的程序占着)也不能当成"从没提醒过",一启动就弹提醒
            if (PromptUtc == DateTime.MinValue) PromptUtc = DateTime.UtcNow;
            if (PromptUtc > DateTime.UtcNow.AddDays(1)) PromptUtc = DateTime.UtcNow;      // 系统时间被往回调过
        }

        static DateTime Ticks(string v, DateTime def)
        {
            long t;
            if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out t) && t > 0 && t < DateTime.MaxValue.Ticks) return new DateTime(t, DateTimeKind.Utc);
            return def;
        }

        public static void Save()
        {
            if (Config.NoSave || AppPaths.Demo) return;     // 截图 / 界面自检 / 演示模式不落盘
            lock (gate)
            {
                try
                {
                    Directory.CreateDirectory(Config.Dir);
                    File.WriteAllLines(FilePath, new string[]
                    {
                        "# Promus 检查更新的记录(程序自动维护)",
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

        // 该弹"要不要检查更新"的提醒了吗(纯本地判断,不联网)
        public static bool PromptDue(DateTime nowUtc)
        {
            if (Auto || NoPrompt || !UpdateChecker.Enabled()) return false;
            return nowUtc - PromptUtc >= TimeSpan.FromDays(PromptDays);
        }

        // 自动检查:离上次检查满一天了吗
        public static bool AutoDue(DateTime nowUtc)
        {
            if (!Auto || Checking || !UpdateChecker.Enabled()) return false;
            return nowUtc - CheckedUtc >= TimeSpan.FromHours(24) || CheckedUtc > nowUtc.AddDays(1);
        }

        // 给界面看的一句话
        public static string StatusText()
        {
            if (!UpdateChecker.Enabled()) return AppPaths.Demo ? "演示模式不联网,不检查更新。" : "已用环境变量关闭检查更新。";
            if (Checking) return "正在检查…";
            string when = CheckedUtc == DateTime.MinValue ? "" : "(上次检查:" + CheckedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ")";
            if (Available) return "有新版本 " + Latest + ",当前 " + AppInfo.Version + "。" + when;
            switch (Last)
            {
                case UpdateResult.Failed: return "检查失败:" + FailText(Detail) + "。" + when;
                case UpdateResult.UpToDate: return "已是最新版本(" + AppInfo.Version + ")。" + when;
            }
            if (CheckedUtc != DateTime.MinValue) return "已是最新版本(" + AppInfo.Version + ")。" + when;
            return "还没检查过。";
        }

        public static string FailText(string d)
        {
            if (d == "network") return "连不上 GitHub(没网或被拦截)";
            if (d == "rate-limit") return "GitHub 暂时限制了访问次数,过一会儿再试";
            if (d == "bad-response") return "GitHub 返回的内容看不懂";
            if (d.StartsWith("http-")) return "GitHub 返回错误 " + d.Substring(5);
            return "未知原因";
        }
    }

    internal static class UpdateChecker
    {
        // 「v0.2.0」「0.2.0-beta.1」→「0.2.0」;认不出来就是空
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

        // 取开头的数字部分:「v1.2.3」→ [1,2,3];「1.2」→ [1,2]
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

        // 只打开 GitHub 的页面(测试用的本机地址除外):接口返回的链接不能直接信
        public static bool SafeUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            if (url.IndexOfAny(new char[] { '"', ' ', '\r', '\n', '\t', '\\' }) >= 0) return false;
            if (url.IndexOf("..", StringComparison.Ordinal) >= 0 || url.IndexOf("%2e", StringComparison.OrdinalIgnoreCase) >= 0) return false;   // 浏览器会把 ../%2e%2e 化简成别的路径
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.UserInfo.Length > 0) return false;          // http://127.0.0.1:@别的主机/ 这种写法的真实主机不是前缀里那个
            // 只认本项目在 GitHub 上的页面(Release 页、仓库主页、#donate)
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
            // 测试用的覆盖地址只接受本机:一个残留的环境变量不能把请求引到外面的服务器
            Uri u;
            if (!string.IsNullOrEmpty(over) && Uri.TryCreate(over, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttp && u.UserInfo.Length == 0
                && (u.Host == "127.0.0.1" || string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase))) return over;
            return AppInfo.LatestApi;
        }

        public static bool Enabled()
        {
            return !AppPaths.Demo && Environment.GetEnvironmentVariable("PROMUS_NO_UPDATE_CHECK") != "1";
        }

        // 用浏览器打开(只开 SafeUrl 认可的地址)
        public static bool OpenPage(string url)
        {
            if (!SafeUrl(url)) return false;
            try
            {
                // 以管理员身份运行时直接 Process.Start(url),浏览器会继承管理员权限;交给(普通权限的)资源管理器去打开
                if (Sys.IsAdmin && !AppPaths.Demo)
                    System.Diagnostics.Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + url + "\"");
                else System.Diagnostics.Process.Start(url);
                return true;
            }
            catch { return false; }
        }

        // 阻塞地查一次(在后台线程里调)。结果写进 UpdateState;调用方负责回到界面线程刷新
        public static UpdateResult CheckBlocking()
        {
            if (!Enabled())
            {
                UpdateState.Last = UpdateResult.Disabled;
                UpdateState.Checking = false;       // CheckAsync 可能已经先把它设成 true 了
                return UpdateState.Last;
            }
            UpdateState.Checking = true;
            try
            {
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }      // TLS 1.2(.NET 4.x 的老默认值连不上 GitHub)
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
                    char[] buf = new char[256 * 1024];          // 最多读 256K 字符:Release 的 JSON 一般只有几 K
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
                if (draft || pre) ver = "";         // 草稿 / 预发布版不提醒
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
                    // 仓库还没有发布过 Release:不算出错,当作已是最新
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

        // 后台查一次;done 在后台线程里被调用(要碰界面请自己 BeginInvoke)。正在查的时候再调用会被忽略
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

    // 只够读 GitHub 返回的 JSON 的小解析器:对象 → Dictionary<string, object>,数组 → List<object>,
    // 字符串、数字(double)、true/false、null。格式不对就抛 FormatException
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
            i++;    // 开头的 "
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

    // 每 30 天一次的小窗口:"要不要检查一下有没有新版本?"(弹出来的时候还没联网)
    internal sealed class UpdatePromptForm : Form
    {
        public int Choice = -1;     // 0 检查一次 · 1 以后自动检查 · 2 不再提醒 · -1 直接关掉

        public UpdatePromptForm()
        {
            Text = "Promus · 检查更新";
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Bg; ForeColor = Theme.Main; Font = Theme.Base;
            ClientSize = new Size(Ui.S(500), Ui.S(214));
            KeyPreview = true;

            Label head = Ui.L("要不要检查一下有没有新版本?", Theme.Bold, Theme.Main, Theme.Bg);
            head.Location = new Point(Ui.S(22), Ui.S(20));
            Label body = Ui.L("已经 " + UpdateState.PromptDays + " 天没有提醒过了。检查会联网访问 GitHub 一次(只带程序名和版本号),\n不会自动下载或安装。这个提醒本身没有联网。", Theme.Base, Theme.Main, Theme.Bg);
            body.Location = new Point(Ui.S(22), Ui.S(52));
            Label note = Ui.L("以后可以在「设置 → 常规与外观 → 更新与支持」里改。", Theme.Small, Theme.Dim, Theme.Bg);
            note.Location = new Point(Ui.S(22), Ui.S(110));

            InkButton b0 = Ui.Btn("检查一次", true, 130, 32);
            InkButton b1 = Ui.Btn("以后自动检查", false, 130, 32);
            InkButton b2 = Ui.Btn("不再提醒", false, 130, 32);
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
