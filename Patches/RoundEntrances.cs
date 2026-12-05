using UnityEngine;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// The level's EntranceTeleports, read by the Command Net minimap, Sixth Sense and Lone Wolf.
    /// Entrances spawn with the level and do not move, so one scan serves every reader
    /// until StartOfRound changes, an entry is destroyed, or <see cref="Forget"/> runs at round start.
    /// A scan taken before this peer finished generating the level is dropped once it has, for a
    /// late joiner that never sees a round start. An empty scan is kept only while the ship is landed
    /// with its doors open, when every peer has generated the level; before that the entrances may
    /// not have spawned yet.
    /// </summary>
    internal static class RoundEntrances
    {
        private static EntranceTeleport[] _entrances;
        private static StartOfRound _round;
        private static bool _scannedBeforeLevelGenerated;

        /// <summary>The level's entrances in instance-id order (the FindObjectsOfType order), never null.</summary>
        internal static EntranceTeleport[] Get()
        {
            StartOfRound round = StartOfRound.Instance;
            EntranceTeleport[] entrances = _entrances;
            bool kept = entrances != null
                && _round == round
                && (entrances.Length > 0 || IsLanded(round))
                && !(_scannedBeforeLevelGenerated && IsLevelGenerated());
            for (int i = 0; kept && i < entrances.Length; i++)
            {
                if (entrances[i] == null)
                    kept = false;
            }

            if (kept)
                return entrances;

            return Scan();
        }

        private static EntranceTeleport[] Scan()
        {
            StartOfRound round = StartOfRound.Instance;
            EntranceTeleport[] entrances = Object.FindObjectsByType<EntranceTeleport>(FindObjectsSortMode.InstanceID);
            _entrances = entrances.Length > 0 || IsLanded(round) ? entrances : null;
            _round = round;
            _scannedBeforeLevelGenerated = !IsLevelGenerated();
            return entrances;
        }

        /// <summary>RoundLifecycle.RoundStarted: the first read of a round scans the generated level.</summary>
        internal static void Forget()
        {
            _entrances = null;
            _round = null;
        }

        // The doors open in StartOfRound.openingDoorsSequence, which starts once every peer has
        // generated the level, and close at the start of EndOfGame.
        private static bool IsLanded(StartOfRound round)
        {
            return round != null && !round.inShipPhase && round.shipDoorsEnabled;
        }

        // RoundManager.GenerateNewLevelClientRpc clears this and FinishGeneratingLevel sets it once
        // this peer's interior exists; a new lobby's RoundManager starts with it clear. A moon
        // without an interior returns before generating, so the flag stays clear there all round.
        private static bool IsLevelGenerated()
        {
            RoundManager roundManager = RoundManager.Instance;
            return roundManager != null && roundManager.dungeonCompletedGenerating;
        }
    }
}
