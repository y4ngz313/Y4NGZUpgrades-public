using UnityEngine;

namespace Y4NGZUpgrades.Gui;

public partial class MenuController
{
    private readonly PlayerMenuSettle _settle = new PlayerMenuSettle();
    private RectTransform[] _content;
    private Vector3[] _restPositions, _restScales;
    private Vector2 _contentCentre;
    private Rect _contentRect;
    private int _motionFrame;

    private void BeginStockMotion(bool opening)
    {
        if (!PlayerMenuSettle.Enabled(Plugin.ReduceMenuMotion?.Value ?? false, PurchaseMenu.IsHudSurfaceThemed))
        {
            RestoreContent();
            return;
        }
        if (_content == null)
        {
            string[] paths = { PlayerMenuPaths.Shell.Header, PlayerMenuPaths.Shell.BodyShell,
                PlayerMenuPaths.Shell.CloseBtn, PlayerMenuPaths.Shell.ThemeButton };
            _content = new RectTransform[paths.Length];
            _restPositions = new Vector3[paths.Length];
            _restScales = new Vector3[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                _content[i] = _root.transform.Find(paths[i]) as RectTransform;
            }
        }
        if (!_settle.Running)
        {
            _contentRect = _panelRt.rect;
            _contentCentre = _contentRect.center;
            for (int i = 0; i < _content.Length; i++)
            {
                RectTransform node = _content[i];
                if (node == null) continue;
                _restPositions[i] = node.localPosition;
                _restScales[i] = node.localScale;
            }
        }
        _settle.Begin(opening);
        _motionFrame = Time.frameCount;
        ApplyContentScale();
    }

    private void TickStockMotion()
    {
        if (!_settle.Running) return;
        if (!_panelRt.rect.Equals(_contentRect)
            || !PlayerMenuSettle.Enabled(Plugin.ReduceMenuMotion?.Value ?? false, PurchaseMenu.IsHudSurfaceThemed))
        {
            RestoreContent();
            return;
        }
        if (Time.frameCount == _motionFrame) return;
        _settle.Advance(Mathf.Min(Time.unscaledDeltaTime, PlayerMenuRootFade.MaxStepSeconds));
        if (_settle.Running) ApplyContentScale();
        else RestoreContent();
    }

    private void ApplyContentScale()
    {
        for (int i = 0; i < _content.Length; i++)
        {
            RectTransform node = _content[i];
            if (node == null) continue;
            Vector3 p = _restPositions[i];
            node.localScale = new Vector3(_settle.Scale, _settle.Scale, 1f);
            node.localPosition = new Vector3(PlayerMenuSettle.Pivot(p.x, _contentCentre.x, _settle.Scale),
                PlayerMenuSettle.Pivot(p.y, _contentCentre.y, _settle.Scale), p.z);
        }
    }

    private void RestoreContent()
    {
        _settle.Rest();
        if (_content == null) return;
        for (int i = 0; i < _content.Length; i++)
        {
            if (_content[i] == null) continue;
            _content[i].localPosition = _restPositions[i];
            _content[i].localScale = _restScales[i];
        }
    }
}
