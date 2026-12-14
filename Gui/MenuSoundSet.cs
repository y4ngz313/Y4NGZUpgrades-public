using System;

namespace Y4NGZUpgrades.Gui
{
    /// <summary>The player menu's sound events.</summary>
    internal enum MenuSound
    {
        Move,
        Click,
        Close,
        Buy,
        Refused
    }

    /// <summary>
    /// The player menu's clips and the gain each one plays at. Every gain is derived from the clip's measured
    /// loudness, so the set sits level with the vanilla UI sounds. Move has two clips, played at random.
    /// </summary>
    internal static class MenuSoundSet
    {
        internal const string Folder = "MenuSfx";

        /// <summary>
        /// The median loudness, in LUFS, of the vanilla HUD and main-menu UI clips; every clip's gain brings it there.
        /// </summary>
        internal const float TargetLoudness = -35.6f;

        private static readonly MenuSound[] Sounds =
        {
            MenuSound.Move, MenuSound.Move, MenuSound.Click, MenuSound.Close, MenuSound.Buy, MenuSound.Refused
        };

        private static readonly string[] Files =
        {
            "menu01.wav", "menu02.wav", "click.wav", "exit.wav", "buy.wav", "refused.wav"
        };

        /// <summary>
        /// Each shipped clip's loudness in LUFS: its loudest 400 ms window, K-weighted (ITU-R BS.1770), mono.
        /// </summary>
        private static readonly float[] Loudness =
        {
            -23.48f, -23.40f, -27.55f, -16.10f, -17.20f, -16.45f
        };

        private static readonly float[] Gains = ComputeGains();

        internal static int ClipCount => Files.Length;

        internal static MenuSound SoundOf(int clip) => Sounds[clip];

        internal static string File(int clip) => Files[clip];

        internal static float ClipLoudness(int clip) => Loudness[clip];

        internal static float Gain(int clip) => Gains[clip];

        private static float[] ComputeGains()
        {
            var gains = new float[Loudness.Length];
            for (int i = 0; i < gains.Length; i++)
                gains[i] = (float)Math.Pow(10.0, (TargetLoudness - Loudness[i]) / 20.0);
            return gains;
        }
    }
}
