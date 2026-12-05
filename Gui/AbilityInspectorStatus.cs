using System;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZUpgrades.Patches;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

/// <summary>
/// Read-only live details for the existing upgrade inspector. This class never initializes,
/// advances, resets, or persists ability state: it only describes the state gameplay owns now.
/// </summary>
internal static class AbilityInspectorStatus
{
    /// <summary>The live readout gameplay owns now; refreshed in place while the inspector is open.</summary>
    internal static string Describe(string upgradeId)
    {
        if (string.IsNullOrWhiteSpace(upgradeId))
            return null;

        switch (upgradeId.Trim().ToLowerInvariant())
        {
            case "adrenaline_rush":
                return DescribeNineLives();
            case "lone_wolf":
                return DescribeLoneWolf();
            case "buddy_system":
                return DescribeBuddySystem();
            case "shadow_step":
                return DescribeShadowStep();
            default:
                return null;
        }
    }

    /// <summary>
    /// The <c>Dormant: ...</c> sentence for this file, or null. The inspector draws it as a
    /// footnote under the description rather than with the live readout.
    /// </summary>
    internal static string DescribeDormant(string upgradeId)
    {
        if (string.IsNullOrWhiteSpace(upgradeId))
            return null;
        return DescribeDormantOwnership(upgradeId.Trim());
    }

    /// <summary>
    /// The rank this save owns in the other progression record, when it owns one (#435). Full
    /// native ranks and unique-only ranks are kept separately and forever: changing
    /// <c>LGU Upgrade Mode</c>, or losing Late Game Upgrades, changes which record is live but
    /// never converts, promotes or refunds the other. Saying so here is the difference between a
    /// player believing their Field Optics ranks were deleted and knowing they are parked.
    /// </summary>
    private static string DescribeDormantOwnership(string upgradeId)
    {
        if (!NativeUpgradeFamilies.TryGet(upgradeId, out NativeUpgradeFamily family))
            return null;

        NativeUpgradeVariant variant = family.UniqueVariant;
        if (variant == null)
            return null;

        switch (Y4NGZUpgradeManager.ModeOf(upgradeId))
        {
            case NativeFamilyMode.UniqueOnly:
            {
                int full = Y4NGZUpgradeManager.GetFullNativeLevel(upgradeId);
                if (full <= 0)
                    return null;
                return "Dormant: full " + FullNativeTitle(upgradeId) + " rank " + full
                    + " kept for native mode; never converted or refunded.";
            }
            case NativeFamilyMode.Full:
            {
                int unique = Y4NGZUpgradeManager.GetUniqueOnlyLevel(upgradeId);
                if (unique <= 0)
                    return null;
                return "Dormant: " + variant.DisplayName + " rank " + unique
                    + " kept for Late Game Upgrades mode; never converted or refunded.";
            }
            default:
                return null;
        }
    }

    private static string FullNativeTitle(string upgradeId)
    {
        return UpgradeCatalogTable.TryGet(upgradeId, out UpgradeCatalogTable.Entry entry)
            ? entry.DisplayName
            : upgradeId;
    }

    private static string DescribeNineLives()
    {
        int tier = NineLivesUpgrade.GetTier();
        if (tier <= 0)
            return null;

        NineLivesState state = NineLivesPatch.State;
        // The shield is sized from the ceiling the damage path actually enforces, which an
        // external health provider can raise, so the readout has to use the same figure or it
        // reports a full shield as partial.
        int capacity = MergedUpgradePatches.GetEffectiveMaxHealth();
        string shield = "Shield " + state.Shield + "/" + capacity;
        int rechargeSeconds = state.Shield < capacity
            ? Mathf.CeilToInt(Mathf.Max(0f, state.RechargeAt - Time.time))
            : 0;
        if (rechargeSeconds > 0)
            shield += " | recharge " + rechargeSeconds + "s";
        if (tier < 2)
            return shield;

        if (state.IsProtected(Time.time))
            return shield + " | death save active";
        return shield + (state.SaveUsed ? " | death save spent" : " | death save ready");
    }

    private static string DescribeLoneWolf()
    {
        if (Y4NGZUpgradeManager.GetExactLevel("lone_wolf") <= 0)
            return null;
        if (LoneWolfUpgrade.LoneWolfActive)
            return LoneWolfUpgrade.HomewardBoostActive ? "Lone Wolf active, homeward speed" : "Lone Wolf active";
        if (!LoneWolfUpgrade.Eligible)
            return "Lone Wolf inactive";

        return "Teammate within 10 m";
    }

    private static string DescribeBuddySystem()
    {
        if (!BuddySystemUpgrade.IsUnlocked())
            return null;

        int count = ForemanSupportPatch.SuppliedTeammateCount;
        string status = ForemanSupportPatch.IsBuddyAuraSuppliedByLocal
            ? (count == 1 ? "Aura on 1 teammate" : $"Aura on {count} teammates")
            : "No teammate within 15 m";
        return ForemanSupportPatch.IsBuddyAuraActiveForLocal
            ? status + ", receiving aura"
            : status;
    }

    private static string DescribeShadowStep()
    {
        if (!ShadowStepUpgrade.HasActiveAbility())
            return null;

        // One cloak per round, no cooldown.
        if (ShadowStepUpgrade.Cloak.IsCloaked)
            return "Cloak active | " + Mathf.CeilToInt(ShadowStepUpgrade.Cloak.Remaining(Time.time)) + "s";
        return ShadowStepUpgrade.Cloak.UsedThisRound ? "Cloak used this round" : "Cloak ready";
    }
}
