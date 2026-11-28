using System;
using System.Drawing;
using System.Windows.Forms;

namespace Promus
{
    // 主窗口里和"检查更新 / 支持这个项目 / 关于"有关的部分(逻辑在 Update.cs)
    internal sealed partial class MainForm
    {
        Section secUpdate;
        InkCheck chkUpdAuto, chkUpdRemind;
        InkButton btnUpdCheck, btnUpdPage, btnHome, btnDonate;
        Label lblUpd;
        bool updBalloon, updManual;
        string updShownText = "";
        int updPromptTick = -1;

        // 构造函数里调:读记录;开着自动检查就在启动后约 20 秒查一次
        void InitUpdate()
        {
            UpdateState.Load();
            top.DotClicked += delegate { GoUpdateSection(); };
            tray.BalloonTipClicked += delegate { if (updBalloon) { updBalloon = false; ShowFromTray(); GoUpdateSection(); } };
            tray.BalloonTipClosed += delegate { updBalloon = false; };
            if (UpdateState.AutoDue(DateTime.UtcNow) && !Config.NoSave) StartUpdateCheck(20000, false);
            SyncUpdateUi();
        }

        // 每秒一次(OnTick):红点、设置里的状态文字;每分钟看一次要不要自动检查 / 弹 30 天提醒
        void UpdateTick()
        {
            bool dot = UpdateState.Available;
            if (top.Dot != dot)
            {
                top.Dot = dot;
                tips.SetToolTip(top, dot ? "有新版本 " + UpdateState.Latest + " · 点红点查看" : "");
            }
            if (cur == 6) SyncUpdateUi();
            if (tickN % 60 != 0 || Config.NoSave) return;
            DateTime now = DateTime.UtcNow;
            if (UpdateState.AutoDue(now)) StartUpdateCheck(0, false);
            // 30 天提醒:只在主窗口开着、而且没有别的对话框时弹;窗口藏在托盘里就等下次打开
            else if (UpdateState.PromptDue(now) && Visible && WindowState != FormWindowState.Minimized && CanFocus && updPromptTick != tickN)
            {
                updPromptTick = tickN;
                ShowUpdatePrompt();
            }
        }

        void ShowUpdatePrompt()
        {
            int choice;
            using (UpdatePromptForm f = new UpdatePromptForm())
            {
                f.ShowDialog(this);
                choice = f.Choice;
            }
            UpdateState.PromptUtc = DateTime.UtcNow;
            if (choice == 1) UpdateState.Auto = true;
            if (choice == 2) UpdateState.NoPrompt = true;
            UpdateState.Save();
            SyncUpdateUi();
            if (choice == 0 || choice == 1) StartUpdateCheck(0, true);
            else if (choice == 2) SetStatus("以后不再提醒检查更新。需要时可以在「设置 → 常规与外观」里手动检查。");
            else SetStatus("好的," + UpdateState.PromptDays + " 天后再问。");
        }

        // manual = 用户点的(结果要在状态栏说一声;有新版本时问要不要打开下载页面)
        void StartUpdateCheck(int delayMs, bool manual)
        {
            if (!UpdateChecker.Enabled()) { if (manual) SetStatus(UpdateState.StatusText()); return; }
            if (manual) updManual = true;
            bool started = UpdateChecker.CheckAsync(delayMs, delegate(UpdateResult r)
            {
                try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action<UpdateResult>(OnUpdateResult), r); } catch { }
            });
            if (started && manual) SetStatus("正在检查更新…");
            SyncUpdateUi();
        }

        void OnUpdateResult(UpdateResult r)
        {
            bool manual = updManual; updManual = false;
            SyncUpdateUi();
            if (UpdateState.Available)
            {
                top.Dot = true;
                if (manual)
                {
                    SetStatus("有新版本 " + UpdateState.Latest + "。");
                    if (MessageBox.Show(this, "有新版本 " + UpdateState.Latest + "(当前 " + AppInfo.Version + ")。\n\n要在浏览器里打开下载页面吗?Promus 不会自动下载或安装。",
                        "Promus · 有新版本", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1) == DialogResult.Yes)
                        UpdateChecker.OpenPage(UpdateState.PageUrl);
                }
                else if (UpdateState.Notified != UpdateState.Latest && tray != null)
                {
                    UpdateState.Notified = UpdateState.Latest; UpdateState.Save();
                    updBalloon = true;
                    tray.ShowBalloonTip(6000, "Promus 有新版本 " + UpdateState.Latest, "点这里查看。不会自动下载或安装。", ToolTipIcon.Info);
                }
                return;
            }
            if (manual) SetStatus(UpdateState.StatusText());
            else if (r == UpdateResult.Failed) Log.Info("自动检查更新失败:" + UpdateState.FailText(UpdateState.Detail));
        }

        // 小红点 / 托盘气泡 → 设置 · 常规与外观 · 更新与支持
        void GoUpdateSection()
        {
            SelectPage(6);
            if (segSet.SelectedIndex != 0) segSet.SelectedIndex = 0;
            if (secUpdate != null) pSetGeneral.ScrollControlIntoView(secUpdate);
            LayoutGeneralTab();
        }

        void SyncUpdateUi()
        {
            if (lblUpd == null) return;
            string s = UpdateState.StatusText();
            if (s != updShownText) { updShownText = s; lblUpd.Text = s; lblUpd.ForeColor = UpdateState.Available ? Theme.Warn : Theme.Main; }
            bool en = UpdateChecker.Enabled();
            if (chkUpdAuto.Checked != UpdateState.Auto) { syncing = true; chkUpdAuto.Checked = UpdateState.Auto; syncing = false; }
            if (chkUpdRemind.Checked != !UpdateState.NoPrompt) { syncing = true; chkUpdRemind.Checked = !UpdateState.NoPrompt; syncing = false; }
            chkUpdAuto.Enabled = en; chkUpdRemind.Enabled = en && !UpdateState.Auto; btnUpdCheck.Enabled = en && !UpdateState.Checking;
            btnUpdPage.Text = UpdateState.Available ? "前往更新页面" : "查看所有版本";
            if (btnUpdPage.Primary != UpdateState.Available) { btnUpdPage.Primary = UpdateState.Available; btnUpdPage.Invalidate(); }
        }

        // 设置页里的「更新与支持」卡片(和「常规」「外观」并排的第三行,占满宽度)
        Section BuildUpdateSection()
        {
            Section u = new Section(); u.Title = "UPDATE|更新与支持"; secUpdate = u;
            Lb(u, "Promus " + AppInfo.Version + " · 独立的个人开源项目(MIT),与 Microsoft、NVIDIA、ASUS 等公司无关。", 14, 38, Theme.Small, Theme.Dim);
            chkUpdAuto = At(u, Ui.Chk("自动检查更新(启动时和之后每天最多一次,会联网访问 GitHub)", Theme.Bg), 14, 62);
            chkUpdRemind = At(u, Ui.Chk("没开自动检查时,每 " + UpdateState.PromptDays + " 天问我一次要不要检查", Theme.Bg), 14, 90);
            lblUpd = Lb(u, "", 14, 124, Theme.Base, Theme.Main);
            Label note = Lb(u, "检查更新只向 GitHub 发一个请求,只带程序名和版本号;不会自动下载或安装。默认关闭,程序平时不联网。", 14, 150, Theme.Small, Theme.Dim);
            note.AutoSize = false; note.Size = new Size(S(560), S(34));

            btnUpdCheck = Ui.Btn("立即检查", false, 128, 30);
            btnUpdPage = Ui.Btn("查看所有版本", false, 128, 30);
            btnHome = Ui.Btn("项目主页", false, 128, 30);
            btnDonate = Ui.Btn("捐赠支持…", false, 128, 30);
            u.Controls.Add(btnUpdCheck); u.Controls.Add(btnUpdPage); u.Controls.Add(btnHome); u.Controls.Add(btnDonate);
            tips.SetToolTip(btnDonate, "在浏览器里打开项目主页的捐赠说明");
            tips.SetToolTip(btnHome, AppInfo.RepoUrl);
            u.Resize += delegate
            {
                int bw = btnUpdCheck.Width, gap = S(10), x2 = u.Width - S(14) - bw, x1 = x2 - gap - bw;
                btnUpdCheck.Location = new Point(x1, S(58)); btnUpdPage.Location = new Point(x2, S(58));
                btnHome.Location = new Point(x1, S(98)); btnDonate.Location = new Point(x2, S(98));
                note.Width = Math.Max(S(200), x1 - S(28));
            };

            chkUpdAuto.CheckedChanged += delegate
            {
                if (syncing) return;
                UpdateState.Auto = chkUpdAuto.Checked; UpdateState.Save();
                SetStatus(UpdateState.Auto ? "已开启自动检查更新(每天最多一次)。" : "已关闭自动检查更新。");
                if (UpdateState.Auto && UpdateState.AutoDue(DateTime.UtcNow)) StartUpdateCheck(0, false);
                SyncUpdateUi();
            };
            chkUpdRemind.CheckedChanged += delegate
            {
                if (syncing) return;
                UpdateState.NoPrompt = !chkUpdRemind.Checked;
                if (!UpdateState.NoPrompt) UpdateState.PromptUtc = DateTime.UtcNow;     // 重新打开提醒:从今天开始数
                UpdateState.Save(); SyncUpdateUi();
            };
            btnUpdCheck.Click += delegate { StartUpdateCheck(0, true); };
            btnUpdPage.Click += delegate { UpdateChecker.OpenPage(UpdateState.Available ? UpdateState.PageUrl : AppInfo.RepoUrl + "/releases"); };
            btnHome.Click += delegate { UpdateChecker.OpenPage(AppInfo.RepoUrl); };
            btnDonate.Click += delegate { UpdateChecker.OpenPage(AppInfo.DonateUrl); };
            return u;
        }
    }
}
