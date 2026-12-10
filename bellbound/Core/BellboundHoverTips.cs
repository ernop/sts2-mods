using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;

namespace Bellbound.Core;

internal static class BellboundHoverTips
{
    private static HoverTip Tip(string key) =>
        new(new LocString("static_hover_tips", key + ".title"),
            new LocString("static_hover_tips", key + ".description"));

    internal static IHoverTip Depth => Tip("BELLBOUND_DEPTH");
    internal static IHoverTip Dive => Tip("BELLBOUND_DIVE");
    internal static IHoverTip Rise => Tip("BELLBOUND_RISE");
    internal static IHoverTip Surface => Tip("BELLBOUND_SURFACE");
    internal static IHoverTip Salvage => Tip("BELLBOUND_SALVAGE");
}
