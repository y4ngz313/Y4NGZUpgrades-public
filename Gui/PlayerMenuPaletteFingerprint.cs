using System.Globalization;
using System.Text;

namespace Y4NGZUpgrades.Gui;

// Exact RGBA values, so provider-defined palettes and edits within a preset remain distinguishable.
internal static class PlayerMenuPaletteFingerprint
{
    internal static string Create(params (float r, float g, float b, float a)[] colors)
    {
        var key = new StringBuilder();
        foreach (var color in colors)
        {
            key.Append(color.r.ToString("R", CultureInfo.InvariantCulture)).Append(',');
            key.Append(color.g.ToString("R", CultureInfo.InvariantCulture)).Append(',');
            key.Append(color.b.ToString("R", CultureInfo.InvariantCulture)).Append(',');
            key.Append(color.a.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        }
        return key.ToString();
    }
}
