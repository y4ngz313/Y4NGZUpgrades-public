namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// The DRONE tab's command rows as plan data. Pure and Unity-free: the runtime maps the roles
    /// to colours and shows the lock glyph when Locked is set.
    /// </summary>
    internal static class FieldTabletDronePlan
    {
        /// <summary>
        /// One command row. An available row has a green label and no detail; a refused row has a
        /// dim label and its reason in red, or in dim when the row is locked (the rank gate).
        /// </summary>
        internal static FieldTabletRowSpec Row(string label, bool available, bool locked, string reason)
            => new FieldTabletRowSpec
            {
                Label = label ?? string.Empty,
                LabelRole = available ? FieldTabletColorRole.Green : FieldTabletColorRole.Dim,
                Detail = available ? string.Empty : reason ?? string.Empty,
                DetailRole = locked ? FieldTabletColorRole.Dim : FieldTabletColorRole.Red,
                Enabled = available,
                OpensPage = false,
                Action = FieldTabletRowAction.None,
                Payload = 0,
                Locked = locked
            };
    }
}
