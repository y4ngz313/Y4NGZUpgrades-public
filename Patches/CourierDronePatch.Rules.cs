using System;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Courier Drone orders a UI can issue for the local player (CourierDroneApi). Summon spawns a
    /// drone, or calls one back from the ship or a teammate guard; SendHome flies it to the ship,
    /// banks its cargo and parks it. It sits with the pure rules so the plain .NET checks compile it.
    /// </summary>
    public enum CourierDroneCommand
    {
        // #806 S8: 1 (Dismiss) and 2 (GuardMe) are retired; SendHome keeps ReturnToShip's 3.
        Summon = 0,
        SendHome = 3,
        Pilot = 4
    }

    /// <summary>One tablet command row: the order, its label and why it is unavailable.</summary>
    public readonly struct CourierDroneCommandRow
    {
        public readonly CourierDroneCommand Command;
        public readonly string Label;
        public readonly bool Available;
        public readonly string Reason;

        // #806 S6b: the tablet draws a lock on the row; true exactly when the row reads PILOT LOCKED.
        public readonly bool Locked;

        public CourierDroneCommandRow(CourierDroneCommand command, string label, bool available, string reason, bool locked)
        {
            Command = command;
            Label = label;
            Available = available;
            Reason = reason;
            Locked = locked;
        }
    }

    internal static partial class CourierDronePatch
    {
        // #806 S8: wire values (Request, Command and pointer payloads). 2 (DISMISS) and 3 (GUARD ME)
        // are retired and never reused; Recall is host-generated only, never a client request.
        internal enum CourierCommandType
        {
            None = 0,
            Spawn = 1,
            SendHome = 4,
            Pilot = 5,
            PointerAttack = 6,
            PointerFetch = 7,
            PointerGuard = 8,
            Recall = 9
        }

        // #806 S8: int-encoded in the State snapshot. 4 (the DISMISS flight) is retired and never
        // reused. ParkedAtShip: SEND HOME arrived and the drone holds at the ship drop.
        internal enum DroneMode
        {
            NotSpawned = 0,
            IdleAtPlayer = 1,
            GuardingPlayer = 2,
            ReturningToShip = 3,
            ManualControl = 5,
            PointerAttack = 6,
            PointerFetch = 7,
            ParkedAtShip = 8
        }

        /// <summary>
        /// Courier Drone ownership, pointer, cargo, light and state-snapshot rules (#701 S9). Pure
        /// logic: no Unity calls and no reads of CourierDronePatch state, so a plain .NET harness can
        /// load it by reflection without running the outer static constructor. Production code calls
        /// these directly.
        /// </summary>
        internal static class DroneRules
        {
            internal const int NoOwner = -1;
            internal const string BusyPrompt = "DRONE BUSY";
            internal const string LockedPrompt = "DRONE LOCKED";
            internal const string PilotLockedPrompt = "PILOT LOCKED";
            // ~7 PM on the HUD clock (6 AM + 0.72 * 18 h).
            internal const float DarkOutdoorNormalizedTime = 0.72f;

            // The enemy order is a silent focus: the reticle marks the enemy and no text shows.
            // Must stay non-null: a null tip hides the reticle (UpdatePointerTargeting).
            internal const string AttackTip = "";
            internal const string FetchTip = "FETCH";
            internal const string GuardTipPrefix = "GUARD ";
            // Teammate with no resolvable name.
            internal const string GuardUnnamedTip = "GUARD PLAYER";

            internal enum RequestVerdict
            {
                Accept,
                AcceptAndClaim,
                RefuseNoTier,
                RefuseBusy,
                RefuseLocked
            }

            internal enum PointerTargetKind
            {
                None,
                Enemy,
                Scrap,
                Teammate
            }

            internal readonly struct PointerDecision
            {
                internal readonly CourierCommandType Command;
                internal readonly string Tip;
                internal readonly bool Send;

                internal PointerDecision(CourierCommandType command, string tip, bool send)
                {
                    Command = command;
                    Tip = tip;
                    Send = send;
                }
            }

            internal struct StateSnapshot
            {
                internal int Health;
                internal bool Destroyed;
                internal bool Inside;
                internal int Mode;
                internal int OwnerPlayerId;
                internal int OwnerTier;
                internal int GuardAnchorPlayerId;
                internal float X;
                internal float Y;
                internal float Z;
            }

            internal const byte SnapshotVersion = 1;

            // Layout: byte version, int Health, byte Destroyed, byte Inside, int Mode,
            // int OwnerPlayerId, int OwnerTier, int GuardAnchorPlayerId, float X, float Y, float Z.
            internal const int SnapshotByteSize = 1 + sizeof(int) + 1 + 1 + sizeof(int) * 4 + sizeof(float) * 3;

            /// <summary>
            /// Host gate for every drone order. Order matters: no tier, then someone else's drone,
            /// then a rank too low for the order, then a free drone (the order claims it).
            /// </summary>
            internal static RequestVerdict EvaluateRequest(int ownerPlayerId, int senderPlayerId, int senderTier, int requiredTier)
            {
                if (senderTier < 1)
                    return RequestVerdict.RefuseNoTier;
                if (ownerPlayerId >= 0 && ownerPlayerId != senderPlayerId)
                    return RequestVerdict.RefuseBusy;
                if (senderTier < requiredTier)
                    return RequestVerdict.RefuseLocked;
                return ownerPlayerId < 0 ? RequestVerdict.AcceptAndClaim : RequestVerdict.Accept;
            }

            internal static int RequiredTier(CourierCommandType type)
            {
                switch (type)
                {
                    case CourierCommandType.Spawn:
                    case CourierCommandType.SendHome:
                    case CourierCommandType.Recall:
                    case CourierCommandType.PointerFetch:
                    case CourierCommandType.PointerGuard:
                        return 1;
                    case CourierCommandType.PointerAttack:
                        return 2;
                    case CourierCommandType.Pilot:
                        return 3;
                    default:
                        return int.MaxValue;
                }
            }

            /// <summary>#806 S8: the orders a client may send on the Request channel: SUMMON, SEND HOME and PILOT.</summary>
            internal static bool IsClientRequestType(int value)
            {
                return value == (int)CourierCommandType.Spawn
                    || value == (int)CourierCommandType.SendHome
                    || value == (int)CourierCommandType.Pilot;
            }

            /// <summary>
            /// #806 S8: the orders the host's Command broadcast carries: SUMMON, SEND HOME, PILOT and
            /// Recall. Pointer orders have their own channel and never arrive here.
            /// </summary>
            internal static bool IsCommandChannelType(int value)
            {
                return value == (int)CourierCommandType.Spawn
                    || value == (int)CourierCommandType.SendHome
                    || value == (int)CourierCommandType.Pilot
                    || value == (int)CourierCommandType.Recall;
            }

            /// <summary>#806 S8: a State snapshot mode this build knows; the retired 4 is not.</summary>
            internal static bool IsKnownDroneMode(int value)
            {
                switch ((DroneMode)value)
                {
                    case DroneMode.NotSpawned:
                    case DroneMode.IdleAtPlayer:
                    case DroneMode.GuardingPlayer:
                    case DroneMode.ReturningToShip:
                    case DroneMode.ManualControl:
                    case DroneMode.PointerAttack:
                    case DroneMode.PointerFetch:
                    case DroneMode.ParkedAtShip:
                        return true;
                    default:
                        return false;
                }
            }

            /// <summary>
            /// #806 S8: what SUMMON does with the drone in <paramref name="effectiveMode"/> (NotSpawned
            /// when none is out): Spawn with no drone; Recall while it heads home, is parked at the ship
            /// or guards a teammate; None (refused, already with its owner or busy) otherwise.
            /// </summary>
            internal static CourierCommandType SummonCommandFor(DroneMode effectiveMode, bool hasTeammateAnchor)
            {
                switch (effectiveMode)
                {
                    case DroneMode.NotSpawned:
                        return CourierCommandType.Spawn;
                    case DroneMode.ReturningToShip:
                    case DroneMode.ParkedAtShip:
                        return CourierCommandType.Recall;
                    case DroneMode.GuardingPlayer:
                        return hasTeammateAnchor ? CourierCommandType.Recall : CourierCommandType.None;
                    default:
                        return CourierCommandType.None;
                }
            }

            /// <summary>#806 S8: the tablet's first row: SUMMON (Spawn) whenever SUMMON would act, else SEND HOME.</summary>
            internal static CourierCommandType PrimaryCommand(DroneMode effectiveMode, bool hasTeammateAnchor)
            {
                return SummonCommandFor(effectiveMode, hasTeammateAnchor) != CourierCommandType.None
                    ? CourierCommandType.Spawn
                    : CourierCommandType.SendHome;
            }

            /// <summary>
            /// #806 S8: why SEND HOME is refused, or null when it is accepted. It needs a drone out
            /// (NO DRONE); IDLE, a guard and an enemy attack (which it cancels) accept it unless the
            /// magnet is lifting scrap; every other mode (heading home, parked, piloted, fetching) is BUSY.
            /// </summary>
            internal static string SendHomeRefusal(DroneMode effectiveMode, bool magnetActive)
            {
                switch (effectiveMode)
                {
                    case DroneMode.NotSpawned:
                        return "NO DRONE";
                    case DroneMode.IdleAtPlayer:
                    case DroneMode.GuardingPlayer:
                    case DroneMode.PointerAttack:
                        return magnetActive ? "BUSY" : null;
                    default:
                        return "BUSY";
                }
            }

            /// <summary>
            /// #806 S8: why PILOT is refused for the drone in <paramref name="effectiveMode"/>, or null:
            /// NO DRONE, ACTIVE while a link is up, BUSY while it heads home or runs a pointer order,
            /// MAGNET BUSY while the magnet lifts scrap or a link just let go of it.
            /// </summary>
            internal static string PilotRefusal(DroneMode effectiveMode, bool magnetBusy)
            {
                switch (effectiveMode)
                {
                    case DroneMode.NotSpawned:
                        return "NO DRONE";
                    case DroneMode.ManualControl:
                        return "ACTIVE";
                    case DroneMode.ReturningToShip:
                    case DroneMode.PointerAttack:
                    case DroneMode.PointerFetch:
                        return "BUSY";
                    default:
                        return magnetBusy ? "MAGNET BUSY" : null;
                }
            }

            /// <summary>#806 S8: what the tablet's command gate reads for the local player, captured once per refresh.</summary>
            internal readonly struct TabletGate
            {
                // NotSpawned while no drone is out.
                internal readonly DroneMode Mode;
                internal readonly bool HasTeammateAnchor;
                internal readonly int Rank;
                internal readonly bool Unlocked;
                internal readonly bool BusyForLocal;
                internal readonly bool PlayerUsable;
                internal readonly bool Destroyed;
                // Seconds left on the command lock; <= 0 when none runs.
                internal readonly float CooldownSeconds;
                internal readonly bool MagnetActive;
                internal readonly bool ManualPickupLocked;

                internal TabletGate(
                    DroneMode mode, bool hasTeammateAnchor, int rank, bool unlocked, bool busyForLocal,
                    bool playerUsable, bool destroyed, float cooldownSeconds, bool magnetActive, bool manualPickupLocked)
                {
                    Mode = mode;
                    HasTeammateAnchor = hasTeammateAnchor;
                    Rank = rank;
                    Unlocked = unlocked;
                    BusyForLocal = busyForLocal;
                    PlayerUsable = playerUsable;
                    Destroyed = destroyed;
                    CooldownSeconds = cooldownSeconds;
                    MagnetActive = magnetActive;
                    ManualPickupLocked = manualPickupLocked;
                }
            }

            internal static string CommandLabel(CourierDroneCommand command)
            {
                switch (command)
                {
                    case CourierDroneCommand.Summon:
                        return "SUMMON";
                    case CourierDroneCommand.SendHome:
                        return "SEND HOME";
                    case CourierDroneCommand.Pilot:
                        return "PILOT";
                    default:
                        return "COMMAND";
                }
            }

            /// <summary>
            /// #806 S8: why the tablet refuses <paramref name="command"/>, or null when it is available.
            /// Order: an unknown order, someone else's drone, PILOT below its rank, no Courier Drone, a
            /// busy player, a drone lost this round, the command lock, then the order's own rule.
            /// </summary>
            internal static string CommandRefusal(CourierDroneCommand command, in TabletGate gate)
            {
                if (command != CourierDroneCommand.Summon && command != CourierDroneCommand.SendHome && command != CourierDroneCommand.Pilot)
                    return "NO COMMAND";
                // #701 S9: someone else's drone takes no order from this player; nothing is sent.
                if (gate.BusyForLocal)
                    return BusyPrompt;
                if (command == CourierDroneCommand.Pilot && gate.Rank < RequiredTier(CourierCommandType.Pilot))
                    return PilotLockedPrompt;
                if (!gate.Unlocked)
                    return LockedPrompt;
                if (!gate.PlayerUsable)
                    return "PLAYER BUSY";
                if (gate.Destroyed)
                    return "NEXT ROUND";
                if (gate.CooldownSeconds > 0f)
                    return CooldownRefusal((int)Math.Ceiling(gate.CooldownSeconds));

                switch (command)
                {
                    case CourierDroneCommand.Summon:
                        // SUMMON spawns with no drone out, and recalls one heading home, parked at the
                        // ship or guarding a teammate; a drone already with its owner refuses it.
                        return SummonCommandFor(gate.Mode, gate.HasTeammateAnchor) == CourierCommandType.None ? "DEPLOYED" : null;
                    case CourierDroneCommand.SendHome:
                        return SendHomeRefusal(gate.Mode, gate.MagnetActive);
                    default:
                        return PilotRefusal(gate.Mode, gate.MagnetActive || gate.ManualPickupLocked);
                }
            }

            // "LOCK nS" per whole second, built once: the tablet asks for this every refresh while the lock runs.
            private const int CooldownRefusalCacheSize = 100;
            private static string[] _cooldownRefusals;

            private static string CooldownRefusal(int seconds)
            {
                if (seconds < 0 || seconds >= CooldownRefusalCacheSize)
                    return "LOCK " + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "S";
                string[] cache = _cooldownRefusals;
                if (cache == null)
                {
                    cache = new string[CooldownRefusalCacheSize];
                    for (int i = 0; i < cache.Length; i++)
                        cache[i] = "LOCK " + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "S";
                    _cooldownRefusals = cache;
                }
                return cache[seconds];
            }

            /// <summary>
            /// #806 S8: the tablet's two command rows: SUMMON or SEND HOME (PrimaryCommand), then PILOT,
            /// which stays listed and reads PILOT LOCKED below its rank. Returns the rows written, at
            /// most rows.Length.
            /// </summary>
            internal static int FillCommandRows(in TabletGate gate, CourierDroneCommandRow[] rows)
            {
                if (rows == null)
                    return 0;

                int count = 0;
                CourierDroneCommand primary = PrimaryCommand(gate.Mode, gate.HasTeammateAnchor) == CourierCommandType.Spawn
                    ? CourierDroneCommand.Summon
                    : CourierDroneCommand.SendHome;
                WriteCommandRow(primary, gate, rows, ref count);
                WriteCommandRow(CourierDroneCommand.Pilot, gate, rows, ref count);
                return count;
            }

            private static void WriteCommandRow(CourierDroneCommand command, in TabletGate gate, CourierDroneCommandRow[] rows, ref int count)
            {
                if (count >= rows.Length)
                    return;

                string refusal = CommandRefusal(command, gate);
                rows[count++] = new CourierDroneCommandRow(command, CommandLabel(command), refusal == null, refusal ?? string.Empty,
                    refusal == PilotLockedPrompt);
            }

            /// <summary>
            /// #806 S8: the mode a pilot link or pointer order hands back to: the teammate guard it
            /// interrupted while that anchor is still set, else IDLE with the owner (a parked or
            /// anchorless drone included).
            /// </summary>
            internal static DroneMode ResumeModeAfter(DroneMode previous, bool hasTeammateAnchor)
            {
                return previous == DroneMode.GuardingPlayer && hasTeammateAnchor
                    ? DroneMode.GuardingPlayer
                    : DroneMode.IdleAtPlayer;
            }

            internal static bool IsBusyFor(int ownerPlayerId, int localPlayerId)
            {
                return ownerPlayerId >= 0 && ownerPlayerId != localPlayerId;
            }

            internal static bool ShouldReleaseOwner(bool ownerResolved, bool ownerDead, bool ownerControlled)
            {
                return !ownerResolved || ownerDead || !ownerControlled;
            }

            internal static PointerDecision ClassifyPointer(
                PointerTargetKind kind, int localTier, bool busyForLocal, bool scrapFits, float capLb, string teammateName)
            {
                if (kind == PointerTargetKind.None)
                    return new PointerDecision(CourierCommandType.None, null, false);
                if (busyForLocal)
                    return new PointerDecision(CourierCommandType.None, BusyPrompt, false);

                switch (kind)
                {
                    case PointerTargetKind.Enemy:
                        return localTier >= 2
                            ? new PointerDecision(CourierCommandType.PointerAttack, AttackTip, true)
                            : new PointerDecision(CourierCommandType.None, LockedPrompt, false);
                    case PointerTargetKind.Scrap:
                        return scrapFits
                            ? new PointerDecision(CourierCommandType.PointerFetch, FetchTip, true)
                            : new PointerDecision(CourierCommandType.None, TooHeavyTip(capLb), false);
                    case PointerTargetKind.Teammate:
                        return new PointerDecision(CourierCommandType.PointerGuard, GuardLabel(teammateName), true);
                    default:
                        return new PointerDecision(CourierCommandType.None, null, false);
                }
            }

            /// <summary>
            /// "[KEY]" shown above the world reticle while the order will be sent; null otherwise
            /// (refusals, no target, or no bound key to show).
            /// </summary>
            internal static string PointerKeyLine(PointerDecision decision, string keyLabel)
            {
                return decision.Send && !string.IsNullOrEmpty(keyLabel) ? "[" + keyLabel + "]" : null;
            }

            /// <summary>The action or refusal text shown below the world reticle; never carries the key.</summary>
            internal static string PointerLabelLine(PointerDecision decision)
            {
                return decision.Tip ?? string.Empty;
            }

            /// <summary>"GUARD &lt;NAME&gt;"; the pointer tip and the guard mode name share it.</summary>
            internal static string GuardLabel(string playerName)
            {
                return string.IsNullOrEmpty(playerName)
                    ? GuardUnnamedTip
                    : GuardTipPrefix + playerName.ToUpperInvariant();
            }

            internal static float ItemPounds(float itemWeight)
            {
                return Math.Max(0f, itemWeight - 1f) * 105f;
            }

            internal static bool WouldExceedCargo(float reservedLb, float itemLb, float capLb)
            {
                return reservedLb + itemLb > capLb + 0.01f;
            }

            internal static string CargoRefusalText(float capLb)
            {
                return $"That scrap would exceed {capLb:0} lb cargo.";
            }

            internal static string TooHeavyTip(float capLb)
            {
                return $"TOO HEAVY ({capLb:0} LB MAX)";
            }

            internal static bool IsDark(bool droneInside, bool eclipsed, float normalizedTimeOfDay)
            {
                return droneInside || eclipsed || normalizedTimeOfDay >= DarkOutdoorNormalizedTime;
            }

            /// <summary>
            /// Whether the courier counts an item as inside the facility. A Better Armory ammo box counts
            /// where it lies when the level has both inside and outside AI nodes: vanilla rewrites
            /// <c>GrabbableObject.isInFactory</c> only on a pickup, at an entrance and in a belt bag, so a
            /// box nobody has held keeps the value it spawned with wherever it lies. Every other item,
            /// and an ammo box on a level missing either node set, counts by its flag.
            /// </summary>
            internal static bool ItemCountsAsInside(bool isInFactory, bool isArmoryAmmo, bool levelHasBothNodeSets, bool liesInside)
            {
                return isArmoryAmmo && levelHasBothNodeSets ? liesInside : isInFactory;
            }

            internal static void EncodeSnapshot(in StateSnapshot s, byte[] buffer)
            {
                if (buffer == null || buffer.Length < SnapshotByteSize)
                    throw new ArgumentException("Snapshot buffer is shorter than SnapshotByteSize.", nameof(buffer));

                int offset = 0;
                buffer[offset++] = SnapshotVersion;
                WriteInt(buffer, ref offset, s.Health);
                buffer[offset++] = s.Destroyed ? (byte)1 : (byte)0;
                buffer[offset++] = s.Inside ? (byte)1 : (byte)0;
                WriteInt(buffer, ref offset, s.Mode);
                WriteInt(buffer, ref offset, s.OwnerPlayerId);
                WriteInt(buffer, ref offset, s.OwnerTier);
                WriteInt(buffer, ref offset, s.GuardAnchorPlayerId);
                WriteFloat(buffer, ref offset, s.X);
                WriteFloat(buffer, ref offset, s.Y);
                WriteFloat(buffer, ref offset, s.Z);
            }

            internal static bool TryDecodeSnapshot(byte[] buffer, int length, out StateSnapshot s)
            {
                s = default;
                if (buffer == null || length < SnapshotByteSize || buffer.Length < SnapshotByteSize)
                    return false;
                if (buffer[0] != SnapshotVersion)
                    return false;

                int offset = 1;
                s.Health = ReadInt(buffer, ref offset);
                s.Destroyed = buffer[offset++] != 0;
                s.Inside = buffer[offset++] != 0;
                s.Mode = ReadInt(buffer, ref offset);
                s.OwnerPlayerId = ReadInt(buffer, ref offset);
                s.OwnerTier = ReadInt(buffer, ref offset);
                s.GuardAnchorPlayerId = ReadInt(buffer, ref offset);
                s.X = ReadFloat(buffer, ref offset);
                s.Y = ReadFloat(buffer, ref offset);
                s.Z = ReadFloat(buffer, ref offset);
                return true;
            }

            private static void WriteInt(byte[] buffer, ref int offset, int value)
            {
                BitConverter.TryWriteBytes(new Span<byte>(buffer, offset, sizeof(int)), value);
                offset += sizeof(int);
            }

            private static void WriteFloat(byte[] buffer, ref int offset, float value)
            {
                BitConverter.TryWriteBytes(new Span<byte>(buffer, offset, sizeof(float)), value);
                offset += sizeof(float);
            }

            private static int ReadInt(byte[] buffer, ref int offset)
            {
                int value = BitConverter.ToInt32(buffer, offset);
                offset += sizeof(int);
                return value;
            }

            private static float ReadFloat(byte[] buffer, ref int offset)
            {
                float value = BitConverter.ToSingle(buffer, offset);
                offset += sizeof(float);
                return value;
            }
        }
    }
}
