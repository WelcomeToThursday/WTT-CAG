using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Unity.IL2CPP;

namespace WTT_CAG.Client.WikiLinksCompat;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
[BepInDependency(WikiLinksGuid, BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BasePlugin
{
    private const string WikiLinksGuid = "com.tyfon.wikilinks";

    public override void Load()
    {
        if (IL2CPPChainloader.Instance.Plugins.ContainsKey(WikiLinksGuid))
        {
            RegisterRedirects();
        }
    }

    // Keep the optional assembly reference out of the JIT compilation of Load.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RegisterRedirects()
    {
        WikiLinks.RedirectRegistry.AddWikiRedirect("65719f0775149d62ce0a670b", "https://welcometothursday.wiki.gg/wiki/NPP_KlASS_Tor-2_L_helmet_(Olive_Drab)"); // TOR-2 base
        WikiLinks.RedirectRegistry.AddWikiRedirect("5a7c4850e899ef00150be885", "https://welcometothursday.wiki.gg/wiki/6B47_Ratnik-BSh_helmet_(Olive_Drab)"); // 6B47 base
        WikiLinks.RedirectRegistry.AddWikiRedirect("6745895717824b1ec20570a6", "https://welcometothursday.wiki.gg/wiki/6B47_Ratnik-BSh_helmet_(Mobilisation)"); // 6B47 Mobilisation
        WikiLinks.RedirectRegistry.AddWikiRedirect("5aa7cfc0e5b5b00015693143", "https://welcometothursday.wiki.gg/wiki/6B47_Ratnik-BSh_helmet_(Syrian_Tan)"); // 6B47 Syrian Tan
    }
}
