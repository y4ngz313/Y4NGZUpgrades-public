namespace Y4NGZUpgrades.Patches
{
    /// <summary>The kinds of Command Net radar marker.</summary>
    internal enum CommandNetMinimapMarkerKind
    {
        Self,
        Teammate,
        Ship,
        EntranceMain,
        EntranceFire,
        Camera,
        Objective,
        Enemy,
    }

    /// <summary>
    /// Every radar marker GameObject carries the name of its kind so a HUD theme can tell the kinds apart.
    /// The names are a contract with Y4NGZUI; Unity-free so checks can pin them.
    /// </summary>
    internal static class CommandNetMinimapMarkers
    {
        internal static string NameOf(CommandNetMinimapMarkerKind kind)
        {
            switch (kind)
            {
                case CommandNetMinimapMarkerKind.Self: return "Y4NGZ_MinimapMarker_Self";
                case CommandNetMinimapMarkerKind.Teammate: return "Y4NGZ_MinimapMarker_Teammate";
                case CommandNetMinimapMarkerKind.Ship: return "Y4NGZ_MinimapMarker_Ship";
                case CommandNetMinimapMarkerKind.EntranceMain: return "Y4NGZ_MinimapMarker_EntranceMain";
                case CommandNetMinimapMarkerKind.EntranceFire: return "Y4NGZ_MinimapMarker_EntranceFire";
                case CommandNetMinimapMarkerKind.Camera: return "Y4NGZ_MinimapMarker_Camera";
                case CommandNetMinimapMarkerKind.Objective: return "Y4NGZ_MinimapMarker_Objective";
                case CommandNetMinimapMarkerKind.Enemy: return "Y4NGZ_MinimapMarker_Enemy";
                default: return string.Empty;
            }
        }
    }
}
