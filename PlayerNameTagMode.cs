using System.Collections.Generic;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Client-local crewmate nametag presentation mode (<c>D8</c>).
    /// </summary>
    internal enum PlayerNameTagMode
    {
        /// <summary>Custom orbit rank + username tags in orbit, and vanilla look-at billboards on moons.</summary>
        OrbitRankAndHover = 0,

        /// <summary>Disables custom orbit rank tags; leaves vanilla look-at billboards active everywhere.</summary>
        VanillaHoverOnly = 1,

        /// <summary>Hides all player nametags: disables orbit rank tags and suppresses vanilla billboards everywhere.</summary>
        Off = 2
    }

    /// <summary>
    /// Unity-free rules, legacy bool migration, and live preview state for <see cref="PlayerNameTagMode"/>.
    /// </summary>
    internal static class PlayerNameTagRules
    {
        internal const PlayerNameTagMode Default = PlayerNameTagMode.OrbitRankAndHover;

        internal static readonly IReadOnlyList<string> Options = new[]
        {
            "Orbit Rank + Hover",
            "Vanilla Hover Only",
            "Off"
        };

        internal static PlayerNameTagMode Normalize(int raw)
        {
            return raw >= (int)PlayerNameTagMode.OrbitRankAndHover && raw <= (int)PlayerNameTagMode.Off
                ? (PlayerNameTagMode)raw
                : Default;
        }

        internal static PlayerNameTagMode MigrateLegacyBool(bool showOrbitNameTags)
        {
            return showOrbitNameTags
                ? PlayerNameTagMode.OrbitRankAndHover
                : PlayerNameTagMode.VanillaHoverOnly;
        }

        internal static bool ShowsOrbitRankTags(PlayerNameTagMode mode, bool inOrbit)
        {
            return inOrbit && mode == PlayerNameTagMode.OrbitRankAndHover;
        }

        internal static bool SuppressesAllVanillaBillboards(PlayerNameTagMode mode)
        {
            return mode == PlayerNameTagMode.Off;
        }

        internal static bool PublishesLocalOrbitRank(PlayerNameTagMode mode, bool inOrbit)
        {
            // Outbound rank sync in orbit is independent of local display preference: hiding local
            // nametags (VanillaHoverOnly or Off) must never leave teammates seeing Rank 0.
            _ = mode;
            return inOrbit;
        }
    }

    internal sealed class PlayerNameTagPreviewState
    {
        private PlayerNameTagMode? _preview;

        internal bool HasPreview => _preview.HasValue;

        internal PlayerNameTagMode Effective(PlayerNameTagMode saved)
        {
            return _preview ?? PlayerNameTagRules.Normalize((int)saved);
        }

        internal void SetPreview(int index, PlayerNameTagMode saved)
        {
            PlayerNameTagMode normalizedSaved = PlayerNameTagRules.Normalize((int)saved);
            PlayerNameTagMode candidate = PlayerNameTagRules.Normalize(index);
            _preview = candidate == normalizedSaved ? (PlayerNameTagMode?)null : candidate;
        }

        internal void Clear()
        {
            _preview = null;
        }
    }

    /// <summary>
    /// Unity-free server slot validation for <see cref="ProgressionRankSync"/> (<c>Upgrades#626</c>).
    /// </summary>
    internal static class ProgressionRankSlotRules
    {
        internal static bool TryResolveSenderSlot(
            IReadOnlyDictionary<ulong, int> clientPlayerList,
            ulong senderClientId,
            ulong payloadSlot,
            out ulong authoritativeSlot)
        {
            authoritativeSlot = 0uL;
            if (clientPlayerList == null
                || !clientPlayerList.TryGetValue(senderClientId, out int slotIndex)
                || slotIndex < 0)
            {
                return false;
            }

            authoritativeSlot = (ulong)slotIndex;
            return payloadSlot == authoritativeSlot;
        }

        internal static bool IsOccupiedPlayerSlot(
            IReadOnlyDictionary<ulong, int> clientPlayerList,
            ulong playerSlot)
        {
            if (clientPlayerList == null || playerSlot > int.MaxValue)
                return false;

            int target = (int)playerSlot;
            foreach (KeyValuePair<ulong, int> pair in clientPlayerList)
            {
                if (pair.Value == target)
                    return true;
            }

            return false;
        }
    }
}
