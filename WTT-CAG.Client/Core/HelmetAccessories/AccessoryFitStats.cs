using System.Text;

namespace WTT_CAG.Client.Core.HelmetAccessories;

// Counters for the verification pass: with a stable equipped helmet and the editor closed, nothing
// here except the reads in a snapshot should move between two log dumps.
public static class AccessoryFitStats
{
    public static long Loads;
    public static long Lookups;
    public static long Hits;
    public static long Writes;
    public static long WriteFailures;

    // Incremented by the lifecycle hooks once they exist.
    public static long InsertCallbacks;
    public static long InsertsFiltered;
    public static long PathsDerived;
    public static long TransformWrites;
    public static long Restores;
    public static long EditorRefreshes;

    public static string Snapshot()
    {
        return new StringBuilder(256)
            .Append("loads=").Append(Loads)
            .Append(" lookups=").Append(Lookups)
            .Append(" hits=").Append(Hits)
            .Append(" writes=").Append(Writes)
            .Append(" writeFailures=").Append(WriteFailures)
            .Append(" inserts=").Append(InsertCallbacks)
            .Append(" filtered=").Append(InsertsFiltered)
            .Append(" paths=").Append(PathsDerived)
            .Append(" transformWrites=").Append(TransformWrites)
            .Append(" restores=").Append(Restores)
            .Append(" editorRefreshes=").Append(EditorRefreshes)
            .ToString();
    }
}
