namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Which other animation on a player cancels a running Foreman gesture, and when the gesture
    /// layer keeps the presenter's weight over vanilla's per-frame write. Sprint, walk and idle
    /// deliberately have no hook: a gesture runs on top of locomotion and never touches it.
    /// </summary>
    internal static class ForemanGestureCancelRules
    {
        // Another pack's interaction cancels the gesture; Foreman's own start replaces its
        // gesture itself, and a request without a pack id is not an interaction.
        internal static bool CancelsForInteractionStart(string requestPackId, string foremanPackId)
        {
            return !string.IsNullOrEmpty(requestPackId)
                && !string.Equals(requestPackId, foremanPackId, System.StringComparison.Ordinal);
        }

        // Only crouch entry cancels. Standing up never does, so the sprint path's Crouch(false)
        // never ends a gesture.
        internal static bool CancelsForCrouch(bool requestedCrouch, bool currentlyCrouching)
        {
            return requestedCrouch && !currentlyCrouching;
        }

        // Entering a ladder or a special interact animation cancels; leaving one does not.
        internal static bool CancelsForSpecialAnimation(bool entering)
        {
            return entering;
        }

        // Mirrors the single guard of PlayerControllerB.PerformEmote: only an emote vanilla will
        // actually start cancels.
        internal static bool CancelsForVanillaEmote(
            bool performed, bool ownerControlled, bool conditionsMet, float timeSinceStartingEmote)
        {
            return performed && ownerControlled && conditionsMet && timeSinceStartingEmote >= 0.5f;
        }

        // True while a gesture state plays and will not reach its end in this frame's animator
        // evaluation. On the frame it ends, the layer falls to vanilla's weight so the empty
        // default state never renders at full weight.
        internal static bool KeepsGestureLayerWeight(
            bool gestureStatePlaying, float normalizedTime, float stateLengthSeconds, float deltaTime)
        {
            return gestureStatePlaying
                && stateLengthSeconds > 0f
                && (1f - normalizedTime) * stateLengthSeconds > deltaTime;
        }
    }
}
