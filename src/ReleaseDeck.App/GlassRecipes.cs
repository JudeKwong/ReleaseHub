using LiquidGlass;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

public static class GlassRecipes
{
    public static GlassMaterial Create(GlassStyle style)
    {
        var material = GlassMaterial.Liquid();
        switch (style)
        {
            case GlassStyle.Subtle:
                material.Highlight = 0.45;
                material.Blur = 0.70;
                material.Refraction = 14;
                material.Edge = 14;
                material.Dispersion = 0.10;
                break;
            case GlassStyle.Crystal:
                material.Highlight = 0.95;
                material.Refraction = 34;
                material.Edge = 26;
                material.Dispersion = 0.40;
                material.Blur = 0.15;
                break;
            default:
                material.Highlight = 0.62;
                material.Refraction = 26;
                material.Edge = 22;
                material.Blur = 0.50;
                break;
        }
        material.Shadow = 0;
        material.Normalize();
        return material;
    }

    public static string Describe(GlassStyle style) => style switch
    {
        GlassStyle.Subtle => "低调微光：静止接近实底，按压与交互时才浮起细光。",
        GlassStyle.Crystal => "晶莹通透：更强的方向高光与边沿色散。",
        _ => "自然融合：常驻柔和玻璃，亮边克制，适合长时间使用（推荐）。",
    };
}
