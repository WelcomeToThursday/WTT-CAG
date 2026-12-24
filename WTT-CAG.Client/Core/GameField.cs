using System;
using HarmonyLib;

namespace WTT_CAG.Client.Core;

// A private field of a game class, read and written as fast as a public one (compiled once, no
// reflection per use). Null, with a warning, if a game update renamed it: callers do without.
internal static class GameField
{
    public static AccessTools.FieldRef<TClass, TField>? Ref<TClass, TField>(string name) where TClass : class
    {
        try
        {
            return AccessTools.FieldRefAccess<TClass, TField>(name);
        }
        catch (Exception e)
        {
            Plugin.logger?.LogWarning($"[WTT-CAG] {typeof(TClass).Name}.{name} can't be read in this game version: {e.Message}");
            return null;
        }
    }
}
