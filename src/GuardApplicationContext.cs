using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace K2FloodGuard
{
    /// <summary>タスクトレイ常駐と、検知条件の設定を担当する。</summary>
    public sealed class GuardApplicationContext : ApplicationContext
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly NotifyIcon trayIcon;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem statusItem;
        private readonly ToolStripMenuItem toggleItem;
        private readonly ToolStripMenuItem countItem;
        private readonly ToolStripMenuItem modelItem;
        private readonly ToolStripMenuItem highItem;
        private readonly ToolStripMenuItem standardItem;
        private readonly ToolStripMenuItem lowItem;
        private readonly System.Windows.Forms.Timer statusTimer;
        private readonly KeyboardHook hook;

        private IInputDetector detector = new FloodDetector(DetectorSettings.Standard());
        private string modelStatus = "既定ルール";
        private int sensitivityLevel = 1;
        private bool protectionEnabled = true;
        private bool hookFailed;
        private bool noticePending;
        private bool errorPending;
        private bool cleanedUp;
        private string errorMessage = string.Empty;
        private long detectionCount;
        private long suppressedCount;
        private long lastNoticeMs = long.MinValue;

        public GuardApplicationContext()
        {
            LoadLearnedModel();
            menu = new ContextMenuStrip();

            statusItem = new ToolStripMenuItem("保護中");
            statusItem.Enabled = false;

            toggleItem = new ToolStripMenuItem("保護を停止（全入力を通す）");
            toggleItem.Click += delegate { ToggleProtection(); };

            countItem = new ToolStripMenuItem("検知 0 回 / 抑止 0 件");
            countItem.Enabled = false;

            modelItem = new ToolStripMenuItem(modelStatus);
            modelItem.Enabled = false;

            ToolStripMenuItem sensitivityItem = new ToolStripMenuItem("感度");
            highItem = CreateSensitivityItem("高（早く止める）", 0);
            standardItem = CreateSensitivityItem("標準（推奨）", 1);
            lowItem = CreateSensitivityItem("低（誤検知を減らす）", 2);
            sensitivityItem.DropDownItems.Add(highItem);
            sensitivityItem.DropDownItems.Add(standardItem);
            sensitivityItem.DropDownItems.Add(lowItem);

            ToolStripMenuItem aboutItem = new ToolStripMenuItem("このソフトについて");
            aboutItem.Click += delegate { ShowAbout(); };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("終了");
            exitItem.Click += delegate { Application.Exit(); };

            menu.Items.Add(statusItem);
            menu.Items.Add(countItem);
            menu.Items.Add(modelItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(toggleItem);
            menu.Items.Add(sensitivityItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(aboutItem);
            menu.Items.Add(exitItem);

            trayIcon = new NotifyIcon();
            trayIcon.Icon = SystemIcons.Shield;
            trayIcon.Text = "K2 Flood Guard - 保護中";
            trayIcon.ContextMenuStrip = menu;
            trayIcon.Visible = true;
            trayIcon.DoubleClick += delegate { ShowAbout(); };

            statusTimer = new System.Windows.Forms.Timer();
            statusTimer.Interval = 300;
            statusTimer.Tick += delegate { OnStatusTimer(); };

            hook = new KeyboardHook();
            hook.KeyDown += OnKeyDown;
            hook.Error += OnHookError;
            try
            {
                hook.Start();
            }
            catch (Exception ex)
            {
                hookFailed = true;
                protectionEnabled = false;
                hook.Enabled = false;
                errorMessage = ex.Message;
            }

            UpdateSensitivityChecks();
            UpdateMenu();
            statusTimer.Start();

            if (hookFailed)
            {
                MessageBox.Show(
                    "キーボードフックを開始できなかったため、保護は停止しています。\n\n" + errorMessage,
                    "K2 Flood Guard",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            else
            {
                trayIcon.ShowBalloonTip(
                    3000,
                    "K2 Flood Guard",
                    "保護を開始しました。キー入力の保存・外部送信は行いません。",
                    ToolTipIcon.Info);
            }
        }

        private ToolStripMenuItem CreateSensitivityItem(string text, int level)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text);
            item.Tag = level;
            item.Click += delegate(object sender, EventArgs e)
            {
                ChangeSensitivity((int)((ToolStripMenuItem)sender).Tag);
            };
            return item;
        }

        private bool OnKeyDown(uint scanCode, uint flags)
        {
            if (!protectionEnabled || hookFailed)
                return false;

            const uint injected = KeyboardHook.LLKHF_INJECTED | KeyboardHook.LLKHF_LOWER_IL_INJECTED;
            if ((flags & injected) != 0)
                return false;

            DetectorResult result = detector.ProcessDown(scanCode, clock.ElapsedMilliseconds);
            if (result.Suppress)
                suppressedCount++;
            if (result.Triggered)
            {
                detectionCount++;
                // ネイティブのフック内で UI を開かず、タイマー側で通知する。
                noticePending = true;
            }
            return result.Suppress;
        }

        private void OnHookError(Exception ex)
        {
            hookFailed = true;
            protectionEnabled = false;
            errorMessage = ex.Message;
            errorPending = true;
            detector.Reset();
        }

        private void OnStatusTimer()
        {
            if (errorPending)
            {
                errorPending = false;
                UpdateMenu();
                MessageBox.Show(
                    "キーボードフックでエラーが発生したため、保護を停止しました。\n\n" + errorMessage,
                    "K2 Flood Guard",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }

            if (noticePending)
            {
                noticePending = false;
                long now = clock.ElapsedMilliseconds;
                if (!hookFailed && (lastNoticeMs == long.MinValue || now - lastNoticeMs >= 3000))
                {
                    lastNoticeMs = now;
                    trayIcon.ShowBalloonTip(
                        2500,
                        "異常な連打を検知",
                        "該当キーの入力を一時的に抑止しています。",
                        ToolTipIcon.Warning);
                }
            }

            UpdateMenu();
        }

        private void LoadLearnedModel()
        {
            string path = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "K2FloodGuard.model.json");
            if (!File.Exists(path))
                return;

            try
            {
                detector = new LearnedDetector(LearningModel.Load(path));
                modelStatus = "学習モデル: 適用中";
                sensitivityLevel = -1;
            }
            catch (Exception)
            {
                // 不正・非公開・訓練誤検知ありのモデルは使わず、安全な既定ルールへ戻す。
                detector = new FloodDetector(DetectorSettings.Standard());
                modelStatus = "学習モデル: 読み込み失敗→既定";
            }
        }

        private void ToggleProtection()
        {
            if (hookFailed)
            {
                MessageBox.Show(
                    "フックが停止しているため保護を再開できません。アプリを終了して再起動してください。\n\n" + errorMessage,
                    "K2 Flood Guard",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            protectionEnabled = !protectionEnabled;
            hook.Enabled = protectionEnabled;
            detector.Reset();
            UpdateMenu();
        }

        private void ChangeSensitivity(int level)
        {
            DetectorSettings newSettings;
            switch (level)
            {
                case 0:
                    newSettings = DetectorSettings.HighSensitivity();
                    break;
                case 1:
                    newSettings = DetectorSettings.Standard();
                    break;
                case 2:
                    newSettings = DetectorSettings.LowSensitivity();
                    break;
                default:
                    return;
            }

            sensitivityLevel = level;
            detector = new FloodDetector(newSettings);
            modelStatus = "既定ルール（手動感度）";
            UpdateSensitivityChecks();
            UpdateMenu();
        }

        private void UpdateSensitivityChecks()
        {
            highItem.Checked = sensitivityLevel == 0;
            standardItem.Checked = sensitivityLevel == 1;
            lowItem.Checked = sensitivityLevel == 2;
        }

        private void UpdateMenu()
        {
            string state = hookFailed ? "エラーで停止中" :
                (protectionEnabled ? "保護中" : "停止中");
            statusItem.Text = state;
            toggleItem.Text = protectionEnabled ? "保護を停止（全入力を通す）" : "保護を再開";
            toggleItem.Enabled = !hookFailed;
            countItem.Text = "検知 " + detectionCount + " 回 / 抑止 " + suppressedCount + " 件";
            modelItem.Text = modelStatus;
            trayIcon.Text = "K2 Flood Guard - " + state;
        }

        private void ShowAbout()
        {
            MessageBox.Show(
                "K2 Flood Guard 1.1\n\n" +
                "人間ではありえない速度の数字段入力を検知し、該当キーの down イベントだけを一時的に抑止します。\n" +
                "検出方式: " + modelStatus + "\n\n" +
                "・キー内容の保存・外部送信はしません\n" +
                "・管理者権限は不要です\n" +
                "・検知前の入力は取り消せません\n" +
                "・前の入力へ Backspace や Ctrl+Z を自動送信することはありません\n" +
                "・同じパターンを別のキーボードが入力した場合も抑止します\n" +
                "・管理者権限で動いているアプリには効かない場合があります\n\n" +
                "K2 本体の故障を修理するソフトではありません。",
                "K2 Flood Guard",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void Cleanup()
        {
            if (cleanedUp)
                return;
            cleanedUp = true;

            if (statusTimer != null)
            {
                statusTimer.Stop();
                statusTimer.Dispose();
            }
            if (hook != null)
            {
                hook.KeyDown -= OnKeyDown;
                hook.Error -= OnHookError;
                try { hook.Dispose(); }
                catch { }
            }
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
            }
            if (menu != null)
                menu.Dispose();
        }

        protected override void ExitThreadCore()
        {
            Cleanup();
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Cleanup();
            base.Dispose(disposing);
        }
    }
}
