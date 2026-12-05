using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Unity-free fist impact audio shared by the host, every receiver and the rule checks: a hit
    /// kind's clip family (knuckle on walls and objects, flesh on creatures and players, none on a
    /// miss) and the clip a variant index names in it. The host sends the variant; every peer
    /// resolves the same clip name from the bundle <see cref="BundleFileName"/>.
    /// </summary>
    internal static class NativeFistImpactAudioRules
    {
        internal const string BundleFileName = "y4ngz-fist-audio.bundle";

        /// <summary>The variant of a hit that plays no fist clip.</summary>
        internal const byte NoClip = byte.MaxValue;

        internal static readonly IReadOnlyList<string> KnuckleClips = Array.AsReadOnly(new[]
        {
            "Y4NGZ_FistKnuckle_01",
            "Y4NGZ_FistKnuckle_02",
            "Y4NGZ_FistKnuckle_03",
            "Y4NGZ_FistKnuckle_04",
        });

        internal static readonly IReadOnlyList<string> FleshClips = Array.AsReadOnly(new[]
        {
            "Y4NGZ_FistFlesh_01",
            "Y4NGZ_FistFlesh_02",
            "Y4NGZ_FistFlesh_03",
            "Y4NGZ_FistFlesh_04",
        });

        /// <summary>The clips a hit of <paramref name="kind"/> picks from; empty for a miss or an unknown kind.</summary>
        internal static IReadOnlyList<string> Family(NativeFistHitKind kind) => kind switch
        {
            NativeFistHitKind.Surface => KnuckleClips,
            NativeFistHitKind.Enemy or NativeFistHitKind.ClingingEnemy or NativeFistHitKind.Player => FleshClips,
            _ => Array.Empty<string>(),
        };

        /// <summary>The clip <paramref name="variant"/> names in the family of <paramref name="kind"/>, or null outside it.</summary>
        internal static string ClipName(NativeFistHitKind kind, byte variant)
        {
            IReadOnlyList<string> family = Family(kind);
            return variant < family.Count ? family[variant] : null;
        }
    }
}
