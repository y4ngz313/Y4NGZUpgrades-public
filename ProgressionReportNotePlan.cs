using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Selects, words and composes the XP lines Upgrades writes into a player's Notes slot of the
    /// performance report (#220, #671). A composed slot reads <c>Notes:</c> and at most
    /// <see cref="MaxNoteLines"/> lines under it: at most one cause-of-death line another mod wrote
    /// (Coroner's, or the one an earlier pass kept) first, then the highest XP lines as
    /// <c>label: N XP</c>, and, under fewer than <see cref="MaxNoteLines"/> of those, one joke line
    /// last (Coroner's note on a living player's slot); everything else the slot held is replaced.
    /// Plain text only: no bullet, no plus sign, no dollar sign, no colour or other rich text, no
    /// trailing period on an XP line, and never a shift total or remainder line. Unity-free so
    /// <c>verification/ProgressionChecks</c> can pin ranking, wording, Coroner coexistence and
    /// idempotence without loading the game.
    /// </summary>
    public static class ProgressionReportNotePlan
    {
        public const string NotesHeader = "Notes:";

        /// <summary>Lines under <see cref="NotesHeader"/>, the cause-of-death and joke lines included.</summary>
        public const int MaxNoteLines = 3;

        // Coroner 2.4.2's cause-of-death heading in every language it ships, trimmed
        // (BepInEx/config/EliteMasterEric-Coroner/Strings_<lang>.xml, UICauseOfDeath). Coroner writes
        // the heading as its own row and the cause on a bullet row under it; the slot shows the
        // cause alone, as one line.
        private static readonly string[] CauseOfDeathHeadings =
        {
            "Cause of Death:",     // en-us, test
            "Todesursache:",       // de
            "Causa de la muerte:", // es
            "Cause de la mort:",   // fr
            "Halál oka:",          // hu
            "Causa della Morte:",  // it
            "사망 원인:",          // ko
            "Doodsoorzaak:",       // nl
            "Causa da Morte:",     // pt-br
            "Причина смерти:",     // ru
            "死因:"                // zh-cn
        };

        // Vanilla's award notes (StartOfRound), never a joke.
        private static readonly string[] VanillaAwards =
        {
            "The laziest employee.",
            "The most paranoid employee.",
            "Sustained the most injuries.",
            "Most profitable"
        };

        private static readonly Regex RichTextTag = new Regex("<[^>]*>", RegexOptions.CultureInvariant);

        // A row that ends in an XP amount, ours ("label: N XP") or another writer's ("(N XP)").
        private static readonly Regex XpShapedRow = new Regex(@"\d+ XP\)?$", RegexOptions.CultureInvariant);

        /// <summary>
        /// One XP line, <c>label: N XP</c> with invariant digits. A CR, LF or tab in the label
        /// becomes a space and the label is trimmed; a blank label gives an empty string.
        /// </summary>
        public static string FormatXpLine(string label, int amount)
        {
            if (string.IsNullOrWhiteSpace(label))
                return string.Empty;

            string text = label.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            return text + ": " + amount.ToString(CultureInfo.InvariantCulture) + " XP";
        }

        /// <summary>
        /// Every XP line of the local player's round, ranked: amount descending, then earned order
        /// (<see cref="ProgressionReportSource.Order"/>), then key. Skips a null source, an unpaid
        /// one, a crew award (#1201: a <see cref="ProgressionReportLineKeys.CrewWidePrefix"/> key is
        /// never a line), a second source under a key already listed, and a source with no label.
        /// <see cref="ComposeNotes"/> decides how many of them the slot shows.
        /// </summary>
        public static IReadOnlyList<string> BuildXpNotes(IReadOnlyList<ProgressionReportSource> sources)
        {
            var result = new List<string>();
            if (sources == null)
                return result;

            var ranked = new List<ProgressionReportSource>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < sources.Count; i++)
            {
                ProgressionReportSource source = sources[i];
                if (source == null || source.Amount <= 0 || ProgressionReportLineKeys.IsCrewWideKey(source.Key)
                    || !seen.Add(source.Key))
                    continue;
                ranked.Add(source);
            }

            ranked.Sort((left, right) =>
            {
                int amount = right.Amount.CompareTo(left.Amount);
                if (amount != 0)
                    return amount;
                int order = left.Order.CompareTo(right.Order);
                return order != 0
                    ? order
                    : string.Compare(left.Key, right.Key, StringComparison.Ordinal);
            });

            for (int i = 0; i < ranked.Count; i++)
            {
                string line = FormatXpLine(BuildSentence(ranked[i]), ranked[i].Amount);
                if (line.Length > 0)
                    result.Add(line);
            }

            return result;
        }

        /// <summary>
        /// #458: a crewmate's XP lines from the share it sent, whose sources arrive in the sender's
        /// earned order. The same filters as the local overload (a null key stands for a null
        /// source); ranked by amount descending, then share index. Each label is read through
        /// <see cref="XpSourceLabel.Sanitize"/> first (an older peer may still send a dollar sign or
        /// a label past the line budget) and an entry whose label ends blank is skipped. Entries
        /// past the shortest of the three lists are ignored.
        /// </summary>
        public static IReadOnlyList<string> BuildXpNotes(
            IReadOnlyList<string> keys,
            IReadOnlyList<string> labels,
            IReadOnlyList<int> amounts)
        {
            var result = new List<string>();
            if (keys == null || labels == null || amounts == null)
                return result;

            int count = Math.Min(keys.Count, Math.Min(labels.Count, amounts.Count));
            var ranked = new List<int>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                string key = keys[i];
                if (key == null || amounts[i] <= 0 || ProgressionReportLineKeys.IsCrewWideKey(key)
                    || !seen.Add(key))
                    continue;
                ranked.Add(i);
            }

            ranked.Sort((left, right) =>
            {
                int amount = amounts[right].CompareTo(amounts[left]);
                return amount != 0 ? amount : left.CompareTo(right);
            });

            for (int i = 0; i < ranked.Count; i++)
            {
                string line = FormatXpLine(XpSourceLabel.Sanitize(labels[ranked[i]]), amounts[ranked[i]]);
                if (line.Length > 0)
                    result.Add(line);
            }

            return result;
        }

        /// <summary>
        /// The slot text with Upgrades' XP lines composed in (#671). With no XP line the existing
        /// text is returned unchanged. Otherwise the result is <c>Notes:</c>, at most one
        /// cause-of-death line, then as many of <paramref name="xpNotes"/> (already ranked) as fit
        /// under <see cref="MaxNoteLines"/>, then, when that leaves a line free, the joke line;
        /// joined by newlines with no trailing one. Every other row of the existing text (headers,
        /// vanilla's award notes, an earlier pass's XP lines, unknown mods' lines, a second cause) is
        /// replaced.
        /// The cause comes from a Coroner cause-of-death heading row in any language Coroner ships:
        /// the next row that is not blank once its rich text is stripped, read as one plain line;
        /// the first heading with such a row wins.
        /// The joke is the one row left when the text holds no cause heading at all (as a row, or
        /// after a bullet) and blank rows, rows ending in a colon (headers, headings) and rows ending
        /// in an XP amount are set aside, when that row is a bullet row and not one of vanilla's
        /// award notes. It is written as one plain line, with no bullet and no rich text, after the
        /// XP lines, and dropped when the cause and XP lines fill the slot. That is Coroner's note on
        /// a living player's slot in any language, another mod's single line, and also a dead
        /// player's cause under a heading Coroner does not ship or with no heading at all, which
        /// cannot be told apart from a joke.
        /// Text with no heading that already holds one of <paramref name="xpNotes"/> is an earlier
        /// pass of this method: the first non-blank row under its <c>Notes:</c> header, when it is
        /// not an XP line, is that pass's cause, and the first non-blank row after its last XP line,
        /// when it is not a header or a row ending in an XP amount, is that pass's joke. Composing
        /// the result again therefore returns it unchanged.
        /// </summary>
        public static string ComposeNotes(string existingText, IReadOnlyList<string> xpNotes)
        {
            string existing = existingText ?? string.Empty;
            List<string> mine = TrimmedLines(xpNotes);
            if (mine.Count == 0)
                return existing;

            var own = new HashSet<string>(mine, StringComparer.Ordinal);
            string[] rows = SplitRows(existing);
            string cause = ReadCoronerCause(rows, own, out bool hasHeading);
            string joke = string.Empty;
            if (!hasHeading)
            {
                // Vanilla text never holds one of this slot's XP lines: text that does is an
                // earlier pass of this method.
                if (Array.Exists(rows, row => own.Contains(row.Trim())))
                {
                    cause = ReadEarlierCause(rows, own);
                    joke = ReadEarlierJoke(rows, own);
                }
                else
                {
                    joke = ReadJoke(rows);
                }
            }

            int room = MaxNoteLines - (cause.Length > 0 ? 1 : 0);
            int shown = Math.Min(mine.Count, room);
            var output = new StringBuilder(NotesHeader);
            if (cause.Length > 0)
                output.Append('\n').Append(cause);
            for (int i = 0; i < shown; i++)
                output.Append('\n').Append(mine[i]);
            if (joke.Length > 0 && shown < room)
                output.Append('\n').Append(joke);
            return output.ToString();
        }

        /// <summary>How many rows of <paramref name="composedText"/> are one of <paramref name="xpNotes"/>.</summary>
        public static int CountXpLines(string composedText, IReadOnlyList<string> xpNotes)
        {
            if (string.IsNullOrEmpty(composedText))
                return 0;

            var own = new HashSet<string>(TrimmedLines(xpNotes), StringComparer.Ordinal);
            if (own.Count == 0)
                return 0;

            int count = 0;
            string[] rows = SplitRows(composedText);
            for (int i = 0; i < rows.Length; i++)
            {
                if (own.Contains(rows[i].Trim()))
                    count++;
            }
            return count;
        }

        /// <summary>
        /// The cause under the first cause-of-death heading row that has one: the next row not
        /// blank after tag stripping, when it reads as a usable cause. A header, heading or XP row
        /// there leaves that heading without a cause. Empty when no heading yields one;
        /// <paramref name="hasHeading"/> says whether the text holds a heading row at all.
        /// </summary>
        private static string ReadCoronerCause(string[] rows, HashSet<string> own, out bool hasHeading)
        {
            hasHeading = false;
            for (int i = 0; i < rows.Length; i++)
            {
                if (!IsCauseHeading(rows[i].Trim()))
                    continue;

                hasHeading = true;
                for (int next = i + 1; next < rows.Length; next++)
                {
                    string cause = ReadCause(rows[next]);
                    if (cause.Length == 0)
                        continue;
                    if (IsUsableCause(cause, own))
                        return cause;
                    break;
                }
            }
            return string.Empty;
        }

        /// <summary>
        /// The cause an earlier pass of <see cref="ComposeNotes"/> kept: the first row under the
        /// first <c>Notes:</c> header that is not blank after tag stripping, unless it is an XP line.
        /// Empty otherwise.
        /// </summary>
        private static string ReadEarlierCause(string[] rows, HashSet<string> own)
        {
            int header = Array.FindIndex(rows,
                row => string.Equals(row.Trim(), NotesHeader, StringComparison.OrdinalIgnoreCase));
            if (header < 0)
                return string.Empty;

            for (int next = header + 1; next < rows.Length; next++)
            {
                // A doubled header collapses.
                if (string.Equals(rows[next].Trim(), NotesHeader, StringComparison.OrdinalIgnoreCase))
                    continue;
                string cause = ReadCause(rows[next]);
                if (cause.Length == 0)
                    continue;
                return IsUsableCause(cause, own) ? cause : string.Empty;
            }
            return string.Empty;
        }

        /// <summary>
        /// The joke an earlier pass of <see cref="ComposeNotes"/> kept: the first row after the last
        /// of this slot's XP lines that is not blank after tag stripping, unless it ends in a colon
        /// or an XP amount. Empty otherwise.
        /// </summary>
        private static string ReadEarlierJoke(string[] rows, HashSet<string> own)
        {
            int last = Array.FindLastIndex(rows, row => own.Contains(row.Trim()));
            for (int next = last + 1; last >= 0 && next < rows.Length; next++)
            {
                string joke = ReadCause(rows[next]);
                if (joke.Length == 0)
                    continue;
                return IsHeaderRow(joke) || XpShapedRow.IsMatch(joke) ? string.Empty : joke;
            }
            return string.Empty;
        }

        /// <summary>
        /// The joke in text no pass of <see cref="ComposeNotes"/> wrote: with no cause heading in any
        /// row (at its start or after a bullet), and blank rows, rows ending in a colon and rows ending
        /// in an XP amount set aside (tags stripped), exactly one row is left, a bullet row that is
        /// not one of vanilla's award notes. That row as one plain line; empty otherwise.
        /// </summary>
        private static string ReadJoke(string[] rows)
        {
            string joke = null;
            for (int i = 0; i < rows.Length; i++)
            {
                string line = ReadCause(rows[i]);
                if (OpensWithCauseHeading(line))
                    return string.Empty;

                string text = RichTextTag.Replace(rows[i], string.Empty).Trim();
                if (text.Length == 0 || IsHeaderRow(text) || XpShapedRow.IsMatch(text))
                    continue;
                if (joke != null || text[0] != '*')
                    return string.Empty;
                joke = line;
            }

            return joke == null || Array.Exists(VanillaAwards,
                award => string.Equals(joke, award, StringComparison.OrdinalIgnoreCase))
                ? string.Empty
                : joke;
        }

        /// <summary>
        /// A cause row as one plain line: rich-text tags stripped, the leading bullet and spaces
        /// dropped, trimmed. Reading its own result again returns it unchanged.
        /// </summary>
        private static string ReadCause(string row)
        {
            string text = RichTextTag.Replace(row, string.Empty);
            int start = 0;
            while (start < text.Length && (text[start] == '*' || char.IsWhiteSpace(text[start])))
                start++;
            return text.Substring(start).TrimEnd();
        }

        // A cause that reads as a header, a heading or one of this slot's XP lines would not
        // survive a second pass as a cause, so it is never one.
        private static bool IsUsableCause(string cause, HashSet<string> own)
        {
            return !string.Equals(cause, NotesHeader, StringComparison.OrdinalIgnoreCase)
                   && !IsCauseHeading(cause)
                   && !own.Contains(cause);
        }

        private static bool IsCauseHeading(string text)
        {
            return Array.Exists(CauseOfDeathHeadings,
                heading => string.Equals(text, heading, StringComparison.OrdinalIgnoreCase));
        }

        private static bool OpensWithCauseHeading(string text)
        {
            return Array.Exists(CauseOfDeathHeadings,
                heading => text.StartsWith(heading, StringComparison.OrdinalIgnoreCase));
        }

        // A header or a heading: a trimmed row ending in an ASCII or fullwidth colon.
        private static bool IsHeaderRow(string text)
        {
            char last = text[text.Length - 1];
            return last == ':' || last == '\uFF1A';
        }

        private static List<string> TrimmedLines(IReadOnlyList<string> lines)
        {
            var result = new List<string>();
            if (lines == null)
                return result;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i]?.Trim();
                if (!string.IsNullOrEmpty(line))
                    result.Add(line);
            }
            return result;
        }

        private static string[] SplitRows(string text)
        {
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        }

        public static string DescribeSource(ProgressionReportSource source)
        {
            return BuildSentence(source);
        }

        /// <summary>
        /// #1614: <see cref="DescribeSource"/> for every source, in order - the labels handed to
        /// Company's report and what the label budget check reads. A null source gives an empty
        /// label so indices stay aligned with the keys and amounts.
        /// </summary>
        public static string[] DescribeSources(IReadOnlyList<ProgressionReportSource> sources)
        {
            if (sources == null)
                return Array.Empty<string>();

            var labels = new string[sources.Count];
            for (int i = 0; i < sources.Count; i++)
                labels[i] = sources[i] == null ? string.Empty : DescribeSource(sources[i]);
            return labels;
        }

        /// <summary>
        /// #1614: the one wording of a source, from the approved table. Each kind lists its
        /// wordings longest first and <see cref="XpSourceLabel.Pick(string, string, string)"/> takes
        /// the first that fits the Notes line; the last wording of every kind is a fixed phrase that
        /// always fits. Never a player's name.
        /// </summary>
        private static string BuildSentence(ProgressionReportSource source)
        {
            switch (source.Kind)
            {
                case ProgressionReportSourceKind.ScrapDiscovered:
                    if (source.Value > 0)
                    {
                        // #671: the haul is a bare number; the report font has no usable dollar sign.
                        string haul = source.Value.ToString(CultureInfo.InvariantCulture);
                        return XpSourceLabel.Pick("Found " + haul + " of scrap", "Found " + haul + " scrap", "Found scrap");
                    }
                    return XpSourceLabel.Pick("Found " + FormatCount(source.Count) + " scrap", "Found scrap");
                case ProgressionReportSourceKind.ScrapDelivered:
                    if (source.Value > 0)
                    {
                        string haul = source.Value.ToString(CultureInfo.InvariantCulture);
                        return XpSourceLabel.Pick("Delivered " + haul + " scrap", "Delivered " + haul, "Delivered scrap");
                    }
                    return XpSourceLabel.Pick("Delivered " + FormatCount(source.Count) + " scrap", "Delivered scrap");
                case ProgressionReportSourceKind.MonsterKill:
                    // One line for the round's kills: the enemy name when every kill was the same
                    // type, the generic noun once the round mixed types (#456).
                    return XpSourceLabel.Pick(
                        "Killed " + FormatCountedSubject(source.Subject, source.Count),
                        "Killed " + FormatCountedSubject(null, source.Count),
                        "Killed monsters");
                case ProgressionReportSourceKind.Survival:
                    return string.Equals(source.Subject, "extracted", StringComparison.OrdinalIgnoreCase)
                        ? "Survived the shift"
                        : XpSourceLabel.Pick("Lasted " + FormatMinutes(source.Count), "Lasted a while");
                case ProgressionReportSourceKind.BodyRetrieval:
                    return source.Count <= 1
                        ? "Recovered a body"
                        : XpSourceLabel.Pick("Recovered " + FormatCount(source.Count) + " bodies", "Recovered bodies");
                case ProgressionReportSourceKind.MainframeHack:
                    return source.Count <= 1
                        ? "Hacked a mainframe"
                        : XpSourceLabel.Pick("Hacked " + FormatCount(source.Count) + " mainframes", "Hacked mainframes");
                case ProgressionReportSourceKind.Clutch:
                    return "Last one out alive";
                case ProgressionReportSourceKind.Contract:
                    return XpSourceLabel.Pick(TrimSentence(source.Subject, "Contract bonus"), "Contract bonus");
                // #459: one line per kind per round, counted once the round paid more than one.
                case ProgressionReportSourceKind.ShipBatteryReplaced:
                    return source.Count <= 1
                        ? "Replaced a battery"
                        : XpSourceLabel.Pick("Swapped " + FormatCount(source.Count) + " batteries", "Swapped batteries");
                case ProgressionReportSourceKind.ShipApparatusDocked:
                    return source.Count <= 1
                        ? "Docked an apparatus"
                        : XpSourceLabel.Pick("Docked " + FormatCount(source.Count) + " apparatus", "Docked apparatus");
                default:
                    return string.Empty;
            }
        }

        private static string FormatCount(int count)
        {
            return Math.Max(1, count).ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatCountedSubject(string subject, int count)
        {
            string noun = EscapeRichText(string.IsNullOrWhiteSpace(subject) ? "monster" : subject.Trim());
            noun = LowerFirst(noun);
            if (Math.Max(1, count) != 1)
                noun = Pluralize(noun);
            return FormatCount(count) + " " + noun;
        }

        private static string FormatMinutes(int minutes)
        {
            int resolved = Math.Max(1, minutes);
            return resolved.ToString(CultureInfo.InvariantCulture)
                   + (resolved == 1 ? " minute" : " minutes");
        }

        /// <summary>
        /// #456: Upgrades' report lines never carry a trailing period, so a label that arrives
        /// with sentence punctuation (a contract outcome worded elsewhere) loses it here.
        /// </summary>
        private static string TrimSentence(string value, string fallback)
        {
            string text = EscapeRichText(string.IsNullOrWhiteSpace(value) ? fallback : value.Trim());
            return text.TrimEnd('.', '!', '?', ' ');
        }

        private static string EscapeRichText(string value)
        {
            return (value ?? string.Empty)
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;");
        }

        private static string LowerFirst(string value)
        {
            if (string.IsNullOrEmpty(value) || !char.IsUpper(value[0]))
                return value;
            if (value.Length == 1)
                return char.ToLowerInvariant(value[0]).ToString();
            return char.ToLowerInvariant(value[0]) + value.Substring(1);
        }

        private static string Pluralize(string noun)
        {
            if (string.IsNullOrEmpty(noun))
                return noun;

            if (string.Equals(noun, "teeth", StringComparison.OrdinalIgnoreCase)
                || string.Equals(noun, "scissors", StringComparison.OrdinalIgnoreCase)
                || string.Equals(noun, "dice", StringComparison.OrdinalIgnoreCase))
            {
                return noun;
            }

            if (noun.EndsWith("ch", StringComparison.OrdinalIgnoreCase)
                || noun.EndsWith("sh", StringComparison.OrdinalIgnoreCase)
                || noun.EndsWith("s", StringComparison.OrdinalIgnoreCase)
                || noun.EndsWith("x", StringComparison.OrdinalIgnoreCase)
                || noun.EndsWith("z", StringComparison.OrdinalIgnoreCase))
            {
                return noun + "es";
            }

            if (noun.Length > 1
                && noun.EndsWith("y", StringComparison.OrdinalIgnoreCase)
                && "aeiou".IndexOf(char.ToLowerInvariant(noun[noun.Length - 2])) < 0)
            {
                return noun.Substring(0, noun.Length - 1) + "ies";
            }

            return noun + "s";
        }
    }
}
