using System;
using System.Collections.Generic;
using System.Linq;

namespace CompactAiUsageBar
{
    internal sealed class HistoryBin
    {
        public readonly Dictionary<string, long> Models = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, long> Tools = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        public long Tokens;
        public long PricedTokens;
        public decimal ApiCost;
        public long Turns;
        public long Subagents;

        public void Add(Activity row)
        {
            if (row.Tokens > 0) Increment(Models, row.ChartModel ?? "Unknown model", row.Tokens);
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
            Subagents += bin.Subagents;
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
    }

    internal sealed class UsageHistory
    {
        public readonly DateTime Today;
        private readonly Dictionary<DateTime, HistoryBin> days = new Dictionary<DateTime, HistoryBin>();
        private readonly Dictionary<DateTime, HistoryBin> hours = new Dictionary<DateTime, HistoryBin>();

        public UsageHistory(DateTimeOffset now, IEnumerable<Activity> activity, IEnumerable<DateTimeOffset> started)
        {
            Today = now.LocalDateTime.Date;
            foreach (Activity row in activity)
            {
                if (row.At > now || (row.Tokens <= 0 && !row.TurnFinished && row.Tool == null)) continue;
                var local = row.At.LocalDateTime;
                GetBin(days, local.Date).Add(row);
                if (local.Date == Today) GetBin(hours, local.Date.AddHours(local.Hour)).Add(row);
            }
            foreach (DateTimeOffset time in started)
            {
                if (time > now) continue;
                var local = time.LocalDateTime;
                GetBin(days, local.Date).Subagents++;
                if (local.Date == Today) GetBin(hours, local.Date.AddHours(local.Hour)).Subagents++;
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
            return new HistorySeries { Bins = bins, Dates = dates, Total = total };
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
