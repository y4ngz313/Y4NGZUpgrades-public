using System;
using System.Collections.Generic;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private static string GetPlannedSkillTreeNodeSummary(Y4NGZSkillTreeNodeDefinition node)
    {
        if (node == null)
            return "This perk file is planned for a later implementation phase.";

        UpgradeLevelCopy.CopyVariant variant = ResolveUpgradeCopyVariant(node.UpgradeId);
        if (variant != null && !string.IsNullOrWhiteSpace(variant.Summary))
            return UpgradeLevelCopy.EnsurePeriod(variant.Summary);

        if (UpgradeCatalogTable.TryGet(node.UpgradeId, out UpgradeCatalogTable.Entry entry))
        {
            UpgradeLevelCopy.ExtractLevelEffects(entry.Description, entry.DisplayName, entry.MaxTier, out string lore);
            string summary = UpgradeLevelCopy.CleanDescriptionText(lore);
            if (!string.IsNullOrWhiteSpace(summary))
                return summary;
        }

        return "This perk file is planned for a later implementation phase.";
    }

    private sealed class UpgradeCopy
    {
        internal readonly string Summary;
        internal readonly string[] TierEffects;

        internal UpgradeCopy(string summary, params string[] tierEffects)
        {
            Summary = summary ?? "";
            TierEffects = tierEffects ?? Array.Empty<string>();
        }
    }

    private sealed class UpgradeLevelDetail
    {
        internal int Tier;
        internal bool Complete;
        internal bool Next;
        internal int Price = int.MaxValue;
        internal string Effect = "";
    }

    // #366: the catalog row IS the copy. UpgradeCatalogTable.Description is parsed by
    // ExtractUpgradeLevelEffects into the file summary and the per-level rows, so there is no
    // second authored copy of any upgrade's text to drift.
    //
    // The one exception is capability-aware trimming: when the mod that supplies part of an
    // upgrade's effect is not installed, showing that line would advertise a dead effect. Each
    // entry below returns a fully authored replacement for exactly those combinations, and
    // returns null whenever the catalog text is already correct as written.
    private static readonly Dictionary<string, Func<UpgradeCopy>> UpgradeCopyVariants =
        new Dictionary<string, Func<UpgradeCopy>>(StringComparer.OrdinalIgnoreCase)
    {
        { "turret_hacker", BuildFieldMechanicUpgradeCopy },
        { "sixth_sense", BuildSixthSenseUpgradeCopy },
        { "field_operations", BuildFieldOperationsUpgradeCopy },
    };

    private static List<UpgradeLevelDetail> BuildUpgradeLevelDetails(
        Y4NGZUpgradeNode node,
        out string summaryText)
    {
        summaryText = "";
        var result = new List<UpgradeLevelDetail>();
        if (node == null)
            return result;

        int currentLevel = node.GetCurrentLevel();
        int maxTier = Mathf.Max(1, node.MaxUpgrade + 1);
        bool maxed = node.GetRemainingLevels() == 0
            || (node.Unlocked && node.CurrentUpgrade >= node.MaxUpgrade);

        var effects = ExtractUpgradeLevelEffects(node, maxTier, out string descriptionText);
        UpgradeCopy copy = GetUpgradeCopy(node);
        if (copy != null)
        {
            for (int i = 0; i < copy.TierEffects.Length && i < maxTier; i++)
                effects[i + 1] = copy.TierEffects[i];
        }

        for (int tier = 1; tier <= maxTier; tier++)
        {
            result.Add(new UpgradeLevelDetail
            {
                Tier = tier,
                Complete = tier <= currentLevel,
                Next = !maxed && tier == Mathf.Clamp(currentLevel + 1, 1, maxTier),
                Price = tier <= currentLevel ? int.MaxValue : GetTierPriceBxp(node, tier - 1),
                Effect = GetUpgradeTierEffect(node, tier, effects)
            });
        }

        summaryText = GetUpgradeSummary(node, copy, descriptionText);
        return result;
    }

    /// <summary>
    /// Returns an authored override for this upgrade, or null to use the catalog text as written.
    /// Only the capability-variant table can override; there is no second static copy of any
    /// upgrade's prose (#366).
    /// </summary>
    private static UpgradeCopy GetUpgradeCopy(Y4NGZUpgradeNode node)
    {
        if (node == null) return null;
        return UpgradeCopyVariants.TryGetValue(node.Id ?? "", out Func<UpgradeCopy> build)
            ? build()
            : null;
    }

    private static UpgradeLevelCopy.CopyVariant ResolveUpgradeCopyVariant(string upgradeId)
    {
        return UpgradeLevelCopy.ResolveVariant(
            upgradeId,
            OptionalPluginCapabilities.ShipSystems,
            HasFacilityObjectives,
            OptionalPluginCapabilities.LethalCctv);
    }

    private static UpgradeCopy WrapVariant(UpgradeLevelCopy.CopyVariant variant)
    {
        return variant == null ? null : new UpgradeCopy(variant.Summary, variant.TierEffects);
    }

    /// <summary>
    /// Field Mechanic lists locked doors, then battery repair with Ship Systems; the copy follows
    /// the ladder sold.
    /// </summary>
    private static UpgradeCopy BuildFieldMechanicUpgradeCopy()
    {
        return WrapVariant(ResolveUpgradeCopyVariant("turret_hacker"));
    }

    /// <summary>
    /// Sixth Sense outlines mainframes, storage lockers and contract objectives only when one of the
    /// Y4NGZ facility plugins is present to define them. Everything else is vanilla.
    /// </summary>
    private static UpgradeCopy BuildSixthSenseUpgradeCopy()
    {
        return WrapVariant(ResolveUpgradeCopyVariant("sixth_sense"));
    }

    /// <summary>
    /// Field Operations advertises security tools only when LethalCCTV is installed.
    /// </summary>
    private static UpgradeCopy BuildFieldOperationsUpgradeCopy()
    {
        return WrapVariant(ResolveUpgradeCopyVariant("field_operations"));
    }

    /// <summary>Any plugin that can define mainframes, storage lockers or contract objectives.</summary>
    private static bool HasFacilityObjectives =>
        OptionalPluginCapabilities.Contracted
        || OptionalPluginCapabilities.LethalCctv
        || OptionalPluginCapabilities.ShipSystems;


    /// <summary>
    /// The authored effect for one rank, or an empty string when the catalog row does not
    /// describe it. Imported rows and unique-only variants author only the ranks that do
    /// something, so the inspector shows those ranks with a price and no sentence rather than
    /// with fabricated "unlocks the next level" filler (#435).
    /// </summary>
    private static string GetUpgradeTierEffect(
        Y4NGZUpgradeNode node,
        int tier,
        Dictionary<int, string> parsedEffects)
    {
        if (parsedEffects != null
            && parsedEffects.TryGetValue(tier, out string parsed)
            && !UpgradeLevelCopy.IsPlaceholder(parsed))
            return UpgradeLevelCopy.Summarize(parsed);

        UpgradeCopy copy = GetUpgradeCopy(node);
        if (copy != null && tier >= 1 && tier <= copy.TierEffects.Length)
            return UpgradeLevelCopy.EnsurePeriod(copy.TierEffects[tier - 1]);

        return "";
    }

    private static string GetUpgradeSummary(Y4NGZUpgradeNode node, UpgradeCopy copy, string parsedSummary)
    {
        if (copy != null && !string.IsNullOrWhiteSpace(copy.Summary))
            return UpgradeLevelCopy.EnsurePeriod(copy.Summary);

        string cleaned = UpgradeLevelCopy.CleanDescriptionText(parsedSummary);
        if (!string.IsNullOrWhiteSpace(cleaned) && !UpgradeLevelCopy.IsPlaceholder(cleaned))
            return UpgradeLevelCopy.Summarize(cleaned);

        return "";
    }

    private static string ColorTag(Color color, string text)
    {
        string hex = "#" + ColorUtility.ToHtmlStringRGBA(color);
        return "<color=" + hex + ">" + text + "</color>";
    }

    private static Dictionary<int, string> ExtractUpgradeLevelEffects(
        Y4NGZUpgradeNode node, int maxTier, out string loreText)
    {
        string description = "";
        try { description = node.Description ?? ""; } catch { }
        return UpgradeLevelCopy.ExtractLevelEffects(description, node?.Name, maxTier, out loreText);
    }
}
