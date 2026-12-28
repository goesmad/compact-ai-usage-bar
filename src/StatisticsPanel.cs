using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace CompactAiUsageBar
{
    internal sealed class StatisticsPanel : Form
    {
        private static readonly Color Surface = Color.FromArgb(17, 18, 20);
        private static readonly Color Rule = Color.FromArgb(48, 50, 55);
        private static readonly Color TextInk = Color.FromArgb(249, 246, 238);
        private static readonly Color Muted = Color.FromArgb(168, 169, 173);
        private static readonly Color Gold = Color.FromArgb(255, 170, 53);
        private static readonly Color[] ModelColors =
        {
            Gold, Color.FromArgb(64, 199, 255), Color.FromArgb(111, 227, 140),
            Color.FromArgb(236, 147, 252), Color.FromArgb(255, 209, 94)
        };
        private const TextFormatFlags DrawFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        private readonly double scale;
        private readonly Font small = new Font("Segoe UI", 8.25f);
        private readonly Font medium = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        private readonly Font large = new Font("Segoe UI", 18f, FontStyle.Bold);
        private readonly Button[] tabs = new Button[2];
        private readonly Button[] ranges = new Button[3];
        private UsageHistory history;
        private HistorySeries series;
        private HistoryRange range = HistoryRange.Week;
        private bool activity;
        private bool above;

        public StatisticsPanel(double scale)
        {
            this.scale = scale;
            AutoScaleMode = AutoScaleMode.None;
            Font = small;
            Text = "Codex statistics";
            AccessibleName = Text;
            BackColor = Surface;
            ForeColor = TextInk;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            ClientSize = new Size(Px(568), Px(325));

            tabs[0] = CreateButton("Usage", () => { activity = false; UpdateSelection(); });
            tabs[1] = CreateButton("Activity", () => { activity = true; UpdateSelection(); });
            string[] labels = { "7D", "31D", "12M" };
            for (int i = 0; i < labels.Length; i++)
            {
                var selectedRange = (HistoryRange)(i + 1);
                ranges[i] = CreateButton(labels[i], () =>
                {
                    range = selectedRange;
                    series = history == null ? null : history.Series(range);
                    UpdateSelection();
                });
            }
            LayoutButtons();
            UpdateSelection();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public void SetHistory(UsageHistory data)
        {
            if (ReferenceEquals(history, data)) return;
            history = data;
            series = data == null ? null : data.Series(range);
            UpdateSelection();
        }

        public Rectangle DockTo(Rectangle bar, Rectangle screen)
        {
            int roomAbove = Math.Max(0, bar.Top - screen.Top);
            int roomBelow = Math.Max(0, screen.Bottom - bar.Bottom);
            above = roomAbove >= Px(325) || roomAbove > roomBelow;
            int width = Math.Min(Math.Max(Px(568), bar.Width), screen.Width);
            int height = Math.Min(Px(325), above ? roomAbove : roomBelow);
            int x = bar.Left + bar.Width / 2 > screen.Left + screen.Width / 2 ? bar.Right - width : bar.Left;
            x = Math.Max(screen.Left, Math.Min(screen.Right - width, x));
            return new Rectangle(x, above ? bar.Top - height : bar.Bottom, width, height);
        }

        public void Attach(Rectangle bar, Rectangle screen)
        {
            var bounds = DockTo(bar, screen);
            if (Bounds != bounds) Bounds = bounds;
            Invalidate();
        }

        private int Px(int units)
        {
            return (int)Math.Round(units * scale);
        }

        private Button CreateButton(string label, Action selected)
        {
            var button = new Button { Text = label, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                ForeColor = TextInk, BackColor = Surface, Cursor = Cursors.Hand };
            button.FlatAppearance.BorderColor = Rule;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(39, 39, 42);
            button.Click += (sender, args) => selected();
            Controls.Add(button);
            return button;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (ranges != null && ranges[2] != null) LayoutButtons();
        }

        private void LayoutButtons()
        {
            tabs[0].SetBounds(Px(13), Px(9), Px(63), Px(27));
            tabs[1].SetBounds(Px(81), Px(9), Px(67), Px(27));
            int right = ClientSize.Width - Px(13);
            for (int i = ranges.Length - 1; i >= 0; i--)
            {
                int width = Px(56);
                ranges[i].SetBounds(right - width, Px(9), width, Px(27));
                right -= width + Px(4);
            }
        }

        private void UpdateSelection()
        {
            for (int i = 0; i < tabs.Length; i++) Mark(tabs[i], (i == 1) == activity);
            for (int i = 0; i < ranges.Length; i++) Mark(ranges[i], i + 1 == (int)range);
            AccessibleDescription = series == null ? "Reading local Codex logs" : activity
                ? (series.Total.Turns == 1 ? "1 completed turn, " : series.Total.Turns + " completed turns, ") +
                    (series.Total.Subagents == 1 ? "1 subagent started, " : series.Total.Subagents + " subagents started, ") +
                    series.Total.Tools.Values.Sum() + " recorded MCP calls"
                : Overlay.Compact(series.Total.Tokens) + " tokens. " + String.Join(", ",
                    series.Total.Models.OrderByDescending(pair => pair.Value).Select(pair => pair.Key + " " + Overlay.Compact(pair.Value)));
            Invalidate();
        }

        private static void Mark(Button button, bool selected)
        {
            button.BackColor = selected ? Color.FromArgb(54, 41, 22) : Surface;
            button.ForeColor = selected ? Gold : Muted;
            button.FlatAppearance.BorderColor = selected ? Color.FromArgb(128, 89, 39) : Rule;
            button.AccessibleDescription = selected ? "Selected" : null;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            using (var edge = new Pen(Rule))
            {
                int y = above ? ClientSize.Height - 1 : 0;
                g.DrawLine(edge, 0, y, ClientSize.Width - 1, y);
                g.DrawLine(edge, Px(13), Px(45), ClientSize.Width - Px(13), Px(45));
            }
            if (series == null)
            {
                Draw(g, "Reading local Codex logs...", medium, Muted, Px(16), Px(62), ClientSize.Width - Px(32), Px(30));
                return;
            }
            if (activity) DrawActivity(g);
            else DrawUsage(g);
        }

        private void DrawUsage(Graphics g)
        {
            int left = Px(16);
            int right = ClientSize.Width - left;
            int peak = Array.IndexOf(series.Bins, series.Bins.OrderByDescending(bin => bin.Tokens).First());
            Draw(g, Overlay.Compact(series.Total.Tokens), large, TextInk, left, Px(53), Px(150), Px(36));
            Draw(g, "tokens", small, Muted, left, Px(87), Px(140), Px(17));
            if (series.Total.Tokens > 0)
            {
                string price = series.Total.PricedTokens == 0 ? "API estimate unavailable" :
                    "~" + series.Total.ApiCost.ToString("C2", CultureInfo.GetCultureInfo("en-US")) + " USD at Standard API rates";
                if (series.Total.PricedTokens > 0 && series.Total.PricedTokens < series.Total.Tokens)
                    price += " (" + Overlay.Compact(series.Total.PricedTokens) + " tokens priced)";
                Draw(g, price, small, Muted, left + Px(158), Px(87), right - left - Px(158), Px(17), true);
            }
            if (series.Total.Tokens == 0)
            {
                Draw(g, "No tokens recorded in this range.", medium, Muted, left, Px(135), right - left, Px(40));
                return;
            }

            var ranked = series.Total.Models.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).ToArray();
            var models = ranked.Take(4).ToList();
            bool lumped = ranked.Length > 4;
            if (lumped) models.Add(new KeyValuePair<string, long>("Other models", ranked.Skip(4).Sum(pair => pair.Value)));
            int plotLeft = Px(51);
            int top = Px(113);
            int bottom = ClientSize.Height - Px(range == HistoryRange.Year ? 132 : range == HistoryRange.Month ? 106 : 92);
            if (bottom <= top + Px(24)) return;
            int plotWidth = right - plotLeft;
            long max = series.Bins[peak].Tokens;
            string peakPeriod = Period(series.Dates[peak]);
            Draw(g, "Peak " + Overlay.Compact(max) + "  " + peakPeriod, small, Muted, right - Px(230), Px(62), Px(230), Px(24), true);
            using (var grid = new Pen(Rule))
            {
                for (int i = 0; i <= 2; i++)
                {
                    int y = top + (bottom - top) * i / 2;
                    g.DrawLine(grid, plotLeft, y, right, y);
                    Draw(g, Overlay.Compact(max * (2 - i) / 2), small, Muted, left, y - Px(8), Px(31), Px(16));
                }
            }

            double step = (double)plotWidth / series.Bins.Length;
            int barWidth = Math.Max(1, (int)step - Px(series.Bins.Length < 13 ? 5 : 2));
            for (int i = 0; i < series.Bins.Length; i++)
            {
                var bin = series.Bins[i];
                int x = plotLeft + (int)(i * step + (step - barWidth) / 2);
                long cumulative = 0;
                int edge = bottom;
                for (int m = 0; m < models.Count; m++)
                {
                    long count;
                    if (lumped && m == models.Count - 1) count = bin.Tokens - cumulative;
                    else bin.Models.TryGetValue(models[m].Key, out count);
                    cumulative += count;
                    int y = bottom - (int)Math.Round((double)cumulative / max * (bottom - top));
                    if (y < edge) using (var brush = new SolidBrush(ModelColors[m])) g.FillRectangle(brush, x, y, barWidth, edge - y);
                    edge = y;
                }
            }

            int last = series.Bins.Length - 1;
            for (int i = 0; i <= last; i++)
            {
                int center = plotLeft + (int)((i + 0.5) * step);
                if (range == HistoryRange.Week)
                {
                    int x = plotLeft + (int)(i * step);
                    Draw(g, series.Dates[i].ToString("dddd", CultureInfo.CurrentCulture), small, Muted, x, bottom + Px(3), (int)step, Px(14));
                    Draw(g, series.Dates[i].ToString("dd-MM", CultureInfo.InvariantCulture), small, Muted, x, bottom + Px(17), (int)step, Px(14));
                }
                else
                {
                    string text = range == HistoryRange.Month ? series.Dates[i].ToString("dd-MM", CultureInfo.InvariantCulture) :
                        series.Dates[i].ToString("MMMM", CultureInfo.CurrentCulture);
                    var state = g.Save();
                    g.TranslateTransform(center, bottom + Px(4));
                    g.RotateTransform(90);
                    using (var ink = new SolidBrush(Muted)) g.DrawString(text, small, ink, 0, -Px(7), StringFormat.GenericTypographic);
                    g.Restore(state);
                }
            }

            int column = (right - left) / 2;
            for (int i = 0; i < models.Count; i++)
            {
                int x = left + i % 2 * column;
                int y = bottom + Px((range == HistoryRange.Year ? 84 : range == HistoryRange.Month ? 61 : 39) + i / 2 * 15);
                using (var swatch = new SolidBrush(ModelColors[i])) g.FillRectangle(swatch, x, y + Px(4), Px(7), Px(7));
                Draw(g, models[i].Key == "codex-auto-review" ? "Codex Auto Review" : models[i].Key,
                    small, TextInk, x + Px(12), y, column - Px(65), Px(15));
                Draw(g, Overlay.Compact(models[i].Value), small, Muted, x + column - Px(59), y, Px(47), Px(15), true);
            }
        }

        private void DrawActivity(Graphics g)
        {
            int left = Px(16);
            int right = ClientSize.Width - left;
            int area = (right - left) / 3;
            var totals = series.Total;
            var tools = totals.Tools.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).ToArray();
            Metric(g, left, area, totals.Turns, "completed turns");
            Metric(g, left + area, area, totals.Subagents, "subagents started");
            Metric(g, left + area * 2, area, tools.Sum(pair => pair.Value), "recorded MCP calls");

            int top = Px(129);
            Draw(g, "MCP calls by app or server", medium, TextInk, left, top, right - left, Px(20));
            if (tools.Length == 0)
            {
                Draw(g, "No MCP calls recorded in this range.", small, Muted, left, top + Px(28), right - left, Px(22));
                return;
            }
            for (int i = 0; i < Math.Min(5, tools.Length); i++)
            {
                int y = top + Px(27 + i * 27);
                int barX = left + (right - left) / 2;
                int barWidth = right - barX - Px(48);
                using (var track = new SolidBrush(Rule)) g.FillRectangle(track, barX, y + Px(7), barWidth, Px(5));
                using (var fill = new SolidBrush(Gold))
                    g.FillRectangle(fill, barX, y + Px(7), Math.Max(1, (int)((double)tools[i].Value / tools[0].Value * barWidth)), Px(5));
                Draw(g, tools[i].Key, small, TextInk, left, y, barX - left - Px(12), Px(18));
                Draw(g, Overlay.Compact(tools[i].Value), small, Muted, right - Px(42), y, Px(42), Px(18), true);
            }
        }

        private void Metric(Graphics graphics, int x, int width, long number, string label)
        {
            Draw(graphics, Overlay.Compact(number), large, TextInk, x, Px(58), width, Px(34));
            Draw(graphics, label, small, Muted, x, Px(94), width, Px(19));
        }

        private string Period(DateTime time)
        {
            return time.ToString(range == HistoryRange.Today ? "HH:mm" : range == HistoryRange.Year ? "MMM" : "MMM d",
                CultureInfo.CurrentCulture);
        }

        private static void Draw(Graphics g, string text, Font font, Color color, int x, int y, int width, int height, bool alignRight = false)
        {
            if (width <= 0 || height <= 0) return;
            TextRenderer.DrawText(g, text, font, new Rectangle(x, y, width, height), color,
                alignRight ? DrawFlags | TextFormatFlags.Right : DrawFlags);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keys)
        {
            if (keys != Keys.Escape) return base.ProcessCmdKey(ref message, keys);
            Hide();
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            small.Dispose();
            medium.Dispose();
            large.Dispose();
        }
    }
}
