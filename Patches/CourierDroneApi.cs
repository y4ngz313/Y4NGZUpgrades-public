using UnityEngine;

namespace Y4NGZUpgrades.Patches
{
    // CourierDroneCommand and CourierDroneCommandRow live in CourierDronePatch.Rules.cs, where the
    // plain .NET checks compile them with the tablet row rules.

    /// <summary>The local player's view of the Courier Drone.</summary>
    public readonly struct CourierDroneStatus
    {
        public readonly bool Unlocked;
        public readonly int Rank;
        public readonly bool Deployed;
        public readonly bool Destroyed;
        public readonly int OwnerSlot;
        public readonly string OwnerName;
        public readonly bool BusyForLocal;
        public readonly string ModeName;
        public readonly string StatusText;
        public readonly int Health;
        public readonly int MaxHealth;
        public readonly float HealthNormalized;
        public readonly float CargoLb;
        public readonly float CargoCapLb;
        public readonly float CargoNormalized;
        public readonly int CargoCount;
        public readonly bool Inside;
        public readonly Vector3 Position;

        public CourierDroneStatus(
            bool unlocked,
            int rank,
            bool deployed,
            bool destroyed,
            int ownerSlot,
            string ownerName,
            bool busyForLocal,
            string modeName,
            string statusText,
            int health,
            int maxHealth,
            float healthNormalized,
            float cargoLb,
            float cargoCapLb,
            float cargoNormalized,
            int cargoCount,
            bool inside,
            Vector3 position)
        {
            Unlocked = unlocked;
            Rank = rank;
            Deployed = deployed;
            Destroyed = destroyed;
            OwnerSlot = ownerSlot;
            OwnerName = ownerName;
            BusyForLocal = busyForLocal;
            ModeName = modeName;
            StatusText = statusText;
            Health = health;
            MaxHealth = maxHealth;
            HealthNormalized = healthNormalized;
            CargoLb = cargoLb;
            CargoCapLb = cargoCapLb;
            CargoNormalized = cargoNormalized;
            CargoCount = cargoCount;
            Inside = inside;
            Position = position;
        }
    }

    /// <summary>
    /// Public Courier Drone surface for UIs (the Field Operations tablet and other mods). Orders go
    /// through the same host gate as every other drone order: on the host or offline they apply at
    /// once, on a client they are sent to the host, which decides.
    /// </summary>
    public static class CourierDroneApi
    {
        public const string BusyPrompt = CourierDronePatch.DroneRules.BusyPrompt;
        public const string LockedPrompt = CourierDronePatch.DroneRules.LockedPrompt;

        /// <summary>The local player's view. Allocates nothing.</summary>
        public static CourierDroneStatus Status() => CourierDronePatch.GetApiStatus();

        public static bool Summon() => Execute(CourierDroneCommand.Summon);
        public static bool SendHome() => Execute(CourierDroneCommand.SendHome);
        public static bool Pilot() => Execute(CourierDroneCommand.Pilot);

        /// <summary>True when applied (host/offline) or sent (client); false when refused locally.</summary>
        public static bool Execute(CourierDroneCommand command) => CourierDronePatch.ExecuteApiCommand(command);

        /// <summary>Fills the tablet rows for the local player; returns the count, at most rows.Length.</summary>
        public static int GetCommandRows(CourierDroneCommandRow[] rows) => CourierDronePatch.GetApiCommandRows(rows);

        // -------------------------------------------------------------------------------------------
        // #782: the drone as a target. Y4NGZCompany's Blacksite soldiers load before this plugin and
        // bind these members by reflection (exact signatures), host-side. Every member is safe on any
        // peer and never throws: an internal failure returns the neutral value and logs once.
        // -------------------------------------------------------------------------------------------

        /// <summary>
        /// Bump only when an existing member's meaning or signature changes; new members alone do not
        /// require it. Reflected consumers read this field first and refuse a protocol they do not know.
        /// </summary>
        public const int ProtocolVersion = 1;

        /// <summary>One warning per member for the session; Blacksite soldiers ask every perception tick.</summary>
        private static readonly System.Collections.Generic.HashSet<string> Reported =
            new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);

        /// <summary>
        /// True while the drone is spawned and not destroyed this round. <paramref name="position"/> is
        /// this peer's drone visual world position, <paramref name="inside"/> whether it is inside the
        /// facility, <paramref name="health"/>/<paramref name="maxHealth"/> current and maximum health
        /// (host data; clients mirror it). False leaves the outs zero/false/0/0.
        /// </summary>
        public static bool TryGetDrone(out Vector3 position, out bool inside, out int health, out int maxHealth)
        {
            try
            {
                return CourierDronePatch.TryGetApiDrone(out position, out inside, out health, out maxHealth);
            }
            catch (System.Exception e)
            {
                ReportOnce(nameof(TryGetDrone), e);
                position = Vector3.zero;
                inside = false;
                health = 0;
                maxHealth = 0;
                return false;
            }
        }

        /// <summary>True while the drone can take damage: spawned, active, health above 0, not destroyed.</summary>
        public static bool IsTargetable()
        {
            try
            {
                return CourierDronePatch.IsApiDroneTargetable();
            }
            catch (System.Exception e)
            {
                ReportOnce(nameof(IsTargetable), e);
                return false;
            }
        }

        /// <summary>
        /// Host: applies <paramref name="damage"/> through the drone's own damage path (hit broadcast,
        /// flame burst answered at <paramref name="source"/>, retreat, death broadcast) and returns true
        /// iff it was applied (damage above 0, targetable, server authority). A client, or a drone that
        /// is not targetable, gets false and nothing is sent or changed. <paramref name="source"/> may be null.
        /// </summary>
        public static bool TryDamage(int damage, EnemyAI source)
        {
            try
            {
                return CourierDronePatch.TryApplyApiDroneDamage(damage, source);
            }
            catch (System.Exception e)
            {
                ReportOnce(nameof(TryDamage), e);
                return false;
            }
        }

        /// <summary>
        /// The <c>Y4NGZ_CourierDrone_Hitbox</c> trigger under the live drone visual, or null (no visual,
        /// destroyed, not targetable, or missing). Its world position is the drone body centre: aim there.
        /// </summary>
        public static Transform HitboxOrNull()
        {
            try
            {
                return CourierDronePatch.GetApiDroneHitbox();
            }
            catch (System.Exception e)
            {
                ReportOnce(nameof(HitboxOrNull), e);
                return null;
            }
        }

        /// <summary>
        /// True while the drone's own attack mark on <paramref name="enemy"/> is live: 8 s after a gun or flame
        /// hit, 20 s after a pointer attack names it (each later attack resets it to 8 s). Host data: false on clients and for null.
        /// </summary>
        public static bool HasRecentlyAttacked(EnemyAI enemy)
        {
            try
            {
                return CourierDronePatch.IsApiDroneAttackThreat(enemy);
            }
            catch (System.Exception e)
            {
                ReportOnce(nameof(HasRecentlyAttacked), e);
                return false;
            }
        }

        private static void ReportOnce(string member, System.Exception e)
        {
            if (!Reported.Add(member))
                return;

            Plugin.Log?.LogWarning($"[Y4NGZ.Drone] CourierDroneApi.{member} failed: {e} Logged once.");
        }
    }
}
