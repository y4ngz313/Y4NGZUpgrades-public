using System.Collections.Generic;
using System.Text;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// #1614, #671: the budget an XP source label must meet to fit one Notes line of the
    /// end-of-round performance report. The vanilla Notes rect is 168.70 report units wide and the
    /// slot draws at a fixed 10 units, where the report font advances 5.25 units a character, so a
    /// line holds 32 characters. A line renders as <c>label: N XP</c>; a label gets 19 characters,
    /// so the longest realistic line (19 + <c>: 99999 XP</c> = 29 characters, 152.30 units) stays
    /// on one row. Every character must also be one the report font draws. Unity-free so
    /// <c>verification/ProgressionChecks</c> can pin the budget without loading the game.
    /// </summary>
    public static class XpSourceLabel
    {
        public const int MaxChars = 19;

        // The printable ASCII characters a label must not use. Measured offline, the vanilla Notes
        // TMP font (IBM 3270 SDF atlas, Lethal Company_Data/sharedassets3.assets, path id 34515,
        // 90 characters) has no glyph for the double quote, '&', '+', '@', '^', '{' or '~'; it does
        // have the apostrophe, ':' and the digits. It also has the dollar sign, which is refused
        // anyway (#671): Company's report font draws it as the missing-glyph box (screenshot
        // 2026-10-25), and both report writers print these labels. U+00B7 and other non-ASCII
        // characters fail the range check below.
        private const string MissingGlyphs = "\"$&+@^{~";

        /// <summary>
        /// True when <paramref name="label"/> is non-empty, at most <see cref="MaxChars"/>
        /// characters, and drawn entirely from printable ASCII outside <see cref="MissingGlyphs"/>.
        /// </summary>
        public static bool Fits(string label)
        {
            if (string.IsNullOrEmpty(label) || label.Length > MaxChars)
                return false;
            for (int i = 0; i < label.Length; i++)
            {
                char c = label[i];
                if (c < 0x20 || c > 0x7E || MissingGlyphs.IndexOf(c) >= 0)
                    return false;
            }
            return true;
        }

        /// <summary>The first of two candidates that <see cref="Fits"/>, else the last non-null one unchanged.</summary>
        public static string Pick(string first, string fallback)
        {
            if (Fits(first))
                return first;
            return Fits(fallback) ? fallback : (fallback ?? first ?? string.Empty);
        }

        /// <summary><see cref="Pick(string, string)"/> for three candidates.</summary>
        public static string Pick(string first, string second, string fallback)
        {
            if (Fits(first))
                return first;
            if (Fits(second))
                return second;
            return Fits(fallback) ? fallback : (fallback ?? second ?? first ?? string.Empty);
        }

        /// <summary>
        /// #671: a label from outside this build (a crewmate's share; an older peer may still send
        /// <c>Found $412 of scrap</c>) made to fit one Notes line: a control character (below U+0020,
        /// such as tab, CR or LF) becomes a space; any other character outside printable ASCII and
        /// every <see cref="MissingGlyphs"/> character is dropped; each run of whitespace collapses
        /// to one space, the label is trimmed, then cut to <see cref="MaxChars"/> and trimmed at the end. Null gives an empty
        /// string; a label that is already clean is returned as is.
        /// </summary>
        public static string Sanitize(string label)
        {
            if (string.IsNullOrEmpty(label))
                return string.Empty;
            if (IsClean(label))
                return label;

            var text = new StringBuilder(label.Length);
            bool pendingSpace = false;
            for (int i = 0; i < label.Length; i++)
            {
                char c = label[i];
                if (c < 0x20)
                    c = ' ';
                if (c > 0x7E || MissingGlyphs.IndexOf(c) >= 0)
                    continue;
                if (c == ' ')
                {
                    pendingSpace = text.Length > 0;
                    continue;
                }
                if (pendingSpace)
                {
                    text.Append(' ');
                    pendingSpace = false;
                }
                text.Append(c);
            }

            string result = text.ToString();
            return result.Length > MaxChars ? result.Substring(0, MaxChars).TrimEnd() : result;
        }

        // True when Sanitize would return the label unchanged: it fits and has no edge space and
        // no doubled space.
        private static bool IsClean(string label)
        {
            if (!Fits(label) || label[0] == ' ' || label[label.Length - 1] == ' ')
                return false;
            for (int i = 1; i < label.Length; i++)
            {
                if (label[i] == ' ' && label[i - 1] == ' ')
                    return false;
            }
            return true;
        }

        /// <summary>
        /// The first non-null, non-empty label that does not <see cref="Fits"/>, or null when every
        /// such label fits (or the list is null).
        /// </summary>
        public static string FirstOverBudget(IReadOnlyList<string> labels)
        {
            if (labels == null)
                return null;
            for (int i = 0; i < labels.Count; i++)
            {
                string label = labels[i];
                if (!string.IsNullOrEmpty(label) && !Fits(label))
                    return label;
            }
            return null;
        }
    }
}
