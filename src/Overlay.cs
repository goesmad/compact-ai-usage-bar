using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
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
        private static readonly Color Ink = Color.FromArgb(245, 248, 252);
        private static readonly Color Cyan = Color.FromArgb(100, 224, 245);
        private static readonly Color Lime = Color.FromArgb(164, 242, 154);
        private static readonly Color Amber = Color.FromArgb(255, 202, 115);
        private static readonly Color Rose = Color.FromArgb(255, 131, 146);
        private static readonly Color Violet = Color.FromArgb(201, 168, 255);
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
        private readonly System.Windows.Forms.Timer closeTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        private Point dragOffset;
        private bool pressed;
        private bool closePressed;
        private bool closeVisible;
        private bool dragging;
        private bool busy;
        private bool readError;
        private double scale = 1;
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
            ShowInTaskbar = false;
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

            closeTimer.Tick += (sender, args) =>
            {
                closeTimer.Stop();
                if (!RectangleToScreen(ClientRectangle).Contains(Cursor.Position) && !pressed)
                {
                    closeVisible = false;
                    Invalidate(CloseBounds);
                }
            };
            timer.Tick += async (sender, args) => await RefreshUsage();
            Shown += async (sender, args) => { timer.Start(); await RefreshUsage(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x80 | 0x08000000; // Tool window, no activation.
                return parameters;
            }
        }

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

            if (!IsDisposed) RenderSnapshot();
        }

        private void SetWindow(bool weeklyWindow)
        {
            preferences.Weekly = weeklyWindow;
            preferences.Save();
            RenderSnapshot();
        }

        private void PositionOverlay()
        {
            var area = Screen.PrimaryScreen.Bounds;
            Location = preferences.X.HasValue && preferences.Y.HasValue
                ? new Point(preferences.X.Value, preferences.Y.Value)
                : new Point(area.Right - Width - Pixels(14), area.Top + Pixels(12));
            KeepOnScreen();
        }

        private void KeepOnScreen(bool snap = false)
        {
            var area = Screen.FromRectangle(Bounds).Bounds;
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
            Add(preferences.Weekly ? "[7d]" : "[5h]", Ink, true);
            Add(" ", Ink, true);
            Add(live ? Compact(current.Tokens) : missing, Cyan, true);
            Add(" TOK ", Ink);
            Add("(" + (live ? quota.Used.ToString("0.#", CultureInfo.InvariantCulture) + "%" : missing) + ")", quotaColor, true);
            Add(" RESET IN ", Ink);
            Add(countdown, Violet, true);
            Add(" SOL LEFT ", Ink);
            Add(Prompts(live ? current.Sol : null), Amber, true);
            Add(" ASTRA LEFT ", Ink);
            Add(Prompts(live ? current.Astra : null), Cyan, true);

            AccessibleDescription = String.Concat(parts.ConvertAll(part => part.Text));
            int width = Pixels(3) + closeWidth;
            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero))
            {
                foreach (Part part in parts)
                {
                    part.Width = TextRenderer.MeasureText(graphics, part.Text, part.Font, Size.Empty, TextFlags).Width;
                    width += part.Width;
                }
            }
            var size = new Size(width, Pixels(19));
            if (ClientSize != size)
            {
                bool wasVisible = Visible;
                int right = Right;
                bool atRightEdge = wasVisible && right == Screen.FromRectangle(Bounds).Bounds.Right;
                ClientSize = size;
                if (wasVisible && !dragging)
                {
                    if (!preferences.X.HasValue || atRightEdge) Left = right - Width;
                    KeepOnScreen();
                }
            }

            string detail = readError ? "Unable to read the Codex session folder." : live
                ? current.Tokens.ToString("N0", CultureInfo.InvariantCulture) + " tokens recorded locally in this window. Includes cached input.\n" +
                    "Last read at " + current.Now.ToLocalTime().ToString("HH:mm:ss") +
                    ". Resets " + quota.Reset.ToLocalTime().ToString("ddd, MMM d HH:mm") + "."
                : quota == null ? "Waiting for a local Codex quota snapshot." : "Reset passed. Waiting for a fresh quota snapshot.";
            if (live)
            {
                detail += "\nSol and Astra estimates use completed local turns and observed quota movement.";
                if (!current.Sol.HasValue || !current.Astra.HasValue)
                    detail += "\n\u2014 means this window has insufficient history for that model.";
            }
            detail += "\nDrag to move. Click to switch windows. Click the X to exit.";
            if (tooltip.GetToolTip(this) != detail) tooltip.SetToolTip(this, detail);
            Invalidate();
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
            closeTimer.Stop();
            if (closeVisible) return;
            closeVisible = true;
            Invalidate(CloseBounds);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            RevealClose();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            closeTimer.Stop();
            closeTimer.Start();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            RevealClose();
            if (e.Button != MouseButtons.Left) return;
            dragOffset = e.Location;
            pressed = true;
            closePressed = CloseBounds.Contains(e.Location);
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
            if (!RectangleToScreen(ClientRectangle).Contains(Cursor.Position))
            {
                closeTimer.Stop();
                closeTimer.Start();
            }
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
            if (remaining.TotalDays >= 1) return remaining.Days + "d " + remaining.Hours + "h";
            if (remaining.TotalHours >= 1) return remaining.Hours + "h " + remaining.Minutes + "m";
            if (remaining.TotalMinutes >= 1) return remaining.Minutes + "m";
            return "<1m";
        }

        private static string Prompts(long? count)
        {
            return count.HasValue ? (count.Value == 0 ? "0P" : "~" + Compact(count.Value) + "P") : "\u2014";
        }

        private sealed class Part
        {
            public string Text;
            public Color Color;
            public Font Font;
            public int Width;
        }
    }
}
