using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

// Keyboard grid cells for laid-out player menu items (the cosmetic cards), read
// from the positions the layout groups produced instead of hard-coded tile sizes (#1614). Unity-free: a
// verification console project compiles this file.
internal static class MenuFocusGrid
{
    // positions are item top-left points in a y-up space (larger y is higher on screen). A row is a cluster
    // of items whose top edges lie within tolerance of the row's highest item; rows run top to bottom and
    // columns left to right. Equal coordinates keep input order, so the result is deterministic. The
    // returned cells line up with the input order.
    internal static (int row, int col)[] Cells(IReadOnlyList<(float x, float y)> positions, float tolerance)
    {
        if (positions == null)
            throw new ArgumentNullException(nameof(positions));

        int count = positions.Count;
        var cells = new (int row, int col)[count];
        if (count == 0)
            return cells;
        if (!(tolerance > 0f))
            tolerance = 0f;

        var order = new int[count];
        for (int i = 0; i < count; i++)
            order[i] = i;
        Array.Sort(order, Comparer<int>.Create((a, b) =>
        {
            int byY = positions[b].y.CompareTo(positions[a].y);
            return byY != 0 ? byY : a.CompareTo(b);
        }));

        IComparer<int> byX = Comparer<int>.Create((a, b) =>
        {
            int compare = positions[a].x.CompareTo(positions[b].x);
            return compare != 0 ? compare : a.CompareTo(b);
        });

        int row = 0;
        int start = 0;
        while (start < count)
        {
            float top = positions[order[start]].y;
            int end = start + 1;
            while (end < count && top - positions[order[end]].y <= tolerance)
                end++;

            Array.Sort(order, start, end - start, byX);
            for (int i = start; i < end; i++)
                cells[order[i]] = (row, i - start);

            row++;
            start = end;
        }

        return cells;
    }
}
