using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace CompactAiUsageBar
{
    internal sealed class StatisticsPanel : TrayWindow
    {
        private static readonly Color Surface = Color.FromArgb(8, 8, 8);
        private static readonly Color Raised = Color.FromArgb(19, 19, 19);
        private static readonly Color Rule = Color.FromArgb(50, 48, 39);
        private static readonly Color TextInk = Color.FromArgb(247, 245, 236);
        private static readonly Color Muted = Color.FromArgb(176, 175, 166);
        private static readonly Color Gold = Color.FromArgb(255, 215, 54);
        private static readonly Color Blue = Color.FromArgb(115, 193, 255);
        private static readonly Color Selected = Color.FromArgb(49, 40, 13);
        private static readonly Color[] ModelColors =
        {
            Gold, Blue, Color.FromArgb(168, 141, 245), Color.FromArgb(119, 213, 164),
            Color.FromArgb(252, 144, 110), Color.FromArgb(243, 145, 195), Color.FromArgb(155, 162, 179)
        };
        private const int DashboardWidth = 1160;
        private const int DashboardHeight = 968;
        private const TextFormatFlags DrawFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        private readonly double scale;
        private readonly Font small = new Font("Segoe UI", 9f);
        private readonly Font medium = new Font("Segoe UI", 11f, FontStyle.Bold);
        private readonly Font large = new Font("Segoe UI", 23f, FontStyle.Bold);
        private readonly Button[] ranges = new Button[3];
        private readonly Panel content;
        private readonly Panel charts;
        private readonly Panel tools;
        private readonly Label agentTitle;
        private readonly Label prefixLabel;
        private readonly TextBox prefix;
        private readonly Label groupingLabel;
        private readonly ComboBox groupingPicker;
        private readonly DataGridView agents;
        private readonly Label emptyAgents;
        private readonly Label runLabel;
        private readonly ComboBox runPicker;
        private readonly Label ratingLabel;
        private readonly ComboBox ratingPicker;
        private readonly Label runDetails;
        private readonly Label chatOrigin;
        private readonly Button openChat;
        private readonly SubagentRatings ratings;
        private readonly Pager agentPager;
        private readonly Pager toolPager;
        private AgentGroup[] agentGroups = new AgentGroup[0];
        private KeyValuePair<string, long>[] toolCalls = new KeyValuePair<string, long>[0];
        private int agentPage;
        private int agentPageSize = 1;
        private int toolPage;
        private int toolPageSize = 1;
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
                var button = CreateButton(labels[i], periods[i]);
                button.Click += (sender, args) =>
                {
                    if (range == selectedRange) return;
                    range = selectedRange;
                    agentPage = toolPage = 0;
                    UpdateSeries();
                };
                ranges[i] = button;
                Controls.Add(button);
            }

            content = new Panel();
            charts = new Panel { AccessibleName = "Usage and activity overview" };
            charts.Paint += (sender, args) => DrawOverview(args.Graphics);
            tools = new Panel { AccessibleName = "MCP calls by app or server" };
            tools.Paint += (sender, args) => DrawTools(args.Graphics);
            agentTitle = NewLabel("Subagents", medium);
            prefixLabel = NewLabel("Prefix", small);
            prefix = new TextBox { BackColor = Raised, ForeColor = TextInk, BorderStyle = BorderStyle.FixedSingle,
                AccessibleName = "Filter subagents by agent, role, skill, project, or folder prefix" };
            prefix.TextChanged += (sender, args) =>
            {
                agentPage = 0;
                UpdateAgents();
            };
            groupingLabel = NewLabel("Group by", small);
            groupingPicker = CreatePicker("Group subagents by");
            groupingPicker.Items.AddRange(new[] { "Role / skill", "Agent name", "Project", "Workspace folder" });
            groupingPicker.SelectedIndex = (int)AgentGrouping.RoleAndSkill;
            groupingPicker.SelectedIndexChanged += (sender, args) => UpdateAgents(true);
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
            chatOrigin = NewLabel("", small);
            chatOrigin.AutoEllipsis = true;
            openChat = CreateButton("Open chat", "Open the spawning chat in Codex");
            openChat.Click += (sender, args) => OpenSelectedChat();
            agentPager = new Pager(scale, "subagents", delta =>
            {
                agentPage += delta;
                ShowAgentPage(null, null);
            });
            toolPager = new Pager(scale, "MCP apps and servers", delta =>
            {
                toolPage += delta;
                toolPager.Update(toolPage, toolPageSize, toolCalls.Length);
                tools.Invalidate();
            });
            content.Controls.AddRange(new Control[] { charts, agentTitle, groupingLabel, groupingPicker, prefixLabel, prefix, agents, emptyAgents,
                agentPager, runLabel, runPicker, ratingLabel, ratingPicker, runDetails, chatOrigin, openChat, tools, toolPager });
            Controls.Add(content);
            ClientSize = new Size(Px(DashboardWidth), Px(DashboardHeight));
            UpdateSeries();
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        public bool PickerOpen
        {
            get { return runPicker.DroppedDown || ratingPicker.DroppedDown || groupingPicker.DroppedDown; }
        }

        public void SetHistory(UsageHistory data)
        {
            if (PickerOpen) return;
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
            if (PickerOpen) return;
            int roomAbove = Math.Max(0, bar.Top - screen.Top);
            int roomBelow = Math.Max(0, screen.Bottom - bar.Bottom);
            bool dockAbove = roomAbove > roomBelow;
            if (above != dockAbove)
            {
                above = dockAbove;
                Invalidate();
            }
            int width = Math.Min(Math.Max(Px(DashboardWidth), bar.Width), screen.Width);
            int height = Math.Min(Px(DashboardHeight), above ? roomAbove : roomBelow);
            int x = bar.Left + bar.Width / 2 > screen.Left + screen.Width / 2 ? bar.Right - width : bar.Left;
            x = Math.Max(screen.Left, Math.Min(screen.Right - width, x));
            var bounds = new Rectangle(x, above ? bar.Top - height : bar.Bottom, width, height);
            if (Bounds != bounds) Bounds = bounds;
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

        private static Button CreateButton(string label, string name)
        {
            var button = new Button { Text = label, AccessibleName = name, FlatStyle = FlatStyle.Flat,
                BackColor = Raised, ForeColor = Gold, UseVisualStyleBackColor = false, Cursor = Cursors.Hand };
            button.FlatAppearance.BorderColor = Rule;
            button.FlatAppearance.MouseOverBackColor = Selected;
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(79, 63, 13);
            return button;
        }

        private static ComboBox CreatePicker(string name)
        {
            var picker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                DrawMode = DrawMode.OwnerDrawFixed, BackColor = Raised, ForeColor = TextInk, AccessibleName = name, Cursor = Cursors.Hand };
            picker.DrawItem += (sender, args) =>
            {
                bool selected = (args.State & DrawItemState.Selected) != 0;
                using (var fill = new SolidBrush(selected ? Selected : Raised))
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
                ScrollBars = ScrollBars.None, StandardTab = true, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal
            };
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = Px(29);
            grid.RowTemplate.Height = Px(26);
            grid.DefaultCellStyle.BackColor = Surface;
            grid.DefaultCellStyle.ForeColor = TextInk;
            grid.DefaultCellStyle.SelectionBackColor = Selected;
            grid.DefaultCellStyle.SelectionForeColor = TextInk;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Raised;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Raised;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Gold;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Raised;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Gold;
            grid.ColumnHeadersDefaultCellStyle.Font = small;

            string[] headers = { "Name", "Starts", "Done", "Tokens", "Effort", "Helpful" };
            int[] weights = { 33, 8, 8, 13, 23, 15 };
            for (int i = 0; i < headers.Length; i++)
            {
                var column = new DataGridViewTextBoxColumn { HeaderText = headers[i], FillWeight = weights[i],
                    MinimumWidth = Px(24), SortMode = DataGridViewColumnSortMode.NotSortable };
                if (i >= 1 && i <= 3)
                {
                    column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                    column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
                }
                grid.Columns.Add(column);
            }
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.DefaultCellStyle.Padding = new Padding(Px(6), 0, Px(6), 0);
            grid.ColumnHeadersDefaultCellStyle.Padding = grid.DefaultCellStyle.Padding;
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
            if (toolPager == null) return;
            int previousPageSize = agentPageSize;
            LayoutDashboard();
            if (series != null && previousPageSize != agentPageSize)
                ShowAgentPage(SelectedGroupKey(), SelectedRunId());
        }

        private void LayoutDashboard()
        {
            int side = Px(22);
            int right = ClientSize.Width - side;
            for (int i = ranges.Length - 1; i >= 0; i--)
            {
                int buttonWidth = Px(56);
                ranges[i].SetBounds(right - buttonWidth, Px(12), buttonWidth, Px(29));
                right -= buttonWidth + Px(5);
            }

            content.SetBounds(0, Px(55), ClientSize.Width, Math.Max(0, ClientSize.Height - Px(55)));
            if (series == null) return;

            int width = Math.Max(0, ClientSize.Width - side * 2);
            int height = Math.Max(0, content.Height - Px(9));
            bool sideBySide = width >= Px(810);
            int chartHeight = height >= Px(570) ? Px(252) : height >= Px(460) ? Px(196) : Px(156);
            if (!sideBySide) chartHeight = Math.Min(chartHeight, Math.Max(Px(117), height - Px(222)));
            charts.SetBounds(side, 0, width, chartHeight);

            int lowerY = chartHeight + Px(8);
            int lowerHeight = Math.Max(0, height - lowerY);
            int toolWidth = sideBySide ? Math.Max(Px(256), width * 29 / 100) : width;
            int agentWidth = sideBySide ? width - toolWidth - Px(22) : width;
            int toolRoom = Math.Max(Px(59), lowerHeight - Px(157));
            int toolHeight = sideBySide ? lowerHeight :
                Math.Min(toolRoom, Math.Min(Px(151), Math.Max(Px(59), Px(35 + toolCalls.Length * 24))));
            int agentHeight = sideBySide ? lowerHeight : Math.Max(0, lowerHeight - toolHeight - Px(7));
            int toolX = sideBySide ? side + width - toolWidth : side;
            int toolY = sideBySide ? lowerY : lowerY + agentHeight + Px(7);
            tools.SetBounds(toolX, toolY, toolWidth, toolHeight);
            toolPageSize = Math.Max(1, (toolHeight - Px(34)) / Px(24));
            toolPage = Math.Min(toolPage, LastPage(toolPageSize, toolCalls.Length));
            toolPager.SetBounds(toolX + Math.Max(0, toolWidth - Px(126)), toolY, Px(126), Px(28));
            toolPager.Update(toolPage, toolPageSize, toolCalls.Length);
            tools.Invalidate();

            int gridY = lowerY + Px(36);
            int roomForRows = agentHeight - Px(36) - Px(58) - agents.ColumnHeadersHeight - 2;
            agentPageSize = Math.Max(1, roomForRows / agents.RowTemplate.Height);
            agentPage = Math.Min(agentPage, LastPage(agentPageSize, agentGroups.Length));
            bool paged = agentGroups.Length > agentPageSize;
            int filterWidth = Math.Min(Px(136), agentWidth / 5);
            int filterX = side + agentWidth - filterWidth;
            int groupX = filterX - Px(174);
            int pagerX = groupX - Px(61) - (paged ? Px(136) : 0);
            prefix.SetBounds(filterX, lowerY + Px(4), filterWidth, Px(26));
            prefixLabel.SetBounds(filterX - Px(43), lowerY, Px(40), Px(32));
            groupingPicker.SetBounds(groupX, lowerY + Px(4), Px(122), Px(26));
            groupingLabel.SetBounds(groupX - Px(57), lowerY, Px(56), Px(32));
            agentTitle.SetBounds(side, lowerY, Math.Max(0, pagerX - side), Px(32));
            agentPager.SetBounds(pagerX, lowerY + Px(1), Px(126), Px(28));
            agentPager.Update(agentPage, agentPageSize, agentGroups.Length);

            int listHeight = agentGroups.Length == 0 ? 0 :
                agents.ColumnHeadersHeight + Math.Min(agentPageSize, agentGroups.Length) * agents.RowTemplate.Height + 2;
            agents.SetBounds(side, gridY, agentWidth, listHeight);
            emptyAgents.SetBounds(side, gridY, agentWidth, Px(27));
            int detailsY = gridY + listHeight + Px(8);
            int pickerWidth = Math.Min(Px(312), Math.Max(0, agentWidth - Px(351)));
            runLabel.SetBounds(side, detailsY, Px(29), Px(25));
            runPicker.SetBounds(side + Px(34), detailsY, pickerWidth, Px(25));
            ratingLabel.SetBounds(side + Px(47) + pickerWidth, detailsY, Px(70), Px(25));
            ratingPicker.SetBounds(side + Px(119) + pickerWidth, detailsY, Px(112), Px(25));
            openChat.SetBounds(side + agentWidth - Px(108), detailsY, Px(108), Px(25));
            int detailWidth = agentWidth / 2;
            chatOrigin.SetBounds(side, detailsY + Px(27), Math.Max(0, agentWidth - detailWidth - Px(12)), Px(20));
            runDetails.SetBounds(side + agentWidth - detailWidth, detailsY + Px(27), detailWidth, Px(20));
        }

        private static int LastPage(int pageSize, int count)
        {
            return Math.Max(0, count - 1) / pageSize;
        }

        private sealed class Pager : Panel
        {
            private readonly Button previous;
            private readonly Button next;
            private readonly Label count;

            public Pager(double scale, string name, Action<int> flip)
            {
                int buttonWidth = (int)Math.Round(27 * scale);
                previous = CreateButton("‹", "Previous page of " + name);
                next = CreateButton("›", "Next page of " + name);
                count = new Label { ForeColor = Muted, TextAlign = ContentAlignment.MiddleCenter };
                previous.Click += (sender, args) => flip(-1);
                next.Click += (sender, args) => flip(1);
                Controls.AddRange(new Control[] { previous, count, next });
                Resize += (sender, args) =>
                {
                    previous.SetBounds(0, 0, buttonWidth, Height);
                    next.SetBounds(Width - buttonWidth, 0, buttonWidth, Height);
                    count.SetBounds(buttonWidth, 0, Math.Max(0, Width - buttonWidth * 2), Height);
                };
            }

            public void Update(int page, int pageSize, int total)
            {
                Visible = total > pageSize;
                previous.Enabled = page > 0;
                next.Enabled = page < LastPage(pageSize, total);
                count.Text = String.Format(CultureInfo.CurrentCulture, "{0}–{1} / {2}",
                    page * pageSize + 1, Math.Min((page + 1) * pageSize, total), total);
                AccessibleDescription = count.Text;
            }
        }

        private void UpdateSeries()
        {
            series = history == null ? null : history.Series(range);
            toolCalls = series == null ? new KeyValuePair<string, long>[0] :
                series.Total.Tools.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).ToArray();
            for (int i = 0; i < ranges.Length; i++)
            {
                var button = ranges[i];
                bool selected = i + 1 == (int)range;
                button.BackColor = selected ? Gold : Raised;
                button.ForeColor = selected ? Surface : TextInk;
                button.FlatAppearance.MouseOverBackColor = selected ? Color.FromArgb(255, 229, 108) : Selected;
                button.FlatAppearance.MouseDownBackColor = selected ? Color.FromArgb(233, 190, 25) : Selected;
                button.FlatAppearance.BorderColor = selected ? Gold : Rule;
                button.AccessibleDescription = selected ? "Selected" : null;
            }
            content.Visible = series != null;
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

        private enum AgentGrouping { RoleAndSkill, AgentName, Project, WorkspaceFolder }

        private sealed class AgentGroup
        {
            public string Key;
            public string Title;
            public SubagentUsage[] Runs;
        }

        private string SelectedGroupKey()
        {
            var row = agents.CurrentRow;
            return row == null ? null : row.Cells[0].Tag as string;
        }

        private static KeyValuePair<string, string> GroupIdentity(SubagentRun run, AgentGrouping grouping)
        {
            switch (grouping)
            {
                case AgentGrouping.AgentName:
                    string name = run.StableName ?? run.Name;
                    return new KeyValuePair<string, string>("name:" + name, name);
                case AgentGrouping.Project:
                    return new KeyValuePair<string, string>(run.ProjectKey ?? "", run.ProjectName ?? "Project unrecorded");
                case AgentGrouping.WorkspaceFolder:
                    return new KeyValuePair<string, string>(run.WorkspaceKey ?? "", run.WorkspaceFolder ?? "Folder unrecorded");
                default:
                    string role = run.Role;
                    if (role == null) return new KeyValuePair<string, string>("", "Role unrecorded");
                    string label = role.Replace('_', ' ') + (run.Skill == null ? "" : "  ·  " + run.Skill.Replace('_', ' '));
                    return new KeyValuePair<string, string>(role + "|" + run.Skill, label);
            }
        }

        private void UpdateAgents(bool groupingChanged = false)
        {
            if (series == null) return;
            string query = prefix.Text.Trim().Replace('_', '-');
            string selectedKey = SelectedGroupKey();
            string selectedRun = SelectedRunId();
            var grouping = (AgentGrouping)groupingPicker.SelectedIndex;
            agents.Columns[0].HeaderText = groupingPicker.Text;
            agentGroups = series.Subagents.Where(entry => query.Length == 0 ||
                    StartsWithPrefix(entry.Run.Name, query) || StartsWithPrefix(entry.Run.Role, query) ||
                    StartsWithPrefix(entry.Run.Skill, query) || StartsWithPrefix(entry.Run.Nickname, query) ||
                    StartsWithPrefix(entry.Run.ProjectTag, query) || StartsWithPrefix(entry.Run.ProjectName, query) ||
                    StartsWithPrefix(entry.Run.WorkspaceFolder, query) ||
                    StartsWithPrefix(CodexWorkspace.FolderName(entry.Run.WorkspaceKey), query))
                .Select(entry => new { Usage = entry, Identity = GroupIdentity(entry.Run, grouping) })
                .GroupBy(entry => entry.Identity.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => new AgentGroup { Key = group.Key, Title = group.First().Identity.Value,
                    Runs = group.Select(entry => entry.Usage).OrderByDescending(entry => entry.Run.Started).ToArray() })
                .OrderByDescending(group => group.Runs.Length).ThenByDescending(group => group.Runs.Sum(entry => entry.Tokens))
                .ThenBy(group => group.Title, StringComparer.OrdinalIgnoreCase).ToArray();
            UpdateAgentTitle();
            if (groupingChanged) agentPage = 0;
            LayoutDashboard();
            if (groupingChanged && selectedRun != null)
            {
                int index = Array.FindIndex(agentGroups, group => group.Runs.Any(entry => entry.Run.Id == selectedRun));
                if (index >= 0)
                {
                    agentPage = index / agentPageSize;
                    selectedKey = agentGroups[index].Key;
                }
            }
            ShowAgentPage(selectedKey, selectedRun);
        }

        private void ShowAgentPage(string selectedKey, string selectedRun)
        {
            updatingAgents = true;
            agents.SuspendLayout();
            try
            {
                agents.Rows.Clear();
                foreach (var group in agentGroups.Skip(agentPage * agentPageSize).Take(agentPageSize))
                {
                    var runs = group.Runs;
                    long tokens = runs.Sum(entry => entry.Tokens);
                    int index = agents.Rows.Add(group.Title, runs.Length, runs.Count(entry => entry.Run.Completed),
                        Overlay.Compact(tokens), EffortSummary(runs), HelpfulSummary(runs));
                    var row = agents.Rows[index];
                    row.Tag = runs;
                    row.Cells[0].Tag = group.Key;
                    row.Cells[0].ToolTipText = group.Title;
                    row.Cells[3].ToolTipText = tokens.ToString("N0", CultureInfo.CurrentCulture);
                    row.Cells[4].ToolTipText = (string)row.Cells[4].Value;
                    if (String.Equals(group.Key, selectedKey, StringComparison.OrdinalIgnoreCase)) agents.CurrentCell = row.Cells[0];
                }
                bool hasAgents = agentGroups.Length > 0;
                if (hasAgents && agents.CurrentRow == null) agents.CurrentCell = agents.Rows[0].Cells[0];
                agents.Visible = hasAgents;
                emptyAgents.Visible = !hasAgents;
                emptyAgents.Text = prefix.Text.Trim().Length == 0 ? "No subagents started in this range." :
                    "No subagents match this prefix.";
                agentPager.Update(agentPage, agentPageSize, agentGroups.Length);
            }
            finally
            {
                agents.ResumeLayout();
                updatingAgents = false;
            }
            UpdateRuns(selectedRun);
        }

        private void UpdateAgentTitle()
        {
            var visible = agentGroups.SelectMany(group => group.Runs).ToArray();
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
            runLabel.Visible = runPicker.Visible = ratingLabel.Visible = ratingPicker.Visible =
                runDetails.Visible = chatOrigin.Visible = available;
            openChat.Visible = available && option.Usage.Run.SpawningChatId != null;
            if (!available) return;

            var run = option.Usage.Run;
            chatOrigin.ForeColor = run.SpawningChatId == null ? Muted : TextInk;
            chatOrigin.Text = run.SpawningChatId == null ? "Spawning chat unavailable" :
                "From " + (run.SpawningChatTitle ?? "chat " + run.SpawningChatId);
            openChat.AccessibleDescription = run.SpawningChatTitle;
            bool? rating = ratings.Get(run.Id);
            ratingPicker.SelectedIndex = rating.HasValue ? rating.Value ? 1 : 2 : 0;
            string[] details = { run.Outcome ?? "No completion recorded", run.Model,
                run.Effort == null ? null : run.Effort + " effort", option.Usage.Tokens.ToString("N0", CultureInfo.CurrentCulture) + " tokens",
                run.Role == run.Name ? null : run.Role, run.Nickname == run.Name ? null : run.Nickname };
            runDetails.Text = String.Join("  ·  ", details.Where(detail => detail != null));
        }

        private void OpenSelectedChat()
        {
            var option = runPicker.SelectedItem as RunOption;
            if (option == null || option.Usage.Run.SpawningChatId == null) return;

            if (TryOpenChat(option.Usage.Run.SpawningChatId)) Dismiss();
            else chatOrigin.Text = "Could not open the spawning chat in Codex.";
        }

        private static bool TryOpenChat(string chatId)
        {
            try
            {
                var start = new ProcessStartInfo("codex://threads/" + chatId) { UseShellExecute = true };
                using (Process.Start(start)) { }
                return true;
            }
            catch (Win32Exception) { return false; }
            catch (InvalidOperationException) { return false; }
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
                var run = Usage.Run;
                return run.Started.LocalDateTime.ToString("MMM d, HH:mm:ss", CultureInfo.CurrentCulture) +
                    "  ·  " + run.Name + (run.SpawningChatTitle == null ? "" : "  ·  " + run.SpawningChatTitle);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            Draw(g, Text, medium, Gold, Px(22), Px(9), ClientSize.Width - Px(220), Px(33));
            Line(g, Px(22), ClientSize.Width - Px(22), Px(53));
            using (var edge = new Pen(Gold))
            {
                int y = above ? ClientSize.Height - 1 : 0;
                g.DrawLine(edge, 0, y, ClientSize.Width - 1, y);
            }
            if (series == null)
                Draw(g, LoadMessage(), small, Muted, Px(18), Px(64), ClientSize.Width - Px(36), Px(28));
        }

        private void DrawOverview(Graphics g)
        {
            if (series == null) return;
            int width = charts.ClientSize.Width;
            int height = charts.ClientSize.Height;
            bool compact = height < Px(210);
            int headingY = Px(compact ? 53 : 83);
            var totals = series.Total;
            int area = width / 4;
            Metric(g, 0, area, totals.Tokens, "Tokens", Gold, compact);
            Metric(g, area, area, totals.Turns, "Completed turns", TextInk, compact);
            Metric(g, area * 2, area, series.Subagents.Length, "Subagent starts", Blue, compact);
            Metric(g, area * 3, area, totals.Tools.Values.Sum(), "MCP calls", TextInk, compact);
            Line(g, 0, width, headingY - Px(4));

            Draw(g, "Tokens by model", medium, TextInk, 0, headingY, width / 2, Px(22));
            if (totals.Tokens == 0)
            {
                Draw(g, "No tokens recorded in this range.", small, Muted, 0, headingY + Px(25), width, Px(23));
                Line(g, 0, width, height - 1);
                return;
            }

            string price = totals.PricedTokens == 0 ? "API estimate unavailable" :
                totals.ApiCost.ToString("C2", CultureInfo.GetCultureInfo("en-US")) + " estimated API cost";
            if (totals.PricedTokens > 0 && totals.PricedTokens < totals.Tokens)
                price += "  ·  " + Overlay.Compact(totals.PricedTokens) + " tokens priced";
            Draw(g, price, small, Muted, width / 2, headingY, width - width / 2, Px(22), true);

            var ranked = totals.Models.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).ToArray();
            const string autoReview = "codex-auto-review";
            var review = ranked.Where(pair => pair.Key == autoReview).ToArray();
            int columns = Math.Min(ModelColors.Length, Math.Max(2, width / Px(164)));
            int legendRows = height < Px(151) ? 1 : 2;
            int modelLimit = Math.Min(ModelColors.Length - 1, columns * legendRows - 1);
            var models = ranked.Where(pair => pair.Key != autoReview).Take(modelLimit - review.Length).Concat(review).ToArray();
            bool lumped = ranked.Length > models.Length;
            int entries = models.Length + (lumped ? 1 : 0);
            int actualRows = (entries + columns - 1) / columns;
            int plotLeft = Px(47);
            int top = headingY + Px(26);
            int bottom = height - Px(24 + actualRows * 17);
            int plotWidth = width - plotLeft;
            if (plotWidth <= 0 || bottom <= top) return;
            long max = series.Bins.Max(bin => bin.Tokens);
            for (int i = 0; i < 3; i++)
            {
                if (i == 1 && bottom - top < Px(34)) continue;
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
                    for (int m = 0; m < entries; m++)
                    {
                        long count;
                        if (m == models.Length) count = bin.Tokens - cumulative;
                        else bin.Models.TryGetValue(models[m].Key, out count);
                        cumulative += count;
                        int y = bottom - (int)Math.Round((double)cumulative / max * (bottom - top));
                        if (y < edge) g.FillRectangle(colors[m == models.Length ? colors.Length - 1 : m], x, y, barWidth, edge - y);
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

                int columnWidth = width / columns;
                for (int i = 0; i < entries; i++)
                {
                    bool other = i == models.Length;
                    string name = other ? "Other models" : models[i].Key == autoReview ? "Codex Auto Review" : models[i].Key;
                    long value = other ? totals.Tokens - models.Sum(pair => pair.Value) : models[i].Value;
                    int x = i % columns * columnWidth;
                    int y = bottom + Px(22 + i / columns * 17);
                    g.FillRectangle(colors[other ? colors.Length - 1 : i], x, y + Px(5), Px(7), Px(7));
                    Draw(g, name, small, TextInk, x + Px(11), y, columnWidth - Px(61), Px(17));
                    Draw(g, Overlay.Compact(value), small, Muted, x + columnWidth - Px(47), y, Px(39), Px(17), true);
                }
            }
            finally
            {
                foreach (var brush in colors) brush.Dispose();
            }
            Line(g, 0, width, height - 1);
        }

        private void Metric(Graphics g, int x, int width, long number, string label, Color color, bool compact)
        {
            Draw(g, Overlay.Compact(number), large, color, x, Px(compact ? 1 : 7), width - Px(7), Px(compact ? 32 : 39));
            Draw(g, label, small, Muted, x, Px(compact ? 33 : 48), width - Px(7), Px(compact ? 15 : 20));
        }

        private void DrawTools(Graphics g)
        {
            if (series == null) return;
            int width = tools.ClientSize.Width;
            Draw(g, "MCP calls", medium, TextInk, 0, 0, width - (toolCalls.Length > toolPageSize ? Px(130) : 0), Px(33));
            if (toolCalls.Length == 0)
            {
                Draw(g, "No MCP calls recorded in this range.", small, Muted, 0, Px(34), width, Px(21));
                return;
            }

            var calls = toolCalls.Skip(toolPage * toolPageSize).Take(toolPageSize).ToArray();
            int barX = width * 49 / 100;
            int barWidth = Math.Max(0, width - barX - Px(48));
            using (var track = new SolidBrush(Rule))
            using (var fill = new SolidBrush(Gold))
            {
                for (int i = 0; i < calls.Length; i++)
                {
                    int y = Px(34 + i * 24);
                    Draw(g, calls[i].Key, small, TextInk, 0, y, barX - Px(8), Px(22));
                    g.FillRectangle(track, barX, y + Px(9), barWidth, Px(4));
                    g.FillRectangle(fill, barX, y + Px(9),
                        Math.Max(1, (int)Math.Round((double)calls[i].Value / toolCalls[0].Value * barWidth)), Px(4));
                    Draw(g, Overlay.Compact(calls[i].Value), small, Muted, width - Px(42), y, Px(42), Px(22), true);
                    Line(g, 0, width, y + Px(22));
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
            if (keys != Keys.Escape || PickerOpen)
                return base.ProcessCmdKey(ref message, keys);
            Dismiss();
            return true;
        }

        public void Dismiss()
        {
            if (runPicker.DroppedDown) runPicker.DroppedDown = false;
            if (ratingPicker.DroppedDown) ratingPicker.DroppedDown = false;
            if (groupingPicker.DroppedDown) groupingPicker.DroppedDown = false;
            Hide();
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
