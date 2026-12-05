namespace Y4NGZUpgrades.UITheme
{
    /// <summary>
    /// The names and the text of the XP token strip, which other plugins read. Y4NGZUI (Company repo)
    /// finds the strip root by <see cref="StripName"/> and its counter child by <see cref="CounterName"/>
    /// in <c>VisorRoundEndTokenStrip</c>; <c>VisorFrameRoundEndPage.Tokens</c> with
    /// <c>VisorRoundEndPageText.Tokens</c> reads the count from the counter text and shows the line only
    /// while the strip is <c>activeInHierarchy</c>; Hairline's <c>HairlineUpgradesHudLook.TokenStripRoot</c>
    /// and <c>TokenStripCounter</c> classify the same two objects; Contracted's
    /// <c>ContractPerformanceReportUi.IsUpgradeTokenStripVisible</c> matches the strip root by name.
    /// Renaming either object, or moving the count out of the first digit run, drops Y4NGZUI's token
    /// line. Check U1-TK1 pins both.
    /// </summary>
    internal static class TokenStripText
    {
        internal const string StripName = "Y4NGZ_TokensGrantedExtension";
        internal const string CounterName = "Y4NGZ_TokensGrantedCounter";

        /// <summary>
        /// The counter text for <paramref name="marks"/> tokens. Y4NGZUI reads the count as the first
        /// run of decimal digits outside the <c>&lt;...&gt;</c> tags (<c>VisorRoundEndPageText.Tokens</c>),
        /// so the number must stay the first digits in the text; check U1-TK1 pins this.
        /// </summary>
        internal static string Counter(int marks)
        {
            return marks == 1
                ? "<color=#ffff00>1 TOKEN GRANTED</color>"
                : $"<color=#ffff00>{marks} TOKENS GRANTED</color>";
        }
    }
}
