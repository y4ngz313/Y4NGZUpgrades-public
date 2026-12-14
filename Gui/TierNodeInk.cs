using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Gui;

/// <summary>Dims ink toward the plate in RGB, preserving opacity, focus and the card backing.</summary>
internal sealed class TierNodeInk : BaseMeshEffect
{
    [SerializeField] private Transform node;
    [SerializeField] private Color plate;
    private TMP_Text text;

    internal static void Bind(TreeNodeView view, Color background)
    {
        foreach (Graphic graphic in view.Root.GetComponentsInChildren<Graphic>(true))
        {
            if (graphic == view.Plate || graphic.transform.parent.name == "KeyboardFocusRing") continue;
            var effect = graphic.GetComponent<TierNodeInk>() ?? graphic.gameObject.AddComponent<TierNodeInk>();
            effect.node = view.Root.transform;
            effect.plate = background;
        }
    }

    private Color32 Ink(Color32 original)
    {
        float share = TierBarrierAnimation.ContrastAtScale(node.localScale.x);
        Color mixed = Color.Lerp(plate, original, share);
        mixed.a = original.a / 255f;
        return mixed;
    }

    public override void ModifyMesh(VertexHelper mesh)
    {
        if (!IsActive() || node == null || PurchaseMenu.IsHudSurfaceThemed || text != null) return;
        UIVertex vertex = default;
        for (int i = 0; i < mesh.currentVertCount; i++)
        {
            mesh.PopulateUIVertex(ref vertex, i);
            vertex.color = Ink(vertex.color);
            mesh.SetUIVertex(vertex, i);
        }
    }

    private void InkText(TMP_TextInfo info)
    {
        if (node == null || PurchaseMenu.IsHudSurfaceThemed) return;
        // Side labels sit outside the plate and carry their own focus contrast.
        if (node is RectTransform rect && text.rectTransform.anchoredPosition.x > rect.rect.width) return;
        for (int m = 0; m < info.meshInfo.Length; m++)
            for (int v = 0; v < info.meshInfo[m].vertexCount; v++)
                info.meshInfo[m].colors32[v] = Ink(info.meshInfo[m].colors32[v]);
    }

    public override void OnEnable()
    {
        base.OnEnable();
        text = GetComponent<TMP_Text>();
        if (text != null) { text.OnPreRenderText -= InkText; text.OnPreRenderText += InkText; }
    }

    public override void OnDestroy()
    {
        if (text != null) text.OnPreRenderText -= InkText;
        base.OnDestroy();
    }
}
