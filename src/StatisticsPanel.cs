using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace CompactAiUsageBar
{
    internal sealed class StatisticsPanel : TrayWindow
    {
        private static readonly Color Surface = Color.FromArgb(17, 18, 20);
        private static readonly Color Raised = Color.FromArgb(25, 27, 31);
        private static readonly Color Rule = Color.FromArgb(55, 59, 66);
        private static readonly Color TextInk = Color.FromArgb(249, 246, 238);
        private static readonly Color Muted = Color.FromArgb(174, 178, 186);
        private static readonly Color Gold = Color.FromArgb(255, 187, 83);
        private static readonly Color Blue = Color.FromArgb(123, 194, 255);
        private static readonly Color[] ModelColors =
        {
            Gold, Blue, Color.FromArgb(129, 210, 165), Color.FromArgb(219, 167, 229), Color.FromArgb(140, 148, 164)
        };
        private const TextFormatFlags DrawFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        private readonly double scale;
        private readonly Font small = new Font("Segoe UI", 9f);
        private readonly Font medium = new Font("Segoe UI", 11f, FontStyle.Bold);
        private readonly Font large = new Font("Segoe UI", 23f, FontStyle.Bold);
        private readonly Button[] ranges = new Button[3];
        private readonly Panel viewport;
        private readonly Panel content;
        private readonly Panel charts;
        private readonly Panel tools;
        private readonly Label agentTitle;
        private readonly Label prefixLabel;
        private readonly TextBox prefix;
        private readonly DataGridView agents;
        private readonly Label emptyAgents;
        private readonly Label runLabel;
        private readonly ComboBox runPicker;
        private readonly Label ratingLabel;
        private readonly ComboBox ratingPicker;
        private readonly Label runDetails;
        private readonly SubagentRatings ratings;
        private UsageHistory history;
        private HistorySeries series;
        private HistoryRange range = HistoryRange.Week;
        private bool updatingAgents;
        private bool loadFailed;
        private bool above;

        public StatisticsPanel(double scale) : this(scale, new SubagentRatings()) { }

        internal StatisticsPanel(double scale, SubagentRatings ratings)
        {
            this.scale = scale;
            this.ratings = ratings;
            AutoScaleMode = AutoScaleMode.None;
            Font = small;
            Text = "Codex statistics";
            AccessibleName = Text;
            BackColor = Surface;
            ForeColor = TextInk;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;

            string[] labels = { "7D", "31D", "12M" };
            string[] periods = { "Last 7 days", "Last 31 days", "Last 12 months" };
            for (int i = 0; i < labels.Length; i++)
            {
                var selectedRange = (HistoryRange)(i + 1);
                var button = new Button { Text = labels[i], AccessibleName = periods[i], FlatStyle = FlatStyle.Flat,
                    UseVisualStyleBackColor = false, Cursor = Cursors.Hand };
                button.FlatAppearance.MouseOverBackColor = Rule;
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(74, 59, 39);
                button.Click += (sender, args) =>
                {
                    if (range == selectedRange) return;
                    range = selectedRange;
                    UpdateSeries();
                };
                ranges[i] = button;
                Controls.Add(button);
            }

            viewport = new Panel { AutoScroll = true };
            content = new Panel();
            charts = new Panel { AccessibleName = "Usage and activity overview" };
            charts.Paint += (sender, args) => DrawOverview(args.Graphics);
            tools = new Panel { AccessibleName = "MCP calls by app or server" };
            tools.Paint += (sender, args) => DrawTools(args.Graphics);
            agentTitle = NewLabel("Subagents", medium);
            prefixLabel = NewLabel("Name prefix", small);
            prefix = new TextBox { BackColor = Raised, ForeColor = TextInk, BorderStyle = BorderStyle.FixedSingle,
                AccessibleName = "Filter subagents by name prefix" };
            prefix.TextChanged += (sender, args) => UpdateAgents();
            agents = CreateAgentGrid();
            emptyAgents = NewLabel("", small);
            emptyAgents.ForeColor = Muted;
            runLabel = NewLabel("Run", small);
            runPicker = CreatePicker("Subagent run");
            runPicker.SelectedIndexChanged += (sender, args) =>
            {
                if (!updatingAgents) ShowRun();
            };
            ratingLabel = NewLabel("Your rating", small);
            ratingPicker = CreatePicker("Your rating for the selected subagent run");
            ratingPicker.Items.AddRange(new[] { "Unrated", "Helpful", "Not helpful" });
            ratingPicker.SelectionChangeCommitted += (sender, args) => SaveRating();
            runDetails = NewLabel("", small);
            runDetails.ForeColor = Muted;
            runDetails.AutoEllipsis = true;
            content.Controls.AddRange(new Control[] { charts, agentTitle, prefixLabel, prefix, agents, emptyAgents,
                runLabel, runPicker, ratingLabel, ratingPicker, runDetails, tools });
            viewport.Controls.Add(content);
            Controls.Add(viewport);
            ClientSize = new Size(Px(864), Px(742));
            UpdateSeries();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public void SetHistory(UsageHistory data)
        {
            if (runPicker.DroppedDown || ratingPicker.DroppedDown) return;
            if (ReferenceEquals(history, data) && !loadFailed) return;
            history = data;
            loadFailed = false;
            UpdateSeries();
        }

        public void ShowLoadError()
        {
            if (history != null || loadFailed) return;
            loadFailed = true;
            UpdateSeries();
        }

        public void Attach(Rectangle bar, Rectangle screen)
        {
            int roomAbove = Math.Max(0, bar.Top - screen.Top);
            int roomBelow = Math.Max(0, screen.Bottom - bar.Bottom);
            above = roomAbove >= Px(742) || roomAbove > roomBelow;
            int width = Math.Min(Math.Max(Px(864), bar.Width), screen.Width);
            int height = Math.Min(Px(742), above ? roomAbove : roomBelow);
            int x = bar.Left + bar.Width / 2 > screen.Left + screen.Width / 2 ? bar.Right - width : bar.Left;
            x = Math.Max(screen.Left, Math.Min(screen.Right - width, x));
            var bounds = new Rectangle(x, above ? bar.Top - height : bar.Bottom, width, height);
            if (Bounds != bounds) Bounds = bounds;
            Invalidate();
        }

        private int Px(int units)
        {
            return (int)Math.Round(units * scale);
        }

        private Label NewLabel(string text, Font font)
        {
            return new Label { Text = text, Font = font, ForeColor = TextInk, TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false };
        }

        private static ComboBox CreatePicker(string name)
        {
            var picker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                DrawMode = DrawMode.OwnerDrawFixed, BackColor = Raised, ForeColor = TextInk, AccessibleName = name };
            picker.DrawItem += (sender, args) =>
            {
                bool selected = (args.State & DrawItemState.Selected) != 0;
                using (var fill = new SolidBrush(selected ? Color.FromArgb(33, 54, 75) : Raised))
                    args.Graphics.FillRectangle(fill, args.Bounds);
                if (args.Index >= 0)
                    Draw(args.Graphics, picker.GetItemText(picker.Items[args.Index]), picker.Font, TextInk,
                        args.Bounds.X + 3, args.Bounds.Y, args.Bounds.Width - 6, args.Bounds.Height);
                args.DrawFocusRectangle();
            };
            return picker;
        }

        private DataGridView CreateAgentGrid()
        {
            var grid = new DataGridView
            {
                AccessibleName = "Subagent statistics", BackgroundColor = Surface, BorderStyle = BorderStyle.FixedSingle,
                GridColor = Rule, EnableHeadersVisualStyles = false, RowHeadersVisible = false, ReadOnly = true,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeColumns = false,
                AllowUserToResizeRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, ScrollBars = ScrollBars.Vertical
            };
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = Px(27);
            grid.RowTemplate.Height = Px(25);
            grid.DefaultCellStyle.BackColor = Surface;
            grid.DefaultCellStyle.ForeColor = TextInk;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(33, 54, 75);
            grid.DefaultCellStyle.SelectionForeColor = TextInk;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Raised;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Raised;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Raised;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = TextInk;
            grid.ColumnHeadersDefaultCellStyle.Font = small;

            string[] headers = { "Name", "Starts", "Done", "Tokens", "Effort", "Helpful" };
            int[] weights = { 34, 9, 9, 12, 21, 15 };
            for (int i = 0; i < headers.Length; i++)
            {
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = headers[i], FillWeight = weights[i],
                    MinimumWidth = Px(28), SortMode = DataGridViewColumnSortMode.NotSortable });
            }
            for (int i = 0; i < weights.Length; i++) grid.Columns[i].FillWeight = weights[i];
            grid.Columns[0].DefaultCellStyle.ForeColor = Blue;
            grid.Columns[5].ToolTipText = "Helpful ratings out of rated runs";
            grid.CurrentCellChanged += (sender, args) =>
            {
                if (!updatingAgents) UpdateRuns(SelectedRunId());
            };
            return grid;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (viewport != null) LayoutDashboard();
        }

        private void LayoutDashboard()
        {
            int width = ClientSize.Width;
            int right = width - Px(16);
            for (int i = ranges.Length - 1; i >= 0; i--)
            {
                int buttonWidth = Px(54);
                ranges[i].SetBounds(right - buttonWidth, Px(12), buttonWidth, Px(28));
                right -= buttonWidth + Px(5);
            }

            viewport.SetBounds(0, Px(51), width, Math.Max(0, ClientSize.Height - Px(52)));
            if (series == null)
            {
                content.Size = Size.Empty;
                viewport.AutoScrollMinSize = Size.Empty;
                return;
            }

            int left = Px(18);
            width = Math.Max(0, width - left * 2 - SystemInformation.VerticalScrollBarWidth);
            int listHeight = agents.Rows.Count == 0 ? 0 : Px(29 + Math.Min(5, agents.Rows.Count) * 25);
            int start = Px(289);
            int detailsY = start + listHeight + Px(9);
            int toolsY = agents.Rows.Count == 0 ? start + Px(47) : detailsY + Px(66);
            int toolCount = series.Total.Tools.Count;
            tools.Height = Px(toolCount == 0 ? 58 : 40 + toolCount * 22);
            viewport.AutoScrollMinSize = new Size(0, toolsY + tools.Height + Px(13));
            content.Size = new Size(Math.Max(0, ClientSize.Width - SystemInformation.VerticalScrollBarWidth),
                viewport.AutoScrollMinSize.Height);
            charts.SetBounds(left, 0, width, Px(249));
            agentTitle.SetBounds(left, Px(253), Math.Max(0, width - Px(220)), Px(26));
            prefixLabel.SetBounds(left + Math.Max(0, width - Px(211)), Px(253), Px(75), Px(26));
            prefix.SetBounds(left + Math.Max(0, width - Px(132)), Px(255), Px(132), Px(24));
            agents.SetBounds(left, start, width, listHeight);
            emptyAgents.SetBounds(left, start, width, Px(27));
            int pickerWidth = Math.Min(Px(315), Math.Max(0, width - Px(229)));
            runLabel.SetBounds(left, detailsY, Px(29), Px(24));
            runPicker.SetBounds(left + Px(34), detailsY, pickerWidth, Px(24));
            ratingLabel.SetBounds(left + Px(47) + pickerWidth, detailsY, Px(70), Px(24));
            ratingPicker.SetBounds(left + Px(119) + pickerWidth, detailsY, Px(106), Px(24));
            runDetails.SetBounds(left, detailsY + Px(29), width, Px(21));
            tools.SetBounds(left, toolsY, width, tools.Height);
        }

        private void UpdateSeries()
        {
            series = history == null ? null : history.Series(range);
            for (int i = 0; i < ranges.Length; i++)
            {
                var button = ranges[i];
                bool selected = i + 1 == (int)range;
                button.BackColor = selected ? Color.FromArgb(52, 40, 23) : Surface;
                button.ForeColor = selected ? Gold : Muted;
                button.FlatAppearance.BorderColor = selected ? Color.FromArgb(147, 104, 51) : Rule;
                button.AccessibleDescription = selected ? "Selected" : null;
            }
            viewport.Visible = series != null;
            AccessibleDescription = series == null ? LoadMessage() : String.Format(CultureInfo.CurrentCulture,
                "{0:N0} tokens, {1:N0} completed turns, {2:N0} subagent starts and {3:N0} MCP calls.",
                series.Total.Tokens, series.Total.Turns, series.Subagents.Length, series.Total.Tools.Values.Sum());
            UpdateAgents();
            charts.Invalidate();
            tools.Invalidate();
            Invalidate();
        }

        private string LoadMessage()
        {
            return loadFailed ? "Could not read local Codex logs. Retrying..." : "Reading local Codex logs...";
        }

        private string SelectedRunId()
        {
            var current = runPicker.SelectedItem as RunOption;
            return current == null ? null : current.Usage.Run.Id;
        }

        private static bool StartsWithPrefix(string name, string query)
        {
            return name != null && name.Replace('_', '-').StartsWith(query, StringComparison.OrdinalIgnoreCase);
        }

        private void UpdateAgents()
        {
            if (series == null) return;
            string query = prefix.Text.Trim().Replace('_', '-');
            var current = agents.CurrentRow;
            string selectedName = current == null ? null : (string)current.Cells[0].Value;
            string selectedRun = SelectedRunId();
            int first = Math.Max(0, agents.FirstDisplayedScrollingRowIndex);
            var groups = series.Subagents.Where(entry => query.Length == 0 ||
                    StartsWithPrefix(entry.Run.Name, query) || StartsWithPrefix(entry.Run.Role, query) ||
                    StartsWithPrefix(entry.Run.Nickname, query))
                .GroupBy(entry => entry.Run.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(entry => entry.Run.Started).ToArray())
                .OrderByDescending(group => group.Length).ThenByDescending(group => group.Sum(entry => entry.Tokens))
                .ThenBy(group => group[0].Run.Name, StringComparer.OrdinalIgnoreCase).ToArray();

            updatingAgents = true;
            agents.SuspendLayout();
            try
            {
                agents.Rows.Clear();
                foreach (var group in groups)
                {
                    string name = group[0].Run.Name;
                    long tokens = group.Sum(entry => entry.Tokens);
                    int index = agents.Rows.Add(name, group.Length, group.Count(entry => entry.Run.Completed),
                        Overlay.Compact(tokens), EffortSummary(group), HelpfulSummary(group));
                    var row = agents.Rows[index];
                    row.Tag = group;
                    row.Cells[0].ToolTipText = name;
                    row.Cells[3].ToolTipText = tokens.ToString("N0", CultureInfo.CurrentCulture);
                    row.Cells[4].ToolTipText = (string)row.Cells[4].Value;
                    if (String.Equals(name, selectedName, StringComparison.OrdinalIgnoreCase)) agents.CurrentCell = row.Cells[0];
                }
                bool hasAgents = groups.Length > 0;
                agents.Visible = hasAgents;
                emptyAgents.Visible = !hasAgents;
                emptyAgents.Text = query.Length == 0 ? "No subagents started in this range." : "No subagents match this prefix.";
                UpdateAgentTitle();
                LayoutDashboard();
            }
            finally
            {
                agents.ResumeLayout();
                updatingAgents = false;
            }
            if (first > 0 && agents.DisplayedRowCount(false) > 0)
                agents.FirstDisplayedScrollingRowIndex = Math.Min(first, groups.Length - 1);
            UpdateRuns(selectedRun);
        }

        private void UpdateAgentTitle()
        {
            var visible = agents.Rows.Cast<DataGridViewRow>().SelectMany(row => (SubagentUsage[])row.Tag).ToArray();
            var votes = visible.Select(entry => ratings.Get(entry.Run.Id)).ToArray();
            int rated = votes.Count(rating => rating.HasValue);
            string title = "Subagents";
            if (prefix.Text.Trim().Length > 0) title += "  ·  " + visible.Length + " matching starts";
            if (rated > 0) title += "  ·  " + votes.Count(rating => rating == true) + " / " + rated + " helpful";
            agentTitle.Text = title;
        }

        private static string EffortSummary(SubagentUsage[] group)
        {
            return String.Join(", ", group.GroupBy(entry => entry.Run.Effort ?? "Unlogged",
                    StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(level => level.Count()).ThenBy(level => level.Key)
                .Select(level => group.Length == 1 ? level.Key : level.Key + " ×" + level.Count()));
        }

        private string HelpfulSummary(SubagentUsage[] group)
        {
            var votes = group.Select(entry => ratings.Get(entry.Run.Id)).ToArray();
            int rated = votes.Count(rating => rating.HasValue);
            return rated == 0 ? "Unrated" : votes.Count(rating => rating == true) + " / " + rated;
        }

        private void UpdateRuns(string previousId)
        {
            var row = agents.CurrentRow;
            var group = row == null ? null : row.Tag as SubagentUsage[];
            updatingAgents = true;
            try
            {
                runPicker.Items.Clear();
                if (group != null)
                {
                    foreach (var entry in group) runPicker.Items.Add(new RunOption(entry));
                    int index = Array.FindIndex(group, entry => String.Equals(entry.Run.Id, previousId, StringComparison.OrdinalIgnoreCase));
                    runPicker.SelectedIndex = Math.Max(0, index);
                }
            }
            finally { updatingAgents = false; }
            ShowRun();
        }

        private void ShowRun()
        {
            var option = runPicker.SelectedItem as RunOption;
            bool available = option != null;
            runLabel.Visible = runPicker.Visible = ratingLabel.Visible = ratingPicker.Visible = runDetails.Visible = available;
            if (!available) return;

            var run = option.Usage.Run;
            bool? rating = ratings.Get(run.Id);
            ratingPicker.SelectedIndex = rating.HasValue ? rating.Value ? 1 : 2 : 0;
            string[] details = { run.Outcome ?? "No completion recorded", run.Model,
                run.Effort == null ? null : run.Effort + " effort", option.Usage.Tokens.ToString("N0", CultureInfo.CurrentCulture) + " tokens",
                run.Role == run.Name ? null : run.Role, run.Nickname == run.Name ? null : run.Nickname };
            runDetails.Text = String.Join("  ·  ", details.Where(detail => detail != null));
        }

        private void SaveRating()
        {
            string id = SelectedRunId();
            if (id == null) return;
            int selected = ratingPicker.SelectedIndex;
            bool? rating = selected <= 0 ? (bool?)null : selected == 1;
            if (!ratings.Save(id, rating))
            {
                ShowRun();
                runDetails.Text = "Could not save your rating. Select it again to retry.";
                return;
            }
            var row = agents.CurrentRow;
            if (row != null) row.Cells[5].Value = HelpfulSummary((SubagentUsage[])row.Tag);
            UpdateAgentTitle();
        }

        private sealed class RunOption
        {
            public readonly SubagentUsage Usage;

            public RunOption(SubagentUsage usage)
            {
                Usage = usage;
            }

            public override string ToString()
            {
                return Usage.Run.Started.LocalDateTime.ToString("MMM d, HH:mm:ss", CultureInfo.CurrentCulture) +
                    (Usage.Run.Nickname == null ? "" : "  ·  " + Usage.Run.Nickname);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            Draw(g, Text, medium, TextInk, Px(18), Px(8), ClientSize.Width - Px(201), Px(34));
            Line(g, Px(18), ClientSize.Width - Px(18), Px(50));
            Line(g, 0, ClientSize.Width - 1, above ? ClientSize.Height - 1 : 0);
            if (series == null)
                Draw(g, LoadMessage(), small, Muted, Px(18), Px(64), ClientSize.Width - Px(36), Px(28));
        }

        private void DrawOverview(Graphics g)
        {
            if (series == null) return;
            int width = charts.ClientSize.Width;
            var totals = series.Total;
            int area = width / 4;
            Metric(g, 0, area, totals.Tokens, "Tokens", Gold);
            Metric(g, area, area, totals.Turns, "Completed turns", TextInk);
            Metric(g, area * 2, area, series.Subagents.Length, "Subagent starts", Blue);
            Metric(g, area * 3, area, totals.Tools.Values.Sum(), "MCP calls", TextInk);
            Line(g, 0, width, Px(77));

            Draw(g, "Tokens by model", medium, TextInk, 0, Px(85), width / 2, Px(24));
            if (totals.Tokens == 0)
            {
                Draw(g, "No tokens recorded in this range.", small, Muted, 0, Px(119), width, Px(23));
                return;
            }

            string price = totals.PricedTokens == 0 ? "API estimate unavailable" :
                totals.ApiCost.ToString("C2", CultureInfo.GetCultureInfo("en-US")) + " estimated API cost";
            if (totals.PricedTokens > 0 && totals.PricedTokens < totals.Tokens)
                price += "  ·  " + Overlay.Compact(totals.PricedTokens) + " tokens priced";
            Draw(g, price, small, Muted, width / 2, Px(85), width - width / 2, Px(24), true);

            var ranked = totals.Models.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).ToArray();
            const string autoReview = "codex-auto-review";
            var review = ranked.Where(pair => pair.Key == autoReview).ToArray();
            var models = ranked.Where(pair => pair.Key != autoReview).Take(4 - review.Length).Concat(review).ToArray();
            bool lumped = ranked.Length > models.Length;
            int plotLeft = Px(42);
            int top = Px(115);
            int bottom = Px(182);
            int plotWidth = width - plotLeft;
            if (plotWidth <= 0) return;
            long max = series.Bins.Max(bin => bin.Tokens);
            for (int i = 0; i < 3; i++)
            {
                int y = top + (bottom - top) * i / 2;
                Line(g, plotLeft, width, y);
                Draw(g, Overlay.Compact((long)(max * ((2 - i) / 2.0))), small, Muted, 0, y - Px(8), plotLeft - Px(6), Px(16));
            }

            double step = (double)plotWidth / series.Bins.Length;
            int barWidth = Math.Max(1, (int)step - Px(series.Bins.Length > 12 ? 3 : 8));
            var colors = ModelColors.Select(color => new SolidBrush(color)).ToArray();
            try
            {
                int interval = range == HistoryRange.Month ? 5 : 1;
                interval = Math.Max(interval, (int)Math.Ceiling(Px(40) / step));
                for (int i = 0; i < series.Bins.Length; i++)
                {
                    var bin = series.Bins[i];
                    int x = plotLeft + (int)(i * step + (step - barWidth) / 2);
                    long cumulative = 0;
                    int edge = bottom;
                    for (int m = 0; m <= models.Length; m++)
                    {
                        if (m == models.Length && !lumped) break;
                        long count;
                        if (m == models.Length) count = bin.Tokens - cumulative;
                        else bin.Models.TryGetValue(models[m].Key, out count);
                        cumulative += count;
                        int y = bottom - (int)Math.Round((double)cumulative / max * (bottom - top));
                        if (y < edge) g.FillRectangle(colors[m], x, y, barWidth, edge - y);
                        edge = y;
                    }
                    if (i % interval == 0)
                    {
                        string label = series.Dates[i].ToString(range == HistoryRange.Year ? "MMM" : "MMM d", CultureInfo.CurrentCulture);
                        int labelWidth = Math.Min(Px(72), (int)(step * interval));
                        int labelX = plotLeft + (int)((i + 0.5) * step) - labelWidth / 2;
                        labelX = Math.Max(plotLeft, Math.Min(width - labelWidth, labelX));
                        Draw(g, label, small, Muted, labelX, bottom + Px(4), labelWidth, Px(18));
                    }
                }

                int columns = Math.Min(4, Math.Max(3, width / Px(165)));
                int columnWidth = width / columns;
                for (int i = 0; i < models.Length + (lumped ? 1 : 0); i++)
                {
                    bool other = i == models.Length;
                    string name = other ? "Other models" : models[i].Key == autoReview ? "Codex Auto Review" : models[i].Key;
                    long value = other ? totals.Tokens - models.Sum(pair => pair.Value) : models[i].Value;
                    int x = i % columns * columnWidth;
                    int y = Px(207 + i / columns * 18);
                    g.FillRectangle(colors[i], x, y + Px(5), Px(7), Px(7));
                    Draw(g, name, small, TextInk, x + Px(11), y, columnWidth - Px(61), Px(17));
                    Draw(g, Overlay.Compact(value), small, Muted, x + columnWidth - Px(50), y, Px(39), Px(17), true);
                }
            }
            finally
            {
                foreach (var brush in colors) brush.Dispose();
            }
            Line(g, 0, width, Px(247));
        }

        private void Metric(Graphics g, int x, int width, long number, string label, Color color)
        {
            Draw(g, Overlay.Compact(number), large, color, x, Px(8), width - Px(7), Px(39));
            Draw(g, label, small, Muted, x, Px(48), width - Px(7), Px(20));
        }

        private void DrawTools(Graphics g)
        {
            if (series == null) return;
            int width = tools.ClientSize.Width;
            var calls = series.Total.Tools.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).ToArray();
            Line(g, 0, width, 0);
            Draw(g, "MCP calls by app or server", medium, TextInk, 0, Px(8), width, Px(23));
            if (calls.Length == 0)
            {
                Draw(g, "No MCP calls recorded in this range.", small, Muted, 0, Px(34), width, Px(22));
                return;
            }

            int barX = width * 2 / 5;
            int barWidth = Math.Max(0, width - barX - Px(56));
            using (var track = new SolidBrush(Rule))
            using (var fill = new SolidBrush(Gold))
            {
                for (int i = 0; i < calls.Length; i++)
                {
                    int y = Px(34 + i * 22);
                    if (!g.IsVisible(new Rectangle(0, y, width, Px(20)))) continue;
                    Draw(g, calls[i].Key, small, TextInk, 0, y, barX - Px(10), Px(20));
                    g.FillRectangle(track, barX, y + Px(7), barWidth, Px(5));
                    g.FillRectangle(fill, barX, y + Px(7), (int)Math.Round((double)calls[i].Value / calls[0].Value * barWidth), Px(5));
                    Draw(g, Overlay.Compact(calls[i].Value), small, Muted, width - Px(49), y, Px(49), Px(20), true);
                }
            }
        }

        private static void Line(Graphics g, int left, int right, int y)
        {
            using (var pen = new Pen(Rule)) g.DrawLine(pen, left, y, right, y);
        }

        private static void Draw(Graphics g, string text, Font font, Color color, int x, int y, int width, int height,
            bool alignRight = false)
        {
            if (width <= 0 || height <= 0) return;
            TextRenderer.DrawText(g, text, font, new Rectangle(x, y, width, height), color,
                alignRight ? DrawFlags | TextFormatFlags.Right : DrawFlags);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keys)
        {
            if (keys != Keys.Escape || runPicker.DroppedDown || ratingPicker.DroppedDown)
                return base.ProcessCmdKey(ref message, keys);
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
