using System;
using TMPro;
using UnityEngine;

namespace Y4NGZUpgrades.Gui;

public sealed class PlayerMenuHint : MonoBehaviour
{
    private static PlayerMenuHint _instance;
    private static string _bindingPath;
    private static string _promptText;

    private TextMeshProUGUI[] _tipLines;
    private string[] _texts;
    private bool[] _writable;
    private PlayerMenuHintLines.State _state;

    internal static void Initialize(MonoBehaviour host)
    {
        if (OptionalPluginCapabilities.Y4NGZUi || _instance != null)
            return;
        _instance = host.GetComponent<PlayerMenuHint>();
        if (_instance == null)
            _instance = host.gameObject.AddComponent<PlayerMenuHint>();
    }

    internal static void Shutdown()
    {
        PlayerMenuHint instance = _instance;
        _instance = null;
        if (instance == null)
            return;
        instance.enabled = false;
        instance.Release();
        Destroy(instance);
    }

    internal static string GetPromptText()
    {
        string path = UpgradeInput.EffectivePath(Plugin.Keybinds?.PurchaseMenu);
        if (_promptText == null || !string.Equals(path, _bindingPath, StringComparison.Ordinal))
        {
            _bindingPath = path;
            _promptText = "Player Menu : [" + UpgradeInput.DisplayLabel(Plugin.Keybinds?.PurchaseMenu, "P") + "]";
        }
        return _promptText;
    }

    internal static void AfterVanillaWrite(HUDManager hud)
    {
        if (OptionalPluginCapabilities.Y4NGZUi || _instance == null || hud != HUDManager.Instance)
            return;
        _instance.Sync(hud, vanillaWrite: true);
    }

    private void LateUpdate()
    {
        if (OptionalPluginCapabilities.Y4NGZUi)
            return;
        Sync(HUDManager.Instance, vanillaWrite: false);
    }

    private void Sync(HUDManager hud, bool vanillaWrite)
    {
        TextMeshProUGUI[] lines = hud != null ? hud.controlTipLines : null;
        if (!ReferenceEquals(_tipLines, lines))
        {
            Release();
            _tipLines = lines;
            if (lines != null)
            {
                _texts = new string[lines.Length];
                _writable = new bool[lines.Length];
            }
        }
        if (_tipLines == null)
            return;

        Capture();
        var player = StartOfRound.Instance != null ? StartOfRound.Instance.localPlayerController : null;
        bool visible = player != null && !player.isPlayerDead && !player.hasBegunSpectating
            && Plugin.CanOpenPurchaseMenu(out _);
        if (PlayerMenuHintLines.Sync(_texts, visible ? GetPromptText() : null, visible, vanillaWrite,
            ref _state, _writable))
            Apply();
    }

    private void Capture()
    {
        for (int i = 0; i < _tipLines.Length; i++)
        {
            TextMeshProUGUI line = _tipLines[i];
            _writable[i] = line != null;
            _texts[i] = line != null ? line.text : null;
        }
    }

    private void Apply()
    {
        for (int i = 1; i < _tipLines.Length; i++)
        {
            TextMeshProUGUI line = _tipLines[i];
            if (line != null && !string.Equals(line.text, _texts[i], StringComparison.Ordinal))
                line.text = _texts[i];
        }
    }

    private void Release()
    {
        if (_tipLines != null)
        {
            Capture();
            if (!OptionalPluginCapabilities.Y4NGZUi && PlayerMenuHintLines.Release(_texts, ref _state))
                Apply();
        }
        _tipLines = null;
        _texts = null;
        _writable = null;
        _state = default;
    }

    private void OnDisable()
    {
        Release();
    }

    private void OnDestroy()
    {
        Release();
        if (_instance == this)
            _instance = null;
    }
}
