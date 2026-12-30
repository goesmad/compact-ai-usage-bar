using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace CompactAiUsageBar
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool first;
            using (var instance = new Mutex(true, @"Local\CompactAiUsageBar", out first))
            {
                if (!first) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string home = Environment.GetEnvironmentVariable("CODEX_HOME");
                if (String.IsNullOrWhiteSpace(home))
                    home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
                Application.Run(new Overlay(new UsageLog(Path.Combine(home, "sessions"))));
                GC.KeepAlive(instance);
            }
        }
    }

    public sealed class Preferences
    {
        private static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static readonly string FilePath = Path.Combine(LocalData, "CompactAiUsageBar", "settings.json");

        public bool Weekly { get; set; }
        public bool ShowEstimatedPrompts { get; set; }
        public bool ShowTokenSpeed { get; set; }
        public bool ThreadSounds { get; set; }
        public int? X { get; set; }
        public int? Y { get; set; }
        public bool AnchorRight { get; set; }
        public bool AnchorBottom { get; set; }
        public ResetWatch[] Resets { get; set; }

        public Preferences()
        {
            Weekly = true;
            ShowEstimatedPrompts = true;
            ThreadSounds = true;
            Resets = new[] { new ResetWatch(), new ResetWatch(), new ResetWatch(), new ResetWatch() };
        }

        public static Preferences Load()
        {
            try
            {
                string path = File.Exists(FilePath) ? FilePath : Path.Combine(LocalData, "TokenSpendWatcher", "settings.json");
                var saved = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(path));
                if (saved != null && saved.Resets != null && saved.Resets.Length == 4 &&
                    Array.TrueForAll(saved.Resets, watch => watch != null)) return saved;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return new Preferences();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(this));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class Overlay : TrayWindow
    {
        private static readonly Color Ink = Color.FromArgb(248, 249, 250);
        private static readonly Color LabelInk = Color.FromArgb(199, 199, 199);
        private static readonly Color Cyan = Color.FromArgb(21, 239, 255);
        private static readonly Color Lime = Color.FromArgb(66, 255, 45);
        private static readonly Color Amber = Color.FromArgb(255, 189, 47);
        private static readonly Color Yellow = Color.FromArgb(255, 221, 80);
        private static readonly Color Rose = Color.FromArgb(255, 31, 57);
        private static readonly Color Pink = Color.FromArgb(255, 91, 220);
        private static readonly Color Blue = Color.FromArgb(90, 163, 255);
        private static readonly Color AlertBackground = Color.FromArgb(255, 14, 38);
        private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

        private readonly UsageLog log;
        private readonly Preferences preferences = Preferences.Load();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 3000 };
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly Icon trayIcon;
        private readonly System.Windows.Forms.Timer edgeTimer = new System.Windows.Forms.Timer { Interval = 500 };
        private readonly System.Windows.Forms.Timer hoverTimer = new System.Windows.Forms.Timer { Interval = 90 };
        private readonly System.Windows.Forms.Timer activityTimer = new System.Windows.Forms.Timer { Interval = 350 };
        private static readonly string[] ActivityFrames = { "...", "..", ".", ".." };
        private int activityFrame;
        private readonly Font label = new Font("Segoe UI", 8.25f, FontStyle.Regular);
        private readonly Font value = new Font("Segoe UI", 8.25f, FontStyle.Bold);
        private readonly List<Part> parts = new List<Part>();
        private Point dragOffset;
        private bool pressed;
        private bool dragging;
        private bool busy;
        private bool codexOpen;
        private bool claudeOpen;
        private bool quitting;
        private double scale = 1;
        private Snapshot weekly;
        private Snapshot fiveHour;
        private Quota[] claudeQuotas = new Quota[2];
        private readonly Quota[] confirmedCodex = new Quota[2];
        private DateTimeOffset liveCodexAt;
        private DateTimeOffset nextAccountCheck;
        private bool accountRefreshRequested;
        private DateTimeOffset nextCodexCheck;
        private int lastReset = -1;
        private int[] running = new int[2];
        private long outputRate;
        private readonly TurnSounds turnSounds = new TurnSounds();
        private readonly CodexDesktopRequests desktopRequests = new CodexDesktopRequests();
        private StatisticsPanel statistics;
        private UsageHistory history;
        private int awayTicks;
        private bool statisticsEntered;
        private Point? statisticsMenuOrigin;
        private int claudeStart;
        private Rectangle providerGap;
        private int providerRegionWidth;
        private Color claudeBackground;
        private Color partBackground;


        public Overlay(UsageLog log)
        {
            this.log = log;
            Text = "Compact AI Usage Bar";
            Name = "CompactAiUsageBar";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.Black;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AccessibleName = "AI usage overlay";

            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero)) scale = graphics.DpiX / 96.0;
            RenderSnapshot();
            PositionOverlay();

            PopulateMenu(menu, false);
            ContextMenuStrip = menu;

            trayIcon = LoadTrayIcon();
            tray.Icon = trayIcon ?? Icon;
            tray.Text = Text;
            PopulateMenu(trayMenu, true);
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += (sender, args) => ShowFromTray();
            tray.BalloonTipClicked += (sender, args) => { if (lastReset >= 0) EditResetNote(lastReset); };

            edgeTimer.Tick += (sender, args) => RaiseAtScreenEdge();
            hoverTimer.Tick += (sender, args) => CheckStatisticsHover();
            activityTimer.Tick += (sender, args) =>
            {
                activityFrame = (activityFrame + 1) % ActivityFrames.Length;
                Invalidate();
            };
            timer.Tick += async (sender, args) => await RefreshUsage();
            Shown += async (sender, args) =>
            {
                PositionOverlay();
                tray.Visible = true;
                timer.Start();
                edgeTimer.Start();
                RaiseAtScreenEdge();
                await RefreshUsage();
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        private void PopulateMenu(ContextMenuStrip target, bool fromTray)
        {
            var window = new ToolStripMenuItem("Switch 5H / 7D", null, (sender, args) => SetWindow(!preferences.Weekly));
            var estimates = new ToolStripMenuItem("Show estimated prompts left", null, (sender, args) =>
            {
                preferences.ShowEstimatedPrompts = !preferences.ShowEstimatedPrompts;
                preferences.Save();
                RenderSnapshot();
            });
            var refresh = new ToolStripMenuItem("Refresh Codex usage", null, async (sender, args) =>
            {
                accountRefreshRequested = true;
                await RefreshUsage();
            });
            var speed = new ToolStripMenuItem("Show token speed", null, (sender, args) =>
            {
                preferences.ShowTokenSpeed = !preferences.ShowTokenSpeed;
                preferences.Save();
                RenderSnapshot();
            });
            var sounds = new ToolStripMenuItem("Thread notification sounds", null, (sender, args) =>
            {
                preferences.ThreadSounds = !preferences.ThreadSounds;
                preferences.Save();
            });
            var show = new ToolStripMenuItem("Show overlay", null, (sender, args) => ShowFromTray());
            var stats = new ToolStripMenuItem("Statistics", null, (sender, args) =>
            {
                if (!Visible || WindowState == FormWindowState.Minimized) ShowFromTray();
                OpenStatistics(true);
            });
            var notes = new ToolStripMenuItem("Reset notes");
            for (int i = 0; i < preferences.Resets.Length; i++)
            {
                int index = i;
                notes.DropDownItems.Add(ResetName(index), null, (sender, args) => EditResetNote(index));
            }
            target.Items.AddRange(new ToolStripItem[] { window, estimates, speed, sounds, refresh, notes, stats, show, new ToolStripSeparator() });
            if (!fromTray) target.Items.Add("Hide to tray", null, (sender, args) => HideToTray());
            target.Items.Add("Exit", null, (sender, args) =>
            {
                SavePosition();
                quitting = true;
                Close();
            });
            target.Opening += (sender, args) =>
            {
                window.Text = preferences.Weekly ? "Switch to 5H" : "Switch to 7D";
                window.Visible = CanSwitchWindow;
                estimates.Checked = preferences.ShowEstimatedPrompts;
                speed.Checked = preferences.ShowTokenSpeed;
                sounds.Checked = preferences.ThreadSounds;
                show.Enabled = !Visible || WindowState == FormWindowState.Minimized;
            };
        }

        private static string ResetName(int index)
        {
            return (index < 2 ? "Codex" : "Claude") + (index % 2 == 0 ? " 7D" : " 5H");
        }

        private async void EditResetNote(int index)
        {
            var watch = preferences.Resets[index];
            using (var dialog = new TrayWindow { Text = ResetName(index) + " reset note", ClientSize = new Size(420, 230),
                StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, TopMost = true, Icon = Icon })
            {
                var note = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true,
                    MaxLength = 4000, Dock = DockStyle.Fill, Text = watch.Note ?? "" };
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38,
                    FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(3) };
                var save = new Button { Text = "Save", DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
                var copy = new Button { Text = "Copy" };
                copy.Click += (sender, args) =>
                {
                    if (note.Text.Length == 0) return;
                    try { Clipboard.SetText(note.Text); }
                    catch (ExternalException) { }
                };
                buttons.Controls.AddRange(new Control[] { save, cancel, copy });
                dialog.Controls.Add(note);
                dialog.Controls.Add(buttons);
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog() != DialogResult.OK) return;
                watch.Note = note.Text.Trim();
                if (watch.Note.Length == 0 && !watch.HitLimit) watch.DueTicks = 0;
                preferences.Save();
            }
            await RefreshUsage();
        }

        private void HideToTray()
        {
            CloseStatistics();
            SavePosition();
            Hide();
        }

        private void ShowFromTray()
        {
            WindowState = FormWindowState.Normal;
            Show();
            PositionOverlay();
            RaiseAtScreenEdge();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (!quitting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
            }
        }

        private async Task RefreshUsage()
        {
            if (busy) return;
            busy = true;
            bool wasCodexOpen = codexOpen;
            bool wantsHistory = statistics != null && statistics.Visible;
            var checkAt = DateTimeOffset.UtcNow;
            bool queryReset = checkAt >= nextCodexCheck &&
                (preferences.Resets[0].Due(checkAt.AddSeconds(-5)) || preferences.Resets[1].Due(checkAt.AddSeconds(-5)));
            bool queryAccount = accountRefreshRequested || checkAt >= nextAccountCheck;
            accountRefreshRequested = false;
            if (queryAccount || queryReset) nextAccountCheck = checkAt.AddMinutes(5);
            if (queryReset)
            {
                var recent = checkAt.AddMinutes(-15);
                bool overdue = preferences.Resets[0].Due(recent) || preferences.Resets[1].Due(recent);
                nextCodexCheck = checkAt.AddMinutes(overdue ? 5 : 1);
            }
            try
            {
                var results = await Task.Run(() =>
                {
                    var now = DateTimeOffset.UtcNow;
                    bool codex = UsageSources.CodexOpen();
                    bool claude = UsageSources.ClaudeOpen();
                    Snapshot week = null;
                    Snapshot shortWindow = null;
                    int[] threads = new int[2];
                    long rate = 0;
                    TurnSignal signal = TurnSignal.None;
                    UsageHistory stats = null;
                    bool historyFailed = false;
                    if (codex || wantsHistory)
                    {
                        try
                        {
                            log.Refresh(now, wantsHistory);
                            if (codex)
                            {
                                week = log.Summarize(now, true);
                                shortWindow = log.Summarize(now, false);
                                threads = log.Running(now);
                                rate = log.OutputTokensPerSecond(now);
                                signal = log.TakeSignal();
                            }
                            if (wantsHistory) stats = log.History(now);
                        }
                        catch (IOException) { historyFailed = wantsHistory; }
                        catch (UnauthorizedAccessException) { historyFailed = wantsHistory; }
                    }
                    if (codex && desktopRequests.Read(now) && signal < TurnSignal.Input) signal = TurnSignal.Input;
                    return new { Codex = codex, Claude = claude, Week = week, Short = shortWindow, Threads = threads, History = stats,
                        Rate = rate, Signal = signal, HistoryFailed = historyFailed,
                        ClaudeQuotas = claude ? UsageSources.ReadClaudeQuotas(now) : new Quota[2],
                        LiveCodex = queryReset || (codex && (queryAccount || !wasCodexOpen)) ? CodexQuotaProbe.Read() : new Quota[2] };
                });
                if (IsDisposed) return;
                codexOpen = results.Codex;
                claudeOpen = results.Claude;
                weekly = results.Week;
                fiveHour = results.Short;
                running = results.Threads;
                outputRate = results.Rate;
                if (preferences.ThreadSounds && results.Signal != TurnSignal.None) turnSounds.Play(results.Signal);
                if (results.History != null)
                {
                    history = results.History;
                    if (statistics != null) statistics.SetHistory(history);
                }
                else if (results.HistoryFailed && statistics != null) statistics.ShowLoadError();
                claudeQuotas = claudeOpen ? results.ClaudeQuotas : new Quota[2];
                if (results.LiveCodex[0] != null || results.LiveCodex[1] != null)
                {
                    liveCodexAt = checkAt;
                    Array.Copy(results.LiveCodex, confirmedCodex, confirmedCodex.Length);
                }
                CheckResets(results.LiveCodex);
            }
            finally { busy = false; }

            if (!IsDisposed)
            {
                RenderSnapshot();
                if (!pressed && WindowState == FormWindowState.Normal) KeepOnScreen();
                if (statistics != null && statistics.Visible) PlaceStatistics();
            }
        }

        private void CheckResets(Quota[] liveCodex)
        {
            var now = DateTimeOffset.UtcNow;
            var notifications = new List<string>();
            bool changed = false;
            for (int i = 0; i < preferences.Resets.Length; i++)
            {
                var watch = preferences.Resets[i];
                if (i == 1 && liveCodex[0] != null && liveCodex[1] == null)
                {
                    changed |= watch.DueTicks != 0 || watch.HitLimit;
                    watch.DueTicks = 0;
                    watch.HitLimit = false;
                    continue;
                }
                var local = i == 0 ? EffectiveCodexQuota(weekly, 0) :
                    i == 1 ? EffectiveCodexQuota(fiveHour, 1) : claudeQuotas[i - 2];
                long previous = watch.DueTicks;
                bool wasCapped = watch.HitLimit;
                bool reset = watch.Observe(local, now, false);
                if (i < 2 && !reset && watch.Observe(liveCodex[i], now, true))
                {
                    confirmedCodex[i] = liveCodex[i];
                    reset = true;
                }
                changed |= previous != watch.DueTicks || wasCapped != watch.HitLimit;
                if (!reset) continue;
                lastReset = i;
                string text = ResetName(i) + " quota reset.";
                if (!String.IsNullOrWhiteSpace(watch.Note)) text += " " + watch.Note;
                notifications.Add(text);
            }
            if (changed) preferences.Save();
            if (notifications.Count == 0) return;
            SystemSounds.Exclamation.Play();
            string message = String.Join("\n", notifications);
            if (message.Length > 230) message = message.Substring(0, 227) + "...";
            tray.ShowBalloonTip(10000, "Usage limit reset", message, ToolTipIcon.Info);
        }

        private bool CodexWeeklyOnly
        {
            get { return codexOpen && confirmedCodex[0] != null && confirmedCodex[1] == null; }
        }

        private bool CodexSingleWindow
        {
            get { return codexOpen && ((confirmedCodex[0] == null) != (confirmedCodex[1] == null)); }
        }

        private bool CanSwitchWindow
        {
            get
            {
                return (codexOpen && EffectiveCodexQuota(weekly, 0) != null && EffectiveCodexQuota(fiveHour, 1) != null) ||
                    (claudeOpen && claudeQuotas[0] != null && claudeQuotas[1] != null);
            }
        }

        private Quota EffectiveCodexQuota(Snapshot snapshot, int index)
        {
            if (CodexSingleWindow && confirmedCodex[index] == null) return null;
            Quota local = snapshot == null ? null : snapshot.Quota;
            Quota live = confirmedCodex[index];
            if (live == null || (local != null && (snapshot.QuotaObservedAt > liveCodexAt ||
                (local.Reset == live.Reset && local.Used == live.Used)))) return local;
            return live;
        }

        private void SetWindow(bool weeklyWindow)
        {
            if (!CanSwitchWindow) return;
            preferences.Weekly = weeklyWindow;
            preferences.Save();
            RenderSnapshot();
        }

        private void PositionOverlay()
        {
            bool saved = preferences.X.HasValue && preferences.Y.HasValue;
            var point = saved ? new Point(preferences.X.Value, preferences.Y.Value) : Screen.PrimaryScreen.Bounds.Location;
            var area = Screen.FromPoint(point).Bounds;
            Location = new Point(preferences.AnchorRight ? area.Right - Width : point.X,
                !saved || preferences.AnchorBottom ? area.Bottom - Height : point.Y);
            KeepOnScreen();
        }

        private void SavePosition()
        {
            if (!Visible || WindowState != FormWindowState.Normal) return;
            var area = Screen.FromRectangle(Bounds).Bounds;
            preferences.X = Left;
            preferences.Y = Top;
            preferences.AnchorRight = Right == area.Right;
            preferences.AnchorBottom = Bottom == area.Bottom;
            preferences.Save();
        }

        private void KeepOnScreen(bool snap = false)
        {
            var area = Screen.FromRectangle(Bounds).Bounds;
            int distance = snap ? Pixels(12) : 0;
            Location = new Point(EdgePosition(Left, area.Left, area.Right - Width, distance),
                EdgePosition(Top, area.Top, area.Bottom - Height, distance));
        }

        private void RaiseAtScreenEdge()
        {
            if (!Visible || pressed || WindowState != FormWindowState.Normal ||
                (statistics != null && statistics.PickerOpen) ||
                Screen.FromRectangle(Bounds).WorkingArea.Contains(Bounds)) return;
            // Raise within the topmost group without moving, resizing, or activating.
            NativeMethods.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0013);
        }

        private static int EdgePosition(int position, int minimum, int maximum, int distance)
        {
            if (position <= minimum + distance) return minimum;
            if (position >= maximum - distance) return Math.Max(minimum, maximum);
            return position;
        }

        private int Pixels(int pixels)
        {
            return (int)Math.Round(pixels * scale);
        }

        private void RenderSnapshot()
        {
            var now = DateTimeOffset.UtcNow;
            bool codexWeekly = CodexSingleWindow ? CodexWeeklyOnly : preferences.Weekly;
            var current = codexWeekly ? weekly : fiveHour;
            int index = preferences.Weekly ? 0 : 1;
            if (claudeOpen && claudeQuotas[index] == null && claudeQuotas[1 - index] != null) index = 1 - index;
            var claudeQuota = claudeOpen ? claudeQuotas[index] : null;
            var codexQuota = codexOpen ? EffectiveCodexQuota(current, codexWeekly ? 0 : 1) : null;
            bool lowPrompts = preferences.ShowEstimatedPrompts && codexOpen && codexQuota != null && codexQuota.Reset > now &&
                current != null && current.Quota == codexQuota &&
                current.TodayModels.Exists(model => !model.Pending && model.Count < 5);
            claudeBackground = IsWarning(claudeQuota, now) ? AlertBackground : Color.Black;
            BackColor = codexOpen
                ? (!IsCapped(codexQuota) && (IsWarning(codexQuota, now) || lowPrompts) ? AlertBackground : Color.Black)
                : claudeBackground;
            partBackground = BackColor;
            int split = -1;
            parts.Clear();
            if (!codexOpen && !claudeOpen)
            {
                AddLabel("No Codex/Claude detected.");
            }
            else
            {
                if (codexOpen)
                {
                    if (!CodexSingleWindow)
                    {
                        Add(codexWeekly ? "7D" : "5H", Color.White, true);
                        AddLabel(" / ");
                    }
                    if (claudeOpen) AddLabel("codex ");
                    AddCodex(current, codexQuota, now);
                }
                if (claudeOpen)
                {
                    if (codexOpen) split = parts.Count;
                    partBackground = claudeBackground;
                    Add(index == 0 ? "7D" : "5H", Color.White, true);
                    AddLabel(" / ");
                    AddLabel("claude ");
                    if (claudeQuota != null && claudeQuota.Reset > now) AddQuota(claudeQuota, now);
                    else AddLabel("waiting for claude code usage");
                }
            }

            AccessibleDescription = split < 0 ? String.Concat(parts.ConvertAll(part => part.Text)) :
                String.Concat(parts.GetRange(0, split).ConvertAll(part => part.Text)) + ". " +
                String.Concat(parts.GetRange(split, parts.Count - split).ConvertAll(part => part.Text));
            int width = Pixels(10);
            claudeStart = 0;
            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero))
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    if (i == split)
                    {
                        claudeStart = width + Pixels(4);
                        width = claudeStart + Pixels(10);
                    }
                    var part = parts[i];
                    part.Left = width - Pixels(5);
                    string longestText = part.Animated ? part.Text + "..." : part.Text;
                    part.Width = TextRenderer.MeasureText(graphics, longestText, part.Font, Size.Empty, TextFlags).Width;
                    width += part.Width;
                }
            }
            ResizeStrip(width);
            UpdateStripRegion();
            UpdateActivityAnimation();
            Invalidate();
        }

        private void UpdateStripRegion()
        {
            var gap = claudeStart == 0 ? Rectangle.Empty :
                new Rectangle(claudeStart - Pixels(4), 0, Pixels(4), ClientSize.Height);
            if (gap == providerGap && (gap.IsEmpty || providerRegionWidth == ClientSize.Width)) return;
            providerGap = gap;
            providerRegionWidth = ClientSize.Width;
            var old = Region;
            if (claudeStart == 0) Region = null;
            else
            {
                var shape = new Region(new Rectangle(0, 0, claudeStart - Pixels(4), ClientSize.Height));
                shape.Union(new Rectangle(claudeStart, 0, ClientSize.Width - claudeStart, ClientSize.Height));
                Region = shape;
            }
            if (old != null) old.Dispose();
        }

        private static bool IsCapped(Quota quota)
        {
            return quota != null && quota.Used >= 100;
        }

        private static bool IsWarning(Quota quota, DateTimeOffset now)
        {
            return quota != null && quota.Reset > now && quota.Used >= 90 && quota.Used < 100;
        }

        private void AddCodex(Snapshot current, Quota quota, DateTimeOffset now)
        {
            if (quota != null && quota.Reset == DateTimeOffset.MinValue && quota.Used == 0)
            {
                Add("(0%)", Lime, true);
                AddLabel(" quota available");
                AddRunning();
                return;
            }
            if (quota == null || quota.Reset <= now)
            {
                if (IsCapped(quota))
                {
                    Add("(100%)", Rose, true);
                    AddLabel(" checking reset");
                }
                else AddLabel("waiting for codex usage");
                AddRunning();
                return;
            }
            if (current != null && current.Quota == quota)
            {
                Add(Compact(current.Tokens), Cyan, true);
                AddLabel(" tokens spent ");
            }
            AddQuota(quota, now);
            AddRunning();
            if (!preferences.ShowEstimatedPrompts || IsCapped(quota) || current == null || current.Quota != quota) return;
            bool first = true;
            foreach (var estimate in current.TodayModels)
            {
                var color = estimate.Model.StartsWith("SOL-", StringComparison.Ordinal) ? Amber :
                    estimate.Model.StartsWith("ASTRA-", StringComparison.Ordinal) ? Cyan : Ink;
                if (parts.Exists(part => part.Color == color)) color = Ink;
                AddEstimate(estimate, color, ref first);
            }
        }

        private void AddRunning()
        {
            if (preferences.ShowTokenSpeed && outputRate > 0)
            {
                AddLabel(" / ");
                Add(Compact(outputRate), Ink, true);
                AddLabel(" tok/s");
            }
            if (running[0] == 0 && running[1] == 0) return;
            AddLabel(" / ");
            if (running[0] > 0)
            {
                var color = parts.Exists(part => part.Color == Yellow) ? Lime : Amber;
                Add(running[0].ToString(CultureInfo.InvariantCulture) + " running", color, true, true);
            }
            if (running[0] > 0 && running[1] > 0) AddLabel(" ");
            if (running[1] > 0)
                Add(running[1].ToString(CultureInfo.InvariantCulture) + (running[1] == 1 ? " subagent" : " subagents"), Blue, true, true);
        }

        private void AddQuota(Quota quota, DateTimeOffset now)
        {
            Color quotaColor = quota.Used >= 90 ? Rose : quota.Used >= 70 ? Yellow : Lime;
            string percent = (IsCapped(quota) ? 100 : Math.Min(99.9, quota.Used)).ToString("0.#", CultureInfo.InvariantCulture);
            Add("(" + percent + "%)", quotaColor, true);
            AddLabel(" resets in ");
            Add(Countdown(quota.Reset - now), IsCapped(quota) ? Rose : Pink, true);
        }

        private void ResizeStrip(int width)
        {
            var size = new Size(width, Pixels(19));
            if (ClientSize == size) return;

            bool wasVisible = Visible;
            int right = Right;
            int bottom = Bottom;
            var area = Screen.FromRectangle(Bounds).Bounds;
            bool atRightEdge = right == area.Right;
            bool atBottomEdge = bottom == area.Bottom;
            ClientSize = size;
            if (wasVisible && !dragging)
            {
                if (atRightEdge) Left = right - Width;
                if (atBottomEdge) Top = bottom - Height;
                KeepOnScreen();
            }
            Invalidate();
        }

        private void AddEstimate(PromptEstimate estimate, Color color, ref bool first)
        {
            if (estimate == null || (!estimate.Pending && estimate.Count <= 0)) return;
            AddLabel((first ? " / " : ", ") + estimate.Model.ToLowerInvariant());
            if (estimate.Pending) AddLabel(" estimating");
            else
            {
                AddLabel(" left ");
                Add("~" + Compact(estimate.Count), color, true);
            }
            first = false;
        }

        private void AddLabel(string text)
        {
            Add(text, LabelInk);
        }

        private void Add(string text, Color color, bool bold = false, bool animated = false)
        {
            parts.Add(new Part { Text = text, Color = partBackground == AlertBackground ? Color.White : color,
                Font = bold ? value : label, Animated = animated });
        }

        private void UpdateActivityAnimation()
        {
            if (Visible && parts.Exists(part => part.Animated))
            {
                if (!activityTimer.Enabled) activityTimer.Start();
                return;
            }
            activityTimer.Stop();
            activityFrame = 0;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (activityTimer != null && !Disposing && !IsDisposed) UpdateActivityAnimation();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (claudeStart > 0)
                using (var fill = new SolidBrush(claudeBackground))
                    e.Graphics.FillRectangle(fill, claudeStart, 0, ClientSize.Width - claudeStart, ClientSize.Height);
            foreach (Part part in parts)
            {
                var bounds = new Rectangle(part.Left, 0, part.Width, ClientSize.Height);
                string text = part.Animated ? part.Text + ActivityFrames[activityFrame] : part.Text;
                TextRenderer.DrawText(e.Graphics, text, part.Font, bounds, part.Color, TextFlags);
            }
        }

        private async void OpenStatistics(bool fromMenu)
        {
            if (statistics == null)
            {
                statistics = new StatisticsPanel(scale);
                statistics.SetHistory(history);
            }
            PlaceStatistics();
            if (!statistics.Visible)
            {
                statisticsEntered = false;
                statisticsMenuOrigin = fromMenu ? (Point?)Cursor.Position : null;
                awayTicks = 0;
                statistics.Show(this);
            }
            if (fromMenu) statistics.Activate();
            hoverTimer.Start();
            await RefreshUsage();
        }

        private void PlaceStatistics()
        {
            statistics.Attach(Bounds, Screen.FromRectangle(Bounds).Bounds);
        }

        private void CloseStatistics()
        {
            hoverTimer.Stop();
            statisticsEntered = false;
            statisticsMenuOrigin = null;
            awayTicks = 0;
            if (statistics != null) statistics.Dismiss();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            awayTicks = 0;
            hoverTimer.Start();
        }

        private void CheckStatisticsHover()
        {
            if (!Visible || WindowState != FormWindowState.Normal || dragging || menu.Visible)
            {
                CloseStatistics();
                return;
            }
            CheckStatisticsPointer(Cursor.Position);
        }

        private void CheckStatisticsPointer(Point pointer)
        {
            bool overBar = Bounds.Contains(pointer);
            if (statistics == null || !statistics.Visible)
            {
                if (!pressed && overBar && statisticsMenuOrigin == null) OpenStatistics(false);
                else CloseStatistics();
                return;
            }
            // The native list owns mouse capture until it closes.
            if (statistics.PickerOpen) return;
            if (statistics.Bounds.Contains(pointer))
            {
                statisticsEntered = true;
                awayTicks = 0;
                return;
            }
            if (statisticsEntered)
            {
                CloseStatistics();
                return;
            }

            // Give the pointer time to travel from the menu to the dashboard. Keyboard users can stay in place.
            if (overBar || statisticsMenuOrigin == pointer) awayTicks = 0;
            else if (++awayTicks >= (statisticsMenuOrigin.HasValue ? 8 : 3)) CloseStatistics();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragOffset = e.Location;
            pressed = true;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!pressed) return;
            Size slop = SystemInformation.DragSize;
            if (!dragging && Math.Abs(e.X - dragOffset.X) * 2 < slop.Width &&
                Math.Abs(e.Y - dragOffset.Y) * 2 < slop.Height) return;
            if (!dragging) CloseStatistics();
            dragging = true;
            Point cursor = Cursor.Position;
            Location = new Point(cursor.X - dragOffset.X, cursor.Y - dragOffset.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !pressed) return;
            bool moved = dragging;
            pressed = dragging = false;
            Capture = false;
            if (moved)
            {
                KeepOnScreen(snap: true);
                RaiseAtScreenEdge();
                SavePosition();
            }
            else if (ClientRectangle.Contains(e.Location))
            {
                SetWindow(!preferences.Weekly);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture) return;
            pressed = dragging = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                edgeTimer.Dispose();
                hoverTimer.Dispose();
                activityTimer.Dispose();
                turnSounds.Dispose();
                if (statistics != null) statistics.Dispose();
                tray.Dispose();
                if (trayIcon != null) trayIcon.Dispose();
                trayMenu.Dispose();
                menu.Dispose();
                label.Dispose();
                value.Dispose();
            }
            base.Dispose(disposing);
        }

        internal static string Compact(long tokens)
        {
            string[] suffixes = { "", "K", "M", "B", "T", "Q", "E" };
            int unit = 0;
            double count = tokens;
            while (count >= 999.95 && unit < suffixes.Length - 1)
            {
                count /= 1000;
                unit++;
            }
            return count.ToString("0.#", CultureInfo.InvariantCulture) + suffixes[unit];
        }

        internal static string Countdown(TimeSpan remaining)
        {
            if (remaining.TotalDays >= 1) return remaining.Days + "D " + remaining.Hours + "H";
            if (remaining.TotalHours >= 1) return remaining.Hours + "H " + remaining.Minutes + "M";
            if (remaining.TotalMinutes >= 1) return remaining.Minutes + "M";
            return "<1M";
        }

        private sealed class Part
        {
            public int Left;
            public string Text;
            public Color Color;
            public Font Font;
            public int Width;
            public bool Animated;
        }

        private static class NativeMethods
        {
            [DllImport("user32.dll")]
            internal static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        }
    }
}
