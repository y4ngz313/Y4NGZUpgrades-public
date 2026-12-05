using System;

namespace Y4NGZUpgrades.Gui;

// The standalone counterpart of Y4NGZUI's stock-column policy: append after stock, never slot 0.
internal static class PlayerMenuHintLines
{
    private const int FightFrames = 8; // Vanilla's ForceChangeText writes for five frames.

    internal struct Record
    {
        internal string Base;
        internal string Hint;
        internal string Suffix;
        internal string Tail;
        internal string Written;
        internal bool Active;
    }

    internal struct State
    {
        internal string[] Lines;
        internal Record[] Records;
        internal string Hint;
        internal string Suffix;
        internal int Streak;
        internal bool BackedOff;
    }

    internal static bool Sync(string[] lines, string hint, bool visible, bool vanillaWrite,
        ref State state, bool[] writable = null)
    {
        if (!ReferenceEquals(lines, state.Lines))
        {
            state = default;
            if (lines != null)
            {
                state.Lines = lines;
                state.Records = new Record[lines.Length];
            }
        }
        if (lines == null)
            return false;

        bool disturbed = false;
        for (int i = 1; i < lines.Length; i++)
        {
            ref Record record = ref state.Records[i];
            bool wasActive = record.Active;
            record.Active = CanWrite(writable, i) && Refresh(lines[i], ref record);
            disturbed |= wasActive && !record.Active;
        }

        if (vanillaWrite)
        {
            state.Streak = 0;
            state.BackedOff = false;
        }
        else if (disturbed)
        {
            if (++state.Streak >= FightFrames)
                state.BackedOff = true;
        }
        else
        {
            state.Streak = 0;
        }

        bool wanted = visible && !string.IsNullOrWhiteSpace(hint);
        int last = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            ref Record record = ref state.Records[i];
            string foreign = record.Active ? record.Base : lines[i];
            string tail = record.Active ? record.Tail : null;
            if (!string.IsNullOrWhiteSpace(foreign) || !string.IsNullOrWhiteSpace(tail))
                last = i;
            if (wanted && (ContainsLine(foreign, hint) || ContainsLine(tail, hint)))
                wanted = false;
        }

        int target = -1;
        if (wanted && !state.BackedOff)
        {
            int next = Math.Max(1, last + 1);
            while (next < lines.Length && !CanWrite(writable, next))
                next++;
            target = next < lines.Length ? next
                : last >= 1 && CanWrite(writable, last) ? last : -1;
        }

        bool wrote = false;
        bool kept = false;
        for (int i = 1; i < lines.Length; i++)
        {
            ref Record record = ref state.Records[i];
            if (!record.Active)
                continue;
            bool keep = wanted && !kept && string.Equals(record.Hint, hint, StringComparison.Ordinal)
                && (i == target || state.BackedOff)
                && (state.BackedOff || record.Tail == null);
            if (keep)
            {
                kept = true;
                continue;
            }
            // A newly appended foreign tail belongs before our last line, not inside its ownership.
            lines[i] = WithoutHint(ref record);
            record = default;
            wrote = true;
        }

        if (target < 1 || state.Records[target].Active)
            return wrote;

        if (!string.Equals(state.Hint, hint, StringComparison.Ordinal))
        {
            state.Hint = hint;
            state.Suffix = "\n" + hint;
        }

        ref Record destination = ref state.Records[target];
        string basis = lines[target];
        // Reuse a lost write when vanilla's five-frame coroutine clears the same full column.
        if (!string.Equals(destination.Base, basis, StringComparison.Ordinal)
            || !string.Equals(destination.Hint, hint, StringComparison.Ordinal)
            || destination.Tail != null)
        {
            destination.Base = basis;
            destination.Hint = hint;
            destination.Suffix = string.IsNullOrWhiteSpace(basis) ? null : state.Suffix;
            destination.Tail = null;
            destination.Written = string.Concat(basis, destination.Suffix ?? hint);
        }
        destination.Active = true;
        lines[target] = destination.Written;
        return true;
    }

    internal static bool Release(string[] lines, ref State state)
    {
        bool wrote = false;
        if (lines != null && ReferenceEquals(lines, state.Lines))
        {
            for (int i = 1; i < lines.Length; i++)
            {
                ref Record record = ref state.Records[i];
                if (!Refresh(lines[i], ref record))
                    continue;
                lines[i] = WithoutHint(ref record);
                wrote = true;
            }
        }
        state = default;
        return wrote;
    }

    private static bool CanWrite(bool[] writable, int index)
    {
        return writable == null || (index < writable.Length && writable[index]);
    }

    private static bool Refresh(string text, ref Record record)
    {
        if (record.Hint == null || text == null)
            return false;
        if (string.Equals(text, record.Written, StringComparison.Ordinal))
            return true;

        string ours = record.Suffix ?? record.Hint;
        int baseLength = record.Base?.Length ?? 0;
        int prefixLength = baseLength + ours.Length;
        if (text.Length >= prefixLength
            && (baseLength == 0 || string.CompareOrdinal(text, 0, record.Base, 0, baseLength) == 0)
            && string.CompareOrdinal(text, baseLength, ours, 0, ours.Length) == 0
            && (text.Length == prefixLength || text[prefixLength] == '\n'))
        {
            CaptureTail(text, prefixLength, ref record);
            return true;
        }

        // As in Y4NGZUI's stock ledger, only active ownership can follow a changed prefix.
        // A lost snapshot must retain its exact Base + Ours prefix before we may reclaim it.
        if (!record.Active)
            return false;
        for (int start = text.Length - record.Hint.Length; start >= 0; start--)
        {
            int end = start + record.Hint.Length;
            if ((start != 0 && text[start - 1] != '\n')
                || (end != text.Length && text[end] != '\n')
                || string.CompareOrdinal(text, start, record.Hint, 0, record.Hint.Length) != 0)
                continue;
            record.Base = text.Substring(0, Math.Max(0, start - 1));
            record.Suffix = start == 0 ? null : record.Suffix ?? "\n" + record.Hint;
            CaptureTail(text, end, ref record);
            return true;
        }
        return false;
    }

    private static void CaptureTail(string text, int start, ref Record record)
    {
        int length = text.Length - start;
        int oldLength = record.Tail?.Length ?? 0;
        if (length != oldLength
            || (length != 0 && string.CompareOrdinal(text, start, record.Tail, 0, length) != 0))
            record.Tail = length == 0 ? null : text.Substring(start);
        record.Written = text;
    }

    private static string WithoutHint(ref Record record)
    {
        string basis = record.Base;
        string tail = record.Tail;
        if (tail == null)
            return basis;
        if (string.IsNullOrWhiteSpace(basis) && tail[0] == '\n')
            return string.Create((basis?.Length ?? 0) + tail.Length - 1, (basis, tail),
                static (text, state) =>
                {
                    state.basis.AsSpan().CopyTo(text);
                    state.tail.AsSpan(1).CopyTo(text.Slice(state.basis?.Length ?? 0));
                });
        return string.Concat(basis, tail);
    }

    private static bool ContainsLine(string text, string hint)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        int start = 0;
        while ((start = text.IndexOf(hint, start, StringComparison.Ordinal)) >= 0)
        {
            int end = start + hint.Length;
            if ((start == 0 || text[start - 1] == '\n')
                && (end == text.Length || text[end] == '\n'))
                return true;
            start = end;
        }
        return false;
    }
}
