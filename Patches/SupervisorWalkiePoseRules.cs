using System;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>What else the transmitting player's arms are doing, as this peer shows it.</summary>
    internal enum WalkieArmUse
    {
        Free,
        /// <summary>A Y4NGZInteractions first-person presentation: only the speaker's own arms are taken.</summary>
        FirstPersonArms,
        /// <summary>The left hand, or the whole body, is in use: no raise anywhere.</summary>
        LeftHandOrBody,
    }

    /// <summary>
    /// Supervisor walkie pose rules: when the left hand goes to the helmet, and where the raise,
    /// hold and lower sections of the pose clips are sampled. The voice path reads none of this.
    /// </summary>
    internal static class SupervisorWalkiePoseRules
    {
        /// <summary>Share of the raise over which the clip fades in over the game's own arm pose.</summary>
        internal const float FadeShare = 0.3f;

        /// <summary>
        /// Every fact that keeps the hand down. Each is what this peer knows of the speaker: the
        /// vanilla ones are set on every peer, the others are true while this peer plays that
        /// presentation on the speaker. Hands on a wall are not a fact here: the pose takes the
        /// left arm and the right hand stays on the wall.
        /// </summary>
        internal static WalkieArmUse ArmUse(
            bool twoHandedItem,
            bool twoHandedAnimation,
            bool zapGunMinigame,
            bool fieldTablet,
            bool ladder,
            bool realWalkie,
            bool emote,
            bool grenadePinPull,
            bool pingGesture,
            bool slideOrMantle,
            bool terminalOrLever,
            bool heldByEnemy,
            bool vehicleSeat,
            bool bodySession,
            bool firstPersonSession)
        {
            if (twoHandedItem || twoHandedAnimation || zapGunMinigame || fieldTablet || ladder || realWalkie
                || emote || grenadePinPull || pingGesture || slideOrMantle || terminalOrLever || heldByEnemy
                || vehicleSeat || bodySession)
                return WalkieArmUse.LeftHandOrBody;

            return firstPersonSession ? WalkieArmUse.FirstPersonArms : WalkieArmUse.Free;
        }

        /// <summary>What every peer shows on the speaker's body.</summary>
        internal static bool BodyRaises(bool transmitting, bool aliveAndControlled, WalkieArmUse use)
        {
            return transmitting && aliveAndControlled && use != WalkieArmUse.LeftHandOrBody;
        }

        /// <summary>
        /// What the speaker sees on their own first-person arms. No other player's arms are posed,
        /// and the speaker's are not while First Person View draws the body in their place: the
        /// body clip is then what the speaker sees.
        /// </summary>
        internal static bool FirstPersonRaises(
            bool transmitting, bool aliveAndControlled, bool localPlayer, bool bodyDrawnInFirstPerson, WalkieArmUse use)
        {
            return transmitting && aliveAndControlled && localPlayer && !bodyDrawnInFirstPerson && use == WalkieArmUse.Free;
        }

        /// <summary>The raised amount, 0 to 1, one frame later.</summary>
        internal static float Step(float raised, bool raise, float deltaSeconds, float raiseSeconds, float lowerSeconds)
        {
            float next = raise ? raised + deltaSeconds / raiseSeconds : raised - deltaSeconds / lowerSeconds;
            return Math.Min(1f, Math.Max(0f, next));
        }

        /// <summary>
        /// Where a clip laid out as raise, hold, lower is sampled. The lower section is the raise
        /// run backwards, so a raise that is cut short lowers from the pose it reached.
        /// </summary>
        internal static float ClipSeconds(float raised, bool raise, float raiseEndSeconds, float lowerStartSeconds, float lengthSeconds)
        {
            return raise
                ? raised * raiseEndSeconds
                : lowerStartSeconds + (1f - raised) * (lengthSeconds - lowerStartSeconds);
        }

        /// <summary>The clip's weight over the game's own pose: eased in over the first part of the raise.</summary>
        internal static float Weight(float raised)
        {
            float t = Math.Min(1f, Math.Max(0f, raised / FadeShare));
            return t * t * (3f - 2f * t);
        }
    }
}
