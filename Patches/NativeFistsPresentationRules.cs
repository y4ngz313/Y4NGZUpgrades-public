using System;

namespace Y4NGZUpgrades.Patches;

/// <summary>
/// Unity-free rules for the fist presentation session: the interactions, manifests and controller
/// parameters it uses, which session kind a player gets, when a lost session starts again, how
/// often it may try and how long a refusal holds it, which guard value a started body session
/// gets, which trigger takes a viewmodel out of Hidden, when the wall bool is on, which start
/// refusal waits, which event is a stale echo, and when the owner's raise click is ignored.
/// </summary>
internal static class NativeFistsPresentationRules
{
    /// <summary>
    /// The interaction started for the local player's own fists in normal play: the separate
    /// first-person fist model (its own prefab and animator) under the gameplay camera.
    /// </summary>
    internal const string FirstPersonInteractionId = "y4ngz.native-fists.firstperson";

    /// <summary>
    /// The interaction started for the local player's own body while the debug third-person
    /// camera shows it.
    /// </summary>
    internal const string OwnerInteractionId = "y4ngz.native-fists.owner";

    /// <summary>The interaction started for every other player's fists.</summary>
    internal const string RemoteInteractionId = "y4ngz.native-fists.remote";

    /// <summary>The first-person manifest, read from beside the plugin.</summary>
    internal const string FirstPersonManifestFile = "y4ngz-upgrades-fists-firstperson.manifest.json";

    /// <summary>The owner manifest, read from beside the plugin.</summary>
    internal const string OwnerManifestFile = "y4ngz-upgrades-fists-owner.manifest.json";

    /// <summary>The remote manifest, read from beside the plugin.</summary>
    internal const string RemoteManifestFile = "y4ngz-upgrades-fists-remote.manifest.json";

    /// <summary>The body controllers' guard int (owner under the debug third-person camera, remote).</summary>
    internal const string GuardParameter = "Y4NGZ_Fists_Guard";

    /// <summary>The body controllers' punch int.</summary>
    internal const string PunchParameter = "Y4NGZ_Fists_Punch";

    /// <summary><c>Y4NGZ_Fists_Guard</c>: raise the fists (Hidden to Equip).</summary>
    internal const int GuardRaise = 1;

    /// <summary><c>Y4NGZ_Fists_Guard</c>: hold the guard (Idle).</summary>
    internal const int GuardIdle = 2;

    /// <summary><c>Y4NGZ_Fists_Guard</c>: put the fists away (Unequip).</summary>
    internal const int GuardPutAway = 3;

    /// <summary><c>Y4NGZ_Fists_Punch</c>: no punch. A punch is <c>(int)NativeFistHand</c>.</summary>
    internal const int PunchNone = 0;

    /// <summary>First-person controller trigger: raise the fists (Hidden to Equip).</summary>
    internal const string EnterTrigger = "Y4NGZ_Fists_Enter";

    /// <summary>First-person controller trigger: show the fists in the guard (Hidden to Idle).</summary>
    internal const string SyncIdleTrigger = "SyncIdle";

    /// <summary>First-person controller trigger: the left punch.</summary>
    internal const string PunchLeftTrigger = "PunchLeft";

    /// <summary>First-person controller trigger: the right punch.</summary>
    internal const string PunchRightTrigger = "PunchRight";

    /// <summary>
    /// The first-person controller's wall bool: the plugin sets it from the local player's
    /// vanilla wall pose.
    /// </summary>
    internal const string NearWallBool = "FistsNearWall";

    // The vanilla UpperBodyEmotes weight that turns the wall bool on, and off.
    private const float WallOnWeight = 0.5f;
    private const float WallOffWeight = 0.25f;

    // The library appends the bundle path after the colon.
    private const string PreloadInProgressReason = "viewmodel.bundle_preload_in_progress:";

    /// <summary>The shortest unscaled time between two restart attempts for one record.</summary>
    internal const float RestartAttemptIntervalSeconds = 0.25f;

    /// <summary>
    /// Whether the per-frame pass starts a fist session for a player's record: the record wants
    /// fists on screen (Equipping, Idle or Punching), its last start was not refused for good, its
    /// handle is not active, no interaction of either presentation kind is active on that player,
    /// and the body is free. The last three conditions mirror the library's live-body auto-stop
    /// (<c>LiveBodyAnimatorPresenter.DetectAutoStopConditions</c>): a session started for a dead
    /// player, a player on a ladder or a player in a special interact animation is stopped on its
    /// first tick.
    /// </summary>
    internal static bool ShouldStartSession(
        NativeFistPhase phase,
        bool startRefused,
        bool handleActive,
        bool anyInteractionActive,
        bool playerDead,
        bool climbingLadder,
        bool inSpecialAnimation)
    {
        return WantsFists(phase) && !startRefused && !handleActive && !anyInteractionActive &&
               !playerDead && !climbingLadder && !inSpecialAnimation;
    }

    /// <summary>
    /// Whether a player's fist session is the first-person viewmodel: the local player's, except
    /// while the debug third-person camera shows its body, which then gets the owner body session.
    /// Every other player gets the remote body session.
    /// </summary>
    internal static bool UsesViewmodel(bool local, bool debugThirdPersonCamActive)
    {
        return local && !debugThirdPersonCamActive;
    }

    /// <summary>
    /// Whether the per-frame pass stops the local player's live session to start the other kind
    /// (<see cref="UsesViewmodel"/>): the record wants fists on screen and the live session is
    /// not the wanted kind. A put-away keeps playing in the kind it began in.
    /// </summary>
    internal static bool ShouldSwapKind(NativeFistPhase phase, bool liveViewmodel, bool wantViewmodel)
    {
        return WantsFists(phase) && liveViewmodel != wantViewmodel;
    }

    /// <summary>
    /// Whether the local player's fist session may start: not while the slide (with its exit) or
    /// the mantle holds the body. Both run as interaction sessions that hold the body and the
    /// camera, so the library refuses a fist start of either kind beside them as well; this gate
    /// keeps the fists from asking while the local slide or mantle state is set.
    /// </summary>
    internal static bool MayStartLocalSession(bool movementAnimationActive, bool slideActive, bool mantleActive)
    {
        return !movementAnimationActive && !slideActive && !mantleActive;
    }

    /// <summary>
    /// The first-person viewmodel's wall bool, from its current value and the local player's
    /// <c>UpperBodyEmotes</c> layer weight (the game's wall pose): on at 0.50, off at 0.25, and a
    /// weight between them keeps it. The game fades that layer with
    /// <c>Lerp(w, target, 15 * dt)</c>, so falling from 1 the weight passes 0.25 about 0.09 s
    /// after the player turns away, and with a 0.20 s blend out of the wall the hands are back in
    /// the guard about 0.29 s after it. A weight alternating between 0.43 and 0.57 every frame
    /// turns the flag on once when it starts from off (0.57 is above the on-threshold) and then
    /// keeps it on, since 0.43 stays above the off-threshold; from on it never changes. A brush
    /// that lifts the weight to about 0.2 for a frame never reaches 0.50.
    /// </summary>
    internal static bool IsNearWall(bool nearWall, float upperBodyWeight)
    {
        return nearWall ? upperBodyWeight > WallOffWeight : upperBodyWeight >= WallOnWeight;
    }

    /// <summary>
    /// Whether the per-frame pass may call the library's start for a record now: at least
    /// <see cref="RestartAttemptIntervalSeconds"/> after its last restart attempt, accepted or
    /// refused. A record never attempted has <see cref="float.NegativeInfinity"/>.
    /// </summary>
    internal static bool MayAttemptRestart(float now, float lastAttemptAt)
    {
        return now - lastAttemptAt >= RestartAttemptIntervalSeconds;
    }

    /// <summary>
    /// The guard value a session gets as soon as it starts (with the punch at
    /// <see cref="PunchNone"/>): a record still equipping raises the fists, every other start,
    /// and every late-join start, goes straight to the guard. A punch in flight is not replayed.
    /// </summary>
    internal static int GuardAfterStart(NativeFistPhase phase, bool lateJoin)
    {
        return phase == NativeFistPhase.Equipping && !lateJoin ? GuardRaise : GuardIdle;
    }

    /// <summary>
    /// The trigger that takes a first-person viewmodel out of its controller's Hidden state for
    /// the phase it presents, or null. Only Hidden consumes Enter (to Equip) and SyncIdle (to
    /// Idle), and a trigger no edge of the current state consumes stays set until one does. The
    /// put-away ends in Unequip, which has no outgoing edge and holds its last key; the session
    /// is removed there, so a SyncIdle left set would never fire. So a viewmodel gets exactly
    /// one of them, while still in Hidden: the raise for an equip, the guard for a guard or a
    /// punch (the punch trigger follows, which the guard consumes), nothing for a phase that
    /// shows no fists. Once out of Hidden it needs neither again: the controller's own edges
    /// carry the raise and the punches on to the guard, or to HandsOnWall near a wall and back
    /// to the guard when the flag clears.
    /// </summary>
    internal static string ViewmodelLeaveHiddenTrigger(bool leftHidden, NativeFistPhase phase)
    {
        if (leftHidden)
            return null;
        if (phase == NativeFistPhase.Equipping)
            return EnterTrigger;
        if (phase == NativeFistPhase.Idle || phase == NativeFistPhase.Punching)
            return SyncIdleTrigger;
        return null;
    }

    /// <summary>
    /// The phase a punch presents to take a first-person viewmodel out of Hidden
    /// (<see cref="ViewmodelLeaveHiddenTrigger"/>): a record still equipping raises, since Equip
    /// takes a punch trigger too; any other goes straight to the guard.
    /// </summary>
    internal static NativeFistPhase PunchLeaveHiddenPhase(NativeFistPhase recordPhase)
    {
        return recordPhase == NativeFistPhase.Equipping ? NativeFistPhase.Equipping : NativeFistPhase.Punching;
    }

    /// <summary>
    /// Whether a refused start means the session cannot start yet: another interaction holds the
    /// body or the camera, such as the slide or the mantle (<c>interaction_resource_busy</c>), a
    /// controller is set directly on the body animator outside the library
    /// (<c>player_animator_owned_externally</c>), or the first-person bundle is still loading from
    /// its preload (<c>viewmodel.bundle_preload_in_progress:</c> and the bundle path). The record
    /// waits without a handle and the per-frame pass retries. Any other refusal lasts: the record is
    /// left alone until an event, the owner's click or the snapshot starts it again.
    /// </summary>
    internal static bool IsWaitRefusal(string reason)
    {
        return string.Equals(reason, "interaction_resource_busy", StringComparison.Ordinal) ||
               string.Equals(reason, "player_animator_owned_externally", StringComparison.Ordinal) ||
               (reason != null && reason.StartsWith(PreloadInProgressReason, StringComparison.Ordinal));
    }

    /// <summary>
    /// Whether a record's lasting start refusal still holds it: only while the wanted session kind
    /// is the kind that was refused. When the debug third-person camera turns on or off, the other
    /// kind may start at once.
    /// </summary>
    internal static bool RefusalHolds(bool startRefused, bool refusedViewmodel, bool wantViewmodel)
    {
        return startRefused && refusedViewmodel == wantViewmodel;
    }

    /// <summary>
    /// Whether a guard (Idle) event for the owner belongs to a punch older than its record's last
    /// one, so it must not cut the punch now playing: the owner chains a punch as soon as its
    /// prediction ends the last one, before the host's guard event for that one arrives.
    /// Observers never predict and get events in host order, so they take every guard event.
    /// Sequences wrap, compared the way <c>NativeFistSessionModel</c> accepts them.
    /// </summary>
    internal static bool IsStaleIdle(bool hasPunchSequence, uint lastPunchSequence, uint idleSequence)
    {
        return hasPunchSequence && unchecked((int)(idleSequence - lastPunchSequence)) < 0;
    }

    /// <summary>
    /// Whether an event the owner gets while it is Inactive answers a request made after its last
    /// own leave (the sprint put-away or the interrupt it sent): its sequence is wrap-newer than
    /// that leave's, or no leave is recorded. Such an event follows a click whose raise a stale
    /// Inactive cut, and applies; an older or equal one echoes the session the owner left and is
    /// dropped. Sequence 0 never applies: the owner never sends it, and the host sends it only
    /// with the guard that ends an equip with no punch queued, which reaches an Inactive owner
    /// only for a session it left (the equip's own event already moved it out of Inactive).
    /// </summary>
    internal static bool IsEventAfterLeave(bool hasLeaveSequence, uint leaveSequence, uint eventSequence)
    {
        return eventSequence != 0 &&
               (!hasLeaveSequence || unchecked((int)(eventSequence - leaveSequence)) > 0);
    }

    /// <summary>
    /// Whether the owner's raise click may start the fists at <paramref name="now"/>: not before
    /// <paramref name="allowedAt"/>, <see cref="NativeFistSessionModel.UnequipSeconds"/> after its
    /// last sprint put-away began, both on unscaled time. The host refuses a raise until its
    /// put-away ends and sends no answer, so a raise predicted in that window would be cut by the
    /// host's Inactive; the click is ignored instead. Never set (0) allows every click.
    /// </summary>
    internal static bool MayRaiseAfterSprintExit(float now, float allowedAt)
    {
        return now >= allowedAt;
    }

    // Equipping, Idle and Punching show fists; Inactive and Unequipping do not start a session.
    private static bool WantsFists(NativeFistPhase phase)
    {
        return phase == NativeFistPhase.Equipping ||
               phase == NativeFistPhase.Idle ||
               phase == NativeFistPhase.Punching;
    }
}
