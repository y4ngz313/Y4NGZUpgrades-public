namespace Y4NGZUpgrades.Gui;

// The single bind-path table of the authored Field Operations tablet bundle (#806, S6b). A prefab class
// starts with Address and lists Transform.Find paths under that prefab ("." is the root). A template class
// names its Host prefab, one or more Template* paths inside it (every const named Template* is a template
// root under the host) and Root; its other paths are relative to the template. Every such path exists under
// every listed template. scripts/field-tablet-ui-bindpaths.py parses this file with a regex: keep one plain
// `internal const string Name = "literal";` per line, no concatenation.
// A prefab node with no const here is authored and never read or written by the binder; it is shown or hidden with its parent.
internal static class FieldTabletUiPaths
{
    internal static class Screen
    {
        internal const string Address = "FieldTabletScreen";
        internal const string Root = ".";
        internal const string Boot = "Boot";
        internal const string BootTitle = "Boot/Title";
        internal const string BootBarFill = "Boot/BarFill";
        internal const string Header = "Header";
        internal const string HeaderInfo = "Header/Info";
        internal const string HeaderCounter = "Header/Counter";
        internal const string HeaderClock = "Header/Clock";
        internal const string Map = "Map";
        internal const string MapPicture = "Map/Picture";
        internal const string MapMarkers = "Map/Markers";
        internal const string List = "List";
        internal const string Crew = "Crew";
        internal const string Facility = "Facility";
        internal const string FacilityNote = "Facility/Note";
        internal const string FacilityLinking = "Facility/Linking";
        internal const string FacilityLinkingTitle = "Facility/Linking/Title";
        internal const string FacilityLinkingBar = "Facility/Linking/Bar";
        internal const string FacilityLinkingBarFill = "Facility/Linking/Bar/Fill";
        internal const string FacilityLinkingTimeLeft = "Facility/Linking/TimeLeft";
        internal const string Drone = "Drone";
        internal const string DroneFeedPicture = "Drone/Feed/Picture";
        internal const string DroneFeedDroneMarker = "Drone/Feed/DroneMarker";
        internal const string DroneCargo = "Drone/Cargo";
        internal const string Target = "Target";
        internal const string TargetName = "Target/Name";
        internal const string TargetState = "Target/State";
        internal const string TargetBar = "Target/Bar";
        internal const string TargetBarFill = "Target/Bar/Fill";
        internal const string TargetNote = "Target/Note";
        internal const string Legend = "Legend";
        internal const string CrtRolling = "Crt/Rolling";
    }

    internal static class TabPlate
    {
        internal const string Host = "FieldTabletScreen";
        internal const string Template = "Header/Tabs/Tab_";
        internal const string Root = ".";
        internal const string Fill = "Fill";
        internal const string Line = "Line";
        internal const string Sizer = "Sizer";
        internal const string Name = "Name";
        internal const string Underline = "Underline";
    }

    internal static class ListRow
    {
        internal const string Host = "FieldTabletScreen";
        internal const string TemplateList = "List/Row_";
        internal const string TemplateDrone = "Drone/List/Row_";
        internal const string Root = ".";
        internal const string Highlight = "Highlight";
        internal const string Accent = "Accent";
        internal const string Marker = "Marker";
        internal const string Label = "Content/Label";
        internal const string Lock = "Content/Right/Lock";
        internal const string Detail = "Content/Right/Detail";
        internal const string Open = "Content/Right/Open";
    }

    internal static class CrewRow
    {
        internal const string Host = "FieldTabletScreen";
        internal const string Template = "Crew/List/Row_";
        internal const string Root = ".";
        internal const string Highlight = "Highlight";
        internal const string Accent = "Accent";
        internal const string Marker = "Marker";
        internal const string Name = "Who/Name";
        internal const string You = "Who/You";
        internal const string Place = "Place";
        internal const string Hp = "Hp";
    }

    internal static class LegendEntry
    {
        internal const string Host = "FieldTabletScreen";
        internal const string Template = "Legend/Entry_";
        internal const string Root = ".";
        internal const string CapTemplate = "Caps/Cap_";
        internal const string Word = "Word";
    }

    internal static class KeyCap
    {
        internal const string Host = "FieldTabletScreen";
        internal const string Template = "Legend/Entry_/Caps/Cap_";
        internal const string Root = ".";
        internal const string Label = "Label";
        internal const string Up = "Up";
        internal const string Down = "Down";
        internal const string Left = "Left";
        internal const string Right = "Right";
    }

    internal static class Segment
    {
        internal const string Host = "FieldTabletScreen";
        internal const string TemplateHp = "Drone/HpBar/Segment_";
        internal const string TemplateCargo = "Drone/CargoBar/Segment_";
        internal const string Root = ".";
    }

    internal static class Marker
    {
        internal const string Host = "FieldTabletScreen";
        internal const string TemplateMapPlayer = "Map/Markers/Player_";
        internal const string TemplateMapTeammate = "Map/Markers/Teammate_";
        internal const string TemplateMapEntrance = "Map/Markers/Entrance_";
        internal const string TemplateMapFireExit = "Map/Markers/FireExit_";
        internal const string Root = ".";
    }

    internal static class Assets
    {
        internal const string Font = "fonts/field-tablet-placeholder-sdf";
        internal const string Solid = "sprites/solid";
        internal const string ScreenFrame = "sprites/screen-frame";
        internal const string PlateFill = "sprites/plate-fill";
        internal const string PlateLine = "sprites/plate-line";
        internal const string Accent = "sprites/accent";
        internal const string MapFrame = "sprites/map-frame";
        internal const string BarFrame = "sprites/bar-frame";
        internal const string KeyCap = "sprites/key-cap";
        internal const string Triangle = "sprites/triangle";
        internal const string Lock = "sprites/lock";
        internal const string Disc = "sprites/disc";
        internal const string Diamond = "sprites/diamond";
        internal const string PlayerArrow = "sprites/player-arrow";
    }
}
