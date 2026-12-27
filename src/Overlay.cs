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

namespace TokenSpendWatcher
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool first;
            using (var instance = new Mutex(true, @"Local\TokenSpendWatcher", out first))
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
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TokenSpendWatcher", "settings.json");

        public bool Weekly { get; set; }
        public int? X { get; set; }
        public int? Y { get; set; }

        public Preferences()
        {
            Weekly = true;
        }

        public static Preferences Load()
        {
            try
            {
                return new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(FilePath)) ?? new Preferences();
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
        private static readonly Color Cyan = Color.FromArgb(36, 200, 255);
        private static readonly Color Lime = Color.FromArgb(74, 255, 112);
        private static readonly Color Amber = Color.FromArgb(255, 189, 47);
        private static readonly Color Rose = Color.FromArgb(255, 70, 91);
        private static readonly Color Violet = Color.FromArgb(201, 124, 255);
        private const string CloseText = "[X]";
        private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

        private readonly UsageLog log;
        private readonly Preferences preferences = Preferences.Load();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 5000 };
        private readonly ToolTip tooltip = new ToolTip { InitialDelay = 650, AutoPopDelay = 20000, ShowAlways = true };
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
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
        private bool readError;
        private double scale = 1;
        private int bodyWidth;
        private int closeWidth;
        private Snapshot weekly;
        private Snapshot fiveHour;


        public Overlay(UsageLog log)
        {
            this.log = log;
            Text = "Token Spend Watcher";
            Name = "TokenSpendWatcher";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.Black;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AccessibleName = "Codex token spend overlay";

            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero))
            {
                scale = graphics.DpiX / 96.0;
                closeWidth = TextRenderer.MeasureText(graphics, CloseText, value, Size.Empty, TextFlags).Width + Pixels(6);
            }
            RenderSnapshot();
            PositionOverlay();

            var weekItem = new ToolStripMenuItem("Weekly window", null, (sender, args) => SetWindow(true));
            var fiveItem = new ToolStripMenuItem("Five-hour window", null, (sender, args) => SetWindow(false));
            menu.Items.Add(weekItem);
            menu.Items.Add(fiveItem);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (sender, args) => Close()));
            menu.Opening += (sender, args) =>
            {
                weekItem.Checked = preferences.Weekly;
                fiveItem.Checked = !preferences.Weekly;
            };
            ContextMenuStrip = menu;

            closeTimer.Tick += (sender, args) => CheckCloseVisibility();
            timer.Tick += async (sender, args) => await RefreshUsage();
            Shown += async (sender, args) =>
            {
                KeepOnScreen();
                timer.Start();
                await RefreshUsage();
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        private async Task RefreshUsage()
        {
            if (busy) return;
            busy = true;
            try
            {
                var results = await Task.Run(() =>
                {
                    var now = DateTimeOffset.UtcNow;
                    log.Refresh(now);
                    return new[] { log.Summarize(now, true), log.Summarize(now, false) };
                });
                if (IsDisposed) return;
                weekly = results[0];
                fiveHour = results[1];
                readError = false;
            }
            catch (IOException) { readError = true; }
            catch (UnauthorizedAccessException) { readError = true; }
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
            var area = Screen.PrimaryScreen.WorkingArea;
            Location = preferences.X.HasValue && preferences.Y.HasValue
                ? new Point(preferences.X.Value, preferences.Y.Value)
                : new Point(area.Right - Width - Pixels(14), area.Top + Pixels(12));
            KeepOnScreen();
        }

        private void KeepOnScreen(bool snap = false)
        {
            var area = Screen.FromRectangle(Bounds).WorkingArea;
            int distance = snap ? Pixels(12) : 0;
            Location = new Point(EdgePosition(Left, area.Left, area.Right - Width, distance),
                EdgePosition(Top, area.Top, area.Bottom - Height, distance));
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
            var current = preferences.Weekly ? weekly : fiveHour;
            var now = DateTimeOffset.UtcNow;
            Quota quota = current == null ? null : current.Quota;
            bool live = quota != null && quota.Reset > now;
            double used = live ? quota.Used : 0;
            Color quotaColor = !live ? Ink : used >= 90 ? Rose : used >= 70 ? Color.FromArgb(255, 221, 80) : Lime;
            string missing = "\u2014";
            string countdown = live ? Countdown(quota.Reset - now) : quota == null ? missing : "PENDING";

            parts.Clear();
            Add(preferences.Weekly ? "7D" : "5H", Color.White, true);
            AddLabel(" / ");
            Add(live ? Compact(current.Tokens) : missing, Cyan, true);
            AddLabel(" tokens spent ");
            Add("(" + (live ? quota.Used.ToString("0.#", CultureInfo.InvariantCulture) + "%" : missing) + ")", quotaColor, true);
            AddLabel(" resets in ");
            Add(countdown, Violet, true);
            if (live && (current.Sol != null || current.Astra != null))
            {
                AddLabel(" / prompts left: ");
                if (current.Sol != null) AddEstimate(current.Sol, Amber);
                if (current.Sol != null && current.Astra != null) AddLabel(" / ");
                if (current.Astra != null) AddEstimate(current.Astra, Cyan);
            }

            AccessibleDescription = String.Concat(parts.ConvertAll(part => part.Text));
            bodyWidth = Pixels(6);
            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero))
            {
                foreach (Part part in parts)
                {
                    part.Width = TextRenderer.MeasureText(graphics, part.Text, part.Font, Size.Empty, TextFlags).Width;
                    bodyWidth += part.Width;
                }
            }
            ResizeStrip();

            string detail = readError ? "Unable to read the Codex session folder." : live
                ? current.Tokens.ToString("N0", CultureInfo.InvariantCulture) + " tokens recorded locally in this window. Includes cached input.\n" +
                    "Last read at " + current.Now.ToLocalTime().ToString("HH:mm:ss") +
                    ". Resets " + quota.Reset.ToLocalTime().ToString("ddd, MMM d HH:mm") + "."
                : quota == null ? "Waiting for a local Codex quota snapshot." : "Reset passed. Waiting for a fresh quota snapshot.";
            if (live)
            {
                detail += "\nSol and Astra estimates use completed local turns and observed quota movement.";
            }
            detail += "\nDrag to move. Click to switch windows. Click the X to exit.";
            if (tooltip.GetToolTip(this) != detail) tooltip.SetToolTip(this, detail);
            Invalidate();
        }

        private void ResizeStrip()
        {
            var size = new Size(bodyWidth + (closeVisible ? closeWidth : 0), Pixels(19));
            if (ClientSize == size) return;

            bool wasVisible = Visible;
            int right = Right;
            bool atRightEdge = right == Screen.FromRectangle(Bounds).WorkingArea.Right;
            ClientSize = size;
            if (wasVisible && !dragging)
            {
                if (!preferences.X.HasValue || atRightEdge) Left = right - Width;
                KeepOnScreen();
            }
            Invalidate();
        }

        private void AddEstimate(PromptEstimate estimate, Color color)
        {
            AddLabel(estimate.Model.ToLowerInvariant() + " ");
            Add(Compact(estimate.Count), color, true);
        }

        private void AddLabel(string text)
        {
            Add(text, LabelInk);
        }

        private void Add(string text, Color color, bool bold = false)
        {
            parts.Add(new Part { Text = text, Color = color, Font = bold ? value : label });
        }

        private Rectangle CloseBounds
        {
            get { return new Rectangle(ClientSize.Width - closeWidth, 0, closeWidth, ClientSize.Height); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int left = Pixels(3);
            foreach (Part part in parts)
            {
                var bounds = new Rectangle(left, 0, part.Width, ClientSize.Height);
                TextRenderer.DrawText(e.Graphics, part.Text, part.Font, bounds, part.Color, TextFlags);
                left += part.Width;
            }
            if (closeVisible)
                TextRenderer.DrawText(e.Graphics, CloseText, value, CloseBounds, Ink, TextFlags | TextFormatFlags.HorizontalCenter);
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
                preferences.X = Left;
                preferences.Y = Top;
                preferences.Save();
            }
            else if (close && CloseBounds.Contains(e.Location))
            {
                Close();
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
                tooltip.Dispose();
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

        }
    }
}
