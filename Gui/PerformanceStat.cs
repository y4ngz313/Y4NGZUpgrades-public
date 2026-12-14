namespace Y4NGZUpgrades.Gui;

/// <summary>
/// One line of the Employee File performance record. Context is optional muted sub-text. A plain-text
/// row binds its value and context with rich text and control-character parsing off, so markup and
/// escapes such as \n in host-sent text print as written; every other row keeps the prefab's settings.
/// Unity-free so MenuInteractionChecks pins the flag.
/// </summary>
internal readonly struct PerformanceStat
{
    internal readonly string Key;
    internal readonly string IconKey;
    internal readonly string Label;
    internal readonly string Value;
    internal readonly string Context;
    internal readonly bool PlainText;

    internal PerformanceStat(string key, string iconKey, string label, string value, string context, bool plainText = false)
    {
        Key = key;
        IconKey = iconKey;
        Label = label;
        Value = value;
        Context = context;
        PlainText = plainText;
    }
}

internal readonly struct PerformanceCluster
{
    internal readonly string Title;
    internal readonly PerformanceStat[] Stats;

    internal PerformanceCluster(string title, PerformanceStat[] stats)
    {
        Title = title;
        Stats = stats;
    }
}
