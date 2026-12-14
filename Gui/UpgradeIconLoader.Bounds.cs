using System;

namespace Y4NGZUpgrades.Gui;

internal static partial class UpgradeIconLoader
{
    // Inclusive ink bounds, expanded by two source pixels for the antialiased edge.
    internal static TagRect VisibleUvRect(int width, int height, Func<int, byte> alpha)
    {
        int left = width, bottom = height, right = -1, top = -1;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (alpha(y * width + x) <= 16) continue;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            bottom = Math.Min(bottom, y);
            top = Math.Max(top, y);
        }
        if (right < left || top < bottom) return new TagRect(0, 0, 1, 1);
        left = Math.Max(0, left - 2);
        bottom = Math.Max(0, bottom - 2);
        right = Math.Min(width - 1, right + 2);
        top = Math.Min(height - 1, top + 2);
        return new TagRect((double)left / width, (double)bottom / height,
            (double)(right - left + 1) / width, (double)(top - bottom + 1) / height);
    }
}
