using System;
using Comfort.Common;
using EFT;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Time left in the raid, for the HUD's mission clock. Null outside a raid.
public static class RaidClock
{
    public static TimeSpan? Remaining
    {
        get
        {
            var game = Singleton<AbstractGame>.Instance;
            var timer = game ? game.GameTimer : null;

            if (timer?.SessionTime is not { } session) { return null; }

            var remaining = session - timer.PastTime;

            return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }
    }
}
