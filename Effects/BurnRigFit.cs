using System;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>A world-space point without a Unity dependency.</summary>
    internal struct BurnFitPoint
    {
        public float X, Y, Z;

        public BurnFitPoint(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }
    }

    /// <summary>The body region covered by one fitted flame emitter.</summary>
    internal enum BurnEmitterRole : byte
    {
        Single,
        Top,
        Middle,
        Lower,
    }

    /// <summary>A fitted flame position and its body region.</summary>
    internal struct BurnEmitterSlot
    {
        public BurnFitPoint Position;
        public BurnEmitterRole Role;
    }

    /// <summary>Fits the vanilla Forest Giant fire rig to an enemy's world bounds (#608).</summary>
    internal static class BurnRigFit
    {
        public const float GiantReferenceHeight = 8f;
        public const float MinParticleScale = 0.3f, MaxParticleScale = 1f;
        public const int MaxEmitters = 6;
        public const float PanicFlameBoost = 0.25f;
        public const float PanicLightBoost = 0.2f;
        public const float MinFlickerHz = 8f, MaxFlickerHz = 12f, FlickerAmplitude = 0.12f;
        public const float MinLightIntensityScale = 0.35f;
        public const float MinLightRange = 2.5f, GiantLightRange = 7f;
        public const float GlowIntensity = 0.3f;
        public const float GlowR = 1f, GlowG = 0.38f, GlowB = 0.08f;

        /// <summary>Height relative to the giant, clamped to [0.3, 1]; unknown heights use the floor.</summary>
        public static float ParticleScale(float bodyHeight) => KnownHeight(bodyHeight)
            ? Math.Max(MinParticleScale, Math.Min(MaxParticleScale, bodyHeight / GiantReferenceHeight))
            : MinParticleScale;

        /// <summary>Small creatures use one emitter; taller bodies gain coverage up to six.</summary>
        public static int EmitterCount(float bodyHeight)
        {
            if (!KnownHeight(bodyHeight) || bodyHeight < 0.9f)
                return 1;
            if (bodyHeight < 1.5f)
                return 2;
            if (bodyHeight < 3f)
                return 4;
            if (bodyHeight < 5f)
                return 5;
            return MaxEmitters;
        }

        /// <summary>Fills the available slots inside the world AABB, with lower flames spread around its base.</summary>
        public static int PlaceEmitters(float centerX, float centerY, float centerZ,
            float sizeX, float sizeY, float sizeZ, BurnEmitterSlot[] output)
        {
            if (output == null || output.Length == 0)
                return 0;

            int count = Math.Min(EmitterCount(sizeY), output.Length);
            if (count == 1)
            {
                output[0] = new BurnEmitterSlot
                {
                    Position = new BurnFitPoint(centerX, centerY, centerZ),
                    Role = BurnEmitterRole.Single,
                };
                return 1;
            }

            float minY = centerY - sizeY * 0.5f;
            if (count == 2)
            {
                output[0] = new BurnEmitterSlot
                {
                    Position = new BurnFitPoint(centerX, minY + sizeY * 0.75f, centerZ),
                    Role = BurnEmitterRole.Top,
                };
                output[1] = new BurnEmitterSlot
                {
                    Position = new BurnFitPoint(centerX, minY + sizeY * 0.3f, centerZ),
                    Role = BurnEmitterRole.Lower,
                };
                return 2;
            }

            output[0] = new BurnEmitterSlot
            {
                Position = new BurnFitPoint(centerX, minY + sizeY * 0.85f, centerZ),
                Role = BurnEmitterRole.Top,
            };
            output[1] = new BurnEmitterSlot
            {
                Position = new BurnFitPoint(centerX, minY + sizeY * 0.55f, centerZ),
                Role = BurnEmitterRole.Middle,
            };
            int lowerCount = count - 2;
            float radiusX = 0.35f * sizeX, radiusZ = 0.35f * sizeZ;
            double angleStep = 2d * Math.PI / lowerCount;
            for (int k = 0; k < lowerCount; k++)
            {
                double angle = Math.PI / 4d + angleStep * k;
                output[k + 2] = new BurnEmitterSlot
                {
                    Position = new BurnFitPoint(
                        centerX + radiusX * (float)Math.Cos(angle),
                        minY + sizeY * (k % 2 == 0 ? 0.15f : 0.35f),
                        centerZ + radiusZ * (float)Math.Sin(angle)),
                    Role = BurnEmitterRole.Lower,
                };
            }
            return count;
        }

        /// <summary>World-space flame sphere radius, clamped to [0.08, 1.2] metres.</summary>
        public static float EmitterRadius(float bodyHeight) => KnownHeight(bodyHeight)
            ? Math.Max(0.08f, Math.Min(1.2f, 0.18f * bodyHeight))
            : 0.08f;

        /// <summary>Shares the height-scaled authored rate across the fitted emitters.</summary>
        public static float EmitterRate(float authoredRate, float bodyHeight, int count)
        {
            if (!(authoredRate >= 0f) || float.IsInfinity(authoredRate))
                return 0f;
            float rateScale = Math.Max(0.55f, (float)Math.Sqrt(ParticleScale(bodyHeight)));
            return authoredRate * rateScale / Math.Max(1, count);
        }

        /// <summary>Smaller creatures retain at least 65 percent of the authored particle lifetime.</summary>
        public static float LifetimeScale(float bodyHeight) => 0.5f + 0.5f * ParticleScale(bodyHeight);

        /// <summary>Panic increases the fitted particle scale by at most 25 percent.</summary>
        public static float FlameScale(float bodyHeight, float panicBlend) =>
            ParticleScale(bodyHeight) * (1f + PanicFlameBoost * ClampBlend(panicBlend));

        /// <summary>Height sets the base light intensity; panic adds at most 20 percent.</summary>
        public static float LightIntensityScale(float bodyHeight, float panicBlend)
        {
            float baseScale = KnownHeight(bodyHeight)
                ? Math.Min(1f, MinLightIntensityScale + (1f - MinLightIntensityScale) * bodyHeight / GiantReferenceHeight)
                : MinLightIntensityScale;
            return baseScale * (1f + PanicLightBoost * ClampBlend(panicBlend));
        }

        /// <summary>Height sets the light's world range between 2.5 and 7 metres.</summary>
        public static float LightRange(float bodyHeight) => KnownHeight(bodyHeight)
            ? Math.Min(GiantLightRange, MinLightRange + 0.6f * bodyHeight)
            : MinLightRange;

        /// <summary>A flame can snap to a bone within half the body height, with a 0.25 metre minimum.</summary>
        public static float AnchorSnapDistance(float bodyHeight) => KnownHeight(bodyHeight)
            ? Math.Max(0.25f, 0.5f * bodyHeight)
            : 0.25f;

        /// <summary>Finds the nearest bone within the inclusive radius; the lowest index wins a tie.</summary>
        public static int ChooseAnchor(BurnFitPoint point, BurnFitPoint[] bones, int boneCount, float maxDistance)
        {
            if (bones == null || boneCount <= 0 || !(maxDistance >= 0f))
                return -1;

            int count = Math.Min(boneCount, bones.Length);
            int nearest = -1;
            double nearestSquared = (double)maxDistance * maxDistance;
            for (int i = 0; i < count; i++)
            {
                double dx = (double)point.X - bones[i].X;
                double dy = (double)point.Y - bones[i].Y;
                double dz = (double)point.Z - bones[i].Z;
                double distanceSquared = dx * dx + dy * dy + dz * dz;
                if (distanceSquared <= nearestSquared && (nearest < 0 || distanceSquared < nearestSquared))
                {
                    nearest = i;
                    nearestSquared = distanceSquared;
                }
            }
            return nearest;
        }

        /// <summary>The fractional part of the seed's magnitude selects 8-12 Hz; unknown seeds use 10 Hz.</summary>
        public static float FlickerHz(float seed)
        {
            if (float.IsNaN(seed) || float.IsInfinity(seed))
                return 10f;
            float magnitude = Math.Abs(seed);
            float fraction = (float)(magnitude - Math.Floor(magnitude));
            return MinFlickerHz + (MaxFlickerHz - MinFlickerHz) * fraction;
        }

        /// <summary>Deterministic light modulation within [0.88, 1.12]; unknown times leave intensity unchanged.</summary>
        public static float Flicker(float time, float seed)
        {
            if (float.IsNaN(time) || float.IsInfinity(time))
                return 1f;
            return 1f + FlickerAmplitude * (float)Math.Sin(2d * Math.PI * FlickerHz(seed) * time);
        }

        private static bool KnownHeight(float height) => height > 0f && !float.IsInfinity(height);

        private static float ClampBlend(float blend)
        {
            if (!(blend > 0f))
                return 0f;
            return blend < 1f ? blend : 1f;
        }
    }

    /// <summary>Overlapping burns share one pre-burn renderer snapshot, restored by the last releaser.</summary>
    internal sealed class BurnGlowLedger<T>
    {
        private struct Entry
        {
            public T Snapshot;
            public int References;
        }

        private readonly System.Collections.Generic.Dictionary<int, Entry> _entries =
            new System.Collections.Generic.Dictionary<int, Entry>();

        /// <summary>Captures once for a new renderer; overlapping acquisitions only increment its reference count.</summary>
        public bool Acquire(int key, Func<T> capture)
        {
            if (_entries.TryGetValue(key, out Entry entry))
            {
                entry.References++;
                _entries[key] = entry;
                return false;
            }

            _entries.Add(key, new Entry { Snapshot = capture(), References = 1 });
            return true;
        }

        public int RefCount(int key) => _entries.TryGetValue(key, out Entry entry) ? entry.References : 0;

        /// <summary>Only the last release returns the first acquisition's snapshot; other releases return default.</summary>
        public bool Release(int key, out T snapshot)
        {
            snapshot = default;
            if (!_entries.TryGetValue(key, out Entry entry))
                return false;
            if (entry.References > 1)
            {
                entry.References--;
                _entries[key] = entry;
                return false;
            }

            _entries.Remove(key);
            snapshot = entry.Snapshot;
            return true;
        }

        public int Count => _entries.Count;
    }
}
