using System;
using System.Collections.Generic;
using System.Linq;

namespace CompactAiUsageBar
{
    internal sealed class SubagentRun
    {
        public string Id;
        public string Name;
        public string ParentId;
        public string SpawningChatId;
        public string SpawningChatTitle;
        public string Role;
        public string Nickname;
        public string Model;
        public string Effort;
        public string Outcome;
        public DateTimeOffset Started;
        public bool Completed;

        public SubagentRun Snapshot()
        {
            return (SubagentRun)MemberwiseClone();
        }
    }

    internal sealed class SubagentUsage
    {
        public SubagentRun Run;
        public long Tokens;
    }

    internal sealed class HistoryBin
    {
        public readonly Dictionary<string, long> Models = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, long> Tools = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        public long Tokens;
        public long PricedTokens;
        public decimal ApiCost;
        public long Turns;
        public readonly Dictionary<string, long> SubagentTokens = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        public void Add(Activity row)
        {
            if (row.Tokens > 0)
            {
                Increment(Models, row.ChartModel ?? "Unknown model", row.Tokens);
                if (row.SubagentId != null) Increment(SubagentTokens, row.SubagentId, row.Tokens);
            }
            if (row.Tool != null) Increment(Tools, row.Tool, 1);
            Tokens += row.Tokens;
            if (row.ApiCost.HasValue)
            {
                PricedTokens += row.Tokens;
                ApiCost += row.ApiCost.Value;
            }
            if (row.TurnFinished) Turns++;
        }

        public void Merge(HistoryBin bin)
        {
            foreach (var model in bin.Models) Increment(Models, model.Key, model.Value);
            foreach (var tool in bin.Tools) Increment(Tools, tool.Key, tool.Value);
            Tokens += bin.Tokens;
            PricedTokens += bin.PricedTokens;
            ApiCost += bin.ApiCost;
            Turns += bin.Turns;
            foreach (var agent in bin.SubagentTokens) Increment(SubagentTokens, agent.Key, agent.Value);
        }

        private static void Increment(Dictionary<string, long> counts, string key, long amount)
        {
            long previous;
            counts.TryGetValue(key, out previous);
            counts[key] = previous + amount;
        }
    }

    internal enum HistoryRange { Today, Week, Month, Year }

    internal sealed class HistorySeries
    {
        public HistoryBin[] Bins;
        public DateTime[] Dates;
        public HistoryBin Total;
        public SubagentUsage[] Subagents;
    }

    internal sealed class UsageHistory
    {
        public readonly DateTime Today;
        private readonly Dictionary<DateTime, HistoryBin> days = new Dictionary<DateTime, HistoryBin>();
        private readonly Dictionary<DateTime, HistoryBin> hours = new Dictionary<DateTime, HistoryBin>();

        private readonly SubagentRun[] subagents;

        public UsageHistory(DateTimeOffset now, IEnumerable<Activity> activity, IEnumerable<SubagentRun> subagents,
            CodexChatIndex chatIndex)
        {
            Today = now.LocalDateTime.Date;
            var runs = subagents.Where(run => run.Started <= now).ToDictionary(run => run.Id, StringComparer.OrdinalIgnoreCase);
            this.subagents = runs.Values.Select(run => SnapshotWithChat(run, runs, chatIndex)).ToArray();
            foreach (Activity row in activity)
            {
                if (row.At > now || (row.Tokens <= 0 && !row.TurnFinished && row.Tool == null)) continue;
                var local = row.At.LocalDateTime;
                GetBin(days, local.Date).Add(row);
                if (local.Date == Today) GetBin(hours, local.Date.AddHours(local.Hour)).Add(row);
            }
        }

        public HistorySeries Series(HistoryRange range)
        {
            int count = range == HistoryRange.Today ? 24 : range == HistoryRange.Week ? 7 : range == HistoryRange.Month ? 31 : 12;
            var start = range == HistoryRange.Year ? new DateTime(Today.Year, Today.Month, 1).AddMonths(1 - count) :
                range == HistoryRange.Today ? Today : Today.AddDays(1 - count);
            var bins = Enumerable.Range(0, count).Select(i => new HistoryBin()).ToArray();
            var dates = Enumerable.Range(0, count).Select(i => range == HistoryRange.Year ? start.AddMonths(i) :
                range == HistoryRange.Today ? start.AddHours(i) : start.AddDays(i)).ToArray();

            foreach (var entry in range == HistoryRange.Today ? hours : days)
            {
                if (entry.Key < start || entry.Key.Date > Today) continue;
                int index = range == HistoryRange.Year ? (entry.Key.Year - start.Year) * 12 + entry.Key.Month - start.Month :
                    range == HistoryRange.Today ? entry.Key.Hour : (entry.Key - start).Days;
                bins[index].Merge(entry.Value);
            }
            var total = new HistoryBin();
            foreach (var bin in bins) total.Merge(bin);
            var agents = subagents.Where(run => run.Started.LocalDateTime.Date >= start).Select(run =>
            {
                long tokens;
                total.SubagentTokens.TryGetValue(run.Id, out tokens);
                return new SubagentUsage { Run = run, Tokens = tokens };
            });
            return new HistorySeries { Bins = bins, Dates = dates, Total = total, Subagents = agents.ToArray() };
        }

        private static SubagentRun SnapshotWithChat(SubagentRun run, Dictionary<string, SubagentRun> runs, CodexChatIndex chatIndex)
        {
            var snapshot = run.Snapshot();
            if (run.ParentId == null) return snapshot;

            string parentId = run.ParentId;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { run.Id };
            SubagentRun parent;
            while (visited.Add(parentId))
            {
                if (!runs.TryGetValue(parentId, out parent) || parent.ParentId == null)
                {
                    Guid threadId;
                    if (Guid.TryParseExact(parentId, "D", out threadId) && threadId != Guid.Empty)
                    {
                        snapshot.SpawningChatId = threadId.ToString("D");
                        snapshot.SpawningChatTitle = chatIndex == null ? null : chatIndex.Title(parentId);
                    }
                    break;
                }
                parentId = parent.ParentId;
            }
            return snapshot;
        }

        private static HistoryBin GetBin(Dictionary<DateTime, HistoryBin> bins, DateTime key)
        {
            HistoryBin bin;
            if (!bins.TryGetValue(key, out bin))
            {
                bin = new HistoryBin();
                bins.Add(key, bin);
            }
            return bin;
        }
    }
}
