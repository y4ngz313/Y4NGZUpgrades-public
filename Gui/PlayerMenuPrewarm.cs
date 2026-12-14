using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace Y4NGZUpgrades.Gui;

// Local scene work only: the round object owns the runner and its destruction cancels the epoch.
[HarmonyPatch]
internal static class PlayerMenuPrewarm
{
    private static readonly PlayerMenuPreparation Preparation =
        new PlayerMenuPreparation(PurchaseMenu.PreparationSteps, ReleaseObjects);
    private static readonly PlayerMenuBuild Preview = new PlayerMenuBuild();
    private static StartOfRound _round;
    private static Runner _runner;
    private static Coroutine _running;
    private static bool _previewPending;
    private static bool _logged;
    private static int _frames;
    private static int _lastFrame = -1;

    internal static bool Ready => Preparation.Ready && PurchaseMenu.HasPreparedShell;
    internal static bool ThemeDiffers() => Preparation.ThemeDiffers(Palette.Fingerprint);

    [HarmonyPatch(typeof(StartOfRound), "Awake")]
    [HarmonyPostfix]
    private static void AfterAwake(StartOfRound __instance) => Start(__instance);

    private static void Start(StartOfRound round)
    {
        if (round == null || ReferenceEquals(round, _round)) return;
        Cancel();
        _round = round;
        _logged = false;
        _frames = 0;
        _lastFrame = -1;
        PlayerMenuTiming.Reset();
        _runner = round.gameObject.AddComponent<Runner>();
        _running = _runner.StartCoroutine(WarmWhenReady(round));
    }

    private static IEnumerator WarmWhenReady(StartOfRound round)
    {
        yield return null;
        while (ReferenceEquals(round, _round) && round != null
            && (round.localPlayerController == null || round.localPlayerController.thisPlayerModel == null
                || HUDManager.Instance == null))
            yield return null;
        if (!ReferenceEquals(round, _round) || round == null) yield break;

        try { Preparation.Ensure(Palette.Fingerprint); }
        catch (Exception ex) { LogFailure(ex); yield break; }
        int epoch = Preparation.Build.Epoch;
        while (epoch == Preparation.Build.Epoch && !Preparation.Ready)
        {
            try
            {
                CountFrame();
                if (!Preparation.Advance(epoch)) yield break;
            }
            catch (Exception ex) { LogFailure(ex); yield break; }
            // Exactly one indivisible step per frame, including each prefab and each icon.
            yield return null;
        }
        if (epoch == Preparation.Build.Epoch && Preparation.Ready) LogCompleted();
        _running = null;
        if (_previewPending) InvalidatePreview();
    }

    internal static bool CompleteForOpen(out bool prewarmed)
    {
        Start(StartOfRound.Instance);
        StopCoroutine();
        // A reveal refreshes the preview through its guarded visible path, without an extra warm render.
        bool previewPending = _previewPending;
        _previewPending = false;
        Preview.Cancel();
        if (!Preparation.Ready) CountFrame();
        bool ready = Preparation.CompleteForOpen(Palette.Fingerprint, out prewarmed);
        prewarmed &= !previewPending;
        if (ready) LogCompleted();
        return ready;
    }

    private static void CountFrame()
    {
        if (Time.frameCount != _lastFrame) { _frames++; _lastFrame = Time.frameCount; }
    }

    private static void LogCompleted()
    {
        if (_logged) return;
        _logged = true;
        Plugin.CustomLogger?.LogInfo(FormattableString.Invariant(
            $"PlayerMenu prewarm: {Preparation.Build.Executed} steps, {Preparation.Build.Milliseconds:F2} ms over {_frames} frames"));
    }

    private static void LogFailure(Exception ex)
    {
        // The bundle owns its permanent failure receipt; every other failure is retryable on P.
        if (!PlayerMenuBundle.Failed)
            Plugin.CustomLogger?.LogWarning($"[PlayerMenu] Preparation failed; the next open retries: {ex}");
    }

    internal static void Invalidate()
    {
        StopCoroutine();
        _previewPending = false;
        Preview.Cancel();
        Preparation.Discard();
        if (_round != null && _runner != null)
            _running = _runner.StartCoroutine(WarmWhenReady(_round));
    }

    // Only the completed close schedules this, after its root is queued for destruction. The
    // runner yields a frame before building; an early open or lobby teardown stops that coroutine.
    internal static void AfterClose()
    {
        if (_round == null || _runner == null || MenuController.IsOpen) return;
        StopCoroutine();
        _running = _runner.StartCoroutine(WarmWhenReady(_round));
    }

    internal static void InvalidatePreview()
    {
        if (!PurchaseMenu.HasPreparedShell || _runner == null) return;
        _previewPending = true;
        if (!Ready) return;
        StopCoroutine();
        Preview.Begin(PurchaseMenu.PreviewPreparationSteps());
        _running = _runner.StartCoroutine(WarmPreview());
    }

    private static IEnumerator WarmPreview()
    {
        int epoch = Preview.Epoch;
        yield return null;
        while (Ready && Preview.Advance(epoch)) yield return null;
        _previewPending = false;
        _running = null;
    }

    internal static void Forget()
    {
        StopCoroutine();
        _previewPending = false;
        Preview.Cancel();
        Preparation.Forget();
    }

    internal static void AbortOpen()
    {
        Forget();
        ReleaseObjects();
    }

    private static void StopCoroutine()
    {
        if (_runner != null && _running != null) _runner.StopCoroutine(_running);
        _running = null;
    }

    private static void ReleaseObjects()
    {
        PurchaseMenu.ReleasePreparedMenu();
        PurchaseMenu.ReleaseEmployeePreview();
        PlayerMenuBundle.CancelLoad();
    }

    internal static void Cancel()
    {
        Forget();
        ReleaseObjects();
        Runner stale = _runner;
        _round = null;
        _runner = null;
        if (stale != null) UnityEngine.Object.Destroy(stale);
    }

    private sealed class Runner : MonoBehaviour
    {
        private void OnDestroy()
        {
            if (ReferenceEquals(_runner, this)) Cancel();
        }
    }
}
