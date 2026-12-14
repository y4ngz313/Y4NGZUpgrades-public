using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Upgrades;

internal enum LguCatalogPreset
{
    Curated = 0,
    Full = 1,
}

/// <summary>
/// Pure, Unity-free curation rules for Late Game Upgrades personal rows (#2226 D12).
/// <see cref="LguCatalogPreset.Curated"/> exposes 14 high-impact, non-overlapping personal upgrades
/// balanced across all four classes; <see cref="LguCatalogPreset.Full"/> restores every imported row
/// that the active <see cref="LguUpgradeMode"/> permits. Hidden rows retain any saved ranks without refund.
/// </summary>
internal static class LguCatalogPresetRules
{
    internal const LguCatalogPreset Default = LguCatalogPreset.Curated;
    internal const string ConfigKey = "LGU Catalog Preset";

    // 14 curated personal upgrades: zero overlap with native Y4NGZUpgrades perks (Tool Belt,
    // Field Mechanic, Supervisor) and zero niche/item-bloat entries (Oxygen Canisters, Weed Genetic
    // Manipulation, Climbing Gloves, Beekeeper, Clay Glasses, Fedora Suit, etc.).
    private static readonly string[] OrderedCuratedIds =
    {
        // Enforcer (4)
        "lgu_back_muscles",
        "lgu_stimpack",
        "lgu_protein_powder",
        "lgu_effective_bandaids",

        // Ghost (4)
        "lgu_running_shoes",
        "lgu_strong_legs",
        "lgu_bigger_lungs",
        "lgu_reinforced_boots",

        // Technician (4)
        "lgu_better_scanner",
        "lgu_mechanical_arms",
        "lgu_lithium_batteries",
        "lgu_nv_headset_batteries",

        // Foreman (2)
        "lgu_medical_nanobots",
        "lgu_tzp_buffer",
    };

    private static readonly HashSet<string> CuratedSet =
        new HashSet<string>(OrderedCuratedIds, StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<string> CuratedIds => OrderedCuratedIds;

    internal static LguCatalogPreset Normalize(LguCatalogPreset preset) =>
        preset == LguCatalogPreset.Full ? LguCatalogPreset.Full : LguCatalogPreset.Curated;

    internal static bool IsCuratedId(string upgradeId) =>
        !string.IsNullOrWhiteSpace(upgradeId) && CuratedSet.Contains(upgradeId);

    internal static bool Includes(LguCatalogPreset preset, string upgradeId)
    {
        if (string.IsNullOrWhiteSpace(upgradeId))
            return false;
        if (!NativeUpgradeFamilies.IsImportedId(upgradeId))
            return true;
        return Normalize(preset) == LguCatalogPreset.Full || CuratedSet.Contains(upgradeId);
    }
}
