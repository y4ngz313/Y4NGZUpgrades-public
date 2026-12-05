// Decides when the Field Operations Tablet keeps the vanilla first-person arms shown over
// First-Person View, which presentation owns those arms (a slide or mantle, or the tablet), and
// whether First-Person View hides its own body arms meanwhile.
// No Unity or game types; compile-linked into verification/ArmVisibilityChecks.
namespace Y4NGZUpgrades.Patches
{
    internal enum FirstPersonArmsOwner { None, Movement, Tablet }

    internal enum FirstPersonArmsRequest { MovementBegin, MovementEnd, TabletHold, TabletRelease }

    internal static class FirstPersonArmsHoldRules
    {
        /// <summary>
        /// First-Person View hides the vanilla arms of a player who stands still holding no item, and the
        /// tablet is not an item. The tablet keeps them shown only while First-Person View shows the local
        /// body (vanilla alone never hides them), the player is alive, the drone pilot (which hides them on
        /// purpose) is off and the debug third-person camera (which owns them) is off.
        /// </summary>
        internal static bool TabletWantsArmsHeld(
            bool tabletActive, bool fpvBodyShown, bool playerDead, bool dronePiloting, bool debugThirdPerson) =>
            tabletActive && fpvBodyShown && !playerDead && !dronePiloting && !debugThirdPerson;

        /// <summary>
        /// A slide or mantle always takes the arms and ends only its own presentation; the tablet never
        /// takes them from a slide or mantle and releases only its own hold.
        /// </summary>
        internal static FirstPersonArmsOwner NextOwner(FirstPersonArmsOwner current, FirstPersonArmsRequest request)
        {
            switch (request)
            {
                case FirstPersonArmsRequest.MovementBegin:
                    return FirstPersonArmsOwner.Movement;
                case FirstPersonArmsRequest.MovementEnd:
                    return current == FirstPersonArmsOwner.Movement ? FirstPersonArmsOwner.None : current;
                case FirstPersonArmsRequest.TabletHold:
                    return current == FirstPersonArmsOwner.Movement ? current : FirstPersonArmsOwner.Tablet;
                case FirstPersonArmsRequest.TabletRelease:
                    return current == FirstPersonArmsOwner.Tablet ? FirstPersonArmsOwner.None : current;
                default:
                    return current;
            }
        }

        /// <summary>
        /// The value of First-Person View's body-arm input, true when its body's arms and arm-only
        /// cosmetics are hidden: always true while the tablet owns the vanilla arms, so only one pair
        /// shows, otherwise First-Person View's own value. It never turns a true into false. The owner is
        /// the one this frame's tablet request leaves, because First-Person View reads the input before
        /// that request is applied: a hold's first frame already hides the body arms, a release frame
        /// already returns First-Person View's own value, and a slide or mantle passes it through.
        /// </summary>
        internal static bool FirstPersonViewHidesBodyArms(FirstPersonArmsOwner owner, bool firstPersonViewHides) =>
            owner == FirstPersonArmsOwner.Tablet || firstPersonViewHides;
    }
}
