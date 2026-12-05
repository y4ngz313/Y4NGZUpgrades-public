using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Y4NGZUpgrades
{
    /// <summary>What a joined client does with the crew run its host sent.</summary>
    internal enum CrewRunDecision
    {
        /// <summary>The snapshot is not for the host save this client applied: nothing changes.</summary>
        Ignore,

        /// <summary>Store the host's run; nothing is reset.</summary>
        Adopt,

        /// <summary>The crew was fired since this client last saw the host save: store the run, then reset.</summary>
        Wipe
    }

    /// <summary>
    /// The rules of a fired crew's reset. A host keeps a crew-run counter in its own save file and
    /// raises it at every firing; a joined client keeps the last run it saw per host save in a small
    /// ledger and resets its progress for that host save when the host's run is higher. Unity-free:
    /// <c>verification/ProgressionChecks</c> compiles this file.
    /// </summary>
    internal static class FiredCrewResetPolicy
    {
        /// <summary>The ES3 key of the host's crew-run counter in its own save file; absent reads 0.</summary>
        internal const string Es3RunKey = "Y4NGZUpgrades_CrewRun";

        /// <summary>The client's ledger file, next to the progression save.</summary>
        internal const string LedgerFileName = "crew_runs.txt";

        /// <summary>Rows the ledger keeps; the oldest goes first.</summary>
        internal const int LedgerMaxRows = 128;

        private const int IdentityLength = 32;

        internal delegate bool TryReadRunDelegate(string es3Key, out int value);

        /// <summary>A joined client's key for a host save: <c>HOST#</c> and exactly 32 hex digits.</summary>
        internal static bool IsJoinedHostKey(string key)
        {
            string prefix = SaveIdentityNames.HostKeyPrefix;
            return key != null
                   && key.Length == prefix.Length + IdentityLength
                   && key.StartsWith(prefix, StringComparison.Ordinal)
                   && IsHex(key, prefix.Length, IdentityLength);
        }

        internal static CrewRunDecision Decide(
            bool fromHost,
            string resolvedHostKey,
            string snapshotIdentity,
            int hostRun,
            bool hasLastSeen,
            int lastSeenRun)
        {
            if (!fromHost)
                return CrewRunDecision.Ignore;

            // The snapshot must name the host save this client applied.
            if (!IsJoinedHostKey(resolvedHostKey))
                return CrewRunDecision.Ignore;
            if (!IsIdentity(snapshotIdentity)
                || !string.Equals(SaveIdentityNames.HostKeyPrefix + snapshotIdentity, resolvedHostKey, StringComparison.OrdinalIgnoreCase))
                return CrewRunDecision.Ignore;

            if (hostRun < 0)
                return CrewRunDecision.Ignore;

            if (!hasLastSeen)
                return CrewRunDecision.Adopt;

            if (hostRun > lastSeenRun)
                return CrewRunDecision.Wipe;

            return CrewRunDecision.Adopt;
        }

        /// <summary>
        /// True when a snapshot names the host save this client has applied, so it is checked at once;
        /// otherwise it waits in the stash for that identity's reply.
        /// </summary>
        internal static bool IsForAppliedSave(string appliedHostKey, string identity)
        {
            return appliedHostKey != null
                   && !string.IsNullOrEmpty(identity)
                   && string.Equals(appliedHostKey, SaveIdentityNames.HostKeyPrefix + identity, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The key a vanilla save-value reset clears: only on the host, only when the original ran
        /// (another mod's prefix can skip it), and only for a managed save slot.
        /// </summary>
        internal static bool TryGetHostResetKey(bool isHostingGame, bool runOriginal, string currentKey, out string key)
        {
            key = null;
            if (!isHostingGame || !runOriginal || !SaveIdentityCleanupPolicy.TryGetManagedSlotName(currentKey, out _))
                return false;

            key = currentKey;
            return true;
        }

        /// <summary>The run after a firing: one more, from 1 for a negative value, never past <see cref="int.MaxValue"/>.</summary>
        internal static int NextRun(int current)
        {
            if (current < 0)
                return 1;
            return current == int.MaxValue ? current : current + 1;
        }

        /// <summary>
        /// A firing on this host: reads the stored counter, raises it and writes it back. False,
        /// with nothing to publish, when the read or the write fails; <paramref name="failedStep"/>
        /// then names it ("read" or "write"), and a failed read writes nothing.
        /// </summary>
        internal static bool TryRaiseRun(TryReadRunDelegate read, Func<string, int, bool> write, out int run, out string failedStep)
        {
            run = 0;
            if (!read(Es3RunKey, out int current))
            {
                failedStep = "read";
                return false;
            }

            int next = NextRun(current);
            if (!write(Es3RunKey, next))
            {
                failedStep = "write";
                return false;
            }

            failedStep = null;
            run = next;
            return true;
        }

        private static bool IsIdentity(string value)
        {
            return value != null && value.Length == IdentityLength && IsHex(value, 0, IdentityLength);
        }

        private static bool IsHex(string value, int start, int length)
        {
            for (int i = start; i < start + length; i++)
            {
                char c = value[i];
                bool hex = c >= '0' && c <= '9'
                           || c >= 'a' && c <= 'f'
                           || c >= 'A' && c <= 'F';
                if (!hex)
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// The crew run a client received before its host's identity reply applied. Holds one snapshot,
    /// a newer one replacing it; the next identity reply that applies empties it.
    /// </summary>
    internal sealed class CrewRunStash
    {
        private string _identity;
        private int _run;

        internal void Stash(string identity, int run)
        {
            _identity = identity;
            _run = run;
        }

        /// <summary>
        /// True, and the stash emptied, only for the same identity (any letter case). A stash for
        /// another identity is emptied too and named in <paramref name="otherIdentity"/>.
        /// </summary>
        internal bool TryTake(string identity, out int run, out string otherIdentity)
        {
            run = 0;
            otherIdentity = null;
            if (_identity == null)
                return false;

            if (!string.Equals(_identity, identity, StringComparison.OrdinalIgnoreCase))
            {
                otherIdentity = _identity;
                Clear();
                return false;
            }

            run = _run;
            Clear();
            return true;
        }

        internal void Clear()
        {
            _identity = null;
            _run = 0;
        }
    }

    /// <summary>
    /// The host's crew run for its save identity, kept in memory so an identity request costs no
    /// ES3 read. One slot: another identity reads again, and a failed read caches nothing.
    /// </summary>
    internal sealed class CrewRunHostCache
    {
        private string _identity;
        private int _run;

        internal bool TryGet(string identity, FiredCrewResetPolicy.TryReadRunDelegate read, out int run)
        {
            if (_identity != null && string.Equals(_identity, identity, StringComparison.OrdinalIgnoreCase))
            {
                run = _run;
                return true;
            }

            if (!read(FiredCrewResetPolicy.Es3RunKey, out run))
            {
                run = 0;
                return false;
            }

            Set(identity, run);
            return true;
        }

        internal void Set(string identity, int run)
        {
            _identity = string.IsNullOrEmpty(identity) ? null : identity;
            _run = run;
        }

        internal void Clear()
        {
            _identity = null;
            _run = 0;
        }
    }

    /// <summary>One lobby's crew-run state: the client's stash and notice and the host's run cache, reset together.</summary>
    internal sealed class CrewRunLobby
    {
        internal readonly CrewRunStash Stash = new CrewRunStash();
        internal readonly FiredCrewNotice Notice = new FiredCrewNotice();
        internal readonly CrewRunHostCache HostCache = new CrewRunHostCache();

        internal void Reset()
        {
            Stash.Clear();
            Notice.Clear();
            HostCache.Clear();
        }
    }

    /// <summary>
    /// The client's last-seen crew run per host save, one <c>HOST#&lt;guid&gt;|&lt;run&gt;</c> row each.
    /// Read again at every check, since two game instances can share the folder. A line that is not
    /// a valid row is skipped, so a corrupt file reads as empty and the next write keeps only valid rows.
    /// </summary>
    internal static class CrewRunLedger
    {
        /// <summary>The valid rows in file order; a key that repeats keeps its last run at its last place.</summary>
        internal static List<KeyValuePair<string, int>> ParseLedger(IEnumerable<string> lines)
        {
            var rows = new List<KeyValuePair<string, int>>();
            if (lines == null)
                return rows;

            foreach (string raw in lines)
            {
                if (!TryParseRow(raw, out string key, out int run))
                    continue;

                int index = IndexOf(rows, key);
                if (index >= 0)
                    rows.RemoveAt(index);
                rows.Add(new KeyValuePair<string, int>(key, run));
            }

            return rows;
        }

        /// <summary>
        /// Reads the run stored for <paramref name="key"/>. False only when the ledger cannot be read
        /// (blank path or an I/O error). When it can, <paramref name="found"/> says whether the key has
        /// a row; a missing file is readable and has none.
        /// </summary>
        internal static bool TryRead(string path, string key, out bool found, out int run)
        {
            found = false;
            run = 0;
            if (!TryReadRows(path, out List<KeyValuePair<string, int>> rows))
                return false;

            int index = IndexOf(rows, key);
            if (index < 0)
                return true;

            found = true;
            run = rows[index].Value;
            return true;
        }

        /// <summary>
        /// Stores <paramref name="run"/> for <paramref name="key"/> (the key moves last), keeping the
        /// newest <see cref="FiredCrewResetPolicy.LedgerMaxRows"/> rows. Writes only when the run
        /// changed. False when the file cannot be read or written.
        /// </summary>
        internal static bool TryWriteRun(string path, string key, int run)
        {
            if (string.IsNullOrWhiteSpace(path) || !FiredCrewResetPolicy.IsJoinedHostKey(key) || run < 0)
                return false;

            if (!TryReadRows(path, out List<KeyValuePair<string, int>> rows))
                return false;

            int index = IndexOf(rows, key);
            if (index >= 0)
            {
                if (rows[index].Value == run)
                    return true;
                rows.RemoveAt(index);
            }

            rows.Add(new KeyValuePair<string, int>(key, run));
            if (rows.Count > FiredCrewResetPolicy.LedgerMaxRows)
                rows.RemoveRange(0, rows.Count - FiredCrewResetPolicy.LedgerMaxRows);

            var lines = new string[rows.Count];
            for (int i = 0; i < rows.Count; i++)
                lines[i] = rows[i].Key + "|" + rows[i].Value.ToString(CultureInfo.InvariantCulture);

            try
            {
                SaveDataFile.WriteAllLinesAtomic(path, lines);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryReadRows(string path, out List<KeyValuePair<string, int>> rows)
        {
            rows = null;
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                rows = ParseLedger(File.ReadAllLines(path));
                return true;
            }
            catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException)
            {
                rows = new List<KeyValuePair<string, int>>();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryParseRow(string raw, out string key, out int run)
        {
            key = null;
            run = 0;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string line = raw.Trim();
            int separator = line.IndexOf('|');
            if (separator <= 0 || separator != line.LastIndexOf('|'))
                return false;

            string candidate = line.Substring(0, separator);
            if (!FiredCrewResetPolicy.IsJoinedHostKey(candidate)
                || !int.TryParse(line.Substring(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out run))
            {
                run = 0;
                return false;
            }

            key = candidate;
            return true;
        }

        private static int IndexOf(List<KeyValuePair<string, int>> rows, string key)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (string.Equals(rows[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }
    }

    /// <summary>
    /// The one line a client shows after its progress was reset: raised by each reset, taken once
    /// when it can be shown.
    /// </summary>
    internal sealed class FiredCrewNotice
    {
        private bool _pending;

        internal bool IsPending => _pending;

        internal void Raise()
        {
            _pending = true;
        }

        /// <summary>True once per raise burst, and only while <paramref name="canShow"/> is true.</summary>
        internal bool TryTake(bool canShow)
        {
            if (!_pending || !canShow)
                return false;

            _pending = false;
            return true;
        }

        internal void Clear()
        {
            _pending = false;
        }
    }
}
