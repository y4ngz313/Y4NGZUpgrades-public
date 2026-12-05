using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Y4NGZInteractions.InteractionAnimationApi;
using Y4NGZUpgrades.Interactive;
using Y4NGZUpgrades.Patches;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>
    /// Plays the Escape Artist slide and mantle animations as interaction-library sessions of the
    /// movement pack (<see cref="MovementPlayerAnimationRuntimeAssets"/>), one per player. The library
    /// swaps the movement controller in and back, fades its layers and shows each layer to its
    /// viewers. This class starts and ends the sessions, keeps the held item stowed for each, plays a
    /// slide's exit and ends it and a mantle on time, and collapses the local head while the slide
    /// draws the player's own body around the first-person camera.
    /// </summary>
    internal static class SlideAnimationBridge
    {
        private const string StowReason = "movement-animation";
        // Backstop only; every session end releases its stow.
        private const float StowTimeoutSeconds = 8f;

        private static readonly Vector3 CollapsedHeadScale = new Vector3(0.001f, 0.001f, 0.001f);
        private static readonly int SlideStartStateHash = Animator.StringToHash("SlideStart");
        private static readonly int Mantle1mStateHash = Animator.StringToHash("Mantle1m");
        private static readonly int Mantle2mStateHash = Animator.StringToHash("Mantle2m");

        private static readonly Dictionary<PlayerControllerB, MovementSession> Sessions =
            new Dictionary<PlayerControllerB, MovementSession>();
        private static readonly List<PlayerControllerB> ScratchPlayers = new List<PlayerControllerB>();
        // Stows of sessions the library or another consumer ended. Released after the next session
        // takes its own stow, or at the next Tick, so a handover never re-equips the item in between.
        private static readonly List<HeldItemStowHandle> PendingStowReleases = new List<HeldItemStowHandle>();
        private static readonly Action<InteractionAnimationFrame> LocalSlideHeadCallback = OnLocalSlidePostAnimation;
        private static bool _endedSubscribed;
        private static string _lastStartFailure;
        private static bool FirstPersonViewProbeResolved;
        private static AccessTools.FieldRef<bool> FirstPersonViewLocalBodyShown;
        private static bool FirstPersonViewArmSteerAttempted;
        private static bool FirstPersonViewArmSteerDisabled;

        private enum MovementAnimKind
        {
            Slide,
            Mantle1m,
            Mantle2m,
        }

        private sealed class MovementSession
        {
            internal InteractionAnimationHandle Handle;
            internal MovementAnimKind Kind;
            internal bool Local;
            internal float StartedAt;
            internal bool Exiting;
            internal float ExitStartedAt;
            // A mantle's whole session: its gameplay ends at 0.9 of it and its clip at its end.
            internal float SessionSeconds;
            internal HeldItemStowHandle Stow;
            internal Transform Head;
            internal Vector3 HeadScale;
            internal bool HeadCollapsed;
            internal int FullBodyLayer;
            internal int FirstPersonArmsLayer;
            internal int LocalBodyLayer;
            internal bool FirstPosePending;
        }

        internal static bool Begin(PlayerControllerB player)
        {
            return BeginSession(player, MovementAnimKind.Slide, 0f);
        }

        /// <summary>Starts a mantle whose clip plays to its end over <paramref name="sessionSeconds"/>.</summary>
        internal static bool BeginMantle(PlayerControllerB player, bool tall, float sessionSeconds)
        {
            return BeginSession(player, tall ? MovementAnimKind.Mantle2m : MovementAnimKind.Mantle1m, sessionSeconds);
        }

        /// <summary>
        /// True while the player slides (its exit included) or mantles. A mantle's gameplay, and so
        /// this, ends at 0.9 of its session while its clip plays on to the end.
        /// </summary>
        internal static bool IsActive(PlayerControllerB player)
        {
            if (!TryGetLiveSession(player, out MovementSession session))
                return false;

            return session.Kind == MovementAnimKind.Slide ||
                EscapeArtistMovementRules.MantleGameplayActive(Time.time - session.StartedAt, session.SessionSeconds);
        }

        /// <summary>True while the player has a slide session, its exit hold included; never for a mantle.</summary>
        internal static bool IsSlideActive(PlayerControllerB player)
        {
            return TryGetLiveSession(player, out MovementSession session) && session.Kind == MovementAnimKind.Slide;
        }

        /// <summary>Whether a slide start for the player begins a session; false while its slide runs and has not begun its exit.</summary>
        internal static bool SlideStartBeginsSession(PlayerControllerB player)
        {
            bool sliding = TryGetLiveSession(player, out MovementSession session) && session.Kind == MovementAnimKind.Slide;
            return EscapeArtistMovementRules.SlideStartBeginsSession(sliding, sliding && session.Exiting);
        }

        /// <summary>Whether a mantle start for the player begins a session; false while its mantle's gameplay part runs.</summary>
        internal static bool MantleStartBeginsSession(PlayerControllerB player)
        {
            bool mantling = TryGetLiveSession(player, out MovementSession session) && session.Kind != MovementAnimKind.Slide;
            return EscapeArtistMovementRules.MantleStartBeginsSession(
                mantling, mantling ? Time.time - session.StartedAt : 0f, mantling ? session.SessionSeconds : 0f);
        }

        /// <summary>True while the player has a slide or mantle session, a mantle's clip tail included.</summary>
        internal static bool HasSession(PlayerControllerB player)
        {
            return TryGetLiveSession(player, out _);
        }

        /// <summary>The movement layer indices of the player's session, found when it started; -1 without one.</summary>
        internal static void GetMovementLayers(
            PlayerControllerB player, out int fullBody, out int firstPersonArms, out int localBody)
        {
            fullBody = -1;
            firstPersonArms = -1;
            localBody = -1;
            if ((object)player == null || !Sessions.TryGetValue(player, out MovementSession session))
                return;

            fullBody = session.FullBodyLayer;
            firstPersonArms = session.FirstPersonArmsLayer;
            localBody = session.LocalBodyLayer;
        }

        /// <summary>An observer's mantle session from the gameplay seconds its owner sent.</summary>
        internal static float ResolveMantleSessionSeconds(bool tall, float receivedSeconds)
        {
            return EscapeArtistMovementRules.RemoteMantleSessionSeconds(receivedSeconds, MantleClipSeconds(tall));
        }

        private static float MantleClipSeconds(bool tall)
        {
            return tall ? PanicSlideUpgrade.MANTLE_TWO_METER_SECONDS : PanicSlideUpgrade.MANTLE_ONE_METER_SECONDS;
        }

        // Also consumed by LedgeMantlePatch/PanicSlidePatch: when First-Person View is actively
        // showing the local body, its priority-0 LateUpdate postfix re-poses the gameplay camera
        // from the body's head bone and re-decides vanilla-arms visibility. PanicSlidePatch's
        // priority -100 LateUpdate postfix runs after it, so our camera-composed FP viewmodel
        // presentation yields to First-Person View's pose instead of overwriting it.
        internal static bool IsFirstPersonViewLocalBodyShown()
        {
            if (!FirstPersonViewProbeResolved)
            {
                FirstPersonViewProbeResolved = true;
                Type controllerType = ResolveFirstPersonViewController();

                try
                {
                    FieldInfo field = controllerType?.GetField(
                        "LocalBodyShown",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (field != null && field.FieldType == typeof(bool))
                        FirstPersonViewLocalBodyShown = AccessTools.StaticFieldRefAccess<bool>(field);
                }
                catch (Exception ex)
                {
                    FirstPersonViewLocalBodyShown = null;
                    Plugin.Log?.LogDebug("[Y4NGZUpgrades.FirstPersonView] Local-body signal bind exception: " + ex);
                }

                if (controllerType == null)
                {
                    if (IsFirstPersonViewAssemblyLoaded())
                    {
                        Plugin.Log?.LogWarning(
                            "[Y4NGZUpgrades.FirstPersonView] First-Person View is loaded but FirstPersonView.LocalBodyViewController was not found; "
                            + "the slide and mantle treat its local body as hidden; check the First-Person View version.");
                    }
                    else
                    {
                        Plugin.Log?.LogInfo("[Y4NGZUpgrades.FirstPersonView] First-Person View is not installed; the slide and mantle treat its local body as hidden.");
                    }
                }
                else if (FirstPersonViewLocalBodyShown == null)
                {
                    Plugin.Log?.LogWarning(
                        "[Panic Slide.presentation] First-Person View is loaded but its local-body visibility signal could not be resolved; the slide and mantle treat its local body as hidden.");
                }
            }

            AccessTools.FieldRef<bool> read = FirstPersonViewLocalBodyShown;
            if (read == null)
                return false;

            try
            {
                return read();
            }
            catch (Exception ex)
            {
                FirstPersonViewLocalBodyShown = null;
                if (LogGate.Once("Y4NGZUpgrades.FirstPersonView.probeFailed", LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        "[Panic Slide.presentation] First-Person View local-body visibility probe failed; " +
                        $"the slide and mantle treat its local body as hidden. error='{ex.Message}'.");
                }
                return false;
            }
        }

        private static bool IsFirstPersonViewAssemblyLoaded()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(assembly.GetName().Name, "FirstPersonView", StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        // First-Person View's LocalBodyViewController by its assembly-qualified name, then by an
        // assembly scan (a renamed assembly file); null when First-Person View is not loaded.
        private static Type ResolveFirstPersonViewController()
        {
            Type controllerType = Type.GetType(
                "FirstPersonView.LocalBodyViewController, FirstPersonView",
                throwOnError: false);
            if (controllerType != null)
                return controllerType;

            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    controllerType = assemblies[i].GetType(
                        "FirstPersonView.LocalBodyViewController",
                        throwOnError: false);
                }
                catch
                {
                    controllerType = null;
                }

                if (controllerType != null)
                    return controllerType;
            }

            return null;
        }

        /// <summary>
        /// Prefixes First-Person View's three body-arm inputs once, from the local player's connect:
        /// every plugin has loaded, and First-Person View has not yet run its local LateUpdate, which
        /// compiles the callers (and could inline the small SetFrameState past a later patch). Each
        /// target installs on its own; a missing one warns once naming the look it loses. Absent
        /// First-Person View, nothing is patched.
        /// </summary>
        internal static void EnsureFirstPersonViewBodyArmSteer()
        {
            if (FirstPersonViewArmSteerAttempted)
                return;

            FirstPersonViewArmSteerAttempted = true;
            Type controllerType = ResolveFirstPersonViewController();
            Harmony harmony = Plugin.HarmonyInstance;
            if (controllerType == null || harmony == null)
            {
                Plugin.Log?.LogDebug(
                    "[Field Tablet] First-Person View body-arm steer not installed: " +
                    (controllerType == null ? "First-Person View is not loaded." : "the plugin is shut down."));
                return;
            }

            Assembly assembly = controllerType.Assembly;
            bool hideHead = SteerFirstPersonViewArmInput(
                harmony, assembly, "FirstPersonBody", "HideHead", 2, "hideArms",
                nameof(HideHeadArmsPrefix),
                "First-Person View's body arms stay visible beside them at idle");
            bool cosmeticBody = SteerFirstPersonViewArmInput(
                harmony, assembly, "CosmeticBodyView", "SetFrameState", 2, "useVanillaArms",
                nameof(CosmeticBodyArmsPrefix),
                "a rigged MoreCompany or replacement body keeps its arms beside them");
            bool armCosmetics = SteerFirstPersonViewArmInput(
                harmony, assembly, "MoreCompanyCompat", "ApplyLocalCosmeticVisibility", 5, "firstPersonArmsActive",
                nameof(MoreCompanyArmCosmeticsPrefix),
                "a right-arm MoreCompany cosmetic may float where the hidden body arm was");
            Plugin.Log?.LogDebug(
                "[Field Tablet] First-Person View body-arm steer: FirstPersonBody.HideHead=" +
                (hideHead ? "installed" : "missing") + ", CosmeticBodyView.SetFrameState=" +
                (cosmeticBody ? "installed" : "missing") + ", MoreCompanyCompat.ApplyLocalCosmeticVisibility=" +
                (armCosmetics ? "installed" : "missing") + ".");
        }

        // Prefixes FirstPersonView.<typeName>.<methodName>: static, parameterCount parameters, one of
        // them bool <armsParameter>. The prefix binds that argument by name and Harmony refuses a
        // prefix argument the target lacks, so the name is checked first. Priority.Last runs it after
        // every other prefix, such as Better Armory's arm steer.
        private static bool SteerFirstPersonViewArmInput(
            Harmony harmony,
            Assembly assembly,
            string typeName,
            string methodName,
            int parameterCount,
            string armsParameter,
            string prefixName,
            string lostLook)
        {
            string failure = "not found";
            try
            {
                MethodInfo target = FindFirstPersonViewArmInput(
                    assembly.GetType("FirstPersonView." + typeName, throwOnError: false),
                    methodName,
                    parameterCount,
                    armsParameter);
                if (target != null)
                {
                    harmony.Patch(
                        target,
                        prefix: new HarmonyMethod(typeof(SlideAnimationBridge), prefixName) { priority = Priority.Last });
                    return true;
                }
            }
            catch (Exception ex)
            {
                failure = ex.Message;
            }

            Plugin.Log?.LogWarning(
                $"[Field Tablet] First-Person View {typeName}.{methodName}(bool {armsParameter}) could not be " +
                $"steered ({failure}); while the tablet holds the first-person arms, {lostLook}.");
            return false;
        }

        private static MethodInfo FindFirstPersonViewArmInput(
            Type type,
            string methodName,
            int parameterCount,
            string armsParameter)
        {
            if (type == null)
                return null;

            MethodInfo[] methods = type.GetMethods(
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (!string.Equals(method.Name, methodName, StringComparison.Ordinal))
                    continue;

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != parameterCount)
                    continue;

                for (int p = 0; p < parameters.Length; p++)
                {
                    if (parameters[p].ParameterType == typeof(bool)
                        && string.Equals(parameters[p].Name, armsParameter, StringComparison.Ordinal))
                    {
                        return method;
                    }
                }
            }

            return null;
        }

        // FirstPersonBody.HideHead: true swaps First-Person View's body to its armless mesh for the
        // gameplay camera.
        private static void HideHeadArmsPrefix(ref bool hideArms) =>
            SteerFirstPersonViewArmsHidden(ref hideArms);

        // CosmeticBodyView.SetFrameState: true picks the armless mesh of a rigged cosmetic body.
        private static void CosmeticBodyArmsPrefix(ref bool useVanillaArms) =>
            SteerFirstPersonViewArmsHidden(ref useVanillaArms);

        // MoreCompanyCompat.ApplyLocalCosmeticVisibility: true hides the right-arm cosmetic.
        private static void MoreCompanyArmCosmeticsPrefix(ref bool firstPersonArmsActive) =>
            SteerFirstPersonViewArmsHidden(ref firstPersonArmsActive);

        // First-Person View calls all three for the local player only, from its LateUpdate Tick and
        // its emote stop. The first failure turns the steer off and leaves First-Person View's own value.
        private static void SteerFirstPersonViewArmsHidden(ref bool armsHidden)
        {
            if (FirstPersonViewArmSteerDisabled)
                return;

            try
            {
                armsHidden = Y4NGZUpgrades.Patches.FirstPersonArmsHoldRules.FirstPersonViewHidesBodyArms(
                    Y4NGZUpgrades.Patches.PanicSlidePatch.FirstPersonArmsOwnerThisFrame(),
                    armsHidden);
            }
            catch (Exception ex)
            {
                FirstPersonViewArmSteerDisabled = true;
                Plugin.Log?.LogWarning(
                    "[Field Tablet] First-Person View body-arm steer failed and is off; First-Person View keeps " +
                    $"its own body arms. error='{ex.Message}'.");
            }
        }

        private static bool BeginSession(PlayerControllerB player, MovementAnimKind kind, float sessionSeconds)
        {
            if (player == null)
                return false;

            // Taken before the session this one replaces ends: a stow that session still holds
            // keeps the item stowed across the handover instead of re-equipping it in between.
            HeldItemStowHandle stow = HeldItemStowService.Begin(player, StowReason, StowTimeoutSeconds, force: true);
            if (EscapeArtistLatencyProbe.Enabled)
                EscapeArtistLatencyProbe.Mark("stow_done", ToProbeKind(kind), player);
            if (Sessions.TryGetValue(player, out MovementSession existing))
                EndSession(player, existing, MovementEndPath.Cancelled);
            FlushPendingStowReleases();

            EnsureEndedSubscription();
            MovementPlayerAnimationRuntimeAssets.EnsureRegistered();
            var request = new InteractionAnimationRequest
            {
                Player = player,
                PackId = MovementPlayerAnimationRuntimeAssets.PackId,
                InteractionId = InteractionIdFor(kind),
                ConflictPolicy = InteractionAnimationConflictPolicy.PreemptByPriority,
                Priority = InteractionAnimationPriority.StationOrMovement,
            };
            if (!LCInteractionAnimationAPI.TryStartInteraction(request, out InteractionAnimationHandle handle, out string reason))
            {
                stow.Dispose();
                LogStartFailureOnce(kind, reason);
                return false;
            }

            Animator animator = player.playerBodyAnimator;
            var session = new MovementSession
            {
                Handle = handle,
                Kind = kind,
                Local = LocalPlayerCheck.IsLocal(player),
                StartedAt = Time.time,
                SessionSeconds = sessionSeconds,
                Stow = stow,
                FullBodyLayer = LayerIndex(animator, MovementPlayerAnimationRuntimeAssets.FullBodyLayerName),
                FirstPersonArmsLayer = LayerIndex(animator, MovementPlayerAnimationRuntimeAssets.FirstPersonArmsLayerName),
                LocalBodyLayer = LayerIndex(animator, MovementPlayerAnimationRuntimeAssets.LocalBodyLayerName),
                FirstPosePending = EscapeArtistLatencyProbe.Enabled,
            };
            Sessions[player] = session;

            if (kind != MovementAnimKind.Slide)
            {
                LCInteractionAnimationAPI.TrySetInteractionFloat(
                    handle,
                    MovementPlayerAnimationRuntimeAssets.MantleSpeedFloat,
                    EscapeArtistMovementRules.MantleSpeed(MantleClipSeconds(kind == MovementAnimKind.Mantle2m), sessionSeconds));
            }
            else if (session.Local)
            {
                session.Head = player.playerGlobalHead;
                LCInteractionAnimationAPI.TrySetInteractionPostAnimationCallback(handle, LocalSlideHeadCallback);
            }

            _lastStartFailure = null;
            if (EscapeArtistLatencyProbe.Enabled)
                EscapeArtistLatencyProbe.Mark("begin_done", ToProbeKind(kind), player);
            Plugin.Log?.LogDebug(
                $"[Panic Slide] {kind} session started: player={FormatPlayerForLog(player)} local={session.Local} " +
                $"sessionSeconds={sessionSeconds:0.###}.");
            return true;
        }

        /// <summary>Plays the slide's exit; its session ends once the exit clip has played.</summary>
        internal static void TriggerExit(PlayerControllerB player)
        {
            if ((object)player != null && Sessions.TryGetValue(player, out MovementSession session))
                BeginExit(session);
        }

        private static void BeginExit(MovementSession session)
        {
            if (session.Kind != MovementAnimKind.Slide || session.Exiting)
                return;

            session.Exiting = true;
            session.ExitStartedAt = Time.time;
            LCInteractionAnimationAPI.TrySetInteractionBool(session.Handle, MovementPlayerAnimationRuntimeAssets.SlideBool, false);
        }

        internal static void End(PlayerControllerB player, MovementEndPath path)
        {
            if ((object)player != null && Sessions.TryGetValue(player, out MovementSession session))
                EndSession(player, session, path);
        }

        /// <summary>
        /// Called every Update of the local player, alive or dead: ends an exiting slide once its exit
        /// clip has played and a mantle once its clip has, plays the exit of a slide whose stop never
        /// came, and releases the stows of sessions ended elsewhere.
        /// </summary>
        internal static void Tick()
        {
            FlushPendingStowReleases();
            if (Sessions.Count == 0)
                return;

            float now = Time.time;
            ScratchPlayers.Clear();
            foreach (KeyValuePair<PlayerControllerB, MovementSession> pair in Sessions)
                ScratchPlayers.Add(pair.Key);

            for (int i = 0; i < ScratchPlayers.Count; i++)
            {
                PlayerControllerB player = ScratchPlayers[i];
                if (!Sessions.TryGetValue(player, out MovementSession session))
                    continue;

                if (session.Kind != MovementAnimKind.Slide)
                {
                    if (EscapeArtistMovementRules.MantleSessionDone(now - session.StartedAt, session.SessionSeconds))
                        EndSession(player, session, MovementEndPath.Finished);
                    continue;
                }

                switch (EscapeArtistMovementRules.SlideStep(
                            session.Exiting,
                            now - session.StartedAt,
                            now - session.ExitStartedAt,
                            PanicSlideUpgrade.SLIDE_REMOTE_EXIT_TIMEOUT_SECONDS,
                            PanicSlideUpgrade.SLIDE_EXIT_ANIMATION_SECONDS))
                {
                    case SlideSessionStep.TriggerExit:
                        Plugin.Log?.LogInfo(
                            $"[Panic Slide] slide session of {FormatPlayerForLog(player)} had no exit after " +
                            $"{PanicSlideUpgrade.SLIDE_REMOTE_EXIT_TIMEOUT_SECONDS:0.##} s; playing its exit.");
                        BeginExit(session);
                        break;
                    case SlideSessionStep.Stop:
                        EndSession(player, session, MovementEndPath.Finished);
                        break;
                }
            }

            ScratchPlayers.Clear();
        }

        internal static void EndAll(MovementEndPath path)
        {
            if (Sessions.Count > 0)
            {
                ScratchPlayers.Clear();
                foreach (KeyValuePair<PlayerControllerB, MovementSession> pair in Sessions)
                    ScratchPlayers.Add(pair.Key);

                for (int i = 0; i < ScratchPlayers.Count; i++)
                {
                    PlayerControllerB player = ScratchPlayers[i];
                    if (Sessions.TryGetValue(player, out MovementSession session))
                        EndSession(player, session, path);
                }

                ScratchPlayers.Clear();
            }

            FlushPendingStowReleases();
        }

        // The entry goes before the stop so InteractionEnded skips it, and the stow goes last: the
        // item comes back once the library has put the vanilla controller back.
        private static void EndSession(PlayerControllerB player, MovementSession session, MovementEndPath path)
        {
            bool probe = EscapeArtistLatencyProbe.Enabled && player != null;
            if (probe)
                EscapeArtistLatencyProbe.Mark("restore_begin", ToProbeKind(session.Kind), player, "at=end");

            RestoreHead(session);
            if (Sessions.TryGetValue(player, out MovementSession registered) && ReferenceEquals(registered, session))
                Sessions.Remove(player);

            MovementStopReason reason = EscapeArtistMovementRules.StopReasonFor(path);
            LCInteractionAnimationAPI.TryStopInteraction(session.Handle, ToLibraryStopReason(reason));
            if (probe)
                EscapeArtistLatencyProbe.Mark("restore_done", ToProbeKind(session.Kind), player);

            session.Stow.Dispose();
            Plugin.Log?.LogDebug(
                $"[Panic Slide] {session.Kind} session ended: player={FormatPlayerForLog(player)} path={path} " +
                $"reason={reason} blend={EscapeArtistMovementRules.LibraryBlendsExit(reason, player != null && player.isPlayerControlled)}.");
        }

        private static void EnsureEndedSubscription()
        {
            if (_endedSubscribed)
                return;

            LCInteractionAnimationAPI.InteractionEnded += OnInteractionEnded;
            _endedSubscribed = true;
        }

        // The library ended one of these sessions itself (death, a ladder, a special animation) or
        // another consumer stopped it: the entry goes and its stow waits for the next release point.
        private static void OnInteractionEnded(object sender, InteractionAnimationEndedEventArgs e)
        {
            PlayerControllerB player = e?.Player;
            if ((object)player == null ||
                !Sessions.TryGetValue(player, out MovementSession session) ||
                session.Handle != e.Handle)
            {
                return;
            }

            RestoreHead(session);
            Sessions.Remove(player);
            PendingStowReleases.Add(session.Stow);
            Plugin.Log?.LogDebug(
                $"[Panic Slide] {session.Kind} session ended by the interaction library: " +
                $"player={FormatPlayerForLog(player)} reason={e.StopReason}.");
        }

        private static void FlushPendingStowReleases()
        {
            while (PendingStowReleases.Count > 0)
            {
                int last = PendingStowReleases.Count - 1;
                HeldItemStowHandle stow = PendingStowReleases[last];
                PendingStowReleases.RemoveAt(last);
                stow.Dispose();
            }
        }

        // Runs after the animator every frame of the local slide session. The slide draws the local
        // body around the first-person camera (PanicSlidePatch's first-person body presentation), and
        // the head would fill the view, so it collapses while that body is drawn, unless the debug
        // third-person camera looks at it from outside.
        private static void OnLocalSlidePostAnimation(InteractionAnimationFrame frame)
        {
            PlayerControllerB player = frame.Player;
            if (player == null ||
                !Sessions.TryGetValue(player, out MovementSession session) ||
                session.Handle != frame.Handle)
            {
                return;
            }

            if (frame.Viewer == InteractionAnimationViewer.LocalThirdPerson &&
                PanicSlidePatch.IsFirstPersonBodyPresentationActive(player) &&
                !LedgeMantlePatch.IsDebugThirdPersonCamActive())
            {
                CollapseHead(session);
            }
            else
            {
                RestoreHead(session);
            }
        }

        private static void CollapseHead(MovementSession session)
        {
            Transform head = session.Head;
            if (head == null)
                return;

            if (!session.HeadCollapsed)
            {
                session.HeadScale = head.localScale;
                session.HeadCollapsed = true;
            }

            head.localScale = CollapsedHeadScale;
        }

        private static void RestoreHead(MovementSession session)
        {
            if (!session.HeadCollapsed)
                return;

            session.HeadCollapsed = false;
            if (session.Head != null)
                session.Head.localScale = session.HeadScale;
        }

        /// <summary>
        /// Latency probe: one first_pose (owner) or remote_first_pose (observer) line per session,
        /// from the first LateUpdate whose arms (owner) or full-body (observer) layer shows the entry
        /// state, current or the target of the running transition.
        /// </summary>
        internal static void ProbeLateUpdate(PlayerControllerB player)
        {
            if (!EscapeArtistLatencyProbe.Enabled ||
                player == null ||
                !Sessions.TryGetValue(player, out MovementSession session) ||
                !session.FirstPosePending)
            {
                return;
            }

            // A probe failure must never reach gameplay.
            try
            {
                Animator animator = player.playerBodyAnimator;
                int layer = session.Local ? session.FirstPersonArmsLayer : session.FullBodyLayer;
                if (animator == null || layer < 0)
                    return;

                int targetHash = session.Kind == MovementAnimKind.Mantle1m
                    ? Mantle1mStateHash
                    : session.Kind == MovementAnimKind.Mantle2m ? Mantle2mStateHash : SlideStartStateHash;
                AnimatorStateInfo current = animator.GetCurrentAnimatorStateInfo(layer);
                float normalizedTime;
                if (current.shortNameHash == targetHash)
                {
                    normalizedTime = current.normalizedTime;
                }
                else if (animator.IsInTransition(layer))
                {
                    AnimatorStateInfo next = animator.GetNextAnimatorStateInfo(layer);
                    if (next.shortNameHash != targetHash)
                        return;

                    normalizedTime = next.normalizedTime;
                }
                else
                {
                    return;
                }

                session.FirstPosePending = false;
                EscapeArtistLatencyProbe.Mark(
                    session.Local ? "first_pose" : "remote_first_pose",
                    ToProbeKind(session.Kind),
                    player.playerClientId,
                    EscapeArtistLatencyProbe.RoleFor(player),
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "layer={0} trans={1:F3} nt={2:F3}",
                        layer,
                        animator.GetAnimatorTransitionInfo(layer).duration,
                        normalizedTime));
            }
            catch (Exception)
            {
            }
        }

        private static bool TryGetLiveSession(PlayerControllerB player, out MovementSession session)
        {
            session = null;
            return player != null &&
                Sessions.TryGetValue(player, out session) &&
                LCInteractionAnimationAPI.IsInteractionActive(session.Handle);
        }

        private static int LayerIndex(Animator animator, string layerName)
        {
            return animator != null ? animator.GetLayerIndex(layerName) : -1;
        }

        private static string InteractionIdFor(MovementAnimKind kind)
        {
            switch (kind)
            {
                case MovementAnimKind.Mantle1m:
                    return MovementPlayerAnimationRuntimeAssets.Mantle1mInteractionId;
                case MovementAnimKind.Mantle2m:
                    return MovementPlayerAnimationRuntimeAssets.Mantle2mInteractionId;
                default:
                    return MovementPlayerAnimationRuntimeAssets.SlideInteractionId;
            }
        }

        private static InteractionAnimationStopReason ToLibraryStopReason(MovementStopReason reason)
        {
            switch (reason)
            {
                case MovementStopReason.NaturalEnd:
                    return InteractionAnimationStopReason.NaturalEnd;
                case MovementStopReason.Interrupted:
                    return InteractionAnimationStopReason.Interrupted;
                case MovementStopReason.PlayerInvalidated:
                    return InteractionAnimationStopReason.PlayerInvalidated;
                case MovementStopReason.PlayerDied:
                    return InteractionAnimationStopReason.PlayerDied;
                case MovementStopReason.RoundUnloaded:
                    return InteractionAnimationStopReason.RoundUnloaded;
                case MovementStopReason.PresenterFailure:
                    return InteractionAnimationStopReason.PresenterFailure;
                case MovementStopReason.Shutdown:
                    return InteractionAnimationStopReason.Shutdown;
                default:
                    return InteractionAnimationStopReason.Requested;
            }
        }

        private static void LogStartFailureOnce(MovementAnimKind kind, string reason)
        {
            string failure = kind + ":" + reason;
            if (string.Equals(failure, _lastStartFailure, StringComparison.Ordinal))
                return;

            _lastStartFailure = failure;
            Plugin.Log?.LogWarning($"[Panic Slide] {kind} animation did not start: {reason}.");
        }

        private static EscapeProbeKind ToProbeKind(MovementAnimKind kind)
        {
            return kind == MovementAnimKind.Slide ? EscapeProbeKind.Slide : EscapeProbeKind.Mantle;
        }

        private static string FormatPlayerForLog(PlayerControllerB player)
        {
            if (player == null)
                return "<null>";

            string username = string.IsNullOrEmpty(player.playerUsername) ? "<unnamed>" : player.playerUsername;
            return "#" + player.playerClientId + " '" + username + "'";
        }
    }
}
