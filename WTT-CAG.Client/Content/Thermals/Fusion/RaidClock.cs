using System;
using Comfort.Common;
using EFT;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

public static class RaidClock
{
    public static TimeSpan? Remaining
    {
        get
        {
            if (!Singleton<AbstractGame>.Instantiated) { return null; }

            var timer = Singleton<AbstractGame>.Instance?.GameTimer;
            if (timer == null) { return null; }

            var session = timer.SessionTime;
            if (!session.HasValue) { return null; }

            return TimeSpan.FromTicks(Math.Max(0L, session.Value.Ticks - timer.PastTime.Ticks));
        }
    }
}
