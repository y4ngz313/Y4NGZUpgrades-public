using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// #701 Pallbearer (Enforcer tier 1, owner-local, no UpgradeTierSync slot). While the held item
    /// is a carried body (<see cref="RagdollGrabbableObject"/>) the player may switch slots and grab
    /// a one-handed item, and the body's share of <c>carryWeight</c> stops slowing movement.
    /// The slot half lives in <see cref="ScannerTransporterPatch"/> (same scope mechanism as Deeper
    /// Pockets); this class owns the rules, the weight filter and the transpilers.
    /// </summary>
    [HarmonyPatch]
    internal static class PallbearerPatch
    {
        internal const string UPGRADE_ID = "pallbearer";

        private static readonly FieldInfo CarryWeightField = AccessTools.Field(typeof(PlayerControllerB), "carryWeight");
        private static readonly MethodInfo MovementCarryWeightMethod =
            AccessTools.Method(typeof(PallbearerPatch), nameof(MovementCarryWeight));

        private static int _excessFrame = -1;
        private static float _bodyExcess;
        private static float _totalExcess;

        internal static bool IsOwned() => Y4NGZUpgradeState.GetActiveUpgrade(UPGRADE_ID);

        /// <summary>The held body occupies one hand, so the other is free.</summary>
        internal static bool BodyFreesOneHand(bool owned, bool nativeSlotsEnabled, bool holdingBody)
            => owned && nativeSlotsEnabled && holdingBody;

        /// <summary>Two-handed grabs are never relaxed; the two-handed cap still forbids a third hand.</summary>
        internal static bool AllowsGrabWhileCarryingBody(bool bodyFreesOneHand, bool targetTwoHanded)
            => bodyFreesOneHand && !targetTwoHanded;

        /// <summary>
        /// Vanilla adds each grabbed item's (weight - 1) to carryWeight and clamps the running total
        /// to [1, 10]. Removing the bodies' proportional share of the excess equals the weight
        /// without the bodies whenever the total is not saturated (and under a uniform per-item
        /// excess multiplier, e.g. LGU Back Muscles); a body alone yields exactly 1f, the
        /// empty-handed value. When saturated at 10 it is an approximation that stays within
        /// [1, carryWeight].
        /// </summary>
        internal static float MovementWeight(float carryWeight, bool owned, float bodyExcess, float totalExcess)
        {
            if (!owned || carryWeight <= 1f || bodyExcess <= 0f || totalExcess <= 0f)
                return carryWeight;

            float fraction = bodyExcess >= totalExcess ? 1f : bodyExcess / totalExcess;
            return carryWeight - (carryWeight - 1f) * fraction;
        }

        internal static bool CanCarryBodyOneHanded(PlayerControllerB player)
        {
            if (player == null || !player.twoHanded || !LocalPlayerCheck.IsLocal(player))
                return false;

            return BodyFreesOneHand(
                IsOwned(),
                ExtraSlotManager.NativeSlotsEnabled,
                player.currentlyHeldObjectServer is RagdollGrabbableObject);
        }

        /// <summary>
        /// Called from the transpiled movement reads of <c>carryWeight</c> (stack: the float just
        /// loaded, then <c>ldarg.0</c>). The field is never written; HUD weight and every other
        /// reader still see the body.
        /// </summary>
        internal static float MovementCarryWeight(float carryWeight, PlayerControllerB player)
        {
            if (carryWeight <= 1f)
                return carryWeight;
            if (!ReferenceEquals(player, GameNetworkManager.Instance?.localPlayerController) || !IsOwned())
                return carryWeight;

            RefreshExcess(player);
            return MovementWeight(carryWeight, true, _bodyExcess, _totalExcess);
        }

        private static void RefreshExcess(PlayerControllerB player)
        {
            int frame = Time.frameCount;
            if (_excessFrame == frame)
                return;

            _excessFrame = frame;
            _bodyExcess = 0f;
            _totalExcess = 0f;

            if (player.ItemSlots != null)
            {
                for (int i = 0; i < player.ItemSlots.Length; i++)
                    AddExcess(player.ItemSlots[i]);
            }

            AddExcess(player.ItemOnlySlot);
        }

        private static void AddExcess(GrabbableObject item)
        {
            if (item == null || item.itemProperties == null)
                return;

            float excess = item.itemProperties.weight - 1f;
            if (excess <= 0f)
                return;

            _totalExcess += excess;
            if (item is RagdollGrabbableObject)
                _bodyExcess += excess;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "Update")]
        [HarmonyTranspiler]
        [HarmonyPriority(Priority.Last)]
        private static IEnumerable<CodeInstruction> UpdateTranspiler(IEnumerable<CodeInstruction> instructions)
            => FilterOwnCarryWeightReads(instructions, "Update", 3);

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyTranspiler]
        [HarmonyPriority(Priority.Last)]
        private static IEnumerable<CodeInstruction> LateUpdateTranspiler(IEnumerable<CodeInstruction> instructions)
            => FilterOwnCarryWeightReads(instructions, "LateUpdate", 1);

        /// <summary>
        /// Inserts the filter call AFTER each own-instance <c>ldfld carryWeight</c> (previous
        /// instruction <c>ldarg.0</c>; other-player reads load a local first). The ldfld is never
        /// replaced, removed or relabeled: LGU (MoreShipUpgrades) transpiles the same Update and
        /// LateUpdate reads by finding that ldfld and inserting its own call after it, and
        /// Priority.Last runs this after normal-priority transpilers.
        /// </summary>
        internal static IEnumerable<CodeInstruction> FilterOwnCarryWeightReads(
            IEnumerable<CodeInstruction> instructions,
            string methodName,
            int expectedSites)
        {
            List<CodeInstruction> result = new List<CodeInstruction>();
            CodeInstruction previous = null;
            int sites = 0;

            foreach (CodeInstruction instruction in instructions)
            {
                result.Add(instruction);
                if (instruction.LoadsField(CarryWeightField)
                    && previous != null
                    && previous.IsLdarg(0))
                {
                    result.Add(new CodeInstruction(OpCodes.Ldarg_0));
                    result.Add(new CodeInstruction(OpCodes.Call, MovementCarryWeightMethod));
                    sites++;
                }

                previous = instruction;
            }

            if (sites != expectedSites)
            {
                Plugin.Log?.LogWarning(
                    $"PallbearerPatch: PlayerControllerB.{methodName} carryWeight read sites = {sites}, expected {expectedSites}; "
                    + "the body weight filter may be incomplete.");
            }

            return result;
        }
    }
}
