using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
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
        public bool ClaudeEnabled { get; set; }
        public int? X { get; set; }
        public int? Y { get; set; }
        public bool AnchorRight { get; set; }
        public bool AnchorBottom { get; set; }

        public Preferences()
        {
            Weekly = true;
            ClaudeEnabled = true;
        }

        public static Preferences Load()
        {
            try
            {
                string path = File.Exists(FilePath) ? FilePath : Path.Combine(LocalData, "TokenSpendWatcher", "settings.json");
                return new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(path)) ?? new Preferences();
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

    internal sealed class Overlay : Form
    {
        private static readonly Color Ink = Color.FromArgb(248, 249, 250);
        private static readonly Color LabelInk = Color.FromArgb(199, 199, 199);
        private static readonly Color Cyan = Color.FromArgb(21, 239, 255);
        private static readonly Color Lime = Color.FromArgb(66, 255, 45);
        private static readonly Color Amber = Color.FromArgb(255, 189, 47);
        private static readonly Color Rose = Color.FromArgb(255, 70, 91);
        private static readonly Color Pink = Color.FromArgb(255, 91, 220);
        private static readonly Color AlertBackground = Color.FromArgb(188, 23, 45);
        private const string CloseText = "[X]";
        private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

        private readonly UsageLog log;
        private readonly Preferences preferences = Preferences.Load();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 3000 };
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly System.Windows.Forms.Timer edgeTimer = new System.Windows.Forms.Timer { Interval = 500 };
        private readonly Font label = new Font("Segoe UI", 8.25f, FontStyle.Regular);
        private readonly Font value = new Font("Segoe UI", 8.25f, FontStyle.Bold);
        private readonly List<Part> parts = new List<Part>();
        private readonly System.Windows.Forms.Timer closeTimer = new System.Windows.Forms.Timer { Interval = 20 };
        private readonly Stopwatch mouseAway = new Stopwatch();
        private Point dragOffset;
        private bool pressed;
        private bool closePressed;
        private bool closeVisible;
        private bool dragging;
        private bool busy;
        private bool codexOpen;
        private bool claudeOpen;
        private bool quitting;
        private double scale = 1;
        private int bodyWidth;
        private int closeWidth;
        private Snapshot weekly;
        private Snapshot fiveHour;
        private Quota[] claudeQuotas = new Quota[2];


        public Overlay(UsageLog log)
        {
            this.log = log;
            Text = "Compact AI Usage Bar";
            Name = "CompactAiUsageBar";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.Black;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AccessibleName = "AI usage overlay";

            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero))
            {
                scale = graphics.DpiX / 96.0;
                closeWidth = TextRenderer.MeasureText(graphics, CloseText, value, Size.Empty, TextFlags).Width + Pixels(6);
            }
            RenderSnapshot();
            PositionOverlay();

            PopulateMenu(menu, false);
            ContextMenuStrip = menu;

            tray.Icon = Icon;
            tray.Text = Text;
            PopulateMenu(trayMenu, true);
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += (sender, args) => ShowFromTray();

            closeTimer.Tick += (sender, args) => CheckCloseVisibility();
            edgeTimer.Tick += (sender, args) => RaiseAtScreenEdge();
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
            var week = new ToolStripMenuItem("Weekly window", null, (sender, args) => SetWindow(true));
            var five = new ToolStripMenuItem("Five-hour window", null, (sender, args) => SetWindow(false));
            var show = new ToolStripMenuItem("Show overlay", null, (sender, args) => ShowFromTray());
            var claude = new ToolStripMenuItem("Monitor Claude") { CheckOnClick = true };
            claude.Click += async (sender, args) =>
            {
                preferences.ClaudeEnabled = claude.Checked;
                preferences.Save();
                if (!preferences.ClaudeEnabled)
                {
                    claudeOpen = false;
                    RenderSnapshot();
                }
                await RefreshUsage();
            };
            target.Items.AddRange(new ToolStripItem[] { week, five, claude, show, new ToolStripSeparator() });
            target.Items.Add(fromTray ? "Exit" : "Hide to tray", null, (sender, args) =>
            {
                if (!fromTray)
                {
                    HideToTray();
                    return;
                }
                SavePosition();
                quitting = true;
                Close();
            });
            target.Opening += (sender, args) =>
            {
                week.Checked = preferences.Weekly;
                five.Checked = !preferences.Weekly;
                claude.Checked = preferences.ClaudeEnabled;
                show.Enabled = !Visible || WindowState == FormWindowState.Minimized;
            };
        }

        private void HideToTray()
        {
            HideClose();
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
            bool monitorClaude = preferences.ClaudeEnabled;
            try
            {
                var results = await Task.Run(() =>
                {
                    var now = DateTimeOffset.UtcNow;
                    bool codex = UsageSources.CodexOpen();
                    bool claude = monitorClaude && UsageSources.ClaudeOpen();
                    Snapshot week = null;
                    Snapshot shortWindow = null;
                    if (codex)
                    {
                        try
                        {
                            log.Refresh(now);
                            week = log.Summarize(now, true);
                            shortWindow = log.Summarize(now, false);
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    return new { Codex = codex, Claude = claude, Week = week, Short = shortWindow,
                        ClaudeQuotas = claude ? UsageSources.ReadClaudeQuotas(now) : new Quota[2] };
                });
                if (IsDisposed) return;
                codexOpen = results.Codex;
                claudeOpen = preferences.ClaudeEnabled && results.Claude;
                weekly = results.Week;
                fiveHour = results.Short;
                claudeQuotas = results.ClaudeQuotas;
            }
            finally { busy = false; }

            if (!IsDisposed)
            {
                RenderSnapshot();
                if (!pressed && WindowState == FormWindowState.Normal) KeepOnScreen();
            }
        }

        private void SetWindow(bool weeklyWindow)
        {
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
            var current = preferences.Weekly ? weekly : fiveHour;
            var claudeQuota = claudeOpen ? claudeQuotas[preferences.Weekly ? 0 : 1] : null;
            BackColor = (codexOpen && AboveThreshold(current == null ? null : current.Quota, now)) ||
                AboveThreshold(claudeQuota, now) ? AlertBackground : Color.Black;
            parts.Clear();
            if (!codexOpen && !claudeOpen)
            {
                AddLabel("No Codex/Claude detected.");
            }
            else
            {
                Add(preferences.Weekly ? "7D" : "5H", Color.White, true);
                AddLabel(" / ");
                if (codexOpen)
                {
                    if (claudeOpen) AddLabel("codex ");
                    AddCodex(current, now);
                }
                if (claudeOpen)
                {
                    if (codexOpen) AddLabel(" / ");
                    AddLabel("claude ");
                    if (claudeQuota != null && claudeQuota.Reset > now) AddQuota(claudeQuota, now);
                    else AddLabel("waiting for claude code usage");
                }
            }

            AccessibleDescription = String.Concat(parts.ConvertAll(part => part.Text));
            bodyWidth = Pixels(10);
            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero))
            {
                foreach (Part part in parts)
                {
                    part.Width = TextRenderer.MeasureText(graphics, part.Text, part.Font, Size.Empty, TextFlags).Width;
                    bodyWidth += part.Width;
                }
            }
            ResizeStrip();
            Invalidate();
        }

        private static bool AboveThreshold(Quota quota, DateTimeOffset now)
        {
            return quota != null && quota.Reset > now && quota.Used > 90;
        }

        private void AddCodex(Snapshot current, DateTimeOffset now)
        {
            Quota quota = current == null ? null : current.Quota;
            if (quota == null || quota.Reset <= now)
            {
                AddLabel("waiting for codex usage");
                return;
            }
            Add(Compact(current.Tokens), Cyan, true);
            AddLabel(" tokens spent ");
            AddQuota(quota, now);
            AddEstimate(current.Sol, Amber);
            AddEstimate(current.Astra, Cyan);
            AddEstimate(current.Terra, Ink);
        }

        private void AddQuota(Quota quota, DateTimeOffset now)
        {
            Color quotaColor = quota.Used >= 90 ? Rose : quota.Used >= 70 ? Color.FromArgb(255, 221, 80) : Lime;
            Add("(" + quota.Used.ToString("0.#", CultureInfo.InvariantCulture) + "%)", quotaColor, true);
            AddLabel(" resets in ");
            Add(Countdown(quota.Reset - now), Pink, true);
        }

        private void ResizeStrip()
        {
            var size = new Size(bodyWidth + (closeVisible ? closeWidth : 0), Pixels(19));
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

        private void AddEstimate(PromptEstimate estimate, Color color)
        {
            if (estimate == null) return;
            AddLabel(" / " + estimate.Model.ToLowerInvariant() + " left ");
            Add("~" + Compact(estimate.Count), color, true);
        }

        private void AddLabel(string text)
        {
            Add(text, LabelInk);
        }

        private void Add(string text, Color color, bool bold = false)
        {
            parts.Add(new Part { Text = text, Color = BackColor == AlertBackground ? Color.White : color,
                Font = bold ? value : label });
        }

        private Rectangle CloseBounds
        {
            get { return new Rectangle(ClientSize.Width - closeWidth, 0, closeWidth, ClientSize.Height); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int left = Pixels(5);
            foreach (Part part in parts)
            {
                var bounds = new Rectangle(left, 0, part.Width, ClientSize.Height);
                TextRenderer.DrawText(e.Graphics, part.Text, part.Font, bounds, part.Color, TextFlags);
                left += part.Width;
            }
            if (closeVisible)
                TextRenderer.DrawText(e.Graphics, CloseText, value, CloseBounds,
                    BackColor == AlertBackground ? Color.White : Ink, TextFlags | TextFormatFlags.HorizontalCenter);
        }

        private void RevealClose()
        {
            mouseAway.Reset();
            if (closeVisible) return;
            closeVisible = true;
            ResizeStrip();
            closeTimer.Start();
        }

        private void HideClose()
        {
            closeTimer.Stop();
            mouseAway.Reset();
            if (!closeVisible) return;
            closeVisible = false;
            ResizeStrip();
        }

        private void CheckCloseVisibility()
        {
            if (pressed || RectangleToScreen(ClientRectangle).Contains(Cursor.Position))
            {
                mouseAway.Reset();
                return;
            }
            if (!mouseAway.IsRunning) mouseAway.Start();
            if (mouseAway.ElapsedMilliseconds >= 5000 ||
                NativeMethods.GetAsyncKeyState(1) < 0 || NativeMethods.GetAsyncKeyState(2) < 0 ||
                NativeMethods.GetAsyncKeyState(4) < 0 || NativeMethods.GetAsyncKeyState(5) < 0 ||
                NativeMethods.GetAsyncKeyState(6) < 0) HideClose();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            RevealClose();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (closeVisible) mouseAway.Restart();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!RectangleToScreen(ClientRectangle).Contains(Cursor.Position)) HideClose();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            var clicked = PointToScreen(e.Location);
            bool overClose = closeVisible && CloseBounds.Contains(e.Location);
            RevealClose();
            if (e.Button != MouseButtons.Left) return;
            dragOffset = PointToClient(clicked);
            pressed = true;
            closePressed = overClose;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!pressed || closePressed) return;
            Size slop = SystemInformation.DragSize;
            if (!dragging && Math.Abs(e.X - dragOffset.X) * 2 < slop.Width &&
                Math.Abs(e.Y - dragOffset.Y) * 2 < slop.Height) return;
            dragging = true;
            Point cursor = Cursor.Position;
            Location = new Point(cursor.X - dragOffset.X, cursor.Y - dragOffset.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !pressed) return;
            bool moved = dragging;
            bool close = closePressed;
            pressed = dragging = closePressed = false;
            Capture = false;
            if (moved)
            {
                KeepOnScreen(snap: true);
                RaiseAtScreenEdge();
                SavePosition();
            }
            else if (close && CloseBounds.Contains(e.Location))
            {
                HideToTray();
                return;
            }
            else if (!close && ClientRectangle.Contains(e.Location))
            {
                SetWindow(!preferences.Weekly);
            }
            if (!RectangleToScreen(ClientRectangle).Contains(Cursor.Position)) mouseAway.Restart();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture) return;
            pressed = dragging = closePressed = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                closeTimer.Dispose();
                edgeTimer.Dispose();
                tray.Dispose();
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
            public string Text;
            public Color Color;
            public Font Font;
            public int Width;
        }

        private static class NativeMethods
        {
            [DllImport("user32.dll")]
            internal static extern short GetAsyncKeyState(int key);

            [DllImport("user32.dll")]
            internal static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        }
    }
}
