using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Y4NGZUpgrades.Gui;

/// <summary>
/// Numbered copy for the imported Late Game Upgrades rows. An imported row's per-level magnitudes
/// are Late Game Upgrades settings, so the row's <c>"Description: ...\nLevel N: ..."</c> block is
/// generated here from the values its own effect code reads, and <see cref="UpgradeLevelCopy"/>
/// parses it for the inspector. One-rank rows whose summary states the whole effect emit only the
/// summary line.
///
/// Unity-free and reflection-free: the caller supplies a reader over the upgrade's live
/// configuration object (members named as LGU declares them, list slots as <c>Name[i]</c>). Any
/// missing member, non-number or non-finite value makes <see cref="TryDescribe"/> return false and
/// the caller keeps the static row copy.
///
/// Late Game Upgrades 3.14.1 has formula bugs. A row whose levels all work but differ from LGU's
/// own text shows the true numbers only when <c>quirkAccurate</c> is set (the exact version
/// verified); any other version gets LGU's nominal formula. A row with a dead level or clause
/// lists what LGU advertises for the whole row so its levels stay monotonic. No line ever claims
/// a level does nothing.
/// </summary>
internal static class LguLevelCopy
{
    /// <summary>Reads one configuration member's live value; false when it does not exist.</summary>
    internal delegate bool ValueReader(string member, out object value);

    private const double VanillaMovementSpeed = 4.6;
    private const double VanillaJumpForce = 13;
    private const double VanillaClimbSpeed = 4;
    private const double VanillaAirSeconds = 12;
    private const double VanillaCrouchDivisor = 1.5;
    private const int VanillaStingDamage = 10;
    private const int VanillaRegenCap = 20;
    private const double HollowPointReferenceDamage = 5;

    /// <param name="incomingFirearmResistance">
    /// Bullet Resistance also reduces the firearm hits Better Armory resolves for this player, so
    /// its copy speaks of firearms rather than only turrets and shotguns.
    /// </param>
    internal static bool TryDescribe(
        string upgradeId,
        int levels,
        bool quirkAccurate,
        bool incomingFirearmResistance,
        ValueReader read,
        out string text)
    {
        text = null;
        if (string.IsNullOrEmpty(upgradeId) || levels < 1 || read == null)
            return false;

        var values = new Values(read);
        var lines = new string[levels];
        string description = Compose(
            upgradeId,
            levels,
            quirkAccurate,
            incomingFirearmResistance,
            values,
            lines);
        if (description == null || !values.Valid)
            return false;

        bool summaryOnly = levels == 1 && string.IsNullOrEmpty(lines[0]);
        var builder = new StringBuilder("Description: ").Append(description);
        if (!summaryOnly)
        {
            for (int level = 1; level <= levels; level++)
            {
                string line = lines[level - 1];
                if (string.IsNullOrWhiteSpace(line)
                    || line.IndexOf("no effect", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }

                builder.Append("\nLevel ").Append(level.ToString(CultureInfo.InvariantCulture))
                    .Append(": ").Append(line);
            }
        }

        string composed = builder.ToString();
        if (!RoundTrips(composed, description, lines, summaryOnly))
            return false;

        text = composed;
        return true;
    }

    /// <summary>
    /// The generated block must survive the parser unchanged: the description may not read as a
    /// level line, and no effect may lose a leading token to the price stripper.
    /// </summary>
    private static bool RoundTrips(string composed, string description, string[] lines, bool summaryOnly)
    {
        Dictionary<int, string> parsed = UpgradeLevelCopy.ExtractLevelEffects(
            composed, string.Empty, lines.Length, out string lore);
        int expectedLevels = summaryOnly ? 0 : lines.Length;
        if (parsed.Count != expectedLevels
            || !string.Equals(
                UpgradeLevelCopy.CleanDescriptionText(lore),
                UpgradeLevelCopy.CleanDescriptionText(description),
                StringComparison.Ordinal))
        {
            return false;
        }

        for (int level = 1; level <= expectedLevels; level++)
        {
            if (!parsed.TryGetValue(level, out string effect)
                || !string.Equals(effect, UpgradeLevelCopy.CleanEffectText(lines[level - 1]), StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Fills one line per level and returns the description, or null for an unknown row.</summary>
    private static string Compose(
        string id,
        int levels,
        bool quirkAccurate,
        bool incomingFirearmResistance,
        Values v,
        string[] lines)
    {
        switch (id)
        {
            // - Enforcer -
            case "lgu_back_muscles":
                return BackMuscles(v, lines);
            case "lgu_stimpack":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i =>
                {
                    double add = start + i * step;
                    return $"+{N(add)} max health ({N(100 + add)} total)";
                });
                return "Increases your maximum health.";
            }
            case "lgu_protein_powder":
            {
                // Advertised row: LGU 3.14.1 never rolls the crit, but LGU sells it for the top
                // level, so the whole row lists what LGU advertises.
                double start = v.Num("InitialEffects[0]"), step = v.Num("IncrementalEffects[0]");
                double crit = v.Num("InitialSecondEffects[0]") * 100;
                Fill(lines, i =>
                {
                    string force = $"+{N(start + i * step)} melee damage";
                    return i == levels - 1 && crit > 0
                        ? $"{force}; {P(crit)} instant-kill chance"
                        : force;
                });
                return "Increases melee damage with shovels, signs and kitchen knives.";
            }
            case "lgu_deeper_pockets":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"{N(1 + start + i * step)} two-handed items");
                return "Carry more two-handed items at once.";
            }
            case "lgu_explosion_resistance":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"-{P(Clamp(start + i * step, 0, 100))} explosion damage");
                return "Reduces damage taken from explosions.";
            }
            case "lgu_bullet_resistance":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"-{P(Clamp(start + i * step, 0, 100))} bullet damage");
                return incomingFirearmResistance
                    ? "Reduces damage from turret and firearm bullets."
                    : "Reduces damage from turret and shotgun bullets.";
            }
            case "lgu_hollow_point":
            {
                // The percentage Better Armory applies: GetHollowPointDamageBoost(5) / 5.
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{P((start + i * step) / HollowPointReferenceDamage * 100)} firearm damage");
                return "Increases damage dealt by your firearms.";
            }
            case "lgu_long_barrel":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{P(start + i * step)} firearm range");
                return "Increases firearm range and effective damage distance.";
            }
            case "lgu_sleight_of_hand":
            {
                // LGU 3.14.1 scales each reload wait by (1 - X/200), which Better Armory applies
                // too, so the time cut holds for every firearm.
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => quirkAccurate
                    ? $"-{P(Clamp((start + i * step) / 2, 0, 100))} reload time"
                    : $"+{P(start + i * step)} reload speed");
                return "Reloads firearms faster.";
            }
            case "lgu_silver_bullets":
                return OneLevel(levels, lines, string.Empty, "Your firearms can kill the Ghost Girl.");

            // - Ghost -
            case "lgu_running_shoes":
            {
                // Advertised row: the top-level footstep reduction never fires in LGU 3.14.1.
                double start = v.Num("InitialEffects[0]"), step = v.Num("IncrementalEffects[0]");
                double noise = v.Num("InitialEffects[1]");
                Fill(lines, i =>
                {
                    double add = start + i * step;
                    string speed = $"+{W(add / VanillaMovementSpeed * 100)}% speed";
                    return i == levels - 1 && noise > 0
                        ? $"{speed}; -{N(noise)}m footstep range"
                        : speed;
                });
                return noise > 0
                    ? "Increases your movement speed and quiets footsteps at max rank."
                    : "Increases your movement speed.";
            }
            case "lgu_strong_legs":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{W((start + i * step) / VanillaJumpForce * 100)}% jump height");
                return "Increases your jump height.";
            }
            case "lgu_bigger_lungs":
                return BiggerLungs(quirkAccurate, v, lines);
            case "lgu_carbon_kneejoints":
                return CarbonKneejoints(quirkAccurate, v, lines);
            case "lgu_hiking_boots":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i =>
                {
                    double less = Clamp(start + i * step, 0, 100);
                    return less >= 100 ? "No uphill slowdown" : $"-{P(less)} uphill slowdown";
                });
                return "Reduces movement slowdown on uphill slopes.";
            }
            case "lgu_reinforced_boots":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"-{P(Clamp(start + i * step, 0, 100))} fall and crash damage");
                return "Reduces damage from falls and jetpack crashes.";
            }
            case "lgu_rubber_boots":
            {
                // Advertised row: lists LGU's configured slowdown percentages directly.
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"-{P(Clamp(start + i * step, 0, 100))} water and quicksand slowdown");
                return "Reduces movement slowdown in water and quicksand.";
            }
            case "lgu_traction_boots":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{P(start + i * step)} traction");
                return "Increases traction for sharper turns and faster stops.";
            }
            case "lgu_climbing_gloves":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{W((start + i * step) / VanillaClimbSpeed * 100)}% climb speed");
                return "Climb ladders faster.";
            }
            case "lgu_oxygen_canisters":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i =>
                {
                    double less = Clamp(start + i * step, 0, 100);
                    return less >= 100
                        ? "Unlimited breath"
                        : $"{N1(VanillaAirSeconds / (1 - less / 100))}s breath (base 12s)";
                });
                return "Hold your breath longer underwater.";
            }
            case "lgu_clay_glasses":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{N(start + i * step)}m spotting range");
                return "Spot the Clay Surgeon from farther away.";
            }

            // - Technician -
            case "lgu_better_scanner":
                return BetterScanner(levels, v, lines);
            case "lgu_quick_hands":
            {
                // Advertised row: LGU 3.14.1 truncates the multiplier, so lower levels do nothing.
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{P(start + i * step)} interaction speed");
                return "Speeds up hold interactions on objects.";
            }
            case "lgu_mechanical_arms":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{N(start + i * step)}m reach");
                return "Grab items and use interactables from farther away.";
            }
            case "lgu_lithium_batteries":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"-{P(Clamp(start + i * step, 0, 100))} battery drain");
                return "Battery-powered items you use drain slower.";
            }
            case "lgu_nv_headset_batteries":
                return NightVision(v, lines);
            case "lgu_locksmith":
                return OneLevel(levels, lines, string.Empty, "Pick locked doors by hand with a pin minigame.");
            case "lgu_aluminium_coils":
            {
                double difficulty = v.Num("InitialEffects[0]"), difficultyStep = v.Num("IncrementalEffects[0]");
                double cooldown = v.Num("InitialEffects[1]"), cooldownStep = v.Num("IncrementalEffects[1]");
                double stun = v.Num("InitialSecondEffects[0]"), stunStep = v.Num("IncrementalSecondEffects[0]");
                double range = v.Num("InitialSecondEffects[1]"), rangeStep = v.Num("IncrementalSecondEffects[1]");
                Fill(lines, i =>
                    $"+{N(range + i * rangeStep)}m range, +{N(stun + i * stunStep)}s stun, "
                    + $"-{P(Clamp(difficulty + i * difficultyStep, 0, 100))} difficulty, "
                    + $"-{P(Clamp(cooldown + i * cooldownStep, 0, 100))} cooldown");
                return "Improves zap gun range, stun time, control and cooldown.";
            }
            case "lgu_jet_fuel":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{P(start + i * step)} jetpack acceleration");
                return "Increases jetpack flight acceleration.";
            }
            case "lgu_jetpack_thrusters":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{P(start + i * step)} jetpack top speed");
                return "Increases jetpack top flight speed.";
            }

            // - Foreman -
            case "lgu_beekeeper":
            {
                // LGU works in float and truncates to int: (int)(10 * (0.64 - 0.15i)).
                float start = (float)v.Num("InitialEffects[0]"), step = (float)v.Num("IncrementalEffects[0]");
                double hive = v.Num("InitialEffects[1]");
                double bonus = (hive - 1) * 100;
                Fill(lines, i =>
                {
                    int sting = Math.Max(0, Math.Min(VanillaStingDamage,
                        (int)(VanillaStingDamage * (start - i * step))));
                    string damage = $"{sting} sting damage (base {VanillaStingDamage})";
                    return i == levels - 1 && bonus > 0
                        ? $"{damage}; +{P(bonus)} hive value"
                        : damage;
                });
                return bonus > 0
                    ? "Reduces bee and hornet sting damage and raises hive value at max rank."
                    : "Reduces bee and hornet sting damage.";
            }
            case "lgu_medical_nanobots":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i =>
                    $"Heal up to {VanillaRegenCap + (int)(VanillaRegenCap * (start + i * step) / 100)} HP (base {VanillaRegenCap})");
                return "Raises the health limit for natural healing.";
            }
            case "lgu_effective_bandaids":
            {
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"{N(1 + start + i * step)} HP per tick (base 1)");
                return "Restores more health per natural healing tick.";
            }
            case "lgu_walkie_gps":
                return OneLevel(levels, lines, string.Empty, "Shows your position and the time while holding a walkie-talkie.");
            case "lgu_sick_beats":
                return SickBeats(levels, v, lines);
            case "lgu_tzp_buffer":
            {
                double buff = v.Num("InitialEffects[0]"), buffStep = v.Num("IncrementalEffects[0]");
                double relief = v.Num("InitialEffects[1]"), reliefStep = v.Num("IncrementalEffects[1]");
                Fill(lines, i =>
                    $"+{P(buff + i * buffStep)} TZP effect, -{P(Clamp(relief + i * reliefStep, 0, 100))} side effects");
                return "Boosts TZP-Inhalant benefits and reduces its side effects.";
            }
            case "lgu_weed_genetic_manipulation":
            {
                // Advertised row: LGU 3.14.1 clamps the first level to no change.
                double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
                Fill(lines, i => $"+{P(start + i * step)} Weed Killer effectiveness");
                return "Makes Weed Killer clear plants faster.";
            }
            case "lgu_fedora_suit":
                return OneLevel(levels, lines, string.Empty, "Butlers leave you alone when you are by yourself.");
            default:
                return null;
        }
    }

    private static string BackMuscles(Values v, string[] lines)
    {
        double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
        string mode = v.Text("AlternativeMode");
        Func<double, string> line;
        string description;
        switch (mode)
        {
            case "ReduceWeight":
                line = less => $"-{P(less)} carried weight";
                description = "Carry items with less weight.";
                break;
            case "ReduceCarryInfluence":
                line = less => $"-{P(less)} weight slowdown";
                description = "Carry heavy items with less slowdown.";
                break;
            case "ReduceCarryStrain":
                line = less => $"-{P(less)} weight stamina drain";
                description = "Carry heavy items with less stamina drain.";
                break;
            default:
                return null;
        }

        Fill(lines, i => line(Clamp((1 - (start - i * step)) * 100, 0, 100)));
        return description;
    }

    private static string BiggerLungs(bool quirkAccurate, Values v, string[] lines)
    {
        double sprint = v.Num("InitialEffects[0]"), sprintStep = v.Num("IncrementalEffects[0]");
        double regen = v.Num("InitialEffects[1]"), regenStep = v.Num("IncrementalEffects[1]");
        double jump = v.Num("InitialEffects[2]"), jumpStep = v.Num("IncrementalEffects[2]");
        double regenLevel = v.Num("StaminaRegenerationLevel"), jumpLevel = v.Num("JumpReductionLevel");
        bool anyRegen = false, anyJump = false;
        Fill(lines, i =>
        {
            int level = i + 1;
            if (level >= regenLevel)
            {
                // LGU 3.14.1 multiplies by |i - level - 1| where it means |i - (level - 1)|.
                double factor = quirkAccurate
                    ? regen + regenStep * Math.Abs(i - regenLevel - 1)
                    : regen + regenStep * (level - regenLevel);
                if (Math.Abs((Clamp(factor, 0, 10) - 1) * 100) >= 0.05)
                    anyRegen = true;
            }

            if (level >= jumpLevel)
            {
                double factor = quirkAccurate
                    ? jump - jumpStep * Math.Abs(i - jumpLevel - 1)
                    : jump - jumpStep * (level - jumpLevel);
                if (Math.Abs((1 - Clamp(factor, 0, 10)) * 100) >= 0.05)
                    anyJump = true;
            }

            return $"+{N(sprint + i * sprintStep)}s sprint";
        });

        var parts = new List<string> { "sprint time" };
        if (anyRegen) parts.Add("stamina recovery");
        if (anyJump) parts.Add("jump efficiency");
        return "Increases " + JoinList(parts) + ".";
    }

    private static string CarbonKneejoints(bool quirkAccurate, Values v, string[] lines)
    {
        double start = v.Num("InitialEffect"), step = v.Num("IncrementalEffect");
        if (!quirkAccurate)
        {
            Fill(lines, i => $"-{P(Clamp(start + i * step, 0, 100))} crouch slowdown");
            return "Move faster while crouching.";
        }

        // LGU 3.14.1 rewrites vanilla's crouch divisor 1.5 to 1.5 + 0.5 * (1 - m), so everyone
        // with Late Game Upgrades crouches at 50% and the upgrade recovers only part of it.
        Fill(lines, i =>
        {
            double reduction = Clamp((start + i * step) / 100, 0, 1);
            double speed = 100 / (VanillaCrouchDivisor + (1 - reduction) * (VanillaCrouchDivisor - 1));
            return $"{W(speed)}% walk speed while crouching";
        });
        return "Move faster while crouching.";
    }

    private static string BetterScanner(int levels, Values v, string[] lines)
    {
        if (levels > 3)
            return null;

        double node = v.Num("NodeRangeIncrease"), outside = v.Num("OutsideNodesRangeIncrease");
        bool enemies = v.Flag("SeeEnemiesThroughWalls");
        string[] authored =
        {
            $"+{N(node)}m scan range; +{N(outside)}m ship and entrance",
            "Terminal scan commands (players, enemies, scrap, hives, doors)",
            enemies ? "Scan scrap and enemies through walls" : "Scan scrap through walls"
        };
        Array.Copy(authored, lines, levels);

        var parts = new List<string> { "Extends scan range" };
        if (levels >= 2) parts.Add("adds terminal scan commands");
        if (levels >= 3) parts.Add("scans through walls");
        return JoinList(parts) + ".";
    }

    private static string NightVision(Values v, string[] lines)
    {
        double charge = v.Num("InitialEffects[0]"), chargeStep = v.Num("IncrementalEffects[0]");
        double regen = v.Num("InitialEffects[1]"), regenStep = v.Num("IncrementalEffects[1]");
        double drain = v.Num("InitialEffects[2]"), drainStep = v.Num("IncrementalEffects[2]");
        double rangeStep = v.Num("IncrementalEffects[3]"), brightnessStep = v.Num("IncrementalEffects[4]");
        Fill(lines, i =>
        {
            // The battery terms scale with the owned level (i + 1); range and brightness with i.
            int level = i + 1;
            double capacity = charge + level * chargeStep;
            double use = drain - level * drainStep;
            double refill = regen + level * regenStep;
            var line = new StringBuilder(use > 0
                ? $"{N1(capacity / use)}s run"
                : "Unlimited run");
            if (refill > 0)
                line.Append(", ").Append(N1(capacity / refill)).Append("s recharge");
            if (Math.Abs(i * rangeStep) > 0)
                line.Append("; ").Append(SignedNumber(i * rangeStep)).Append(" range");
            if (Math.Abs(i * brightnessStep) > 0)
                line.Append("; ").Append(SignedNumber(i * brightnessStep)).Append(" brightness");
            return line.ToString();
        });

        return "Night vision goggles last longer and recharge faster.";
    }

    private static string SickBeats(int levels, Values v, string[] lines)
    {
        double radius = v.Num("Radius");
        var clauses = new List<string>();
        if (v.Flag("EnableSpeed"))
            clauses.Add($"+{N(v.Num("SpeedBoost"))} speed");
        if (v.Flag("EnableDamage"))
            clauses.Add($"+{N(v.Num("DamageBoost"))} melee");
        if (v.Flag("EnableDefense"))
            clauses.Add($"{Signed((v.Num("DefenseBoost") - 1) * 100)} damage taken");
        if (v.Flag("EnableStaminaRegen"))
            clauses.Add($"{Signed((v.Num("StaminaRegenBoost") - 1) * 100)} stamina regen");
        if (clauses.Count == 0)
            return null;

        return OneLevel(levels, lines, $"Within {N(radius)}m: {string.Join(", ", clauses)}",
            "Nearby boombox or Cruiser radio music grants buffs.");
    }

    private static string OneLevel(int levels, string[] lines, string line, string description)
    {
        if (levels != 1)
            return null;
        lines[0] = line;
        return description;
    }

    private static void Fill(string[] lines, Func<int, string> line)
    {
        for (int i = 0; i < lines.Length; i++)
            lines[i] = line(i);
    }

    private static string JoinList(List<string> parts)
    {
        if (parts.Count == 1)
            return parts[0];
        return string.Join(", ", parts.GetRange(0, parts.Count - 1)) + " and " + parts[parts.Count - 1];
    }

    private static double Clamp(double value, double min, double max) =>
        value < min ? min : value > max ? max : value;

    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string N1(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
    private static string W(double value) => Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
    private static string P(double percent) => N1(percent) + "%";
    private static string Signed(double percent) => (percent >= 0 ? "+" : "-") + P(Math.Abs(percent));
    private static string SignedNumber(double value) => (value >= 0 ? "+" : "-") + N(Math.Abs(value));

    /// <summary>Typed access over the reader; any miss or non-finite value poisons the row.</summary>
    private sealed class Values
    {
        private readonly ValueReader _read;

        internal Values(ValueReader read) { _read = read; }

        internal bool Valid { get; private set; } = true;

        internal double Num(string member)
        {
            if (_read(member, out object value) && value is IConvertible convertible
                && !(value is bool) && !(value is string) && !(value is Enum))
            {
                double number = convertible.ToDouble(CultureInfo.InvariantCulture);
                if (!double.IsNaN(number) && !double.IsInfinity(number))
                    return number;
            }

            Valid = false;
            return 0;
        }

        internal bool Flag(string member)
        {
            if (_read(member, out object value) && value is bool flag)
                return flag;
            Valid = false;
            return false;
        }

        internal string Text(string member)
        {
            if (_read(member, out object value) && value != null)
                return value.ToString();
            Valid = false;
            return string.Empty;
        }
    }
}
