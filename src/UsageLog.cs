using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace CompactAiUsageBar
{
    internal sealed class Quota
    {
        public DateTimeOffset Reset;
        public double Used;
    }

    internal sealed class Activity
    {
        public DateTimeOffset At;
        public long Ordinal;
        public long Tokens;
        public string Model;
        public string ChartModel;
        public string SubagentId;
        public string Tool;
        public bool TurnFinished;
        public bool ManualModel;
        public decimal? ApiCost;
        public long CompletedTokens;
        public Quota Weekly;
        public Quota FiveHour;
    }

    internal sealed class Snapshot
    {
        public Quota Quota;
        public DateTimeOffset QuotaObservedAt;
        public long Tokens;
        public readonly List<PromptEstimate> TodayModels = new List<PromptEstimate>();
    }

    internal sealed class PromptEstimate
    {
        public string Model;
        public long Count;
        public bool Pending;
    }

    // One point of use is the smallest change commonly reported in these logs.
    internal sealed class Calibration
    {
        public double Points;
        public double Tokens;

        public double PromptTokens;
        public int Prompts;
        public DateTimeOffset LastPrompt;

        public long? Estimate(double remaining)
        {
            if (Prompts == 0) return null;
            if (remaining <= 0) return 0;
            if (Points < 1 || Tokens <= 0) return null;
            return (long)Math.Min(999999999, Math.Floor(remaining * Tokens * Prompts / (Points * PromptTokens)));
        }
    }

    internal sealed class UsageLog
    {
        private static readonly Regex PromptModel = new Regex(@"^gpt-([0-9]+(?:\.[0-9]+)*)-(sol|astra|terra)(?:-|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly string directory;
        private readonly string archive;
        private readonly CodexChatIndex chatIndex;
        private readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>(StringComparer.OrdinalIgnoreCase);
        private readonly DateTimeOffset observingSince = DateTimeOffset.UtcNow;
        private readonly List<TurnNotice> notices = new List<TurnNotice>();
        private readonly Dictionary<string, DateTimeOffset> announced = new Dictionary<string, DateTimeOffset>();
        private List<Activity> activity = new List<Activity>();
        private UsageHistory history;
        private bool includeHistory;

        public UsageLog(string directory)
        {
            this.directory = directory;
            if (String.Equals(Path.GetFileName(directory), "sessions", StringComparison.OrdinalIgnoreCase))
            {
                string home = Path.GetDirectoryName(directory);
                archive = Path.Combine(home, "archived_sessions");
                chatIndex = new CodexChatIndex(Path.Combine(home, "session_index.jsonl"));
            }
        }

        public void Refresh(DateTimeOffset now, bool loadHistory = false)
        {
            notices.Clear();
            var noticeCutoff = now.AddSeconds(-30);
            foreach (string key in announced.Where(pair => pair.Value < noticeCutoff).Select(pair => pair.Key).ToArray())
                announced.Remove(key);
            if (noticeCutoff < observingSince) noticeCutoff = observingSince;
            includeHistory |= loadHistory;
            var cutoff = includeHistory ? now.AddYears(-1) : now.AddDays(-28);
            var activeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            foreach (string source in new[] { directory, includeHistory ? archive : null })
            {
                if (!Directory.Exists(source)) continue;
                foreach (string path in Directory.EnumerateFiles(source, "rollout-*.jsonl", SearchOption.AllDirectories))
                {
                    var file = new FileInfo(path);
                    if (file.LastWriteTimeUtc < cutoff.UtcDateTime) continue;
                    activeFiles.Add(path);
                    Session session;
                    if (!sessions.TryGetValue(path, out session))
                    {
                        session = new Session { Archived = source == archive };
                        sessions.Add(path, session);
                    }
                    try { changed |= session.Read(file, notices, noticeCutoff); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            foreach (string path in sessions.Keys.Where(path => !activeFiles.Contains(path)).ToArray())
            {
                sessions.Remove(path);
                changed = true;
            }

            if (changed)
            {
                // Forked sessions can contain copies of the original session's history.
                activity = sessions.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(pair => pair.Value.Rows)
                    .GroupBy(row => new { row.At, row.Ordinal, row.Tokens, row.CompletedTokens,
                        row.Model, row.ChartModel, row.SubagentId, row.Tool, row.TurnFinished, row.ManualModel, row.ApiCost,
                        WeeklyReset = row.Weekly == null ? 0 : row.Weekly.Reset.UtcTicks,
                        FiveHourReset = row.FiveHour == null ? 0 : row.FiveHour.Reset.UtcTicks,
                        WeeklyUsed = row.Weekly == null ? -1 : row.Weekly.Used,
                        FiveHourUsed = row.FiveHour == null ? -1 : row.FiveHour.Used })
                    .Select(group => group.First())
                    .OrderBy(row => row.At).ThenBy(row => row.Ordinal).ToList();
                history = null;
            }
            if (includeHistory && chatIndex != null && chatIndex.Refresh()) history = null;
        }

        public int[] Running(DateTimeOffset now)
        {
            var counts = new int[2];
            var cutoff = now.AddMinutes(-30);
            foreach (var session in CurrentSessions())
            {
                if (session.Active && !session.Guardian &&
                    (session.LastEventAt >= cutoff || session.Modified >= cutoff.UtcDateTime))
                    counts[session.Subagent ? 1 : 0]++;
            }
            return counts;
        }

        private IEnumerable<Session> CurrentSessions()
        {
            return sessions.Values.Where(session => !session.Archived)
                .GroupBy(session => session.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(item => item.LastEventAt).ThenByDescending(item => item.Modified).First());
        }

        public long OutputTokensPerSecond(DateTimeOffset now)
        {
            return CurrentSessions().Where(session => session.Active && !session.Guardian)
                .Sum(session => session.RecentOutput(now.AddSeconds(-10), now)) / 10;
        }

        public TurnSignal TakeSignal()
        {
            var signal = TurnSignal.None;
            foreach (var notice in notices)
            {
                if (announced.ContainsKey(notice.Key)) continue;
                announced.Add(notice.Key, notice.At);
                if (notice.Signal > signal) signal = notice.Signal;
            }
            notices.Clear();
            return signal;
        }

        private sealed class TurnNotice
        {
            public string Key;
            public DateTimeOffset At;
            public TurnSignal Signal;
        }

        public UsageHistory History(DateTimeOffset now)
        {
            if (history == null || history.Today != now.LocalDateTime.Date)
            {
                var threads = sessions.Values.GroupBy(session => session.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.OrderByDescending(session => session.LastEventAt)
                        .ThenByDescending(session => session.Modified).First()).ToArray();
                var agents = threads.Where(session => session.Agent != null).Select(session => session.Agent);
                var workspaces = threads.Where(session => session.Workspace != null)
                    .ToDictionary(session => session.Id, session => session.Workspace, StringComparer.OrdinalIgnoreCase);
                history = new UsageHistory(now, activity, agents, chatIndex, workspaces);
            }
            return history;
        }

        public Snapshot Summarize(DateTimeOffset now, bool weekly)
        {
            int minutes = weekly ? 10080 : 300;
            var cutoff = now.AddDays(-28);
            var calibration = new Dictionary<string, Calibration>(StringComparer.Ordinal);
            var todayModels = new HashSet<string>(StringComparer.Ordinal);
            Quota latest = null;
            DateTimeOffset latestAt = default(DateTimeOffset);
            string intervalModel = null;
            double intervalTokens = 0;

            foreach (Activity row in activity)
            {
                if (row.At < cutoff || row.At > now) continue;
                if (row.ManualModel && row.Model != null && row.At.LocalDateTime.Date == now.LocalDateTime.Date)
                    todayModels.Add(row.Model);
                if (row.CompletedTokens > 0 && row.Model != null)
                {
                    var model = GetCalibration(calibration, row.Model);
                    model.PromptTokens += row.CompletedTokens;
                    model.Prompts++;
                    model.LastPrompt = row.At;
                }
                if (row.Tokens > 0)
                {
                    if (intervalTokens == 0) intervalModel = row.Model;
                    else if (intervalModel != row.Model) intervalModel = null;
                    intervalTokens += row.Tokens;
                }

                Quota next = weekly ? row.Weekly : row.FiveHour;
                if (next == null) continue;
                if (latest != null && latest.Reset == next.Reset && next.Used >= latest.Used && intervalModel != null)
                {
                    var model = GetCalibration(calibration, intervalModel);
                    model.Points += next.Used - latest.Used;
                    model.Tokens += intervalTokens;
                }
                latest = next;
                latestAt = row.At;
                intervalModel = null;
                intervalTokens = 0;
            }

            var snapshot = new Snapshot { Quota = latest, QuotaObservedAt = latestAt };
            if (latest == null || latest.Reset <= now) return snapshot;

            DateTimeOffset start = latest.Reset.AddMinutes(-minutes);
            snapshot.Tokens = activity.Where(row => row.At >= start && row.At <= now).Sum(row => row.Tokens);
            double remaining = 100 - latest.Used;
            foreach (var model in calibration.OrderByDescending(pair => pair.Value.LastPrompt))
            {
                var estimate = model.Value.Estimate(remaining);
                if (!estimate.HasValue) continue;
                if (todayModels.Contains(model.Key))
                    snapshot.TodayModels.Add(new PromptEstimate { Model = model.Key, Count = estimate.Value });
            }
            foreach (string model in todayModels.OrderBy(name => name, StringComparer.Ordinal))
                if (!snapshot.TodayModels.Exists(estimate => estimate.Model == model))
                    snapshot.TodayModels.Add(new PromptEstimate { Model = model, Pending = true });
            return snapshot;
        }

        private static Calibration GetCalibration(Dictionary<string, Calibration> calibration, string model)
        {
            Calibration result;
            if (!calibration.TryGetValue(model, out result))
            {
                result = new Calibration();
                calibration.Add(model, result);
            }
            return result;
        }

        private sealed class Session
        {
            private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
            private static readonly Encoding Utf8 = new UTF8Encoding(false);
            public readonly List<Activity> Rows = new List<Activity>();
            private readonly MemoryStream line = new MemoryStream();
            private bool oversized;
            private long offset;
            private long total;
            private long totalOutput;
            private readonly Queue<KeyValuePair<DateTimeOffset, long>> output = new Queue<KeyValuePair<DateTimeOffset, long>>();
            private List<TurnNotice> notices;
            private DateTimeOffset noticeCutoff;
            private long turnTokens;
            private string turn;
            private string model;
            private string chartModel;
            private DateTime modified;
            private string turnActive;
            public string Id;
            public bool Subagent;
            public bool Guardian;
            public bool Archived;
            private bool manual = true;
            private bool hasMetadata;
            private long inheritedThrough;
            public SubagentRun Agent;
            public CodexWorkspace Workspace;
            public DateTimeOffset LastEventAt;
            public bool Active { get { return turnActive != null; } }
            public DateTime Modified { get { return modified; } }

            public long RecentOutput(DateTimeOffset cutoff, DateTimeOffset now)
            {
                return output.Where(sample => sample.Key > cutoff && sample.Key <= now).Sum(sample => sample.Value);
            }

            public bool Read(FileInfo file, List<TurnNotice> pending, DateTimeOffset cutoff)
            {
                if (file.Length == offset && file.LastWriteTimeUtc == modified) return false;
                Id = Id ?? file.FullName;
                notices = pending;
                noticeCutoff = cutoff;
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length < offset || (stream.Length == offset && file.LastWriteTimeUtc != modified))
                    {
                        Rows.Clear();
                        offset = total = totalOutput = turnTokens = 0;
                        output.Clear();
                        turn = null;
                        model = null;
                        chartModel = turnActive = null;
                        Id = file.FullName;
                        hasMetadata = false;
                        inheritedThrough = 0;
                        Agent = null;
                        Workspace = null;
                        LastEventAt = default(DateTimeOffset);
                        Subagent = Guardian = false;
                        manual = true;
                        line.SetLength(0);
                        oversized = false;
                    }
                    stream.Position = offset;
                    var buffer = new byte[65536];
                    long remaining = stream.Length - offset;
                    while (remaining > 0)
                    {
                        int count = stream.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
                        if (count == 0) break;
                        ReadLines(buffer, count);
                        offset += count;
                        remaining -= count;
                    }
                }
                modified = file.LastWriteTimeUtc;
                return true;
            }

            private void ReadLines(byte[] buffer, int count)
            {
                int start = 0;
                while (start < count)
                {
                    int end = Array.IndexOf(buffer, (byte)'\n', start, count - start);
                    int length = (end < 0 ? count : end) - start;
                    if (line.Length + length > 1024 * 1024) oversized = true;
                    if (!oversized) line.Write(buffer, start, length);
                    if (end < 0) break;

                    if (!oversized)
                    {
                        string text = Utf8.GetString(line.GetBuffer(), 0, (int)line.Length);
                        ReadLine(text);
                    }
                    line.SetLength(0);
                    if (line.Capacity > 65536) line.Capacity = 65536;
                    oversized = false;
                    start = end + 1;
                }
            }

            private void ReadLine(string text)
            {
                if (!text.Contains("token_count") && !text.Contains("turn_context") &&
                    !text.Contains("task_complete") && !text.Contains("turn_complete") &&
                    !text.Contains("task_started") && !text.Contains("turn_started") &&
                    !text.Contains("turn_aborted") && !text.Contains("session_meta") && !text.Contains("item_completed") &&
                    !text.Contains("McpToolCall") && !text.Contains("mcpToolCall") && !text.Contains("mcp_tool_call") &&
                    !text.Contains("request_user_input") && !text.Contains("request_permissions") &&
                    !text.Contains("approval_request") && !text.Contains("elicitation_request")) return;

                Dictionary<string, object> root;
                try { root = Json.DeserializeObject(text.TrimStart('\uFEFF')) as Dictionary<string, object>; }
                catch (ArgumentException) { return; }
                catch (InvalidOperationException) { return; }

                var payload = Object(root, "payload");
                string rootType = StringValue(root, "type");
                string eventType = StringValue(payload, "type");
                string turnId = StringValue(payload, "turn_id");
                DateTimeOffset at;
                if (!DateTimeOffset.TryParse(StringValue(root, "timestamp"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out at)) return;
                long ordinal = Integer(root, "ordinal");
                if (rootType == "session_meta")
                {
                    // The first metadata record owns the rollout. Forks can embed the parent's metadata.
                    if (!hasMetadata) ReadMetadata(payload, at);
                    return;
                }
                if (inheritedThrough > 0 && ordinal <= inheritedThrough) return;
                if (at > LastEventAt) LastEventAt = at;
                if (rootType == "turn_context")
                {
                    if (turn != turnId) turnTokens = 0;
                    turn = turnId;
                    chartModel = SafeName(StringValue(payload, "model"));
                    if (Agent != null)
                    {
                        Agent.Model = Agent.Model ?? chartModel;
                        Agent.Effort = Agent.Effort ?? SafeName(StringValue(payload, "effort")) ??
                            SafeName(StringValue(payload, "reasoning_effort"));
                    }
                    var match = PromptModel.Match(chartModel ?? "");
                    model = match.Success ? match.Groups[2].Value.ToUpperInvariant() + "-" + match.Groups[1].Value :
                        chartModel == "codex-auto-review" ? null : chartModel;
                    if (model != null && manual)
                        Rows.Add(new Activity { At = at, Ordinal = Integer(root, "ordinal"), Model = model, ManualModel = true });
                    return;
                }
                if (rootType == "response_item" && eventType == "function_call")
                {
                    string name = StringValue(payload, "name") ?? "";
                    if (name == "request_user_input" || name == "request_permissions" ||
                        name == "request_user_input_async" || name == "mcp__functions__request_user_input_async")
                        Notify(TurnSignal.Input, at, StringValue(payload, "call_id"));
                }
                if (rootType != "event_msg") return;
                if (eventType == "request_user_input" || eventType == "request_permissions" ||
                    eventType == "exec_approval_request" || eventType == "apply_patch_approval_request" ||
                    eventType == "elicitation_request")
                    Notify(TurnSignal.Input, at, StringValue(payload, "call_id"));
                if (eventType == "task_started" || eventType == "turn_started")
                {
                    turn = turnId;
                    turnActive = turnId ?? "";
                    turnTokens = 0;
                    output.Clear();
                    model = chartModel = null;
                    return;
                }

                if (eventType == "task_complete" || eventType == "turn_complete")
                {
                    string message = StringValue(payload, "last_agent_message");
                    object error;
                    bool failed = payload.TryGetValue("error", out error) && error != null ||
                        StringValue(payload, "status") == "failed";
                    bool interrupted = StringValue(payload, "status") == "interrupted";
                    if (Agent != null && !Agent.Completed)
                    {
                        Agent.Completed = !failed && !interrupted;
                        Agent.Outcome = failed ? "Failed" : interrupted ? "Interrupted" : "Completed";
                    }
                    if (!interrupted)
                        Notify(failed ? TurnSignal.Error :
                            (message ?? "").TrimEnd().EndsWith("?", StringComparison.Ordinal) ? TurnSignal.Input :
                            TurnSignal.Ready, at, turnId);
                    Rows.Add(new Activity { At = at, Ordinal = Integer(root, "ordinal"), Model = model,
                        CompletedTokens = turn == turnId || turnId == null ? turnTokens : 0, TurnFinished = !Guardian });
                    if (turnActive == turnId || turnId == null || turnActive == "") turnActive = null;
                    turn = null;
                    model = chartModel = null;
                    turnTokens = 0;
                    return;
                }
                if (eventType == "turn_aborted")
                {
                    if (Agent != null && !Agent.Completed) Agent.Outcome = "Interrupted";
                    if (turnActive == turnId || turnId == null || turnActive == "") turnActive = null;
                    return;
                }
                if (eventType == "item_completed")
                {
                    var item = Object(payload, "item");
                    string kind = StringValue(item, "type");
                    if (kind != "McpToolCall" && kind != "mcpToolCall" && kind != "mcp_tool_call") return;
                    string app = SafeName(StringValue(item, "appName"));
                    string server = SafeName(StringValue(item, "server"));
                    string tool = SafeName(StringValue(item, "tool"));
                    if (tool == null) return;
                    int dot = tool.IndexOf('.');
                    string group = app ?? (dot > 0 ? tool.Substring(0, dot) : server);
                    Rows.Add(new Activity { At = at, Ordinal = Integer(root, "ordinal"), Tool = group ?? "MCP" });
                    return;
                }
                if (eventType != "token_count") return;

                var info = Object(payload, "info");
                var totalUsage = Object(info, "total_token_usage");
                long cumulative = Integer(totalUsage, "total_tokens");
                var lastUsage = Object(info, "last_token_usage");
                long lastOutput = Integer(lastUsage, "output_tokens");
                long outputDelta = lastOutput;
                if (totalUsage != null)
                {
                    long cumulativeOutput = Integer(totalUsage, "output_tokens");
                    outputDelta = cumulativeOutput >= totalOutput ? cumulativeOutput - totalOutput : lastOutput;
                    totalOutput = cumulativeOutput;
                }
                else totalOutput += lastOutput;
                if (Active && outputDelta > 0)
                {
                    while (output.Count > 0 && output.Peek().Key <= at.AddSeconds(-10)) output.Dequeue();
                    output.Enqueue(new KeyValuePair<DateTimeOffset, long>(at, outputDelta));
                }
                long last = Integer(lastUsage, "total_tokens");
                long delta = 0;
                if (totalUsage != null)
                {
                    delta = total > 0 && cumulative >= total ? cumulative - total : last > 0 ? last : cumulative;
                    total = cumulative;
                }
                else
                {
                    delta = last;
                    total += last;
                }
                turnTokens += delta;

                Quota weekly = null;
                Quota fiveHour = null;
                var limits = Object(payload, "rate_limits");
                string bucket = StringValue(limits, "limit_id");
                if (bucket == null || bucket == "codex")
                {
                    foreach (string key in new[] { "primary", "secondary" })
                    {
                        var window = Object(limits, key);
                        Quota quota = ReadQuota(window);
                        if (quota == null) continue;
                        long minutes = Integer(window, "window_minutes");
                        if (minutes == 10080) weekly = quota;
                        if (minutes == 300) fiveHour = quota;
                    }
                }

                if (delta > 0 || weekly != null || fiveHour != null)
                    Rows.Add(new Activity { At = at, Ordinal = Integer(root, "ordinal"), Tokens = delta,
                        Model = model, ChartModel = chartModel, SubagentId = Agent == null ? null : Id, ManualModel = manual,
                        ApiCost = delta > 0 && last == delta ? ApiPrice.Estimate(chartModel, Integer(lastUsage, "input_tokens"),
                            Integer(lastUsage, "cached_input_tokens"), Integer(lastUsage, "cache_write_input_tokens"),
                            Integer(lastUsage, "output_tokens"), delta) : null,
                        Weekly = weekly, FiveHour = fiveHour });
            }

            private void ReadMetadata(Dictionary<string, object> payload, DateTimeOffset at)
            {
                hasMetadata = true;
                LastEventAt = at;
                Id = StringValue(payload, "id") ?? StringValue(payload, "session_id") ?? Id;
                string source = StringValue(payload, "thread_source");
                var spawn = Object(Object(Object(payload, "source"), "subagent"), "thread_spawn");
                Guardian = source == "guardian_review" || StringValue(Object(payload, "source"), "subagent") == "review";
                Subagent = !Guardian && (source == "subagent" || spawn != null);
                manual = !Guardian && !Subagent && (source == null || source == "user");
                object roots;
                payload.TryGetValue("runtime_workspace_roots", out roots);
                Workspace = new CodexWorkspace(StringValue(payload, "cwd"), roots as object[],
                    StringValue(Object(payload, "git"), "repository_url"));
                if (!Subagent) return;

                inheritedThrough = Integer(payload, "subagent_history_start_ordinal");
                string path = StringValue(payload, "agent_path") ?? StringValue(spawn, "agent_path");
                string taskName = path == null ? null : SafeName(path.Substring(path.LastIndexOf('/') + 1));
                string role = SafeName(StringValue(payload, "agent_role")) ?? SafeName(StringValue(spawn, "agent_role"));
                string nickname = SafeName(StringValue(payload, "agent_nickname")) ?? SafeName(StringValue(spawn, "agent_nickname"));
                DateTimeOffset started;
                if (!DateTimeOffset.TryParse(StringValue(payload, "timestamp"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out started)) started = at;
                Agent = new SubagentRun { Id = Id, Name = taskName ?? role ?? nickname ?? "Unnamed subagent",
                    ParentId = StringValue(spawn, "parent_thread_id") ?? StringValue(payload, "parent_thread_id"),
                    Role = role, Nickname = nickname, Started = started };
                if (taskName != null) Agent.ReadTaskName(taskName);
            }

            private void Notify(TurnSignal signal, DateTimeOffset at, string id)
            {
                if (Archived || Subagent || Guardian || at < noticeCutoff) return;
                notices.Add(new TurnNotice { Signal = signal, At = at,
                    Key = signal + "/" + (String.IsNullOrEmpty(id) ? Id + "/" + at.UtcTicks : id) });
            }

            private static string SafeName(string value)
            {
                return value != null && value.Length <= 80 && value.All(character =>
                    char.IsLetterOrDigit(character) || character == '.' || character == '_' || character == '-' || character == ' ')
                    && value.Trim().Length != 0 ? value.Trim() : null;
            }

            private static Quota ReadQuota(Dictionary<string, object> window)
            {
                long seconds = Integer(window, "resets_at");
                object used;
                double percent;
                if (seconds <= 0 || seconds > 253402300799 ||
                    window == null || !window.TryGetValue("used_percent", out used) || used == null ||
                    !double.TryParse(Convert.ToString(used, CultureInfo.InvariantCulture), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out percent) || double.IsNaN(percent) || double.IsInfinity(percent))
                    return null;
                return new Quota { Used = Math.Max(0, Math.Min(100, percent)),
                    Reset = new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(seconds) };
            }

            private static Dictionary<string, object> Object(Dictionary<string, object> data, string key)
            {
                object value;
                return data != null && data.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
            }

            private static string StringValue(Dictionary<string, object> data, string key)
            {
                object value;
                return data != null && data.TryGetValue(key, out value) ? value as string : null;
            }

            private static long Integer(Dictionary<string, object> data, string key)
            {
                object value;
                long number;
                return data != null && data.TryGetValue(key, out value) &&
                    long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out number) ? number : 0;
            }
        }
    }
}
