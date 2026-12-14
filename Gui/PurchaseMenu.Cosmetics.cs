using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using GameNetcodeStuff;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    // - Player Level view -
    // Replaces the old Cosmetics-only tab. Shows Y4NGZ rank header,
    // suits list (gated by rank via auto-generated config), MoreCompany
    // cosmetics, and (if installed) TooManyEmotes unlocked emotes.

    // Cached reflection for MoreCompany
    private static bool       _mcReflResolved;
    private static FieldInfo  _mcInstancesField;     // CosmeticRegistry.cosmeticInstances
    private static FieldInfo  _mcSelectedField;      // CosmeticRegistry.locallySelectedCosmetics
    private static MethodInfo _mcToggleMethod;        // CosmeticRegistry.ToggleCosmetic
    private static MethodInfo _mcIsEquippedMethod;    // CosmeticRegistry.IsEquipped
    private static FieldInfo  _mcDisplayGuyAppField;  // CosmeticRegistry.displayGuyCosmeticApplication
    private static MethodInfo _mcSyncCosmeticsMethod; // CosmeticSyncPatch.SyncCosmeticsToOtherClients
    private static MethodInfo _mcUpdateCosmeticsForPlayerMethod; // CosmeticSyncPatch.UpdateCosmeticsForPlayer
    private static MethodInfo _mcWriteMethod;         // MainClass.WriteCosmeticsToFile
    private static FieldInfo  _mcCosmeticIdField;     // CosmeticInstance.cosmeticId
    private static FieldInfo  _mcIconField;           // CosmeticInstance.icon
    private static FieldInfo  _mcCosmeticTypeField;   // CosmeticInstance.cosmeticType

    // CosmeticApplication - MoreCompany's own component for attaching
    // cosmetics to a humanoid bone chain. We add one to our preview clone's
    // metarig instead of borrowing MoreCompany's UI display guy.
    private static Type       _mcCosmeticApplicationType;
    private static MethodInfo _mcApplyCosmeticMethod;    // ApplyCosmetic(string, bool)
    private static MethodInfo _mcClearCosmeticsMethod;   // ClearCosmetics()
    private static FieldInfo  _mcParentTypeField;        // parentType
    private static FieldInfo  _mcSpawnedCosmeticsField;  // spawnedCosmetics
    private static object     _mcParentTypeDisplayGuy;   // ParentType.DisplayGuy

    private static void ResolveMCReflection()
    {
        if (_mcReflResolved) return;
        _mcReflResolved = true;

        Assembly asm = null;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (a.GetName().Name == "MoreCompany")
            {
                asm = a;
                break;
            }
        }
        if (asm == null) return;

        var regType = asm.GetType("MoreCompany.Cosmetics.CosmeticRegistry");
        if (regType == null) return;

        _mcInstancesField = regType.GetField("cosmeticInstances",
            BindingFlags.Public | BindingFlags.Static);
        _mcSelectedField = regType.GetField("locallySelectedCosmetics",
            BindingFlags.Public | BindingFlags.Static);
        _mcToggleMethod = regType.GetMethod("ToggleCosmetic",
            BindingFlags.Public | BindingFlags.Static);
        _mcIsEquippedMethod = regType.GetMethod("IsEquipped",
            BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
        _mcDisplayGuyAppField = regType.GetField("displayGuyCosmeticApplication",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

        var mainType = asm.GetType("MoreCompany.MainClass");
        if (mainType != null)
        {
            _mcWriteMethod = mainType.GetMethod("WriteCosmeticsToFile",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        }

        var syncType = asm.GetType("MoreCompany.CosmeticSyncPatch");
        if (syncType != null)
        {
            _mcSyncCosmeticsMethod = syncType.GetMethod("SyncCosmeticsToOtherClients",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(PlayerControllerB), typeof(bool), typeof(bool) }, null);
            _mcUpdateCosmeticsForPlayerMethod = syncType.GetMethod("UpdateCosmeticsForPlayer",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(int), typeof(List<string>) }, null);
        }

        // CosmeticInstance fields
        var ciType = asm.GetType("MoreCompany.Cosmetics.CosmeticInstance");
        if (ciType != null)
        {
            _mcCosmeticIdField   = ciType.GetField("cosmeticId",   BindingFlags.Public | BindingFlags.Instance);
            _mcIconField         = ciType.GetField("icon",         BindingFlags.Public | BindingFlags.Instance);
            _mcCosmeticTypeField = ciType.GetField("cosmeticType", BindingFlags.Public | BindingFlags.Instance);
        }

        var caType = asm.GetType("MoreCompany.Cosmetics.CosmeticApplication");
        if (caType != null)
        {
            _mcCosmeticApplicationType = caType;
            _mcApplyCosmeticMethod   = caType.GetMethod("ApplyCosmetic", new[] { typeof(string), typeof(bool) });
            _mcClearCosmeticsMethod  = caType.GetMethod("ClearCosmetics", Type.EmptyTypes);
            _mcParentTypeField       = caType.GetField("parentType", BindingFlags.Public | BindingFlags.Instance);
            _mcSpawnedCosmeticsField = caType.GetField("spawnedCosmetics", BindingFlags.Public | BindingFlags.Instance);
        }

        var ptType = asm.GetType("MoreCompany.Cosmetics.ParentType");
        if (ptType != null)
        {
            try { _mcParentTypeDisplayGuy = Enum.Parse(ptType, "DisplayGuy"); }
            catch { }
        }
    }

    private static string CosmeticSelectionKey(object entry)
    {
        return entry as string ?? entry?.ToString();
    }

    private static bool IsMoreCompanyCosmeticSelected(IList selectedList, string cosmeticId)
    {
        if (selectedList == null || string.IsNullOrEmpty(cosmeticId)) return false;
        foreach (object entry in selectedList)
        {
            string selectedId = CosmeticSelectionKey(entry);
            if (string.Equals(selectedId, cosmeticId, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsMoreCompanyCosmeticEquipped(string cosmeticId, IList selectedList = null)
    {
        if (string.IsNullOrEmpty(cosmeticId)) return false;

        ResolveMCReflection();
        if (_mcIsEquippedMethod != null)
        {
            try
            {
                return Convert.ToBoolean(_mcIsEquippedMethod.Invoke(null, new object[] { cosmeticId }));
            }
            catch { }
        }

        selectedList ??= _mcSelectedField?.GetValue(null) as IList;
        return IsMoreCompanyCosmeticSelected(selectedList, cosmeticId);
    }

    private static bool SetMoreCompanyCosmeticSelected(string cosmeticId, bool selected)
    {
        ResolveMCReflection();
        var selectedList = _mcSelectedField?.GetValue(null) as IList;
        if (selectedList == null || string.IsNullOrEmpty(cosmeticId)) return false;

        bool currentlySelected = IsMoreCompanyCosmeticSelected(selectedList, cosmeticId);
        if (selected)
        {
            if (!currentlySelected) selectedList.Add(cosmeticId);
            return true;
        }

        if (!currentlySelected) return true;
        for (int i = selectedList.Count - 1; i >= 0; i--)
        {
            string selectedId = CosmeticSelectionKey(selectedList[i]);
            if (string.Equals(selectedId, cosmeticId, StringComparison.OrdinalIgnoreCase))
                selectedList.RemoveAt(i);
        }
        return true;
    }

    private static List<string> GetMoreCompanySelectedCosmeticsSnapshot()
    {
        ResolveMCReflection();
        var selectedList = _mcSelectedField?.GetValue(null) as IList;
        var snapshot = new List<string>();
        if (selectedList == null) return snapshot;

        foreach (object entry in selectedList)
        {
            string selectedId = CosmeticSelectionKey(entry);
            if (!string.IsNullOrEmpty(selectedId))
                snapshot.Add(selectedId);
        }
        return snapshot;
    }

    private static int GetLocalPlayerClientId(PlayerControllerB player)
    {
        try
        {
            if (StartOfRound.Instance != null)
                return StartOfRound.Instance.thisClientPlayerId;
        }
        catch { }

        try { return player != null ? (int)player.playerClientId : 0; }
        catch { return 0; }
    }

    private static void HideAndDestroySpawnedCosmetics(object cosmeticApp, Transform requiredAncestor)
    {
        if (cosmeticApp == null) return;

        try
        {
            if (!(_mcSpawnedCosmeticsField?.GetValue(cosmeticApp) is IEnumerable spawned))
                return;

            foreach (object inst in spawned)
            {
                GameObject go = (inst as Component)?.gameObject ?? inst as GameObject;
                if (go == null) continue;
                if (requiredAncestor != null && !go.transform.IsChildOf(requiredAncestor))
                    continue;

                go.SetActive(false);
                Object.Destroy(go);
            }
        }
        catch { }
    }

    private static void ClearMoreCompanyDisplayGuyCosmetics()
    {
        ResolveMCReflection();
        if (_mcDisplayGuyAppField == null || _mcClearCosmeticsMethod == null)
            return;

        try
        {
            object displayGuyApp = _mcDisplayGuyAppField.GetValue(null);
            if (displayGuyApp == null) return;

            HideAndDestroySpawnedCosmetics(displayGuyApp, null);
            _mcClearCosmeticsMethod.Invoke(displayGuyApp, null);
        }
        catch { }
    }

    private static void ClearPlayerMoreCompanyCosmeticsImmediate(PlayerControllerB player)
    {
        ResolveMCReflection();
        if (player == null || _mcCosmeticApplicationType == null)
            return;

        try
        {
            Transform metarig = player.transform.Find("ScavengerModel/metarig");
            if (metarig == null) return;

            var app = metarig.GetComponent(_mcCosmeticApplicationType);
            if (app == null) return;

            // Pass requiredAncestor: null because ModelReplacementAPI's MoreCompanyCosmeticManager
            // unparents spawned cosmetics onto the scene root (transform.parent = null).
            HideAndDestroySpawnedCosmetics(app, null);
            _mcClearCosmeticsMethod?.Invoke(app, null);
            ClearMrapiPlayerCosmeticCache(player);
        }
        catch { }
    }

    private static void RefreshMoreCompanyCosmeticsAfterSelectionChange()
    {
        var selected = GetMoreCompanySelectedCosmeticsSnapshot();

        try { _mcWriteMethod?.Invoke(null, null); }
        catch { }

        ClearMoreCompanyDisplayGuyCosmetics();

        try
        {
            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            if (player != null)
            {
                if (_mcUpdateCosmeticsForPlayerMethod != null)
                {
                    ClearPlayerMoreCompanyCosmeticsImmediate(player);
                    _mcUpdateCosmeticsForPlayerMethod.Invoke(null, new object[]
                    {
                        GetLocalPlayerClientId(player),
                        selected
                    });
                }
                _mcSyncCosmeticsMethod?.Invoke(null, new object[] { player, false, false });
            }
        }
        catch { }
    }

    private static bool ToggleMoreCompanyCosmeticSelection(string cosmeticId)
    {
        if (string.IsNullOrEmpty(cosmeticId)) return false;

        ResolveMCReflection();
        var selectedList = _mcSelectedField?.GetValue(null) as IList;
        bool shouldEquip = !IsMoreCompanyCosmeticEquipped(cosmeticId, selectedList);

        try
        {
            if (_mcToggleMethod != null)
                _mcToggleMethod.Invoke(null, new object[] { cosmeticId });
        }
        catch { }

        try
        {
            bool afterToggle = IsMoreCompanyCosmeticEquipped(cosmeticId);
            if (afterToggle != shouldEquip)
                SetMoreCompanyCosmeticSelected(cosmeticId, shouldEquip);
        }
        catch { }

        RefreshMoreCompanyCosmeticsAfterSelectionChange();
        return shouldEquip;
    }

    // Destroy any cosmetic instances the clone inherited from the real
    // player (MoreCompany parents them to bones, hidden for the local
    // player). The cloned CosmeticApplication's spawnedCosmetics list is
    // remapped to the clone's own children by Instantiate.
    private static void ClearCloneCosmetics(GameObject clone)
    {
        ResolveMCReflection();
        if (_mcCosmeticApplicationType == null || _mcClearCosmeticsMethod == null)
            return;

        try
        {
            foreach (var app in clone.GetComponentsInChildren(_mcCosmeticApplicationType, true))
            {
                HideAndDestroySpawnedCosmetics(app, clone.transform);
                _mcClearCosmeticsMethod.Invoke(app, null);
            }
        }
        catch { }
    }

    private static bool _previewCosmeticsWarned;

    private static void ApplyMoreCompanyCosmeticsToPreview(GameObject metarig)
    {
        ResolveMCReflection();
        if (metarig == null || _mcCosmeticApplicationType == null || _mcApplyCosmeticMethod == null)
            return;

        // CosmeticApplication resolves its attachment points off a vanilla LC
        // metarig in Awake. Handed a rig that has none - a ModelReplacementAPI
        // body being the case that reaches here - it does not throw: it spawns
        // the cosmetics with a null parent, i.e. loose at the world origin in
        // the live scene. Bail before AddComponent rather than leaving that
        // litter behind.
        if (metarig.transform.Find("spine/spine.001/spine.002/spine.003") == null)
            return;

        var selected = _mcSelectedField?.GetValue(null) as IList;
        if (selected == null || selected.Count == 0)
            return;

        try
        {
            var app = metarig.AddComponent(_mcCosmeticApplicationType);
            // DisplayGuy keeps cosmetics visible regardless of the user's
            // "show cosmetics" settings. Set AFTER AddComponent: Awake runs
            // during AddComponent with the default Player type, and the
            // DisplayGuy branch of Awake would call back into MoreCompany's
            // own display guy, which may not exist in-game.
            if (_mcParentTypeField != null && _mcParentTypeDisplayGuy != null)
                _mcParentTypeField.SetValue(app, _mcParentTypeDisplayGuy);

            foreach (object entry in selected)
            {
                string cosmeticId = CosmeticSelectionKey(entry);
                if (!string.IsNullOrEmpty(cosmeticId))
                    _mcApplyCosmeticMethod.Invoke(app, new object[] { cosmeticId, true });
            }

            // MoreCompany scales cosmetics down by this factor when attaching
            // them to real player rigs (COSMETIC_PLAYER_SCALE_MULT).
            if (_mcSpawnedCosmeticsField?.GetValue(app) is IEnumerable spawned)
            {
                foreach (object inst in spawned)
                {
                    var t = (inst as Component)?.transform;
                    if (t != null) t.localScale *= 0.38f;
                }
            }
        }
        catch (Exception e)
        {
            // Once per session: this runs from the preview rebuild path, which
            // fires on every suit/cosmetic change, so a per-rebuild warning
            // would flood the log.
            if (!_previewCosmeticsWarned)
            {
                _previewCosmeticsWarned = true;
                Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] preview cosmetics failed: {e.Message}");
            }
        }
    }

    private static void SelectCosmeticForInspection(string cosmeticId, string label, string typeLabel)
    {
        _selectedCosmeticForPurchase = cosmeticId;
        _selectedCosmeticLabel = label;
        _selectedCosmeticTypeLabel = typeLabel;
    }

    private static void RefreshPlayerLevelAfterCosmeticChange()
    {
        showPlayerLevel();

        var host = _root != null ? _root.GetComponent<MenuController>() : null;
        if (host != null && host.isActiveAndEnabled)
        {
            host.StartCoroutine(DeferredCosmeticPreviewRefresh());
            return;
        }

        InvalidateEmployeePreviewModel();
        showPlayerLevel();
    }

    private static IEnumerator DeferredCosmeticPreviewRefresh()
    {
        yield return null;
        yield return null;

        if (_root == null || _playerLevelView == null || location != nameof(showPlayerLevel))
            yield break;

        InvalidateEmployeePreviewModel();
        showPlayerLevel();
    }

    private static void PurchaseSelectedCosmetic(string cosmeticId, string quotedScope, int quotedPrice)
    {
        if (string.IsNullOrEmpty(cosmeticId)) { MenuAudio.PlayDeny(); return; }

        var live = CosmeticStateService.Capture();
        if (!live.Ready || !SaveKey.TryGetCurrent(out string scope) || scope != quotedScope ||
            !string.Equals(live.ScopeKey, quotedScope, StringComparison.Ordinal) ||
            !live.KnownIds.Contains(cosmeticId, StringComparer.OrdinalIgnoreCase))
        { MenuAudio.PlayDeny(); return; }
        var data = PlayerLevelStore.Get();
        data.cosmetics ??= new List<string>();
        if (live.IsOwned(cosmeticId)) { MenuAudio.PlayDeny(); return; }

        int price = ResolvePurchasePrice(Plugin.CosmeticPrice.Value);
        if (price != quotedPrice) { MenuAudio.PlayDeny(); showPlayerLevel(); return; }
        if (!TryDeductCurrency(price)) { MenuAudio.PlayDeny(); return; }

        MenuAudio.PlayPurchase();
        data.cosmetics.Add(cosmeticId);
        PlayerLevelStore.Save();
        showPlayerLevel();
    }

    private static string GetCosmeticDisplayName(
        string cosmeticId,
        object cosmeticInstance,
        Texture2D iconTex,
        string typeStr,
        out bool fromTypeFallback)
    {
        fromTypeFallback = false;
        var candidates = new List<string>();

        if (cosmeticInstance is Component component)
        {
            if (!string.IsNullOrEmpty(component.gameObject.name))
                candidates.Add(component.gameObject.name);
            if (!string.IsNullOrEmpty(component.name))
                candidates.Add(component.name);
        }
        else if (cosmeticInstance is Object unityObject && !string.IsNullOrEmpty(unityObject.name))
        {
            candidates.Add(unityObject.name);
        }

        if (iconTex != null && !string.IsNullOrEmpty(iconTex.name))
            candidates.Add(iconTex.name);

        try
        {
            if (_mcCosmeticIdField != null)
            {
                string reflectedId = _mcCosmeticIdField.GetValue(cosmeticInstance) as string;
                if (!string.IsNullOrEmpty(reflectedId))
                    candidates.Add(reflectedId);
            }
        }
        catch { }

        candidates.Add(cosmeticId);

        for (int i = 0; i < candidates.Count; i++)
        {
            string cleaned = CleanCosmeticLabel(candidates[i]);
            if (IsUsableCosmeticLabel(cleaned))
                return cleaned;
        }

        string typeLabel = HumanizeCosmeticType(typeStr);
        if (!string.IsNullOrEmpty(typeLabel))
        {
            fromTypeFallback = true;
            return typeLabel;
        }

        string fallback = CleanCosmeticLabel(cosmeticId);
        return !string.IsNullOrEmpty(fallback) ? fallback : Humanize(cosmeticId);
    }

    private static string CleanCosmeticLabel(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        string s = raw.Trim();
        s = s.Replace('\\', '/');
        int slash = s.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < s.Length)
            s = s.Substring(slash + 1);

        s = Regex.Replace(s, @"\.(prefab|asset|png|jpg|jpeg|dds|tga|cosmetics)$", "",
            RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\((clone|instance)\)$", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s,
            @"^(morecompany|more_company|more-company|lethalcompany_cosmetic|lethal_company_cosmetic|mccosmetic|mc_cosmetic|cosmetic)[_\-\.\s]*",
            "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"([a-z])([A-Z])", "$1 $2");
        s = Regex.Replace(s, @"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b",
            " ", RegexOptions.IgnoreCase);
        s = s.Replace('_', ' ').Replace('-', ' ').Replace('.', ' ');

        string[] tokens = s.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>();
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i].Trim();
            token = Regex.Replace(token, @"^[\[\]\{\}\(\)]+|[\[\]\{\}\(\)]+$", "");
            if (string.IsNullOrEmpty(token)) continue;
            if (IsCosmeticStopWord(token)) continue;
            if (IsLikelyHashToken(token)) continue;
            kept.Add(token);
        }

        return kept.Count == 0 ? string.Empty : TitleCaseLabel(string.Join(" ", kept));
    }

    private static bool IsUsableCosmeticLabel(string label)
    {
        if (string.IsNullOrEmpty(label))
            return false;

        string lower = label.ToLowerInvariant();
        if (lower == "cosmetic" || lower == "prefab" || lower == "asset" || lower == "icon")
            return false;

        return !Regex.IsMatch(label, @"^[0-9a-f\s-]{8,}$", RegexOptions.IgnoreCase);
    }

    private static bool IsCosmeticStopWord(string token)
    {
        string lower = token.ToLowerInvariant();
        return lower == "asset"
            || lower == "assets"
            || lower == "bundle"
            || lower == "cosmetic"
            || lower == "cosmetics"
            || lower == "prefab"
            || lower == "icon"
            || lower == "icons"
            || lower == "texture"
            || lower == "tex"
            || lower == "mesh"
            || lower == "mat"
            || lower == "material"
            || lower == "gameobject"
            || lower == "object";
    }

    private static bool IsLikelyHashToken(string token)
    {
        if (token.Length >= 8 && Regex.IsMatch(token, @"^[0-9a-f]+$", RegexOptions.IgnoreCase))
            return true;

        return token.Length >= 16
            && Regex.IsMatch(token, @"^[a-z0-9]+$", RegexOptions.IgnoreCase)
            && token.Any(char.IsDigit)
            && token.Any(char.IsLetter);
    }

    private static string TitleCaseLabel(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        string[] parts = value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part.Length <= 3 && part.Any(char.IsDigit))
                continue;

            string lower = part.ToLowerInvariant();
            parts[i] = char.ToUpperInvariant(lower[0]) + (lower.Length > 1 ? lower.Substring(1) : "");
        }
        return string.Join(" ", parts);
    }

    private static string HumanizeCosmeticType(string typeStr)
    {
        if (string.IsNullOrEmpty(typeStr))
            return string.Empty;

        switch (typeStr.ToUpperInvariant())
        {
            case "HAT": return "Hat";
            case "R_LOWER_ARM": return "Right Arm";
            case "HIP": return "Hip";
            case "L_SHIN": return "Left Shin";
            case "R_SHIN": return "Right Shin";
            case "CHEST": return "Chest";
            default:
                string cleaned = CleanCosmeticLabel(typeStr);
                return !string.IsNullOrEmpty(cleaned) ? cleaned : Humanize(typeStr);
        }
    }
}
