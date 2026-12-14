using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Y4NGZUpgrades.UITheme;
using Y4NGZUpgrades.Upgrades;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private static GameObject _prewarmRoot;
    internal static bool HasPreparedShell => _root != null && _prewarmRoot != null;

    internal static List<PlayerMenuBuildStep> PreparationSteps(bool background)
    {
        var steps = new List<PlayerMenuBuildStep>();
        PlayerMenuBundle.AddLoadSteps(steps);
        steps.Add(new PlayerMenuBuildStep("font", () => UI.GetTerminalFont()));
        steps.Add(new PlayerMenuBuildStep("context", PrepareMenuContext));
        steps.Add(new PlayerMenuBuildStep("shell", BuildShell));
        steps.Add(new PlayerMenuBuildStep("header", () => BindHeader(_shell)));
        steps.Add(new PlayerMenuBuildStep("inspector", BuildInspector));
        steps.Add(new PlayerMenuBuildStep("employee page", BuildEmployeeFile));
        steps.Add(new PlayerMenuBuildStep("pools", BuildPools));
        steps.Add(new PlayerMenuBuildStep("hidden rail", BuildModeRail, backgroundOnly: true));

        if (background)
        {
            var icons = new HashSet<string>();
            foreach (PerformanceCluster cluster in BuildPerformanceClusters(EmployeeStatistics.CurrentSnapshot))
                foreach (PerformanceStat stat in cluster.Stats) icons.Add(stat.IconKey);
            foreach (Y4NGZSkillTreeNodeDefinition node in Y4NGZUpgradeManager.GetSkillTreeNodes())
                icons.Add(node.IconKey);
            foreach (string icon in icons)
                if (!string.IsNullOrEmpty(icon))
                    steps.Add(new PlayerMenuBuildStep("icon " + icon,
                        () => UpgradeIconLoader.LoadUpgradeIconTexture(icon), backgroundOnly: true));
        }

        steps.Add(new PlayerMenuBuildStep("employee content", showEmployeeFile, backgroundOnly: true));
        steps.Add(new PlayerMenuBuildStep("hidden layout", Canvas.ForceUpdateCanvases, backgroundOnly: true));
        steps.AddRange(PreviewPreparationSteps());
        steps.Add(new PlayerMenuBuildStep("park hidden shell", () => _prewarmRoot.SetActive(false), backgroundOnly: true));
        return steps;
    }

    internal static PlayerMenuBuildStep[] PreviewPreparationSteps() => new[]
    {
        new PlayerMenuBuildStep("preview rig", () => GuardEmployeePreview(PrepareEmployeePreviewRig), backgroundOnly: true),
        new PlayerMenuBuildStep("preview model", () => GuardEmployeePreview(() => RefreshEmployeePreviewModel(force: false)), backgroundOnly: true),
        new PlayerMenuBuildStep("preview render", () => GuardEmployeePreview(WarmEmployeePreviewRender), backgroundOnly: true),
    };

    private static void PrepareMenuContext()
    {
        InstallThemeHook();
        InstallCatalogHook();
        _cosmeticState = CosmeticStateService.Capture(importInitial: false);
        // This parent stays transparent even when the shell Animator or an optional theme writes alpha.
        _prewarmRoot = new GameObject("Y4NGZMenuPrewarm", typeof(CanvasGroup));
        _prewarmRoot.SetActive(false);
        CanvasGroup hidden = _prewarmRoot.GetComponent<CanvasGroup>();
        hidden.alpha = 0f;
        hidden.interactable = false;
        hidden.blocksRaycasts = false;
    }

    private static void RevealPreparedShell()
    {
        // Detaching from the inactive parent resumes the shell's canvas and Animator together.
        _root.transform.SetParent(null, false);
        _shell.RootGroup.interactable = true;
        _shell.RootGroup.blocksRaycasts = true;
        Object.Destroy(_prewarmRoot);
        _prewarmRoot = null;
    }

    private static void RefreshPreparedAppearance()
    {
        CosmeticStateSnapshot next = CosmeticStateService.Capture();
        bool outfitChanged = _cosmeticState == null || !_cosmeticState.EquippedIds.SequenceEqual(next.EquippedIds);
        _cosmeticState = next;
        var player = LocalPreviewPlayer();
        PreviewFigure figure = _employeePreviewFigure;
        if (outfitChanged || figure.SourcePlayer != player
            || (player != null && (figure.SuitId != player.currentSuitID || figure.SourceMesh != player.thisPlayerModel))
            || figure.SourceVest != LivePreviewVest(player))
            InvalidateEmployeePreviewModel();
        BuildModeRail();
        _catalogRedrawPending = false;
        RefreshHeaderState();
    }

    internal static void ReleasePreparedMenu()
    {
        GameObject root = _root;
        GameObject staging = _prewarmRoot;
        if (root != null)
        {
            UnbindHudSurface(root);
            root.GetComponent<MenuController>()?.ReleaseForLobby();
            root.SetActive(false);
            Object.Destroy(root);
        }
        if (staging != null) Object.Destroy(staging);
        ClearKeyboardFocus();
        ReleaseViews();
        MenuController.ClearPurchaseMenuStatics();
        _catalogRedrawPending = false;
    }
}
