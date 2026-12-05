namespace Y4NGZUpgrades.Patches
{
    // These values are part of the wire protocol; never renumber them.
    internal enum FieldTabletDeviceKind : byte { None = 0, Turret = 1, Landmine = 2, SpikeTrap = 3, BigDoor = 4 }

    internal struct FieldTabletDeviceRequest
    {
        public bool SenderFound;
        public bool SenderAlive;
        public int SenderTier;
        public float Now;
        public float SenderCooldownUntil;
        public bool DeviceFound;
        public FieldTabletDeviceKind Kind;
        public bool IsSentry;
        public bool DeviceArmed;
        public float DeviceOfflineUntil;
        public bool DoorPowered;
        public float Distance;
    }

    internal static class FieldTabletDeviceRule
    {
        internal const float AimRange = 28f;
        internal const float HostRangeSlack = 4f;
        internal const float HoldSeconds = 1f;
        internal const float OfflineSeconds = 10f;
        internal const float CooldownSeconds = 20f;
        internal const float SpliceSeconds = 4f;
        internal const float HandBackSeconds = 0.5f;
        internal const float SpliceDoneSeconds = 1.15f;
        internal const float PendingTimeoutSeconds = 2f;

        internal const byte ReasonNone = 0, ReasonNoTier = 1, ReasonCooldown = 2, ReasonRefused = 5,
            ReasonOutOfRange = 6, ReasonNotArmed = 7, ReasonNoDevice = 8;

        internal static byte Decide(in FieldTabletDeviceRequest r)
        {
            if (!r.SenderFound || !r.SenderAlive)
                return ReasonRefused;
            if (r.SenderTier < 1)
                return ReasonNoTier;
            if (!r.DeviceFound || r.Kind == FieldTabletDeviceKind.None || r.IsSentry)
                return ReasonNoDevice;
            if (r.Distance > AimRange + HostRangeSlack || float.IsNaN(r.Distance))
                return ReasonOutOfRange;
            if (r.Kind == FieldTabletDeviceKind.BigDoor)
                return r.DoorPowered ? ReasonNone : ReasonRefused;
            if (r.DeviceOfflineUntil > r.Now || !r.DeviceArmed)
                return ReasonNotArmed;
            if (r.Now < r.SenderCooldownUntil)
                return ReasonCooldown;
            return ReasonNone;
        }
    }
}
