using System;
using System.Drawing;
using System.Windows.Forms;

namespace Promus
{
    // The parts of the main window about "check for updates / support this project / about" (the logic is in Update.cs)
    internal sealed partial class MainForm
    {
        Section secUpdate;
        InkCheck chkUpdAuto, chkUpdRemind;
        InkButton btnUpdCheck, btnUpdPage, btnHome, btnDonate;
        Label lblUpd;
        bool updBalloon, updManual;
        string updShownText = "";
        int updPromptTick = -1;

        // Called from the constructor: load the saved state; if auto-check is on, check once about 20 s after startup
        void InitUpdate()
        {
            UpdateState.Load();
            top.DotClicked += delegate { GoUpdateSection(); };
            tray.BalloonTipClicked += delegate { if (updBalloon) { updBalloon = false; ShowFromTray(); GoUpdateSection(); } };
            tray.BalloonTipClosed += delegate { updBalloon = false; };
            if (UpdateState.AutoDue(DateTime.UtcNow) && !Config.NoSave) StartUpdateCheck(20000, false);
            SyncUpdateUi();
        }

        // Once a second (OnTick): red dot and the status text in Settings; once a minute, see whether an auto-check or the 30-day reminder is due
        void UpdateTick()
        {
            bool dot = UpdateState.Available;
            if (top.Dot != dot)
            {
                top.Dot = dot;
                tips.SetToolTip(top, dot ? "New version available: " + UpdateState.Latest + " · click the red dot to see it" : "");
            }
            if (cur == 6) SyncUpdateUi();
            if (tickN % 60 != 0 || Config.NoSave) return;
            DateTime now = DateTime.UtcNow;
            if (UpdateState.AutoDue(now)) StartUpdateCheck(0, false);
            // 30-day reminder: only shown while the main window is open and no other dialog is up; if the window is hidden in the tray, wait until it is opened next time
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
            else if (choice == 2) SetStatus("You won't be reminded to check for updates again. You can still check manually in 'Settings → General'.");
            else SetStatus("OK, I'll ask again in " + UpdateState.PromptDays + " days.");
        }

        // manual = started by the user (report the result in the status bar; if there is a new version, ask whether to open the download page)
        void StartUpdateCheck(int delayMs, bool manual)
        {
            if (!UpdateChecker.Enabled()) { if (manual) SetStatus(UpdateState.StatusText()); return; }
            if (manual) updManual = true;
            bool started = UpdateChecker.CheckAsync(delayMs, delegate(UpdateResult r)
            {
                try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action<UpdateResult>(OnUpdateResult), r); } catch { }
            });
            if (started && manual) SetStatus("Checking for updates…");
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
                    SetStatus("New version available: " + UpdateState.Latest + ". ");
                    if (MessageBox.Show(this, "New version available: " + UpdateState.Latest + " (current " + AppInfo.Version + ").\n\nOpen the download page in your browser? Promus never downloads or installs anything by itself.",
                        "Promus · New version", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1) == DialogResult.Yes)
                        UpdateChecker.OpenPage(UpdateState.PageUrl);
                }
                else if (UpdateState.Notified != UpdateState.Latest && tray != null)
                {
                    UpdateState.Notified = UpdateState.Latest; UpdateState.Save();
                    updBalloon = true;
                    tray.ShowBalloonTip(6000, "Promus: new version " + UpdateState.Latest, "Click here to see it. Nothing is downloaded or installed automatically.", ToolTipIcon.Info);
                }
                return;
            }
            if (manual) SetStatus(UpdateState.StatusText());
            else if (r == UpdateResult.Failed) Log.Info("Automatic update check failed: " + UpdateState.FailText(UpdateState.Detail));
        }

        // Red dot / tray balloon → Settings · General · Updates & support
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
            btnUpdPage.Text = UpdateState.Available ? "Open release page" : "All releases";
            if (btnUpdPage.Primary != UpdateState.Available) { btnUpdPage.Primary = UpdateState.Available; btnUpdPage.Invalidate(); }
        }

        // The "Updates & support" card on the Settings page (third row below "General" and "Appearance", full width)
        Section BuildUpdateSection()
        {
            Section u = new Section(); u.Title = "UPDATE|Updates & support"; secUpdate = u;
            Lb(u, "Promus " + AppInfo.Version + " · an independent personal open-source project (MIT), not affiliated with Microsoft, NVIDIA, ASUS or any other company.", 14, 38, Theme.Small, Theme.Dim);
            chkUpdAuto = At(u, Ui.Chk("Check for updates automatically (at startup, then at most once a day; connects to GitHub)", Theme.Bg), 14, 62);
            chkUpdRemind = At(u, Ui.Chk("When auto-check is off, ask me every " + UpdateState.PromptDays + " days whether to check", Theme.Bg), 14, 90);
            lblUpd = Lb(u, "", 14, 124, Theme.Base, Theme.Main);
            Label note = Lb(u, "An update check sends a single request to GitHub carrying only the program name and version; nothing is downloaded or installed automatically. Off by default; apart from this check, the program never goes online.", 14, 150, Theme.Small, Theme.Dim);
            note.AutoSize = false; note.Size = new Size(S(560), S(34));

            btnUpdCheck = Ui.Btn("Check now", false, 128, 30);
            btnUpdPage = Ui.Btn("All releases", false, 128, 30);
            btnHome = Ui.Btn("Project page", false, 128, 30);
            btnDonate = Ui.Btn("Donate…", false, 128, 30);
            u.Controls.Add(btnUpdCheck); u.Controls.Add(btnUpdPage); u.Controls.Add(btnHome); u.Controls.Add(btnDonate);
            tips.SetToolTip(btnDonate, "Opens the donation info on the project page in your browser");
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
                SetStatus(UpdateState.Auto ? "Automatic update check on (at most once a day)." : "Automatic update check off.");
                if (UpdateState.Auto && UpdateState.AutoDue(DateTime.UtcNow)) StartUpdateCheck(0, false);
                SyncUpdateUi();
            };
            chkUpdRemind.CheckedChanged += delegate
            {
                if (syncing) return;
                UpdateState.NoPrompt = !chkUpdRemind.Checked;
                if (!UpdateState.NoPrompt) UpdateState.PromptUtc = DateTime.UtcNow;     // Reminder turned back on: count from today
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
