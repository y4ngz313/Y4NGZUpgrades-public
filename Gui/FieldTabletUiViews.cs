using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

// The views of the authored Field Operations tablet bundle (#806, S6b). Each view resolves every handle once
// in its constructor through PlayerMenuResolver; a miss becomes a Missing entry, never an exception, so
// FieldTabletUiBundle can name every gap in one error. Part views of the screen prefab take the screen root
// and resolve full paths from FieldTabletUiPaths.Screen; template views take the template (or a clone of it)
// as their root and resolve paths relative to it. FieldTabletScreenRuntime builds one FieldTabletScreenView
// per screen-prefab instance and drops it with the instance.

/// <summary>
/// The clones of one inactive in-prefab template (e.g. <c>Row_</c>), kept in place next to it. Clones are made
/// only when the count grows; surplus clones are deactivated, never destroyed. The template stays inactive.
/// A missing template (null, or destroyed with its instance) records nothing and <see cref="Show"/> returns an
/// empty list.
/// </summary>
internal sealed class FieldTabletUiList<TView> where TView : PlayerMenuView
{
    private readonly Transform _template;
    private readonly Func<Transform, TView> _view;
    private readonly Action<GameObject> _prepare;
    private readonly List<TView> _clones = new List<TView>();
    private readonly List<TView> _shown = new List<TView>();

    // view builds the view of a new clone; prepare runs on the clone first (the binder applies its font there).
    internal FieldTabletUiList(Transform template, Func<Transform, TView> view, Action<GameObject> prepare = null)
    {
        _template = template;
        _view = view;
        _prepare = prepare;
        if (_template != null && _template.gameObject.activeSelf)
            _template.gameObject.SetActive(false);
    }

    internal Transform Template => _template;

    /// <summary>How many clones the last <see cref="Show"/> activated.</summary>
    internal int Count => _shown.Count;

    /// <summary>Activates and returns the first <paramref name="count"/> clones; the list is reused by the next call.</summary>
    internal IReadOnlyList<TView> Show(int count)
    {
        // Unity-null once the instance is destroyed: the clones went with it and are never touched again.
        if (_template == null)
        {
            _clones.Clear();
            _shown.Clear();
            return _shown;
        }
        if (count < 0)
            count = 0;
        while (_clones.Count < count)
        {
            Transform previous = _clones.Count == 0 ? _template : _clones[_clones.Count - 1].Root.transform;
            GameObject clone = Object.Instantiate(_template.gameObject, _template.parent, false);
            clone.transform.SetSiblingIndex(previous.GetSiblingIndex() + 1);
            clone.name = _template.name + _clones.Count;
            _prepare?.Invoke(clone);
            _clones.Add(_view(clone.transform));
        }

        _shown.Clear();
        for (int i = 0; i < _clones.Count; i++)
        {
            GameObject root = _clones[i].Root;
            bool visible = i < count;
            if (root.activeSelf != visible)
                root.SetActive(visible);
            if (visible)
                _shown.Add(_clones[i]);
        }
        return _shown;
    }
}

// Prefab FieldTabletScreen (root). Owns the part views, the template transforms and one list per template.
internal sealed class FieldTabletScreenView : PlayerMenuView
{
    internal readonly BootView Boot;
    internal readonly HeaderView Header;
    internal readonly MapView Map;
    internal readonly GameObject List;
    internal readonly GameObject Crew;
    internal readonly FacilityView Facility;
    internal readonly DroneView Drone;
    internal readonly TargetView Target;
    internal readonly LegendView Legend;
    internal readonly CrtView Crt;

    internal readonly Transform TabTemplate;
    internal readonly Transform ListRowTemplate;
    internal readonly Transform DroneRowTemplate;
    internal readonly Transform CrewRowTemplate;
    internal readonly Transform LegendEntryTemplate;
    internal readonly Transform HpSegmentTemplate;
    internal readonly Transform CargoSegmentTemplate;
    internal readonly Transform MapPlayerTemplate;
    internal readonly Transform MapTeammateTemplate;
    internal readonly Transform MapEntranceTemplate;
    internal readonly Transform MapFireExitTemplate;

    internal readonly FieldTabletUiList<TabPlateView> Tabs;
    internal readonly FieldTabletUiList<FieldTabletListRowView> ListRows;
    internal readonly FieldTabletUiList<FieldTabletListRowView> DroneRows;
    internal readonly FieldTabletUiList<CrewRowView> CrewRows;
    internal readonly FieldTabletUiList<LegendEntryView> LegendEntries;
    internal readonly FieldTabletUiList<SegmentView> HpSegments;
    internal readonly FieldTabletUiList<SegmentView> CargoSegments;
    internal readonly FieldTabletUiList<MarkerView> MapPlayers;
    internal readonly FieldTabletUiList<MarkerView> MapTeammates;
    internal readonly FieldTabletUiList<MarkerView> MapEntrances;
    internal readonly FieldTabletUiList<MarkerView> MapFireExits;

    // One view factory per template, made once; markers and segments name the template they were built from.
    private static readonly Func<Transform, TabPlateView> NewTab = t => new TabPlateView(t);
    private static readonly Func<Transform, FieldTabletListRowView> NewListRow =
        t => new FieldTabletListRowView(t, FieldTabletUiPaths.ListRow.TemplateList);
    private static readonly Func<Transform, FieldTabletListRowView> NewDroneRow =
        t => new FieldTabletListRowView(t, FieldTabletUiPaths.ListRow.TemplateDrone);
    private static readonly Func<Transform, CrewRowView> NewCrewRow = t => new CrewRowView(t);
    private static readonly Func<Transform, SegmentView> NewHpSegment = t => new SegmentView(t, FieldTabletUiPaths.Segment.TemplateHp);
    private static readonly Func<Transform, SegmentView> NewCargoSegment = t => new SegmentView(t, FieldTabletUiPaths.Segment.TemplateCargo);
    private static readonly Func<Transform, MarkerView> NewMapPlayer = t => new MarkerView(t, FieldTabletUiPaths.Marker.TemplateMapPlayer);
    private static readonly Func<Transform, MarkerView> NewMapTeammate = t => new MarkerView(t, FieldTabletUiPaths.Marker.TemplateMapTeammate);
    private static readonly Func<Transform, MarkerView> NewMapEntrance = t => new MarkerView(t, FieldTabletUiPaths.Marker.TemplateMapEntrance);
    private static readonly Func<Transform, MarkerView> NewMapFireExit = t => new MarkerView(t, FieldTabletUiPaths.Marker.TemplateMapFireExit);

    // prepare runs on every new clone of every list, the legend's key caps included (the binder applies the
    // runtime font there).
    internal FieldTabletScreenView(Transform root, Action<GameObject> prepare = null)
        : base(root, FieldTabletUiPaths.Screen.Address)
    {
        PlayerMenuResolver r = Resolver;
        Boot = new BootView(root);
        Header = new HeaderView(root);
        Map = new MapView(root);
        List = r.Go(FieldTabletUiPaths.Screen.List);
        Crew = r.Go(FieldTabletUiPaths.Screen.Crew);
        Facility = new FacilityView(root);
        Drone = new DroneView(root);
        Target = new TargetView(root);
        Legend = new LegendView(root);
        Crt = new CrtView(root);

        TabTemplate = r.Node(FieldTabletUiPaths.TabPlate.Template);
        ListRowTemplate = r.Node(FieldTabletUiPaths.ListRow.TemplateList);
        DroneRowTemplate = r.Node(FieldTabletUiPaths.ListRow.TemplateDrone);
        CrewRowTemplate = r.Node(FieldTabletUiPaths.CrewRow.Template);
        LegendEntryTemplate = r.Node(FieldTabletUiPaths.LegendEntry.Template);
        HpSegmentTemplate = r.Node(FieldTabletUiPaths.Segment.TemplateHp);
        CargoSegmentTemplate = r.Node(FieldTabletUiPaths.Segment.TemplateCargo);
        MapPlayerTemplate = r.Node(FieldTabletUiPaths.Marker.TemplateMapPlayer);
        MapTeammateTemplate = r.Node(FieldTabletUiPaths.Marker.TemplateMapTeammate);
        MapEntranceTemplate = r.Node(FieldTabletUiPaths.Marker.TemplateMapEntrance);
        MapFireExitTemplate = r.Node(FieldTabletUiPaths.Marker.TemplateMapFireExit);

        Tabs = new FieldTabletUiList<TabPlateView>(TabTemplate, NewTab, prepare);
        ListRows = new FieldTabletUiList<FieldTabletListRowView>(ListRowTemplate, NewListRow, prepare);
        DroneRows = new FieldTabletUiList<FieldTabletListRowView>(DroneRowTemplate, NewDroneRow, prepare);
        CrewRows = new FieldTabletUiList<CrewRowView>(CrewRowTemplate, NewCrewRow, prepare);
        LegendEntries = new FieldTabletUiList<LegendEntryView>(LegendEntryTemplate, t => new LegendEntryView(t, prepare), prepare);
        HpSegments = new FieldTabletUiList<SegmentView>(HpSegmentTemplate, NewHpSegment, prepare);
        CargoSegments = new FieldTabletUiList<SegmentView>(CargoSegmentTemplate, NewCargoSegment, prepare);
        MapPlayers = new FieldTabletUiList<MarkerView>(MapPlayerTemplate, NewMapPlayer, prepare);
        MapTeammates = new FieldTabletUiList<MarkerView>(MapTeammateTemplate, NewMapTeammate, prepare);
        MapEntrances = new FieldTabletUiList<MarkerView>(MapEntranceTemplate, NewMapEntrance, prepare);
        MapFireExits = new FieldTabletUiList<MarkerView>(MapFireExitTemplate, NewMapFireExit, prepare);
    }

    /// <summary>Appends this view's Missing and the Missing of every part view (and the two bars).</summary>
    internal void CollectMissing(List<string> errors)
    {
        errors.AddRange(Missing);
        errors.AddRange(Boot.Missing);
        errors.AddRange(Header.Missing);
        errors.AddRange(Map.Missing);
        errors.AddRange(Facility.Missing);
        errors.AddRange(Facility.Bar.Missing);
        errors.AddRange(Drone.Missing);
        errors.AddRange(Target.Missing);
        errors.AddRange(Target.Bar.Missing);
        errors.AddRange(Legend.Missing);
        errors.AddRange(Crt.Missing);
    }
}

// Screen/Boot.
internal sealed class BootView : PlayerMenuView
{
    internal readonly CanvasGroup Boot;
    internal readonly TextMeshProUGUI Title;
    internal readonly Image BarFill;

    internal BootView(Transform root) : base(root, FieldTabletUiPaths.Screen.Address)
    {
        PlayerMenuResolver r = Resolver;
        Boot = r.Get<CanvasGroup>(FieldTabletUiPaths.Screen.Boot);
        Title = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.BootTitle);
        BarFill = r.Get<Image>(FieldTabletUiPaths.Screen.BootBarFill);
    }
}

// Screen/Header.
internal sealed class HeaderView : PlayerMenuView
{
    internal readonly GameObject Header;
    internal readonly TextMeshProUGUI Info;
    internal readonly TextMeshProUGUI Counter;
    internal readonly TextMeshProUGUI Clock;

    internal HeaderView(Transform root) : base(root, FieldTabletUiPaths.Screen.Address)
    {
        PlayerMenuResolver r = Resolver;
        Header = r.Go(FieldTabletUiPaths.Screen.Header);
        Info = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.HeaderInfo);
        Counter = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.HeaderCounter);
        Clock = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.HeaderClock);
    }
}

// Screen/Map.
internal sealed class MapView : PlayerMenuView
{
    internal readonly GameObject Map;
    internal readonly RawImage Picture;
    internal readonly RectTransform Markers;

    internal MapView(Transform root) : base(root, FieldTabletUiPaths.Screen.Address)
    {
        PlayerMenuResolver r = Resolver;
        Map = r.Go(FieldTabletUiPaths.Screen.Map);
        Picture = r.Get<RawImage>(FieldTabletUiPaths.Screen.MapPicture);
        Markers = r.Get<RectTransform>(FieldTabletUiPaths.Screen.MapMarkers);
    }
}

// A progress bar of the screen (Frame + Fill): Facility/Linking/Bar and Target/Bar. The caller passes the
// full paths of the bar node and of its two children from FieldTabletUiPaths.Screen.
internal sealed class BarView : PlayerMenuView
{
    internal readonly GameObject Bar;
    internal readonly Image Fill;

    internal BarView(Transform root, string bar, string fill)
        : base(root, FieldTabletUiPaths.Screen.Address)
    {
        PlayerMenuResolver r = Resolver;
        Bar = r.Go(bar);
        Fill = r.Get<Image>(fill);
    }
}

// Screen/Facility.
internal sealed class FacilityView : PlayerMenuView
{
    internal readonly GameObject Facility;
    internal readonly TextMeshProUGUI Note;
    internal readonly GameObject Linking;
    internal readonly TextMeshProUGUI LinkingTitle;
    internal readonly BarView Bar;
    internal readonly TextMeshProUGUI TimeLeft;

    internal FacilityView(Transform root) : base(root, FieldTabletUiPaths.Screen.Address)
    {
        PlayerMenuResolver r = Resolver;
        Facility = r.Go(FieldTabletUiPaths.Screen.Facility);
        Note = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.FacilityNote);
        Linking = r.Go(FieldTabletUiPaths.Screen.FacilityLinking);
        LinkingTitle = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.FacilityLinkingTitle);
        Bar = new BarView(root, FieldTabletUiPaths.Screen.FacilityLinkingBar, FieldTabletUiPaths.Screen.FacilityLinkingBarFill);
        TimeLeft = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.FacilityLinkingTimeLeft);
    }
}

// Screen/Drone.
internal sealed class DroneView : PlayerMenuView
{
    internal readonly GameObject Drone;
    internal readonly RawImage FeedPicture;
    internal readonly Image FeedDroneMarker;
    internal readonly TextMeshProUGUI Cargo;

    internal DroneView(Transform root) : base(root, FieldTabletUiPaths.Screen.Address)
    {
        PlayerMenuResolver r = Resolver;
        Drone = r.Go(FieldTabletUiPaths.Screen.Drone);
        FeedPicture = r.Get<RawImage>(FieldTabletUiPaths.Screen.DroneFeedPicture);
        FeedDroneMarker = r.Get<Image>(FieldTabletUiPaths.Screen.DroneFeedDroneMarker);
        Cargo = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.DroneCargo);
    }
}

// Screen/Target.
internal sealed class TargetView : PlayerMenuView
{
    internal readonly GameObject Target;
    internal readonly TextMeshProUGUI Name;
    internal readonly TextMeshProUGUI State;
    internal readonly BarView Bar;
    internal readonly TextMeshProUGUI Note;

    internal TargetView(Transform root) : base(root, FieldTabletUiPaths.Screen.Address)
    {
        PlayerMenuResolver r = Resolver;
        Target = r.Go(FieldTabletUiPaths.Screen.Target);
        Name = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.TargetName);
        State = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.TargetState);
        Bar = new BarView(root, FieldTabletUiPaths.Screen.TargetBar, FieldTabletUiPaths.Screen.TargetBarFill);
        Note = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.Screen.TargetNote);
    }
}

// Screen/Legend.
internal sealed class LegendView : PlayerMenuView
{
    internal readonly RectTransform Legend;

    internal LegendView(Transform root) : base(root, FieldTabletUiPaths.Screen.Address)
    {
        Legend = Resolver.Get<RectTransform>(FieldTabletUiPaths.Screen.Legend);
    }
}

// Screen/Crt. The static lines are authored and never touched; only Rolling moves and flickers.
internal sealed class CrtView : PlayerMenuView
{
    internal readonly RectTransform Rolling;
    internal readonly Image RollingImage;

    internal CrtView(Transform root) : base(root, FieldTabletUiPaths.Screen.Address)
    {
        PlayerMenuResolver r = Resolver;
        Rolling = r.Get<RectTransform>(FieldTabletUiPaths.Screen.CrtRolling);
        RollingImage = r.Get<Image>(FieldTabletUiPaths.Screen.CrtRolling);
    }
}

// Template Header/Tabs/Tab_; constructed on a clone (or the template).
internal sealed class TabPlateView : PlayerMenuView
{
    internal readonly GameObject Fill;
    internal readonly Image Line;
    internal readonly TextMeshProUGUI Sizer;
    internal readonly TextMeshProUGUI Name;
    internal readonly GameObject Underline;

    internal TabPlateView(Transform root)
        : base(root, FieldTabletUiPaths.TabPlate.Host, FieldTabletUiPaths.TabPlate.Template)
    {
        PlayerMenuResolver r = Resolver;
        Fill = r.Go(FieldTabletUiPaths.TabPlate.Fill);
        Line = r.Get<Image>(FieldTabletUiPaths.TabPlate.Line);
        Sizer = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.TabPlate.Sizer);
        Name = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.TabPlate.Name);
        Underline = r.Go(FieldTabletUiPaths.TabPlate.Underline);
    }
}

// Templates List/Row_ and Drone/List/Row_ (same parts). Named FieldTabletListRowView because ListRowView
// is the player menu's view of its ListRow prefab.
internal sealed class FieldTabletListRowView : PlayerMenuView
{
    internal readonly GameObject Highlight;
    internal readonly GameObject Accent;
    internal readonly GameObject Marker;
    internal readonly TextMeshProUGUI Label;
    internal readonly GameObject Lock;
    internal readonly TextMeshProUGUI Detail;
    internal readonly GameObject Open;

    internal FieldTabletListRowView(Transform root, string template = FieldTabletUiPaths.ListRow.TemplateList)
        : base(root, FieldTabletUiPaths.ListRow.Host, template)
    {
        PlayerMenuResolver r = Resolver;
        Highlight = r.Go(FieldTabletUiPaths.ListRow.Highlight);
        Accent = r.Go(FieldTabletUiPaths.ListRow.Accent);
        Marker = r.Go(FieldTabletUiPaths.ListRow.Marker);
        Label = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.ListRow.Label);
        Lock = r.Go(FieldTabletUiPaths.ListRow.Lock);
        Detail = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.ListRow.Detail);
        Open = r.Go(FieldTabletUiPaths.ListRow.Open);
    }
}

// Template Crew/List/Row_.
internal sealed class CrewRowView : PlayerMenuView
{
    internal readonly GameObject Highlight;
    internal readonly GameObject Accent;
    internal readonly GameObject Marker;
    internal readonly TextMeshProUGUI Name;
    internal readonly TextMeshProUGUI You;
    internal readonly TextMeshProUGUI Place;
    internal readonly TextMeshProUGUI Hp;

    internal CrewRowView(Transform root)
        : base(root, FieldTabletUiPaths.CrewRow.Host, FieldTabletUiPaths.CrewRow.Template)
    {
        PlayerMenuResolver r = Resolver;
        Highlight = r.Go(FieldTabletUiPaths.CrewRow.Highlight);
        Accent = r.Go(FieldTabletUiPaths.CrewRow.Accent);
        Marker = r.Go(FieldTabletUiPaths.CrewRow.Marker);
        Name = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.CrewRow.Name);
        You = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.CrewRow.You);
        Place = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.CrewRow.Place);
        Hp = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.CrewRow.Hp);
    }
}

// Template Legend/Entry_. Owns the list of its key caps (cloned from its own Caps/Cap_ template).
internal sealed class LegendEntryView : PlayerMenuView
{
    private static readonly Func<Transform, KeyCapView> NewCap = t => new KeyCapView(t);

    internal readonly Transform CapTemplate;
    internal readonly FieldTabletUiList<KeyCapView> CapList;
    internal readonly TextMeshProUGUI Word;

    internal LegendEntryView(Transform root, Action<GameObject> prepare = null)
        : base(root, FieldTabletUiPaths.LegendEntry.Host, FieldTabletUiPaths.LegendEntry.Template)
    {
        PlayerMenuResolver r = Resolver;
        CapTemplate = r.Node(FieldTabletUiPaths.LegendEntry.CapTemplate);
        CapList = new FieldTabletUiList<KeyCapView>(CapTemplate, NewCap, prepare);
        Word = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.LegendEntry.Word);
    }
}

// Template Legend/Entry_/Caps/Cap_.
internal sealed class KeyCapView : PlayerMenuView
{
    internal readonly Image RootImage;
    internal readonly TextMeshProUGUI Label;
    internal readonly GameObject Up;
    internal readonly GameObject Down;
    internal readonly GameObject Left;
    internal readonly GameObject Right;

    internal KeyCapView(Transform root)
        : base(root, FieldTabletUiPaths.KeyCap.Host, FieldTabletUiPaths.KeyCap.Template)
    {
        PlayerMenuResolver r = Resolver;
        RootImage = r.Get<Image>(FieldTabletUiPaths.KeyCap.Root);
        Label = r.Get<TextMeshProUGUI>(FieldTabletUiPaths.KeyCap.Label);
        Up = r.Go(FieldTabletUiPaths.KeyCap.Up);
        Down = r.Go(FieldTabletUiPaths.KeyCap.Down);
        Left = r.Go(FieldTabletUiPaths.KeyCap.Left);
        Right = r.Go(FieldTabletUiPaths.KeyCap.Right);
    }
}

// Templates Drone/HpBar/Segment_ and Drone/CargoBar/Segment_; template is the path it was built from.
internal sealed class SegmentView : PlayerMenuView
{
    internal readonly Image RootImage;

    internal SegmentView(Transform root, string template)
        : base(root, FieldTabletUiPaths.Segment.Host, template)
    {
        RootImage = Resolver.Get<Image>(FieldTabletUiPaths.Segment.Root);
    }
}

// The five map marker templates under Map/Markers; template is the path it was built from. The binder
// writes only anchoredPosition and localEulerAngles.z (Rect) on a marker.
internal sealed class MarkerView : PlayerMenuView
{
    internal MarkerView(Transform root, string template)
        : base(root, FieldTabletUiPaths.Marker.Host, template)
    {
    }
}

internal static class FieldTabletUiViews
{
    // Builds the screen view on the prefab asset, then every template view on every template path, and
    // appends each Missing. A template path the screen view could not find is already reported by it.
    internal static void ValidateAll(Func<string, GameObject> prefab, List<string> errors)
    {
        if (!TryRoot(prefab, FieldTabletUiPaths.Screen.Address, errors, out Transform root))
            return;

        new FieldTabletScreenView(root).CollectMissing(errors);

        Transform node;
        if ((node = PlayerMenuResolver.Find(root, FieldTabletUiPaths.TabPlate.Template)) != null)
            errors.AddRange(new TabPlateView(node).Missing);
        if ((node = PlayerMenuResolver.Find(root, FieldTabletUiPaths.ListRow.TemplateList)) != null)
            errors.AddRange(new FieldTabletListRowView(node, FieldTabletUiPaths.ListRow.TemplateList).Missing);
        if ((node = PlayerMenuResolver.Find(root, FieldTabletUiPaths.ListRow.TemplateDrone)) != null)
            errors.AddRange(new FieldTabletListRowView(node, FieldTabletUiPaths.ListRow.TemplateDrone).Missing);
        if ((node = PlayerMenuResolver.Find(root, FieldTabletUiPaths.CrewRow.Template)) != null)
            errors.AddRange(new CrewRowView(node).Missing);
        if ((node = PlayerMenuResolver.Find(root, FieldTabletUiPaths.LegendEntry.Template)) != null)
            errors.AddRange(new LegendEntryView(node).Missing);
        if ((node = PlayerMenuResolver.Find(root, FieldTabletUiPaths.KeyCap.Template)) != null)
            errors.AddRange(new KeyCapView(node).Missing);
        Segment(root, FieldTabletUiPaths.Segment.TemplateHp, errors);
        Segment(root, FieldTabletUiPaths.Segment.TemplateCargo, errors);
        Marker(root, FieldTabletUiPaths.Marker.TemplateMapPlayer, errors);
        Marker(root, FieldTabletUiPaths.Marker.TemplateMapTeammate, errors);
        Marker(root, FieldTabletUiPaths.Marker.TemplateMapEntrance, errors);
        Marker(root, FieldTabletUiPaths.Marker.TemplateMapFireExit, errors);
    }

    private static void Segment(Transform root, string template, List<string> errors)
    {
        Transform node = PlayerMenuResolver.Find(root, template);
        if (node != null)
            errors.AddRange(new SegmentView(node, template).Missing);
    }

    private static void Marker(Transform root, string template, List<string> errors)
    {
        Transform node = PlayerMenuResolver.Find(root, template);
        if (node != null)
            errors.AddRange(new MarkerView(node, template).Missing);
    }

    private static bool TryRoot(Func<string, GameObject> prefab, string address, List<string> errors, out Transform root)
    {
        GameObject asset = prefab(address);
        if (asset == null)
        {
            errors.Add(address + ": prefab missing");
            root = null;
            return false;
        }

        root = asset.transform;
        return true;
    }
}
