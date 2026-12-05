using GameNetcodeStuff;
using UnityEngine;

namespace Y4NGZUpgrades.Upgrades
{
    internal static class Y4NGZUpgradeState
    {
        /// <summary>
        /// The stored rank a native effect reads, or 0 while the resolved policy hides the row
        /// (#435). Every accessor below passes a catalog STABLE ID, never a display name: only an
        /// id can be asked for its mode, and an id passed verbatim never resolves to an imported
        /// Late Game Upgrades row through a colliding or normalized title. The mode is asked
        /// first so a hidden row stays inert even while its dormant ranks are still registered -
        /// in LGU-only mode that is every native row, whether or not it belongs to a family.
        ///
        /// Two dictionary lookups and no allocation; this is read from per-frame effect paths.
        /// </summary>
        internal static int GetTier(string id)
        {
            return Y4NGZUpgradeManager.ModeOf(id) == NativeFamilyMode.Hidden
                ? 0
                : Y4NGZUpgradeManager.GetExactLevel(id);
        }

        internal static bool GetActiveUpgrade(string id)
        {
            return GetTier(id) > 0;
        }

        /// <summary>
        /// True while this native family sells only its unique variant, so Late Game Upgrades
        /// supplies the overlapping effects and the rank <see cref="GetTier"/> reports is a
        /// unique rank rather than a full-native one (#435).
        /// </summary>
        internal static bool IsUniqueOnly(string id)
        {
            return Y4NGZUpgradeManager.ModeOf(id) == NativeFamilyMode.UniqueOnly;
        }

        /// <summary>
        /// Whether the rank this save has earned owns the effect that full-native rank
        /// <paramref name="originalRank"/> unlocked, in whichever record the row currently sells.
        /// An old rank is never faked: in unique-only mode the variant's milestone table answers,
        /// and a hidden family - or a rank the variant does not carry at all - owns nothing.
        ///
        /// Two dictionary lookups and no allocation; this is read from per-frame effect paths.
        /// </summary>
        internal static bool HasMilestone(string id, int originalRank)
        {
            switch (Y4NGZUpgradeManager.ModeOf(id))
            {
                case NativeFamilyMode.Full:
                    return Y4NGZUpgradeManager.GetExactLevel(id) >= originalRank;
                case NativeFamilyMode.UniqueOnly:
                    return NativeUpgradeFamilies.TryGet(id, out NativeUpgradeFamily family)
                        && family.UniqueVariant != null
                        && family.UniqueVariant.HasMilestone(Y4NGZUpgradeManager.GetExactLevel(id), originalRank);
                default:
                    return false;
            }
        }
    }

    internal static class NativeFistsUpgrade
    {
        public const string UPGRADE_ID = "lethal_hands_training";
        private const float TIER_1_DAMAGE = 0.5f;
        private const float TIER_2_DAMAGE = 1.0f;
        private const float TIER_3_DAMAGE = 1.5f;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);

        // F-INFRA/WP12 dead-code sweep: GetCurrentDamageMultiplier() was unreferenced - every
        // damage site resolves an explicit tier through GetDamageForTier so the server can
        // score a punch for an arbitrary client id.
        public static float GetDamageForTier(int tier)
        {
            switch (tier)
            {
                case 1: return TIER_1_DAMAGE;
                case 2: return TIER_2_DAMAGE;
                case 3: return TIER_3_DAMAGE;
                default: return 0f;
            }
        }
    }

    internal static class NineLivesUpgrade
    {
        // Preserve the purchased ID, config section, prices and existing icon.
        public const string UPGRADE_ID = "adrenaline_rush";
        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
        public static bool HasInsurance() => GetTier() >= 2;
    }

    // WP12 dead-code sweep (F-INFRA-13): ShoulderCheckUpgrade and SpatialAwarenessUpgrade are
    // gone along with ShoulderCheckPatch. Neither "Shoulder Check" nor "Spatial Awareness" is a
    // catalog id or display name, so GetExactLevel returned 0 forever and every gate downstream
    // was unreachable; "Spatial Awareness" was superseded by LightFeetUpgrade below.

    // F-SHADOW-10: EscapeReflexUpgrade lived on after "Escape Reflex" left the catalog, so
    // GetExactLevel("Escape Reflex") returned 0 forever while EscapeReflexPatch still installed
    // four Harmony patches and wrote movementSpeed every LateUpdate from dead code. The accessor
    // and its patch are gone; only the escape_reflex -> sixth_sense migration rule remains.

    internal static class LightFeetUpgrade
    {
        // Needed by UpgradeTierSync: the turret hold-fire is resolved host-side (F-INFRA-4).
        public const string UPGRADE_ID = "light_feet";
        public const int TIER_LIGHT_FEET = 1;
        public const int TIER_TURRET_DELAY = 2;
        public const int TIER_GROUNDED = 3;
        public const float TURRET_FIRE_DELAY_SECONDS = 2.5f;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
        public static bool HasTier(int requiredTier) => GetTier() >= requiredTier;
    }

    // WP12 dead-code sweep (F-INFRA-13): SalvagerUpgrade and PredatorInstinctUpgrade are gone
    // along with LastWillPatch, PredatorInstinctPatch and the PlayerControllerBPatch death-item
    // glow. "Salvager" and "Predator Instinct" are neither catalog ids nor display names, so
    // every gate they fed was permanently false.

    internal static class SixthSenseUpgrade
    {
        public const string UPGRADE_ID = "sixth_sense";
        public const float BASE_RANGE = 15f;
        public const float HAZARD_RANGE = 5f;
        public const float ITEM_RANGE = 10f;
        public const float ENEMY_RANGE = 15f;
        public const float REFRESH_INTERVAL = 0.25f;
        public const float OUTLINE_SECONDS = 0.60f;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
        public static bool ShowsItems() => GetTier() >= 2;
        public static bool ShowsEnemies() => GetTier() >= 3;
    }

    internal static class ShadowStepUpgrade
    {
        public const string UPGRADE_ID = "shadow_step";

        // One cloak per round; the owner's Update postfix drives it (ShadowStepPatch).
        public static readonly Effects.ShadowStepCloakState Cloak = new Effects.ShadowStepCloakState();
        public static bool IsInvisible => Cloak.IsCloaked;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);

        // F-SHADOW-17: this sits on the enemy-sight hot path; one level read per answer.
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
        public static bool HasActiveAbility() => GetTier() >= 1;
    }

    internal static class DeathboundUpgrade
    {
        // F-TECH-1: the host has to confirm a dying client actually owns Deathbound before it
        // spares their far-left slot, which means the tier has to travel through UpgradeTierSync.
        public const string UPGRADE_ID = "deathbound";
        public const int PROTECTED_SLOT_INDEX = 0;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
    }

    // WP12 dead-code sweep (F-INFRA-13): GlowInTheDarkUpgrade is gone along with
    // GlowInTheDarkPatch. "Night Vision" is neither a catalog id nor a display name, so the
    // round-start hook created no light and the whole feature was unreachable.

    internal static class ExtraSlotUpgrade
    {
        // Stable id, never the display name: LGU's Deeper Pockets is an imported row with the
        // same title, and it sells the two-handed allowance rather than hotbar slots (#435).
        public const string UPGRADE_ID = "extra_inventory_slot";

        /// <summary>Full-native rank that unlocked the second two-handed item.</summary>
        public const int TWO_HANDED_TIER = 3;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);

        /// <summary>
        /// Hotbar slot rank. Unchanged in both modes: the unique variant's three ranks are the
        /// same five/six/seven slots.
        /// </summary>
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);

        /// <summary>
        /// The native second two-handed allowance, which the unique variant drops entirely: in
        /// LGU-preferred mode that capacity is LGU Deeper Pockets' to sell.
        /// </summary>
        public static bool CanCarryTwoTwoHandedItems() =>
            !Y4NGZUpgradeState.IsUniqueOnly(UPGRADE_ID) && GetTier() >= TWO_HANDED_TIER;
    }

    internal static class PanicSlideUpgrade
    {
        // Keep this stable ID rather than a display name so the Escape Artist rename
        // preserves all existing purchase state.
        public const string UPGRADE_ID = "panic_slide";

        // Tier 1 slide tuning. Keep these grouped for playtest iteration.
        public const float COOLDOWN_SECONDS = 2.25f;
        public const float STAMINA_COST = 0.14f;
        public const float SLIDE_FORCE = 15.5f;
        public const float MIN_SPRINT_METER = 0.16f;
        public const float SLIDE_DURATION_SECONDS = 1.35f;
        public const float SLIDE_SUSTAIN_FORCE = 4.5f;
        public const float SLIDE_STEERING_DEGREES_PER_SECOND = 60f;
        public const float SLIDE_CAMERA_DIP = 0.5f;
        public const float SLIDE_CAMERA_ROLL_DEGREES = 7f;
        public const float SLIDE_CAMERA_DIP_IN_SECONDS = 0.15f;
        public const float SLIDE_CAMERA_DIP_OUT_SECONDS = 0.20f;
        // The single exit hold: the slide state timer and the slide animation session's exit both
        // read it, and the exit clips are 0.55 s long, the same as the hold. Both timers start in
        // the StartLocalExit frame and UpdateLocalSlide runs before SlideAnimationBridge.Tick, so
        // Crouch(false) runs before the session ends.
        public const float SLIDE_EXIT_ANIMATION_SECONDS = 0.55f;
        // A slide session whose exit has not begun this long after its start (its stop message was
        // lost) begins it; the session ends SLIDE_EXIT_ANIMATION_SECONDS later. SLIDE_DURATION_SECONDS + 0.6 s.
        public const float SLIDE_REMOTE_EXIT_TIMEOUT_SECONDS = 1.95f;
        // How long an observed slide body takes to ease off its ground pin and tilt once the slide ends.
        public const float REMOTE_SLIDE_PIN_RELEASE_SECONDS = 0.2f;
        public const float SLIDE_AIRBORNE_CANCEL_SECONDS = 0.35f;
        public const float SLIDE_MIN_SPEED_GRACE_SECONDS = 0.40f;
        public const float SLIDE_MIN_HORIZONTAL_SPEED = 2.5f;
        // F-ESCAPE-10: carry-weight penalty on the slide impulse, as
        // Clamp(BASE - (carryWeight - 1) * PENALTY_PER_UNIT, MIN, BASE) * SLIDE_FORCE.
        // The old 0.12 coefficient made "a heavy load weakens the slide" a 3-6% effect no
        // player could feel, and its 0.55 floor needed carryWeight 6.0 (unreachable). At 0.6
        // a realistic heavy four-slot loadout (carryWeight ~1.5-1.6) loses ~26-31% of the
        // impulse versus empty, and the floor is reached at carryWeight 1.92.
        public const float SLIDE_WEIGHT_BASE_MULTIPLIER = 1.15f;
        public const float SLIDE_WEIGHT_PENALTY_PER_CARRY_UNIT = 0.6f;
        public const float SLIDE_WEIGHT_MIN_MULTIPLIER = 0.6f;

        // Tier 2 mantle tuning.
        public const float MANTLE_RETRY_SECONDS = 0.05f;
        public const float MANTLE_COOLDOWN_SECONDS = 0.8f;
        public const float MANTLE_FORWARD_REACH = 1.35f;
        public const float MANTLE_MIN_LEDGE_HEIGHT = 0.95f;
        public const float MANTLE_MAX_LEDGE_HEIGHT = 3.0f;
        public const float MANTLE_TALL_THRESHOLD = 1.35f;
        public const float MANTLE_STAMINA_COST = 0.08f;
        // F-ESCAPE-8: the mantle charged 8% stamina without ever requiring it. Mirror the
        // slide's headroom (MIN_SPRINT_METER 0.16 against a 0.14 cost) so the cost is real.
        public const float MANTLE_MIN_SPRINT_METER = 0.10f;
        public const float MANTLE_ONE_METER_SECONDS = 0.667f;
        public const float MANTLE_TWO_METER_SECONDS = 1.3f;
        public const float MANTLE_CAMERA_DIP = 0.25f;
        public const float MANTLE_CAMERA_DIP_IN_SECONDS = 0.12f;
        public const float MANTLE_CAMERA_DIP_OUT_SECONDS = 0.18f;

        // Tier 3 air jump tuning. F-ESCAPE-14: the cost used to be a bare literal in
        // EscapeArtistDoubleJumpPatch, so the catalog's "8%" had no single source of truth.
        public const float AIR_JUMP_STAMINA_COST = 0.08f;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
        public static bool HasDoubleJump() => GetTier() >= 3;
    }

    internal static class TurretHackerUpgrade
    {
        public const string UPGRADE_ID = "turret_hacker";

        /// <summary>
        /// Wire id of the per-player Field Mechanic capability level in <c>UpgradeTierSync</c>
        /// (0-2, see <see cref="GetCapabilityLevel"/>). Ship Systems authorises a battery repair
        /// from the requesting player's published level, never from the host's own upgrade state.
        /// This is not a catalog row and has no save state (#435).
        /// </summary>
        public const string TURRET_HACK_CAPABILITY_ID = "turret_hack_capability";

        /// <summary>Ranks behind each effect (#806): rank 1 unlocks locked doors, rank 2 repairs the ship battery.</summary>
        public const int DOOR_TIER = 1;
        public const int BATTERY_REPAIR_TIER = 2;

        /// <summary>Hold-interact duration for the door unlock.</summary>
        public const float HACK_HOLD_SECONDS = 1.2f;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);

        /// <summary>
        /// The highest rank whose effect this save owns, or 0: 2 for the battery, 1 for doors.
        /// UpgradeTierSync publishes it so Ship Systems can authorise a battery repair for any
        /// player.
        /// </summary>
        public static int GetCapabilityLevel()
        {
            if (Y4NGZUpgradeState.HasMilestone(UPGRADE_ID, BATTERY_REPAIR_TIER))
                return BATTERY_REPAIR_TIER;
            return Y4NGZUpgradeState.HasMilestone(UPGRADE_ID, DOOR_TIER) ? DOOR_TIER : 0;
        }

        // Y4NGZShipSystems resolves this exact signature by reflection. Use the requesting
        // player's synced capability level, never the host's local upgrade state.
        public static bool CanRepairBatteries(PlayerControllerB player) =>
            player != null
            && Patches.UpgradeTierSync.GetTier(player.actualClientId, TURRET_HACK_CAPABILITY_ID) >= BATTERY_REPAIR_TIER;

        public static bool CanHackDoors() => GetTier() >= DOOR_TIER;
    }

    internal static class FieldOperationsUpgrade
    {
        public const string UPGRADE_ID = "field_operations";

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
    }

    internal static class CourierDroneUpgrade
    {
        public const string UPGRADE_ID = "courier_drone";
        public const float COMMAND_COOLDOWN_SECONDS = 3f;
        public const float PICKUP_RADIUS = 10f;
        // #701 S9: the drone carries light scrap only.
        public const float MAX_CARGO_WEIGHT_LB = 25f;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
    }

    internal static class BuddySystemUpgrade
    {
        public const string UPGRADE_ID = "buddy_system";
        private static readonly float[] RangeByTier = { 15f, 15f };
        private static readonly float[] BuffByTier = { 0.07f, 0.07f };

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
        public static float GetRange() => GetRange(GetTier());
        public static float GetRange(int tier) => tier <= 0 ? 0f : RangeByTier[Mathf.Clamp(tier - 1, 0, RangeByTier.Length - 1)];
        public static float GetBuff() => GetBuff(GetTier());
        public static float GetBuff(int tier) => tier <= 0 ? 0f : BuffByTier[Mathf.Clamp(tier - 1, 0, BuffByTier.Length - 1)];
    }

    internal static class PingUpgrade
    {
        public const string UPGRADE_ID = "ping";
        public const float COOLDOWN_SECONDS = 3f;
        public const float MARK_DURATION = 5f;
        public const float TARGET_RANGE = 80f;
        public const float ENEMY_DAMAGE_REDUCTION = 0.25f;
        public const float TEAMMATE_DAMAGE_REDUCTION = 0.25f;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
        public static bool CanMarkTeammates() => GetTier() >= 2;
    }

    internal static class CommandNetUpgrade
    {
        public const string UPGRADE_ID = "command_net";
        public const float DAMAGE_OUTLINE_SECONDS = 5f;
        public const float MINIMAP_RANGE_METERS = 80f;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
        public static bool HasVirtualWalkie() => GetTier() >= 1;
        public static bool HasDamageOutline() => GetTier() >= 2;
        public static bool HasMinimap() => GetTier() >= 3;
    }

    // F-FOREMAN-A-6: RallyCallUpgrade is gone. "Rally Call" resolved against neither an id nor a
    // display name in UpgradeCatalogTable, so IsUnlocked() was permanently false and every
    // consumer in ForemanSupportPatch was unreachable - while the failing name lookup allocated
    // ~150 strings per frame (F-FOREMAN-A-7).

    internal static class WorklightBeaconUpgrade
    {
        public const string UPGRADE_ID = "worklight_beacon";
        public const float THROW_FORCE = 28f;
        public const float LIFE_SECONDS = 180f;

        // F-FOREMAN-B-20: the host will not relay more than this many live beacons per thrower.
        public const int MAX_LIVE_BEACONS_PER_THROWER = 9;

        private static readonly int[] ChargesByTier = { 3, 5, 7 };
        private static readonly float[] IntensityByTier = { 12f, 18f, 26f };
        private static readonly float[] RangeByTier = { 10f, 13f, 17f };
        // F-FOREMAN-B-7: HDRP authors point lights in photometric units. The legacy
        // IntensityByTier numbers are raw Light.intensity and are only the fallback when
        // HDAdditionalLightData cannot be attached; these are the lumen equivalents.
        private static readonly float[] LumensByTier = { 1200f, 1800f, 2600f };

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
        public static int GetMaxCharges() => GetValue(ChargesByTier, GetTier());
        public static float GetIntensity(int tier) => GetValue(IntensityByTier, tier);
        public static float GetLumens(int tier) => GetValue(LumensByTier, tier);
        public static float GetRange(int tier) => GetValue(RangeByTier, tier);

        private static T GetValue<T>(T[] values, int tier)
        {
            if (values == null || values.Length == 0 || tier <= 0)
                return default;

            return values[Mathf.Clamp(tier - 1, 0, values.Length - 1)];
        }
    }

    internal static class InspireUpgrade
    {
        // F-FOREMAN-A-20: the host validates that a revive requester actually owns Inspire, which
        // needs the stable id for the UpgradeTierSync lookup.
        public const string UPGRADE_ID = "inspire";
        public const float REVIVE_RANGE = 7f;
        public const float REVIVE_CHANCE = 0.5f;
        public const float COOLDOWN_SECONDS = 5f;

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);
    }

    internal static class OverachieverUpgrade
    {
        // Keep this stable ID rather than a display name so the Overachiever rename
        // (and any future rename) preserves all existing purchase state. The id
        // "veteran" is load-bearing: the force_field -> veteran save migration depends on it.
        public const string UPGRADE_ID = "veteran";

        private static readonly int[] BonusTokensByTier = { 1, 2, 3 };

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);

        public static int GetBonusTokensPerRank() => GetBonusTokensForTier(GetTier());

        /// <summary>Per-rank token bonus at an explicit tier. Tier 0 (unowned) pays nothing.</summary>
        public static int GetBonusTokensForTier(int tier)
        {
            if (tier <= 0)
                return 0;

            return BonusTokensByTier[Mathf.Clamp(tier - 1, 0, BonusTokensByTier.Length - 1)];
        }

        /// <summary>Per-rank bonus at the highest tier; used by the economy margin audit.</summary>
        public static int MaxBonusTokensPerRank => BonusTokensByTier[BonusTokensByTier.Length - 1];
    }

    internal static class ChameleonUpgrade
    {
        public const string UPGRADE_ID = "chameleon";

        private static readonly float[] ExtraDetectionTimeByTier = { 0.15f, 0.30f, 0.50f };

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);

        /// <summary>Cameras take this factor times as long to detect the player (1.0 = vanilla).</summary>
        public static float GetDetectionTimeMultiplier() => GetDetectionTimeMultiplier(GetTier());

        public static float GetDetectionTimeMultiplier(int tier)
        {
            if (tier <= 0)
                return 1f;

            return 1f + ExtraDetectionTimeByTier[Mathf.Clamp(tier - 1, 0, ExtraDetectionTimeByTier.Length - 1)];
        }
    }

    internal static class ScavengerUpgrade
    {
        public const string UPGRADE_ID = "scavenger";

        private static readonly float[] BonusByTier = { 0.10f, 0.25f, 0.40f };

        public static bool IsUnlocked() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);
        public static int GetTier() => Y4NGZUpgradeState.GetTier(UPGRADE_ID);

        public static float GetAmmoMultiplier() => GetMultiplier(GetTier());

        private static float GetMultiplier(int tier)
        {
            if (tier <= 0)
                return 1f;

            return 1f + BonusByTier[Mathf.Clamp(tier - 1, 0, BonusByTier.Length - 1)];
        }
    }
}
