using System;

namespace CompactAiUsageBar
{
    public sealed class ResetWatch
    {
        public string Note { get; set; }
        public long DueTicks { get; set; }
        public bool HitLimit { get; set; }

        internal bool Due(DateTimeOffset now)
        {
            return DueTicks > 0 && now.UtcTicks >= DueTicks;
        }

        internal bool Observe(Quota quota, DateTimeOffset now, bool live)
        {
            if (quota == null) return false;
            bool confirmed = Due(now) && (quota.Reset > now && quota.Reset.UtcTicks > DueTicks ||
                live && quota.Used == 0 && quota.Reset == DateTimeOffset.MinValue);
            if (confirmed)
            {
                DueTicks = 0;
                HitLimit = false;
            }
            if (quota.Reset > now && (quota.Used >= 100 || !String.IsNullOrWhiteSpace(Note)))
            {
                if (DueTicks != quota.Reset.UtcTicks) HitLimit = false;
                DueTicks = quota.Reset.UtcTicks;
                HitLimit |= quota.Used >= 100;
            }
            return confirmed;
        }
    }
}
