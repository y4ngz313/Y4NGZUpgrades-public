using System;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using UnityEngine;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class FieldTabletScreenRuntime
    {
        // The name-walk fallback reads components into this buffer, so a miss allocates nothing.
        private static readonly List<Component> TargetComponentBuffer = new List<Component>(8);

        // The aim scanner: the nearest actionable thing on the crosshair ray, in front of the first
        // opaque surface. RefreshAimScan calls this every TargetScanInterval (0.1 s), or every frame
        // while a hold or splice channels.
        private static bool TryFindAimTarget(PlayerControllerB player, out FieldTabletTargetKind kind, out Component component)
        {
            kind = FieldTabletTargetKind.None;
            component = null;
            Camera camera = player != null ? player.gameplayCamera : null;
            if (camera == null)
                camera = Camera.main;
            if (camera == null)
                return false;

            Ray ray = new Ray(camera.transform.position, camera.transform.forward);

            // F-TABLET-8: the trigger-inclusive sweep below walks past anything that does not
            // resolve to a target kind, and a wall collider resolves to nothing - so without an
            // occlusion pass first every target could be reached through solid geometry at the
            // full aim range. Take the opaque distance from the room mask and accept only hits in
            // front of it.
            float range = FieldTabletDeviceRule.AimRange;
            float opaqueDistance = range;
            int roomMask = StartOfRound.Instance != null
                ? StartOfRound.Instance.collidersAndRoomMask
                : Physics.DefaultRaycastLayers;
            if (Physics.Raycast(ray, out RaycastHit opaqueHit, range, roomMask, QueryTriggerInteraction.Ignore))
                opaqueDistance = opaqueHit.distance + ScanOcclusionSkinDepth;

            // #500: hits past opaqueDistance are discarded, so clip the sweep to that range.
            // RaycastNonAlloc returns hits unordered, so a full buffer may omit nearer hits: there
            // is no cap, the buffer doubles and the ray recasts until it is not full. The buffer only
            // grows and is kept for later scans, so steady-state scans allocate nothing.
            float sweepRange = Mathf.Min(range, opaqueDistance);
            RaycastHit[] hits = TargetScanHits;
            int count = Physics.RaycastNonAlloc(ray, hits, sweepRange, ~0, QueryTriggerInteraction.Collide);
            while (count >= hits.Length)
            {
                hits = new RaycastHit[hits.Length * 2];
                TargetScanHits = hits;
                count = Physics.RaycastNonAlloc(ray, hits, sweepRange, ~0, QueryTriggerInteraction.Collide);
            }
            if (count <= 0)
                return false;

            Array.Sort(hits, 0, count, TargetScanHitComparer);
            for (int i = 0; i < count; i++)
            {
                if (hits[i].distance > opaqueDistance)
                    break;
                Collider collider = hits[i].collider;
                if (collider == null)
                    continue;
                Transform hitTransform = collider.transform;
                if (hitTransform != null && player != null && hitTransform.IsChildOf(player.transform))
                    continue;
                if (hitTransform != null && IsFieldTabletTransform(hitTransform))
                    continue;

                if (TryResolveTarget(collider, out kind, out component))
                    return true;
            }

            return false;
        }

        private static bool IsFieldTabletTransform(Transform transform)
        {
            int id = transform.GetInstanceID();
            if (!FieldTabletNamedTransforms.TryGetValue(id, out bool named))
            {
                named = transform.name.IndexOf("FieldTablet", StringComparison.OrdinalIgnoreCase) >= 0;
                FieldTabletNamedTransforms[id] = named;
            }
            return named;
        }

        // Turret, landmine, spike trap, big door, then the Company targets. Never a DoorLock, an
        // enemy or scrap (F-TABLET-3: a scrap kind once lit every item in the level and spliced
        // into nothing; the drone's pickup designation is the separate CourierDroneCommand
        // pointer). A hit that is not a target leaves the sweep to the next hit.
        private static bool TryResolveTarget(Collider collider, out FieldTabletTargetKind kind, out Component component)
        {
            kind = FieldTabletTargetKind.None;
            component = null;
            if (collider == null)
                return false;

            Turret turret = collider.GetComponentInParent<Turret>();
            if (turret != null)
                return !PortalSentryBridge.IsSentry(turret) && Resolved(FieldTabletTargetKind.Turret, turret, out kind, out component);

            Landmine mine = collider.GetComponentInParent<Landmine>();
            if (mine != null)
                return !mine.hasExploded && Resolved(FieldTabletTargetKind.Landmine, mine, out kind, out component);

            SpikeRoofTrap spikes = collider.GetComponentInParent<SpikeRoofTrap>();
            if (spikes != null)
                return Resolved(FieldTabletTargetKind.SpikeTrap, spikes, out kind, out component);

            // Turrets, landmines and spike traps carry a TerminalAccessibleObject of their own;
            // only a big door's is a door target.
            TerminalAccessibleObject door = collider.GetComponentInParent<TerminalAccessibleObject>();
            if (door != null && door.isBigDoor)
                return Resolved(FieldTabletTargetKind.BigDoor, door, out kind, out component);

            Component company = FindCompanyComponent(collider, MainframeTypeName, "MainframeSupport");
            if (company != null)
                return Resolved(FieldTabletTargetKind.Mainframe, company, out kind, out component);

            // Camera targets need LethalCCTV: without it the host refuses every shutdown, so a
            // camera is not a target at all (and does not fall through to another kind).
            bool cctv = IsCompanyPresent();
            company = FindCompanyComponent(collider, CctvCameraTypeName, "CCTVCamera");
            if (company != null)
                return cctv && Resolved(FieldTabletTargetKind.Camera, company, out kind, out component);

            ScanNodeProperties scan = collider.GetComponentInParent<ScanNodeProperties>();
            if (scan != null)
            {
                if (Contains(scan.headerText, "mainframe") || Contains(scan.subText, "mainframe"))
                    return Resolved(FieldTabletTargetKind.Mainframe, scan, out kind, out component);
                if (Contains(scan.headerText, "camera") || Contains(scan.subText, "camera")
                    || Contains(scan.headerText, "cctv") || Contains(scan.subText, "cctv"))
                    return cctv && Resolved(FieldTabletTargetKind.Camera, scan, out kind, out component);
            }

            return false;
        }

        private static bool Resolved(FieldTabletTargetKind resolvedKind, Component resolvedComponent,
            out FieldTabletTargetKind kind, out Component component)
        {
            kind = resolvedKind;
            component = resolvedComponent;
            return true;
        }

        private static Type ResolveTargetType(string fullName)
        {
            if (ResolvedTargetTypes.TryGetValue(fullName, out Type cached) && cached != null)
                return cached;

            // A miss is not cached permanently: the CCTV assembly may simply not be loaded yet.
            // It must not be re-probed on every call either: ResolveType allocates a fresh
            // Assembly[] through AppDomain.CurrentDomain.GetAssemblies() and calls GetType on each
            // one, and FindCompanyComponent runs once per Company kind per collider hit inside the
            // aim scanner's raycast loop: every TargetScanInterval (0.1 s), or every frame during
            // a hold or splice. When the assembly behind a compat mainframe or CCTV camera is not
            // loaded, its probe misses on every hit (the scan-node fallback can still find a
            // mainframe), so the retry throttle bounds the whole-AppDomain reflection sweeps.
            float now = Time.unscaledTime;
            if (TargetTypeRetryAt.TryGetValue(fullName, out float retryAt) && now < retryAt)
                return null;
            TargetTypeRetryAt[fullName] = now + TargetTypeRetrySeconds;

            Type resolved = ResolveType(fullName);
            if (resolved != null)
                ResolvedTargetTypes[fullName] = resolved;
            return resolved;
        }

        private static Component FindCompanyComponent(Collider collider, string fullName, string simpleName)
        {
            Type type = ResolveTargetType(fullName);
            if (type != null)
                return collider.GetComponentInParent(type);
            return FindComponentByTypeName(collider, simpleName);
        }

        private static Component FindComponentByTypeName(Collider collider, string fragment)
        {
            if (collider == null)
                return null;

            Transform cursor = collider.transform;
            for (int depth = 0; cursor != null && depth < 8; depth++, cursor = cursor.parent)
            {
                Component found = FindComponentOnTransform(cursor, fragment);
                if (found != null)
                    return found;
            }

            return FindComponentOnTransform(collider.transform.root, fragment);
        }

        private static Component FindComponentOnTransform(Transform transform, string fragment)
        {
            if (transform == null)
                return null;

            List<Component> components = TargetComponentBuffer;
            transform.GetComponents(components);
            Component match = null;
            for (int i = 0; i < components.Count; i++)
            {
                Component component = components[i];
                // F-TABLET-9: Transform is always element 0, and matching used to include
                // component.name - which is the GameObject's name, not the component's - so a
                // well-named GameObject made the Transform itself a "match".
                if (component == null || component is Transform)
                    continue;

                if (Contains(component.GetType().FullName, fragment))
                {
                    match = component;
                    break;
                }
            }

            components.Clear();
            return match;
        }

        // A finished splice: today's success path per kind. True when the request was sent.
        private static bool TryApplySplice(FieldTabletTargetKind kind, Component component)
        {
            switch (kind)
            {
                case FieldTabletTargetKind.Mainframe:
                    return TryInvokeInstanceMethod(component, "MarkHackedServerRpc");
                case FieldTabletTargetKind.Camera:
                    return TryDisableCctvCamera(component);
                default:
                    return false;
            }
        }

        /// <summary>
        /// F-TABLET-2: routes the camera splice through the same host path the FACILITY cameras
        /// list uses, so CctvCameraShutdownSync replicates the shutdown to the whole crew.
        /// It used to call MarkBroken/BreakCamera/DisableCamera - none of which exist on
        /// CCTVCamera any more - and then fall back to CctvSecurityDirector.OnCameraBroken, which
        /// is local security-director bookkeeping with no netcode: the camera kept running, kept
        /// detecting everyone, and still read as online in the cameras list.
        /// </summary>
        private static bool TryDisableCctvCamera(Component component)
        {
            if (component == null || !IsCompanyPresent())
                return false;

            if (!OptionalCctvBridge.TryResolveCameraId(component, out int cameraId))
            {
                Plugin.Log?.LogDebug("[Field Tablet] CCTV splice: no camera id on " + component.GetType().Name);
                return false;
            }

            FieldTabletMainframeNet.RequestCameraDisable(cameraId);
            return true;
        }

        private static bool TryInvokeInstanceMethod(Component component, string methodName, params object[] preferredArgs)
        {
            if (component == null || string.IsNullOrWhiteSpace(methodName))
                return false;

            BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            MethodInfo method = component.GetType().GetMethod(methodName, flags);
            if (method == null)
                return false;

            try
            {
                object[] args = BuildArguments(method.GetParameters(), preferredArgs);
                method.Invoke(component, args);
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] invoke " + methodName + " failed: " + ex.Message);
                return false;
            }
        }

        private static object[] BuildArguments(ParameterInfo[] parameters, object[] preferredArgs)
        {
            if (parameters == null || parameters.Length == 0)
                return Array.Empty<object>();

            object[] args = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                Type type = parameters[i].ParameterType;
                if (preferredArgs != null && i < preferredArgs.Length && preferredArgs[i] != null && type.IsInstanceOfType(preferredArgs[i]))
                {
                    args[i] = preferredArgs[i];
                    continue;
                }
                if (type == typeof(float) && preferredArgs != null && preferredArgs.Length > 0 && preferredArgs[0] is float f)
                {
                    args[i] = f;
                    continue;
                }
                if (parameters[i].HasDefaultValue
                    && parameters[i].DefaultValue != DBNull.Value
                    && parameters[i].DefaultValue != Missing.Value)
                {
                    object defaultValue = parameters[i].DefaultValue;
                    args[i] = defaultValue ?? (type.IsValueType ? Activator.CreateInstance(type) : null);
                    continue;
                }
                args[i] = type.IsValueType ? Activator.CreateInstance(type) : null;
            }
            return args;
        }

        private static Type ResolveType(string fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName))
                return null;

            Type type = Type.GetType(fullName + ", Y4NGZCompany", throwOnError: false)
                        ?? Type.GetType(fullName + ", LethalCCTV", throwOnError: false)
                        ?? Type.GetType(fullName + ", LGUContractHUD", throwOnError: false);
            if (type != null)
                return type;

            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    type = assemblies[i].GetType(fullName, throwOnError: false);
                    if (type != null)
                        return type;
                }
                catch
                {
                    // Ignore dynamic assemblies that cannot enumerate types.
                }
            }

            return null;
        }
    }
}
