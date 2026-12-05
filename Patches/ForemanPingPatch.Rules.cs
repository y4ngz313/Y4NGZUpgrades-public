using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using Y4NGZUpgrades.Effects;

// The class carries [HarmonyPatch] (ForemanPingPatch.cs), so the analyzer reads every method here
// as a patch; same suppression as that file.
#pragma warning disable Harmony003

namespace Y4NGZUpgrades.Patches
{
    // #806: Foreman Ping's Unity-free rules, linked into verification/ForemanPingGestureChecks.
    // Only BCL namespaces here; the runtime halves of the class feed them plain values.
    internal static partial class ForemanPingPatch
    {
        /// <summary>What a ping marked. The value is the first field of ForemanPing_Mark, so values are fixed.</summary>
        internal enum MarkKind
        {
            Location = 0,
            Enemy = 1,
            Player = 2,
            Item = 3,
            Interactable = 4,
            Trap = 5,
            Entrance = 6
        }

        /// <summary>A location ping whose nearest valid hit lies closer than this to the pinger's feet is a miss.</summary>
        internal const float MIN_PING_DISTANCE = 1.5f;

        /// <summary>Scan node header when the pinger has no usable name.</summary>
        internal const string PING_HEADER_FALLBACK = "Ping";

        /// <summary>Bytes of the seven-field ForemanPing_Mark payload every version sends.</summary>
        internal const int MARK_PAYLOAD_BYTES = 32;

        /// <summary>Bytes of the payload with the host-written pinger slot appended.</summary>
        internal const int MARK_PAYLOAD_WITH_PINGER_BYTES = 36;

        // Honest play reaches at most 2 live nodes per player: a node lives 5 s
        // (PingUpgrade.MARK_DURATION) and a player can ping every 3 s (PingUpgrade.COOLDOWN_SECONDS),
        // so ceil(5/3) = 2. 64 covers 32 players (a large MoreCompany lobby); past the cap the
        // oldest node goes first.
        internal const int MAX_LIVE_PING_NODES = 64;

        /// <summary>
        /// Appends item, first evicting and removing the oldest entries (index 0) while the list holds
        /// cap or more; a cap of 0 or less means no cap.
        /// </summary>
        internal static void AddCapped<T>(List<T> list, T item, int cap, Action<T> evict)
        {
            if (cap > 0)
            {
                while (list.Count >= cap)
                {
                    evict(list[0]);
                    list.RemoveAt(0);
                }
            }

            list.Add(item);
        }

        /// <summary>One aim-ray hit as the location picker sees it.</summary>
        internal struct LocationHit
        {
            // Along the aim ray, from the camera.
            internal float RayDistance;
            // From the pinger's feet to the hit point.
            internal float FeetDistance;
            internal bool IsTrigger;
            // The collider belongs to the pinger's own body.
            internal bool IsSelf;
        }

        /// <summary>
        /// The ForemanPing_Mark payload: seven fields (32 bytes, little-endian, the raw values NGO's
        /// WriteValueSafe writes), then an optional pinger slot that only the host writes.
        /// </summary>
        internal struct MarkPayload
        {
            internal int Kind;
            internal ulong NetworkObjectId;
            internal int PlayerId;
            internal float X;
            internal float Y;
            internal float Z;
            internal int Tier;
            internal bool HasPinger;
            // Index into StartOfRound.allPlayerScripts (the pinger's playerClientId).
            internal int PingerSlot;
        }

        /// <summary>Vanilla scan node Animator colorNumber: 1 (red) for an enemy or trap, 2 (green) for a scrap item, else 0 (blue).</summary>
        internal static int ScanNodeColorNumber(MarkKind kind, bool isScrapItem)
        {
            switch (kind)
            {
                case MarkKind.Enemy:
                case MarkKind.Trap:
                    return 1;
                case MarkKind.Item:
                    return isScrapItem ? 2 : 0;
                default:
                    return 0;
            }
        }

        /// <summary>
        /// The outline colour channel of a ping's target: Danger (red) for an enemy or trap, Friendly (blue)
        /// for a player, Utility for everything else (OutlineHaloStyle.SlotFor then picks green for scrap,
        /// blue otherwise). Checked against ScanNodeColorNumber by verification/OutlineHaloChecks.
        /// </summary>
        internal static UpgradeOutlineChannel OutlineChannelFor(MarkKind kind)
        {
            switch (kind)
            {
                case MarkKind.Enemy:
                case MarkKind.Trap:
                    return UpgradeOutlineChannel.Danger;
                case MarkKind.Player:
                    return UpgradeOutlineChannel.Friendly;
                default:
                    return UpgradeOutlineChannel.Utility;
            }
        }

        /// <summary>Scan node header for a ping: the pinger's trimmed name, or "Ping" when it is null or blank.</summary>
        internal static string PingHeaderText(string pingerName)
        {
            return string.IsNullOrWhiteSpace(pingerName) ? PING_HEADER_FALLBACK : pingerName.Trim();
        }

        /// <summary>Whole metres shown for a distance: rounded half-up; negative and NaN show 0.</summary>
        internal static int PingDistanceMetres(float metres)
        {
            if (!(metres > 0f))
                return 0;

            double rounded = Math.Floor(metres + 0.5d);
            return rounded >= int.MaxValue ? int.MaxValue : (int)rounded;
        }

        /// <summary>Scan node sub text for a whole-metre distance, e.g. "23 m".</summary>
        internal static string PingDistanceText(int metres)
        {
            return metres.ToString(CultureInfo.InvariantCulture) + " m";
        }

        /// <summary>
        /// Index of the hit a location ping marks: the nearest hit along the ray that is neither a
        /// trigger nor the pinger's own collider. -1 (a miss) when there is none, or when that
        /// nearest hit lies closer than <see cref="MIN_PING_DISTANCE"/> to the pinger's feet; a
        /// farther hit never stands in for it.
        /// </summary>
        internal static int PickLocationHit(LocationHit[] hits, int count)
        {
            if (hits == null)
                return -1;

            int best = -1;
            float bestDistance = float.PositiveInfinity;
            int limit = Math.Min(count, hits.Length);
            for (int i = 0; i < limit; i++)
            {
                if (hits[i].IsTrigger || hits[i].IsSelf)
                    continue;

                if (hits[i].RayDistance < bestDistance)
                {
                    best = i;
                    bestDistance = hits[i].RayDistance;
                }
            }

            if (best < 0 || !(hits[best].FeetDistance >= MIN_PING_DISTANCE))
                return -1;

            return best;
        }

        /// <summary>
        /// Writes the payload little-endian into buffer: the seven fields, plus the pinger slot when
        /// <see cref="MarkPayload.HasPinger"/>. Returns the length written, or 0 when buffer is too small.
        /// </summary>
        internal static int WriteMarkPayload(in MarkPayload payload, byte[] buffer)
        {
            int length = payload.HasPinger ? MARK_PAYLOAD_WITH_PINGER_BYTES : MARK_PAYLOAD_BYTES;
            if (buffer == null || buffer.Length < length)
                return 0;

            Span<byte> block = new Span<byte>(buffer, 0, length);
            BinaryPrimitives.WriteInt32LittleEndian(block, payload.Kind);
            BinaryPrimitives.WriteUInt64LittleEndian(block.Slice(4), payload.NetworkObjectId);
            BinaryPrimitives.WriteInt32LittleEndian(block.Slice(12), payload.PlayerId);
            BinaryPrimitives.WriteInt32LittleEndian(block.Slice(16), BitConverter.SingleToInt32Bits(payload.X));
            BinaryPrimitives.WriteInt32LittleEndian(block.Slice(20), BitConverter.SingleToInt32Bits(payload.Y));
            BinaryPrimitives.WriteInt32LittleEndian(block.Slice(24), BitConverter.SingleToInt32Bits(payload.Z));
            BinaryPrimitives.WriteInt32LittleEndian(block.Slice(28), payload.Tier);
            if (payload.HasPinger)
                BinaryPrimitives.WriteInt32LittleEndian(block.Slice(32), payload.PingerSlot);
            return length;
        }

        /// <summary>
        /// Reads the first length bytes of buffer. False below 32 bytes; HasPinger from 36 bytes.
        /// Bytes past the known fields are ignored, so a later append stays readable.
        /// </summary>
        internal static bool TryReadMarkPayload(byte[] buffer, int length, out MarkPayload payload)
        {
            payload = default;
            if (buffer == null || length < MARK_PAYLOAD_BYTES || buffer.Length < length)
                return false;

            ReadOnlySpan<byte> block = new ReadOnlySpan<byte>(buffer, 0, length);
            payload.Kind = BinaryPrimitives.ReadInt32LittleEndian(block);
            payload.NetworkObjectId = BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(4));
            payload.PlayerId = BinaryPrimitives.ReadInt32LittleEndian(block.Slice(12));
            payload.X = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(block.Slice(16)));
            payload.Y = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(block.Slice(20)));
            payload.Z = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(block.Slice(24)));
            payload.Tier = BinaryPrimitives.ReadInt32LittleEndian(block.Slice(28));
            payload.HasPinger = length >= MARK_PAYLOAD_WITH_PINGER_BYTES;
            if (payload.HasPinger)
                payload.PingerSlot = BinaryPrimitives.ReadInt32LittleEndian(block.Slice(32));
            return true;
        }

        /// <summary>
        /// The player slot a received mark is credited to. The host always uses the transport
        /// sender's slot and ignores any slot a client wrote. A client uses the host's slot field
        /// when present, inside [0, slotCount) and a real player (isRealPlayer); otherwise the
        /// sender's slot (which may be -1: no pinger).
        /// </summary>
        internal static int ResolvePingerSlot(
            bool receiverIsHost, int senderSlot, bool hasPingerField, int pingerFieldSlot, int slotCount, Func<int, bool> isRealPlayer)
        {
            if (receiverIsHost || !hasPingerField)
                return senderSlot;

            if (pingerFieldSlot < 0 || pingerFieldSlot >= slotCount)
                return senderSlot;

            return isRealPlayer != null && isRealPlayer(pingerFieldSlot) ? pingerFieldSlot : senderSlot;
        }

        /// <summary>
        /// Inspire's revive, as every machine applies it. The ForemanPing_Revive payload is the slot
        /// (int) and the body centre (three floats), 16 bytes, then the host's stand height (float).
        /// </summary>
        internal static class InspireReviveRules
        {
            /// <summary>Above the body centre, the height a revive stands at without a floor height.</summary>
            internal const float NO_FLOOR_LIFT = 0.25f;

            /// <summary>
            /// Above the floor the host's ray hits, the stand height it sends: a walking player's
            /// origin rests this far above the floor (0.29 m on the ship floor, whose hit is 0.24 m).
            /// </summary>
            internal const float STAND_FLOOR_CLEARANCE = 0.05f;

            /// <summary>Bytes of the stand height appended after the body centre.</summary>
            internal const int STAND_HEIGHT_BYTES = sizeof(float);

            /// <summary>
            /// Only the revived player's own machine runs the owner restores (movement hindrance,
            /// screen, listener, spectate camera, ears); a machine watching someone else's revive,
            /// alive or spectating, keeps its own.
            /// </summary>
            internal static bool RestoresOwnScreen(bool revivedIsLocalPlayer)
            {
                return revivedIsLocalPlayer;
            }

            /// <summary>
            /// The revived player's HUD comes back unless the ship is leaving: vanilla's end of round
            /// hides the HUD and shows it again itself.
            /// </summary>
            internal static bool UnhidesHud(bool revivedIsLocalPlayer, bool shipIsLeaving)
            {
                return RestoresOwnScreen(revivedIsLocalPlayer) && !shipIsLeaving;
            }

            /// <summary>The floor height when there is one, else the body centre plus <see cref="NO_FLOOR_LIFT"/>.</summary>
            internal static float StandHeight(bool floorFound, float floorY, float centreY)
            {
                return floorFound ? floorY : centreY + NO_FLOOR_LIFT;
            }

            /// <summary>
            /// Whether the bytes left after the body centre hold the stand height; an older host sends
            /// none. Bytes past it are ignored, so a later append stays readable.
            /// </summary>
            internal static bool HasStandHeight(int bytesRemaining)
            {
                return bytesRemaining >= STAND_HEIGHT_BYTES;
            }

            /// <summary>
            /// Whether this machine keeps the corpse after the revive: only a machine other than
            /// the revived player's own, and only while no player or enemy holds the body.
            /// </summary>
            internal static bool KeepsCorpse(bool revivedIsLocalPlayer, bool bodyHeld)
            {
                return !revivedIsLocalPlayer && !bodyHeld;
            }

            /// <summary>
            /// The host refuses a revive while a player or an enemy holds the body, or once it has
            /// accepted a player's grab of it: the revive would leave the holder a body item with no
            /// corpse.
            /// </summary>
            internal static bool RefusesHeldBody(bool heldByPlayer, bool grabbedOnServer, bool heldByEnemy)
            {
                return heldByPlayer || grabbedOnServer || heldByEnemy;
            }

            internal enum BodyItemRemoval
            {
                None,
                Despawn,
                Destroy
            }

            /// <summary>
            /// What the host does with the body item after the revive, as vanilla's revive does:
            /// an unheld item is despawned, or destroyed when it is not spawned; a held one stays
            /// with its holder.
            /// </summary>
            internal static BodyItemRemoval BodyItemRemovalAfterRevive(bool hasItem, bool bodyHeld, bool itemSpawned)
            {
                if (!hasItem || bodyHeld)
                    return BodyItemRemoval.None;
                return itemSpawned ? BodyItemRemoval.Despawn : BodyItemRemoval.Destroy;
            }
        }

        /// <summary>
        /// When a machine other than the revived player's own shows the revived player: it stays
        /// hidden, beside its kept corpse when there is one, until its copy of the player plays the
        /// owner's wake-up, or until <see cref="REVEAL_TIMEOUT_SECONDS"/> pass.
        /// </summary>
        internal static class InspireRevealRules
        {
            internal enum Outcome
            {
                Wait,
                RevealStateSeen,
                RevealTimeout,
                DropCorpse
            }

            /// <summary>Longest a revived player stays hidden waiting for the wake-up.</summary>
            internal const float REVEAL_TIMEOUT_SECONDS = 1f;

            /// <summary>Special-animation layer weight from which the wake-up counts as showing.</summary>
            internal const float REVEAL_MIN_LAYER_WEIGHT = 0.9f;

            /// <summary>
            /// The wake-up shows: the special-animation flag is set, the layer's current state is the
            /// wake-up (a crossfade into it counts once it has finished), and its weight is at least
            /// <see cref="REVEAL_MIN_LAYER_WEIGHT"/>.
            /// </summary>
            internal static bool StateSeen(bool flagSet, bool currentIsSpawn, float layerWeight)
            {
                return flagSet && currentIsSpawn && layerWeight >= REVEAL_MIN_LAYER_WEIGHT;
            }

            /// <summary>
            /// A dead or uncontrolled player loses the corpse without a reveal; a wake-up seen
            /// reveals; at the timeout the player reveals; before it, wait.
            /// </summary>
            internal static Outcome Decide(bool isDead, bool isControlled, bool stateSeen, float elapsedSeconds)
            {
                if (isDead || !isControlled)
                    return Outcome.DropCorpse;
                if (stateSeen)
                    return Outcome.RevealStateSeen;
                if (elapsedSeconds >= REVEAL_TIMEOUT_SECONDS)
                    return Outcome.RevealTimeout;
                return Outcome.Wait;
            }

            /// <summary>
            /// Whether a pending player's model shows when the wait ends, by any outcome or by a
            /// round boundary or disconnect: every player not dead, controlled or not, as vanilla
            /// leaves a disconnected living player's model on; a dead player's stays hidden.
            /// </summary>
            internal static bool ShowsModelOnRelease(bool isDead)
            {
                return !isDead;
            }
        }

        /// <summary>
        /// One pending entry per player slot with the time it started. A slot pends from
        /// <see cref="Start"/> until <see cref="Take"/> or <see cref="ClearAll"/>, a null item included.
        /// </summary>
        internal sealed class RevealSlots<T>
        {
            private struct Entry
            {
                internal bool Pending;
                internal T Item;
                internal float StartedAt;
            }

            private Entry[] _entries = Array.Empty<Entry>();

            /// <summary>
            /// Starts slot with item at startedAt, first growing the table to slotCount (and past
            /// slot). Returns the item the slot already held, default when it was free.
            /// </summary>
            internal T Start(int slot, T item, float startedAt, int slotCount)
            {
                int size = Math.Max(slotCount, slot + 1);
                if (_entries.Length < size)
                    Array.Resize(ref _entries, size);

                T replaced = _entries[slot].Pending ? _entries[slot].Item : default;
                _entries[slot] = new Entry { Pending = true, Item = item, StartedAt = startedAt };
                return replaced;
            }

            internal bool TryGet(int slot, out T item, out float startedAt)
            {
                if (slot < 0 || slot >= _entries.Length || !_entries[slot].Pending)
                {
                    item = default;
                    startedAt = 0f;
                    return false;
                }

                item = _entries[slot].Item;
                startedAt = _entries[slot].StartedAt;
                return true;
            }

            /// <summary>Frees slot and returns its item, default when it was free.</summary>
            internal T Take(int slot)
            {
                if (!TryGet(slot, out T item, out _))
                    return default;

                _entries[slot] = default;
                return item;
            }

            /// <summary>Frees every pending slot in order, handing each slot and its item to onEntry.</summary>
            internal void ClearAll(Action<int, T> onEntry)
            {
                for (int slot = 0; slot < _entries.Length; slot++)
                {
                    if (!_entries[slot].Pending)
                        continue;

                    T item = _entries[slot].Item;
                    _entries[slot] = default;
                    onEntry(slot, item);
                }
            }
        }
    }
}

#pragma warning restore Harmony003
