using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    // - Flavour sub-categories -
    // The class trees replaced the old category tabs, so these survive only as the tone hint
    // GetFallbackFlavorText reads. They are keyed by stable upgrade id, never by title: an
    // imported row now shows "Quick Hands" and "Deeper Pockets" without the LGU prefix, so a
    // display-name key would silently bind it to the native row's bucket (#435).
    private const string SubSpeed       = "Speed";
    private const string SubDexterity   = "Dexterity";
    private const string SubLethality   = "Lethality";
    private const string SubSurvival    = "Survival";
    private const string SubLogistics   = "Logistics";
    private const string SubOperations  = "Operations";

    private static readonly Dictionary<string, string> UpgradeSubCategories =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        // Enforcer
        { "adrenaline_rush",        SubSurvival },
        { "deathbound",             SubSurvival },
        { "extra_inventory_slot",   SubDexterity },
        { "lethal_hands_training",  SubLethality },
        { "panic_slide",            SubSpeed },

        // Technician / Ghost / Foreman
        { "buddy_system",           SubLogistics },
        { "command_net",            SubOperations },
        { "turret_hacker",          SubOperations },
        { "field_operations",       SubOperations },
        { "inspire",                SubOperations },
        { "chameleon",              SubOperations },
        { "scavenger",              SubLogistics },
        { "veteran",                SubOperations },
        { "light_feet",             SubOperations },
        { "lone_wolf",              SubOperations },
        { "ping",                   SubLogistics },
        { "shadow_step",            SubOperations },
        { "sixth_sense",            SubLogistics },
        { "worklight_beacon",       SubOperations },
    };

    private static string GetSubCategory(string upgradeId)
    {
        return upgradeId != null && UpgradeSubCategories.TryGetValue(upgradeId, out var sub) ? sub : null;
    }

    private static string GetPlannedSkillTreeNodeSummary(Y4NGZSkillTreeNodeDefinition node)
    {
        if (node == null)
            return "This perk file is planned for a later implementation phase.";

        switch (node.UpgradeId)
        {
            case "night_vision":
                return "Interior low-light visibility assist. Exact scaling will be tuned after implementation.";
            case "panic_slide":
                return "Unlocks new movement abilities including a power slide, ledge grab and an extra jump";
            case "escape_protocol":
                return "Passive exit awareness. Every seven seconds, nearby exits will receive a dim outline when the player is within range.";
            case "deathbound":
                return "The item in the hotbar furthest to your left will not be dropped on death and will return with you on respawn.";
            case "field_operations":
                return "Unlocks a portable tablet that shows a map of the facility";
            case "turret_hacker":
                return FieldMechanicCopy.SelectSummary(OptionalPluginCapabilities.ShipSystems);
            case "courier_drone":
                return "Unlocks a commandable drone that is summoned via the Field Operations Tablet. Command the drone to pickup scrap, defend you or another player, attack a monster, or return to the ship.";
            case "buddy_system":
                return "Nearby teammates receive bonus stats when they are within a certain range.";
            case "ping":
                return "Unlocks the ability to ping enemies, objectives, teammates, and monsters to apply an outline and a temporary stat change.";
            case "worklight_beacon":
                return "Unlocks the ability to throw sticky worklights that attach onto any surface to light the area.";
            case "inspire":
                return "Unlocks the ability to revive a teammate with a swift movement of the hand.";
            default:
                return "This perk file is planned for a later implementation phase.";
        }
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
        { "scavenger", BuildScavengerUpgradeCopy },
        { "turret_hacker", BuildFieldMechanicUpgradeCopy },
        { "sixth_sense", BuildSixthSenseUpgradeCopy },
        { "field_operations", BuildFieldOperationsUpgradeCopy },
    };

    private static readonly UpgradeCopy ScavengerAmmoOnlyCopy = new UpgradeCopy(
        "Get extra value out of ammo pickups. Rockets and throwables are excluded.",
        "Ammo pickups grant 10% more rounds.",
        "Ammo pickups grant 25% more rounds.",
        "Ammo pickups grant 40% more rounds.");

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

    private static void BuildUpgradeDescription(Y4NGZUpgradeNode node, out string statsText, out string loreText)
    {
        statsText = "";
        loreText  = "";
        if (node == null) return;

        int currentLevel = node.GetCurrentLevel();
        int maxTier      = Mathf.Max(1, node.MaxUpgrade + 1);
        bool maxed       = node.GetRemainingLevels() == 0 ||
                           (node.Unlocked && node.CurrentUpgrade >= node.MaxUpgrade);

        var effects = ExtractUpgradeLevelEffects(node, maxTier, out string descriptionText);
        UpgradeCopy copy = GetUpgradeCopy(node);
        if (copy != null)
        {
            for (int i = 0; i < copy.TierEffects.Length && i < maxTier; i++)
                effects[i + 1] = copy.TierEffects[i];
        }

        var sb = new StringBuilder();

        string summary = GetUpgradeSummary(node, copy, descriptionText);
        if (!string.IsNullOrWhiteSpace(summary))
        {
            AppendSectionHeader(sb, "DESCRIPTION");
            sb.Append(ColorTag(Palette.Body, UpgradeLevelCopy.EnsurePeriod(summary))).Append('\n');
            sb.Append('\n');
        }

        AppendSectionHeader(sb, "LEVELS");
        for (int tier = 1; tier <= maxTier; tier++)
        {
            if (tier > 1) sb.Append('\n');

            string tierLabel = "LEVEL " + tier;
            int price = int.MaxValue;
            if (tier <= currentLevel)
                tierLabel += " COMPLETE";
            else
                price = GetTierPriceBxp(node, tier - 1);

            AppendTierAuthorization(sb, node, tier, tierLabel,
                GetUpgradeTierEffect(node, tier, effects),
                price);
        }

        statsText = sb.ToString();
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

    private static UpgradeCopy BuildScavengerUpgradeCopy()
    {
        return ScavengerAmmoOnlyCopy;
    }

    /// <summary>
    /// Field Mechanic lists locked doors, then battery repair with Ship Systems; the copy follows
    /// the ladder sold.
    /// </summary>
    private static UpgradeCopy BuildFieldMechanicUpgradeCopy()
    {
        bool shipSystems = OptionalPluginCapabilities.ShipSystems;
        return new UpgradeCopy(
            FieldMechanicCopy.SelectSummary(shipSystems),
            FieldMechanicCopy.SelectLevels(shipSystems));
    }

    /// <summary>
    /// Sixth Sense outlines mainframes, stashes and contract objectives only when one of the
    /// Y4NGZ facility plugins is present to define them. Everything else is vanilla.
    /// </summary>
    private static UpgradeCopy BuildSixthSenseUpgradeCopy()
    {
        if (HasFacilityObjectives)
            return null;

        return new UpgradeCopy(
            "Outlines scrap, exits and enemies through walls.",
            "Entrances and hazards are outlined when within a 15m range.",
            "Scrap and items are outlined when within a 10m range.",
            "Enemies within 15m are outlined");
    }

    /// <summary>
    /// Field Operations card copy: one constant two-line text for every provider case.
    /// </summary>
    private static UpgradeCopy BuildFieldOperationsUpgradeCopy()
    {
        return new UpgradeCopy(
            "Unlocks a tablet with a map and crew, threat and quota readouts",
            "Hold on a turret, mine or trap to switch it off; works big doors too.");
    }

    /// <summary>Any plugin that can define mainframes, stashes or contract objectives.</summary>
    private static bool HasFacilityObjectives =>
        OptionalPluginCapabilities.Contracted
        || OptionalPluginCapabilities.LethalCctv
        || OptionalPluginCapabilities.ShipSystems;


    private static void AppendSectionHeader(StringBuilder sb, string label)
    {
        sb.Append(ColorTag(Palette.Gold, label.ToUpperInvariant())).Append('\n');
    }

    private static void AppendTierAuthorization(
        StringBuilder sb,
        Y4NGZUpgradeNode node,
        int tier,
        string tierLabel,
        string effect,
        int price = int.MaxValue)
    {
        string line = tierLabel.ToUpperInvariant();
        if (price != int.MaxValue)
            line += "   COST: " + FormatBxpPrice(price);

        sb.Append(ColorTag(Palette.Accent, line)).Append('\n');
        // A rank the catalog does not describe gets its price line and nothing else (#435).
        if (effect.Length != 0)
            sb.Append(ColorTag(Palette.Body, effect)).Append('\n');
    }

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

        return GetFallbackFlavorText(node);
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

    /// <summary>
    /// Last resort for a node with no authored catalog description at all. The per-upgrade flavor
    /// table that used to sit in front of this was unreachable - every catalog row authors a
    /// "Description:" line - and was deleted with #366.
    /// </summary>
    private static string GetFallbackFlavorText(Y4NGZUpgradeNode node)
    {
        string sub = GetSubCategory(node?.Id);
        if (string.Equals(sub, SubSpeed, StringComparison.OrdinalIgnoreCase))
            return "Movement paperwork is easier when the employee is still moving.";
        if (string.Equals(sub, SubDexterity, StringComparison.OrdinalIgnoreCase))
            return "Approved for employees with steady hands and unstable priorities.";
        if (string.Equals(sub, SubLethality, StringComparison.OrdinalIgnoreCase))
            return "The Company does not endorse violence. It invoices for outcomes.";
        if (string.Equals(sub, SubSurvival, StringComparison.OrdinalIgnoreCase))
            return "A small comfort between the employee and the incident report.";
        if (string.Equals(sub, SubLogistics, StringComparison.OrdinalIgnoreCase))
            return "Quota optimization disguised as personal development.";
        if (string.Equals(sub, SubOperations, StringComparison.OrdinalIgnoreCase))
            return "Operational awareness for crews with a future tense.";

        return "Company-approved enhancement. Results may vary under pressure.";
    }
}
