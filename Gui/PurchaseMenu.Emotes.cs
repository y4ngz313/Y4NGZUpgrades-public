using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;
using Y4NGZUpgrades.Config;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    // - Purchase the currently-selected emote -
    // Routed from the Purchase button under the preview rig. Selection
    // is preserved across the buy so the now-owned row stays highlighted
    // and the button refreshes to disabled (since selOwned will be true
    // on the next showPlayerLevel rebuild).
    private static void PurchaseSelectedEmote()
    {
        object emoteObj = _selectedEmoteForPurchase;
        if (emoteObj == null) { MenuAudio.PlayDeny(); return; }
        if (TmeIsEmoteUnlocked(emoteObj)) { MenuAudio.PlayDeny(); return; }

        int price = 0;
        bool priceResolved = false;
        var all = GetAllPurchasableEmotes();
        if (all != null)
        {
            foreach (var e in all)
            {
                if (ReferenceEquals(e.obj, emoteObj))
                {
                    price = GetEmotePriceForRarity(e.rarity);
                    priceResolved = true;
                    break;
                }
            }
        }
        if (!priceResolved) { MenuAudio.PlayDeny(); return; }
        if (!TryDeductCurrency(price)) { MenuAudio.PlayDeny(); return; }
        MenuAudio.PlayPurchaseRandom();
        TmeUnlockEmoteLocal(emoteObj);
        // Keep _selectedEmoteForPurchase pointing at the now-owned emote
        // so the row stays highlighted; the Purchase button re-renders
        // disabled because TmeIsEmoteUnlocked is now true.
        showPlayerLevel();
    }

    // - TooManyEmotes preview bridge -
    // The right-side panel always shows our own persistent employee rig -
    // TME's render texture is never displayed there. We still call
    // `AnimationPreviewer.SetPreviewAnimation` when an emote row is clicked
    // so TME's own rig stays in sync and our audio bridge gets fed.
    //
    // If reflection misses the TME types or fields, we soft-fail:
    // PlayEmotePreview becomes a no-op - emote rows still purchase.
    private static MethodInfo _tmeSetPreviewAnim;    // AnimationPreviewer.SetPreviewAnimation(UnlockableEmote)
    private static FieldInfo  _tmePreviewerEnabled;  // AnimationPreviewer.enabled
    private static FieldInfo  _tmeSimpleController;   // AnimationPreviewer.simpleEmoteController
    private static FieldInfo  _tmeSimpleAnimator;     // simpleEmoteController.animator
    private static object     _tmeLastSimpleController;
    private static Animator   _tmePreviewAnimator;
    private static bool       _tmePreviewResolved;
    private static bool       _tmePreviewWarned;

    // Audio bridge - TooManyEmotes' own preview rig is built with a
    // base-class EmoteController (isSimpleEmoteController == true), so it
    // never instantiates a PersonalEmoteAudioSource and never plays preview
    // audio. We sidestep that entirely: pull the AudioClip via
    // AudioManager.LoadAudioClip(audioClipName) and play it through our own
    // AudioSource sitting on the Y4NGZ Menu canvas. 2D blend so the listener
    // position doesn't matter.
    private static MethodInfo  _tmeAudioExists;       // AudioManager.AudioExists(string)
    private static MethodInfo  _tmeLoadAudioClip;     // AudioManager.LoadAudioClip(string)
    private static PropertyInfo _tmeAudioClipName;    // UnlockableEmote.audioClipName
    private static PropertyInfo _tmeAudioLoopName;    // UnlockableEmote.audioLoopClipName
    private static FieldInfo   _tmeTransitionsToClip; // UnlockableEmote.transitionsToClip
    private static MethodInfo  _tmeEmoteLoadAudioClip;     // UnlockableEmote.LoadAudioClip()
    private static MethodInfo  _tmeEmoteLoadAudioLoopClip; // UnlockableEmote.LoadAudioLoopClip()
    private static AudioSource _previewAudioSource;
    private static AudioSource _previewAudioLoopSource;
    private static GameObject  _previewAudioHolder;
    private static bool        _audioDiagDumped;

    private static void EnsurePreviewReflection()
    {
        if (_tmePreviewResolved) return;
        _tmePreviewResolved = true;
        try
        {
            Assembly asm = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "TooManyEmotes") { asm = a; break; }
            if (asm == null) return;

            const BindingFlags PUB_STATIC = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

            var tPreviewer  = asm.GetType("TooManyEmotes.UI.AnimationPreviewer")
                           ?? asm.GetType("TooManyEmotes.AnimationPreviewer");

            if (tPreviewer != null)
            {
                _tmePreviewerEnabled = tPreviewer.GetField("enabled", PUB_STATIC);
                _tmeSimpleController = tPreviewer.GetField("simpleEmoteController", PUB_STATIC);
                foreach (var m in tPreviewer.GetMethods(PUB_STATIC))
                {
                    if (m.Name != "SetPreviewAnimation") continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 1) { _tmeSetPreviewAnim = m; break; }
                }
            }

            var tAudioMgr = asm.GetType("TooManyEmotes.AudioManager");
            if (tAudioMgr != null)
            {
                _tmeAudioExists   = tAudioMgr.GetMethod("AudioExists",   PUB_STATIC, null, new[] { typeof(string) }, null);
                _tmeLoadAudioClip = tAudioMgr.GetMethod("LoadAudioClip", PUB_STATIC, null, new[] { typeof(string) }, null);
            }

            var tEmote = asm.GetType("TooManyEmotes.UnlockableEmote");
            if (tEmote != null)
            {
                const BindingFlags PUB_INST = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                _tmeAudioClipName     = tEmote.GetProperty("audioClipName",     PUB_INST);
                _tmeAudioLoopName     = tEmote.GetProperty("audioLoopClipName", PUB_INST);
                _tmeTransitionsToClip = tEmote.GetField   ("transitionsToClip", PUB_INST);
                // Bug 2: prefer UnlockableEmote.LoadAudioClip()/LoadAudioLoopClip()
                // - these are exactly what TooManyEmotes' own EmoteController
                // calls (SetAudioFromEmote, line 10201 in decompile). Going
                // through this entry point sidesteps name-resolution edge
                // cases (AudioManager.AudioExists checks, override names).
                _tmeEmoteLoadAudioClip     = tEmote.GetMethod("LoadAudioClip",     PUB_INST, null, Type.EmptyTypes, null);
                _tmeEmoteLoadAudioLoopClip = tEmote.GetMethod("LoadAudioLoopClip", PUB_INST, null, Type.EmptyTypes, null);
            }
        }
        catch (Exception e)
        {
            Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] preview reflection failed: {e.Message}");
        }
    }

    private static Animator TryGetTmePreviewAnimator()
    {
        EnsurePreviewReflection();
        try
        {
            object controller = _tmeSimpleController?.GetValue(null);
            if (controller == null)
                return null;

            if (!ReferenceEquals(controller, _tmeLastSimpleController))
            {
                _tmeLastSimpleController = controller;
                _tmePreviewAnimator = null;
                _tmeSimpleAnimator = controller.GetType().GetField(
                    "animator",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }

            if (_tmePreviewAnimator == null && _tmeSimpleAnimator != null)
                _tmePreviewAnimator = _tmeSimpleAnimator.GetValue(controller) as Animator;

            return _tmePreviewAnimator;
        }
        catch
        {
            return null;
        }
    }

    private static void PlayEmotePreview(object emote)
    {
        EnsurePreviewReflection();
        if (_tmeSetPreviewAnim == null || emote == null)
        {
            if (!_tmePreviewWarned)
            {
                _tmePreviewWarned = true;
                Plugin.CustomLogger?.LogWarning(
                    "[Y4NGZMenu] TooManyEmotes preview rig unavailable - falling back to no-preview purchase.");
            }
            return;
        }
        try
        {
            // Force the previewer enabled - TooManyEmotes flips this off
            // when their own EmoteMenu closes. Re-enable for our use.
            if (_tmePreviewerEnabled != null) _tmePreviewerEnabled.SetValue(null, true);
            _tmeSetPreviewAnim.Invoke(null, new object[] { emote });
            _previewingEmote = emote;
            PlayEmoteAudio(emote);
        }
        catch (Exception e)
        {
            Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] PlayEmotePreview failed: {e.Message}");
        }
    }

    private static void StopEmotePreview()
    {
        EnsurePreviewReflection();
        StopEmoteAudio();
        _previewingEmote = null;
        ClearPreviewEmotePoseSource();
        if (_tmeSetPreviewAnim == null) return;
        try { _tmeSetPreviewAnim.Invoke(null, new object[] { null }); } catch { }
    }

    private static void EnsurePreviewAudioSource()
    {
        if (_previewAudioSource != null && _previewAudioLoopSource != null) return;
        var parent = _root != null ? _root.transform : null;
        if (parent == null) return;
        if (_previewAudioHolder == null)
        {
            _previewAudioHolder = new GameObject("Y4NGZ_EmotePreviewAudio");
            _previewAudioHolder.transform.SetParent(parent, false);
        }
        if (_previewAudioSource == null)
        {
            _previewAudioSource = _previewAudioHolder.AddComponent<AudioSource>();
            _previewAudioSource.spatialBlend = 0f;
            _previewAudioSource.loop         = false;
            _previewAudioSource.playOnAwake  = false;
            _previewAudioSource.volume       = 1f;
        }
        if (_previewAudioLoopSource == null)
        {
            _previewAudioLoopSource = _previewAudioHolder.AddComponent<AudioSource>();
            _previewAudioLoopSource.spatialBlend = 0f;
            _previewAudioLoopSource.loop         = true;
            _previewAudioLoopSource.playOnAwake  = false;
            _previewAudioLoopSource.volume       = 1f;
        }
    }

    private static void PlayEmoteAudio(object emote)
    {
        StopEmoteAudio();
        if (emote == null) return;
        EnsurePreviewAudioSource();
        if (_previewAudioSource == null) return;
        try
        {
            // Prefer UnlockableEmote's own loaders - they apply override
            // names + AudioManager lookups in one shot, exactly mirroring
            // what TooManyEmotes' EmoteController does on the main rig.
            AudioClip mainClip = null;
            AudioClip loopClip = null;
            if (_tmeEmoteLoadAudioClip != null)
                mainClip = _tmeEmoteLoadAudioClip.Invoke(emote, null) as AudioClip;
            if (_tmeEmoteLoadAudioLoopClip != null)
                loopClip = _tmeEmoteLoadAudioLoopClip.Invoke(emote, null) as AudioClip;

            // Fallback: resolve via name properties + AudioManager.LoadAudioClip
            if (mainClip == null && _tmeAudioClipName != null && _tmeLoadAudioClip != null)
            {
                string mainName = _tmeAudioClipName.GetValue(emote, null) as string;
                if (!string.IsNullOrEmpty(mainName))
                    mainClip = _tmeLoadAudioClip.Invoke(null, new object[] { mainName }) as AudioClip;
            }
            if (loopClip == null && _tmeAudioLoopName != null && _tmeLoadAudioClip != null)
            {
                string loopName = _tmeAudioLoopName.GetValue(emote, null) as string;
                if (!string.IsNullOrEmpty(loopName))
                    loopClip = _tmeLoadAudioClip.Invoke(null, new object[] { loopName }) as AudioClip;
            }

            if (!_audioDiagDumped)
            {
                _audioDiagDumped = true;
                string emoteLabel = "?";
                try { emoteLabel = TooManyEmotesBridge.GetEmoteName(emote); } catch { }
                Plugin.CustomLogger?.LogInfo(
                    $"[Y4NGZMenu] preview audio diag: emote='{emoteLabel}' mainClip="
                    + (mainClip != null ? mainClip.name : "<null>")
                    + " loopClip=" + (loopClip != null ? loopClip.name : "<null>")
                    + $" src.volume={_previewAudioSource.volume} mute={_previewAudioSource.mute}"
                    + $" mixer={(_previewAudioSource.outputAudioMixerGroup != null ? _previewAudioSource.outputAudioMixerGroup.name : "<default>")}"
                    + $" spatial={_previewAudioSource.spatialBlend}"
                    + $" loadByObj={(_tmeEmoteLoadAudioClip != null ? "yes" : "no")}");
            }

            if (mainClip != null)
            {
                _previewAudioSource.clip = mainClip;
                _previewAudioSource.time = 0f;
                _previewAudioSource.Play();
            }
            if (loopClip != null)
            {
                _previewAudioLoopSource.clip = loopClip;
                _previewAudioLoopSource.time = 0f;
                if (mainClip != null)
                {
                    _previewAudioLoopSource.PlayScheduled(
                        AudioSettings.dspTime + (double)mainClip.length);
                }
                else
                {
                    _previewAudioLoopSource.Play();
                }
            }
        }
        catch (Exception e)
        {
            Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] PlayEmoteAudio failed: {e.Message}");
        }
    }

    private static void StopEmoteAudio()
    {
        try
        {
            if (_previewAudioSource     != null) _previewAudioSource.Stop();
            if (_previewAudioLoopSource != null) _previewAudioLoopSource.Stop();
        }
        catch { }
    }

    // - TooManyEmotes bridge -
    // We do NOT track emote unlocks separately. TooManyEmotes ships its own
    // shop, currency model, save key (TooManyEmotes.UnlockedEmotes), and
    // sync RPC. We just call into it: deduct BXP locally, then invoke
    // SessionManager.UnlockEmoteLocal(emote, purchased=true). TooManyEmotes'
    // own SaveGameValues postfix persists it on host save.
    private static bool _emotesAvailable => TooManyEmotesBridge.IsAvailable;

    private static void EnsureEmotesReflection()
    {
        TooManyEmotesBridge.EnsureResolved();
    }

    private static List<TooManyEmotesEntry> GetAllPurchasableEmotes()
    {
        return TooManyEmotesBridge.GetAllPurchasableEmotes();
    }

    private static Color GetTierColorForRarity(int rarity)
    {
        return TooManyEmotesBridge.GetTierColorForRarity(rarity);
    }

    // Build an ordered (rarity, name) list from whatever tiers TooManyEmotes
    // actually reports. Cached per session - the result is stable for a run
    // because the emote list is built once at game boot.
    private static void EnsureEmoteTiersDiscovered()
    {
        if (_discoveredTiers != null) return;
        var emotes = GetAllPurchasableEmotes();
        var seen = new Dictionary<int, string>();
        if (emotes != null)
        {
            foreach (var e in emotes)
                if (!seen.ContainsKey(e.rarity)) seen[e.rarity] = e.rarityName;
        }
        _discoveredTiers = seen.OrderBy(kv => kv.Key)
                               .Select(kv => (kv.Key, kv.Value))
                               .ToList();
        BindTierPriceConfigs();
    }

    // One readable entry per rarity in Player Menu - Emote Prices by Rarity. TooManyEmotes can
    // add or rename tiers, so these bind after its catalog is available rather than assuming four IDs.
    private static void BindTierPriceConfigs()
    {
        if (Plugin.ConfigScope == null) return;
        int n = _discoveredTiers.Count;
        for (int i = 0; i < n; i++)
        {
            var (rarity, name) = _discoveredTiers[i];
            if (_tierPriceConfigs.ContainsKey(rarity))
                continue;

            _tierPriceConfigs[rarity] = Y4NGZConfigFiles.BindMigrated(
                Plugin.ConfigScope,
                "Emote Prices by Rarity",
                name + " Cost",
                GetDefaultEmoteTierPrice(i, n),
                new ConfigDescription(
                    $"Token cost to unlock one {name}-rarity emote.",
                    new AcceptableValueRange<int>(0, 999)));
        }
    }

    private static int GetDefaultEmoteTierPrice(int index, int count)
    {
        if (count <= 1)
            return 1;

        return Mathf.Clamp(
            Mathf.RoundToInt(Mathf.Lerp(1f, 3f, Mathf.Clamp01(index / (float)(count - 1)))),
            1,
            3);
    }

    // Display-only: turn an underscore-id into a readable label.
    // "fish_dance" - "Fish Dance".
    private static string Humanize(string id)
    {
        if (string.IsNullOrEmpty(id)) return id;
        var parts = id.Split('_');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            parts[i] = char.ToUpperInvariant(parts[i][0]) +
                       (parts[i].Length > 1 ? parts[i].Substring(1) : "");
        }
        return string.Join(" ", parts);
    }

    // Resolve the BXP cost for a given rarity. Falls back to the linear-
    // interpolated default if a config key was hand-deleted from the file.
    private static int GetEmotePriceForRarity(int rarity)
    {
        if (_tierPriceConfigs.TryGetValue(rarity, out var ce) && ce != null)
            return ResolvePurchasePrice(ce.Value);
        if (_discoveredTiers != null)
        {
            int idx = _discoveredTiers.FindIndex(t => t.rarity == rarity);
            int n   = _discoveredTiers.Count;
            if (idx >= 0 && n > 0)
                return ResolvePurchasePrice(GetDefaultEmoteTierPrice(idx, n));
        }
        return ResolvePurchasePrice(1);
    }

    private static bool TmeIsEmoteUnlocked(object emote)
    {
        return TooManyEmotesBridge.IsEmoteUnlocked(emote);
    }

    private static void TmeUnlockEmoteLocal(object emote)
    {
        TooManyEmotesBridge.TryUnlockEmoteLocal(emote);
    }
}
