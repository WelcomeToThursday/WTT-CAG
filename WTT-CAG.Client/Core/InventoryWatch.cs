using Comfort.Common;
using EFT;

namespace WTT_CAG.Client.Core;

// Tells what reads your gear (your own head gear hidden from thermal, what is on each goggle tube)
// when it may have changed: the inventory screen closed (InventoryScreenClosePatch), or you are a
// different player (a new raid). Readers keep the Version they last read at and re-read when it moves.
internal static class InventoryWatch
{
    private static int _version = 1;
    private static Player? _player;

    public static int Version
    {
        get
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;

            if (player != _player)
            {
                _player = player;
                _version++;
            }

            return _version;
        }
    }

    public static void Changed() => _version++;
}
