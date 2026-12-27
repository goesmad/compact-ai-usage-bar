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
        public double Opacity { get; set; }
        public int? X { get; set; }
        public int? Y { get; set; }

        public Preferences()
        {
            Weekly = true;
            Opacity = 0.84;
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
        private static readonly Color Divider = Color.FromArgb(140, 153, 170);
        private static readonly Color Cyan = Color.FromArgb(100, 224, 245);
        private static readonly Color Lime = Color.FromArgb(164, 242, 154);
        private static readonly Color Amber = Color.FromArgb(255, 202, 115);
        private static readonly Color Rose = Color.FromArgb(255, 131, 146);
        private static readonly Color Violet = Color.FromArgb(201, 168, 255);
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
        private Point dragOffset;
        private bool dragging;
        private bool busy;
        private bool readError;
        private double scale = 1;
        private Snapshot weekly;
        private Snapshot fiveHour;
        private Color quotaColor = Lime;
        private double used;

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
            BackColor = Color.FromArgb(19, 24, 35);
            Opacity = preferences.Opacity >= 0.45 && preferences.Opacity <= 1 ? preferences.Opacity : 0.84;
            AccessibleName = "Codex token spend overlay";

            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero)) scale = graphics.DpiX / 96.0;
            RenderSnapshot();
            PositionOverlay();

            var weekItem = new ToolStripMenuItem("Weekly window", null, (sender, args) => SetWindow(true));
            var fiveItem = new ToolStripMenuItem("Five-hour window", null, (sender, args) => SetWindow(false));
            menu.Items.Add(weekItem);
            menu.Items.Add(fiveItem);

            var opacity = new ToolStripMenuItem("Opacity");
            foreach (int percent in new[] { 55, 70, 84, 100 })
            {
                var item = new ToolStripMenuItem(percent + "%", null, (sender, args) =>
                {
                    Opacity = preferences.Opacity = percent / 100.0;
                    preferences.Save();
                });
                opacity.DropDownItems.Add(item);
            }
            menu.Items.Add(opacity);
            menu.Items.Add(new ToolStripMenuItem("Reset position", null, (sender, args) =>
            {
                preferences.X = preferences.Y = null;
                PositionOverlay();
                preferences.Save();
            }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (sender, args) => Close()));
            menu.Opening += (sender, args) =>
            {
                weekItem.Checked = preferences.Weekly;
                fiveItem.Checked = !preferences.Weekly;
                foreach (ToolStripMenuItem item in opacity.DropDownItems)
                    item.Checked = item.Text == Math.Round(Opacity * 100) + "%";
            };
            ContextMenuStrip = menu;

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
            var area = Screen.PrimaryScreen.WorkingArea;
            Location = preferences.X.HasValue && preferences.Y.HasValue
                ? new Point(preferences.X.Value, preferences.Y.Value)
                : new Point(area.Right - Width - Pixels(14), area.Top + Pixels(12));
            KeepOnScreen();
        }

        private void KeepOnScreen()
        {
            var area = Screen.FromRectangle(Bounds).WorkingArea;
            Location = new Point(Math.Max(area.Left, Math.Min(Left, area.Right - Width)),
                Math.Max(area.Top, Math.Min(Top, area.Bottom - Height)));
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
            used = live ? quota.Used : 0;
            quotaColor = used >= 90 ? Rose : used >= 70 ? Amber : Lime;
            string missing = "\u2014";
            string countdown = live ? Countdown(quota.Reset - now) : quota == null ? missing : "pending";

            parts.Clear();
            Add(preferences.Weekly ? "7D" : "5H", Ink, true);
            Add("  ", Ink);
            Add(live ? Compact(current.Tokens) : missing, Cyan, true);
            Add(" tok", Ink);
            Add("  \u00b7  ", Divider);
            Add(live ? quota.Used.ToString("0.#", CultureInfo.InvariantCulture) + "%" : missing, quotaColor, true);
            Add("  \u00b7  ", Divider);
            Add("Reset ", Ink);
            Add(countdown, Violet, true);
            Add("  |  ", Divider);
            Add("Sol ", Ink);
            Add(Prompts(live ? current.Sol : null), Amber, true);
            Add("  Astra ", Ink);
            Add(Prompts(live ? current.Astra : null), Violet, true);

            AccessibleDescription = String.Concat(parts.ConvertAll(part => part.Text));
            int width = Pixels(16);
            foreach (Part part in parts)
            {
                part.Width = TextRenderer.MeasureText(part.Text, part.Font, Size.Empty, TextFlags).Width;
                width += part.Width;
            }
            if (ClientSize != new Size(width, Pixels(25)))
            {
                bool wasVisible = Visible;
                int right = Right;
                ClientSize = new Size(width, Pixels(25));
                if (wasVisible && !dragging)
                {
                    if (!preferences.X.HasValue) Left = right - Width;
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
            detail += "\nDrag to move. Right-click for window, opacity, and exit.";
            if (tooltip.GetToolTip(this) != detail) tooltip.SetToolTip(this, detail);
            Invalidate();
        }

        private void Add(string text, Color color, bool bold = false)
        {
            parts.Add(new Part { Text = text, Color = color, Font = bold ? value : label });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int left = Pixels(8);
            int track = Pixels(2);
            foreach (Part part in parts)
            {
                var bounds = new Rectangle(left, 0, part.Width, ClientSize.Height - track);
                TextRenderer.DrawText(e.Graphics, part.Text, part.Font, bounds, part.Color, TextFlags);
                left += part.Width;
            }

            int barY = ClientSize.Height - track;
            using (var brush = new SolidBrush(Color.FromArgb(53, 65, 81)))
                e.Graphics.FillRectangle(brush, 0, barY, ClientSize.Width, track);
            if (used > 0)
                using (var brush = new SolidBrush(quotaColor))
                    e.Graphics.FillRectangle(brush, 0, barY, Math.Max(1, (int)Math.Round(ClientSize.Width * used / 100)), track);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragOffset = e.Location;
            dragging = true;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            Point cursor = Cursor.Position;
            Location = new Point(cursor.X - dragOffset.X, cursor.Y - dragOffset.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !dragging) return;
            dragging = false;
            Capture = false;
            KeepOnScreen();
            preferences.X = Left;
            preferences.Y = Top;
            preferences.Save();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) dragging = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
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
            return count.HasValue ? (count.Value == 0 ? "0" : "~" + Compact(count.Value)) : "\u2014";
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
