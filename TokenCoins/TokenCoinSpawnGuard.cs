using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>
    /// Keeps coins out of vanilla's single-item day. <c>RoundManager.SpawnScrapInLevel</c> (host only)
    /// sometimes picks one entry of the moon's scrap pool and spawns every scrap as that item at a
    /// clamped 50-170 value; a coin entry passes its rarity test, which would fill the level with
    /// zero-credit coins. Right after that pick, before the scrap list is built, the transpiler
    /// inserts <c>num3 = SingleItemOrNone(this, num3)</c>, so a coin pick becomes a normal day and
    /// every other pick is untouched. Vanilla's random calls are unchanged.
    /// </summary>
    [HarmonyPatch]
    internal static class TokenCoinSpawnGuard
    {
        private static readonly ConstructorInfo ScrapListConstructor =
            AccessTools.Constructor(typeof(List<Item>), Type.EmptyTypes);

        private static readonly MethodInfo GuardMethod =
            AccessTools.Method(typeof(TokenCoinSpawnGuard), nameof(SingleItemOrNone));

        [HarmonyPatch(typeof(RoundManager), nameof(RoundManager.SpawnScrapInLevel))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> SpawnScrapInLevel_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var matcher = new CodeMatcher(instructions);

            // int num3 = -1; the first -1 the method stores is the single-item index.
            matcher.MatchForward(false, new CodeMatch(OpCodes.Ldc_I4_M1), new CodeMatch(instruction => instruction.IsStloc()));
            if (matcher.IsInvalid)
                return NotApplied(matcher, "no 'int num3 = -1' store");
            CodeInstruction indexStore = matcher.InstructionAt(1);
            int indexSlot = LocalSlot(indexStore);

            // List<Item> ScrapToSpawn = new List<Item>(); the first statement after the pick.
            matcher.MatchForward(false, new CodeMatch(OpCodes.Newobj, ScrapListConstructor));
            if (matcher.IsInvalid)
                return NotApplied(matcher, "no 'new List<Item>()' after it");
            int insertAt = matcher.Pos;

            // The later 'num3 != -1' tests prove the store is the single-item index.
            List<CodeInstruction> codes = matcher.Instructions();
            bool indexTestedLater = false;
            for (int i = insertAt; i < codes.Count - 1 && !indexTestedLater; i++)
            {
                indexTestedLater = codes[i].IsLdloc()
                    && LocalSlot(codes[i]) == indexSlot
                    && codes[i + 1].opcode == OpCodes.Ldc_I4_M1;
            }
            if (indexSlot < 0 || !indexTestedLater)
                return NotApplied(matcher, "the -1 store is not the index the scrap loop tests");

            var load = new CodeInstruction(OpCodes.Ldarg_0);
            load.MoveLabelsFrom(matcher.Instruction);
            matcher.Insert(
                load,
                LoadFrom(indexStore),
                new CodeInstruction(OpCodes.Call, GuardMethod),
                new CodeInstruction(indexStore.opcode, indexStore.operand));
            return matcher.InstructionEnumeration();
        }

        /// <summary>The single-item index to use: -1, a normal day, when vanilla picked a coin entry.</summary>
        internal static int SingleItemOrNone(RoundManager round, int index)
        {
            if (index == -1)
                return index;

            try
            {
                List<SpawnableItemWithRarity> pool = round.currentLevel != null ? round.currentLevel.spawnableScrap : null;
                Item item = pool != null && index >= 0 && index < pool.Count && pool[index] != null
                    ? pool[index].spawnableItem
                    : null;
                bool coin = item != null && item.spawnPrefab != null && item.spawnPrefab.TryGetComponent(out TokenCoin _);
                int result = TokenCoinRules.SingleItemDayIndex(index, coin);
                if (result != index)
                {
                    Plugin.Log?.LogInfo(
                        $"[Y4NGZUpgrades.TokenCoins] Single-item day picked {item.itemName}; the day spawns normal scrap instead; " +
                        "coins never fill a level.");
                }
                return result;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades.TokenCoins] Single-item day check failed: {e.Message}; vanilla's pick stands; check the moon's scrap pool.");
                return index;
            }
        }

        private static IEnumerable<CodeInstruction> NotApplied(CodeMatcher matcher, string reason)
        {
            Plugin.Log?.LogWarning(
                $"[Y4NGZUpgrades.TokenCoins] Single-item day guard not applied ({reason}); a single-item day can pick a coin; " +
                "check mods that transpile RoundManager.SpawnScrapInLevel.");
            return matcher.Start().InstructionEnumeration();
        }

        private static int LocalSlot(CodeInstruction instruction)
        {
            OpCode op = instruction.opcode;
            if (op == OpCodes.Stloc_0 || op == OpCodes.Ldloc_0) return 0;
            if (op == OpCodes.Stloc_1 || op == OpCodes.Ldloc_1) return 1;
            if (op == OpCodes.Stloc_2 || op == OpCodes.Ldloc_2) return 2;
            if (op == OpCodes.Stloc_3 || op == OpCodes.Ldloc_3) return 3;
            switch (instruction.operand)
            {
                case LocalBuilder local: return local.LocalIndex;
                case byte index: return index;
                case short index: return index;
                case ushort index: return index;
                case int index: return index;
                default: return -1;
            }
        }

        private static CodeInstruction LoadFrom(CodeInstruction store)
        {
            OpCode op = store.opcode;
            if (op == OpCodes.Stloc_0) return new CodeInstruction(OpCodes.Ldloc_0);
            if (op == OpCodes.Stloc_1) return new CodeInstruction(OpCodes.Ldloc_1);
            if (op == OpCodes.Stloc_2) return new CodeInstruction(OpCodes.Ldloc_2);
            if (op == OpCodes.Stloc_3) return new CodeInstruction(OpCodes.Ldloc_3);
            return new CodeInstruction(op == OpCodes.Stloc_S ? OpCodes.Ldloc_S : OpCodes.Ldloc, store.operand);
        }
    }
}
