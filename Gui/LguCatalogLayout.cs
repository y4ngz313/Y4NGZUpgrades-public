namespace Y4NGZUpgrades.Gui;

/// <summary>How the player menu lays out perks and imported Late Game Upgrades rows (#435, #701).</summary>
internal enum LguUpgradeLayout
{
    /// <summary>
    /// The native perks in their class trees, with the imported rows inside those trees, gated by
    /// the same class ranks and requirements as any other row.
    /// </summary>
    ClassTrees,

    /// <summary>
    /// The imported rows on their own flat UPGRADES page with no gates and no requirements; the
    /// native perks keep the class trees and their rank gates (#806).
    /// </summary>
    SeparateCatalog,

    /// <summary>The fixed combined roster on one four-tier PERKS page.</summary>
    SingleTree
}

/// <summary>The upgrade screen a menu route lands on.</summary>
internal enum UpgradeCatalogView
{
    /// <summary>The PERKS page, with class trees or the combined tree.</summary>
    ClassTrees,

    /// <summary>The flat Augments catalog of imported rows.</summary>
    Augments,

    /// <summary>Neither catalog sells anything: the Employee File hub.</summary>
    EmployeeFile
}

/// <summary>
/// Where imported Late Game Upgrades rows are registered, and which upgrade screen a menu route
/// may open (#435). The catalog pass, the rail and every re-render read these rules, so a route
/// can never open a screen the rail does not offer. Unity-free so the deterministic checks
/// exercise the shipped rules rather than a copy.
/// </summary>
internal static class LguCatalogLayout
{
    /// <summary>The integrated layout bound by a fresh profile.</summary>
    internal const LguUpgradeLayout DefaultLayout = LguUpgradeLayout.ClassTrees;

    /// <summary>
    /// Whether a catalog pass keeps the imported rows out of the class trees, on the flat Augments
    /// catalog (#701). While the resolved policy hides the native
    /// catalog, the class layouts always do. SingleTree keeps every offered row on PERKS.
    /// </summary>
    internal static bool UsesFlatCatalog(LguUpgradeLayout configured, bool nativeCatalogHidden)
    {
        return configured != LguUpgradeLayout.SingleTree
            && (nativeCatalogHidden || configured == LguUpgradeLayout.SeparateCatalog);
    }

    /// <summary>PERKS stays available for SingleTree even when only imported rows are offered.</summary>
    internal static bool ClassTreesAvailable(bool nativeCatalogHidden, LguUpgradeLayout layout)
    {
        return layout == LguUpgradeLayout.SingleTree || !nativeCatalogHidden;
    }

    /// <summary>
    /// Augments is offered only while the registered catalog holds flat rows. A provider that is
    /// absent, not integrated or still loading, every imported row switched off, or the
    /// class-tree layout all leave it empty.
    /// </summary>
    internal static bool AugmentsAvailable(int flatRows)
    {
        return flatRows > 0;
    }

    /// <summary>
    /// The screen a route to <paramref name="requested"/> lands on. An unavailable catalog falls
    /// to the other one, and to the Employee File when neither sells anything. The answer is
    /// always a screen that resolves to itself, so a fallback can never bounce back.
    /// </summary>
    internal static UpgradeCatalogView Resolve(
        UpgradeCatalogView requested,
        bool nativeCatalogHidden,
        int flatRows,
        LguUpgradeLayout layout)
    {
        bool classTrees = ClassTreesAvailable(nativeCatalogHidden, layout);
        bool augments = AugmentsAvailable(flatRows);
        switch (requested)
        {
            case UpgradeCatalogView.ClassTrees:
                if (classTrees)
                    return UpgradeCatalogView.ClassTrees;
                return augments ? UpgradeCatalogView.Augments : UpgradeCatalogView.EmployeeFile;
            case UpgradeCatalogView.Augments:
                if (augments)
                    return UpgradeCatalogView.Augments;
                return classTrees ? UpgradeCatalogView.ClassTrees : UpgradeCatalogView.EmployeeFile;
            default:
                return UpgradeCatalogView.EmployeeFile;
        }
    }
}
