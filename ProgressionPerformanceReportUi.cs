using System;
using System.Collections;
using System.Collections.Generic;
using GameNetcodeStuff;
using TMPro;
using UnityEngine;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Owns the standalone end-of-round XP Notes: the local player's slot and every crewmate slot
    /// that shared its lines, on every write Contracted's report does not take. Each slot is
    /// composed by <see cref="ProgressionReportNotePlan.ComposeNotes"/> into vanilla's own Notes
    /// slot, and the fill makes one bounded delayed pass after Company's report writer has finished;
    /// <see cref="CompanyReportWriterLink.DecideRowWriter"/> names the writer at each write.
    /// </summary>
    internal static class ProgressionPerformanceReportUi
    {
        private static int _lastLoggedRound;
        private static bool _betterExpSkipLogged;
        private static readonly CompanyReportWriterLink ReportWriter = new CompanyReportWriterLink(
            () => OptionalPluginCapabilities.Contracted,
            () => Type.GetType(CompanyReportWriterLink.PresenterTypeName, throwOnError: false),
            () => OptionalPluginCapabilities.PluginLabel(OptionalPluginCapabilities.ContractedGuid, "Contracted"),
            message => Plugin.Log?.LogWarning(message),
            message => Plugin.Log?.LogDebug(message));

        private const int CompanyWriterWaitFrames = 92;
        // #671: the fixed standalone Notes size; ConfigureNoteSlot carries the measurements.
        private const float ReportNotesFontSize = 10f;

        // The Notes label settings ConfigureNoteSlot overwrites, as vanilla authored them.
        private struct NoteSlotSettings
        {
            internal bool EnableAutoSizing;
            internal float FontSize;
            internal bool RichText;
            internal bool EnableWordWrapping;
            internal TextOverflowModes OverflowMode;
        }

        private static readonly ReportNoteSlotStock<TextMeshProUGUI, NoteSlotSettings> NoteSlotStock =
            new ReportNoteSlotStock<TextMeshProUGUI, NoteSlotSettings>(
                label => new NoteSlotSettings
                {
                    EnableAutoSizing = label.enableAutoSizing,
                    FontSize = label.fontSize,
                    RichText = label.richText,
                    EnableWordWrapping = label.enableWordWrapping,
                    OverflowMode = label.overflowMode
                },
                (label, stock) =>
                {
                    label.enableAutoSizing = stock.EnableAutoSizing;
                    label.fontSize = stock.FontSize;
                    label.richText = stock.RichText;
                    label.enableWordWrapping = stock.EnableWordWrapping;
                    label.overflowMode = stock.OverflowMode;
                },
                label => label != null);

        // Crewmates' shared lines for the standalone composer, by sender slot, kept whoever
        // writes the rows. Only the round (host-issued epoch and level token) the shares were
        // stamped with; a share from another round replaces the whole store. OnShare writes it after
        // the share inbox admits the share; the round's close (ship made ready to land) and
        // Disconnect clear it.
        private static readonly Dictionary<int, IReadOnlyList<string>> _remoteNotes =
            new Dictionary<int, IReadOnlyList<string>>();
        private static ulong _remoteEpoch;
        private static ulong _remoteLevelToken;
        // The round whose report this peer has filled; a share for it that arrives after the
        // fill composes its slot at once instead of waiting for a fill that already ran.
        private static ulong _filledEpoch;
        private static ulong _filledLevelToken;

        internal static void Apply(HUDManager hud)
        {
            if (hud == null)
                return;

            // BetterEXP replaces this same report and rank surface. Full interoperability is not
            // possible, so fail closed instead of fighting it one frame at a time.
            if (OptionalPluginCapabilities.BetterExp)
            {
                if (!_betterExpSkipLogged)
                {
                    _betterExpSkipLogged = true;
                    Plugin.Log?.LogWarning(
                        "[Progression] BetterEXP owns the performance-report XP surface; "
                        + "Y4NGZUpgrades Notes rendering is disabled for this session.");
                }
                return;
            }

            RoundXpBreakdown breakdown = ProgressionManager.LastRoundBreakdown;
            if (breakdown == null
                || breakdown.RoundSequence <= 0
)
            {
                return;
            }

            MarkReportFilled();
            IReadOnlyList<string> notes = ProgressionReportNotePlan.BuildXpNotes(
                ProgressionManager.LastRoundReportSources);
            // Nothing to write and nothing to wait for: no line of ours, no crewmate line stored,
            // no paired owner. A crewmate's share that arrives after this fill still writes its slot.
            if (notes.Count == 0 && _remoteNotes.Count == 0 && !CompanyReportXpBridge.HasNoteOwner)
                return;

            // Rows Upgrades writes are written now and again after the wait. Rows Contracted writes
            // wait for its delayed writer: nothing is seeded into the text it captures as foreign.
            if (ReportWriter.DecideRowWriter(CompanyReportXpBridge.HasNoteOwner) == CompanyReportWriterLink.RowWriter.Upgrades)
                WriteRows(hud, breakdown.RoundSequence, notes, CompanyReportWriterLink.RowWriter.Upgrades);
            try
            {
                hud.StartCoroutine(ApplyAfterDelayedWriters(hud, breakdown.RoundSequence, notes));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning(
                    $"[Progression] Could not schedule the delayed report Notes pass: {ex.Message}");
            }
        }

        /// <summary>
        /// A crewmate's share the share inbox admitted, for <paramref name="slot"/>. Its lines are
        /// stored in the round the share was stamped with, whoever writes the row; then the row is
        /// written once, after the same bounded writer wait the local slot uses, by the writer
        /// <see cref="DecideRowWriter"/> names then. Once per received share, so nothing polls.
        /// </summary>
        internal static void RecordRemoteNotes(ulong epoch, ulong levelToken, int slot, IReadOnlyList<string> notes)
        {
            if (OptionalPluginCapabilities.BetterExp || slot < 0 || slot == GetLocalPlayerIndex())
                return;

            if (epoch != 0 && levelToken != 0 && notes != null && notes.Count > 0)
            {
                if (epoch != _remoteEpoch || levelToken != _remoteLevelToken)
                {
                    _remoteNotes.Clear();
                    _remoteEpoch = epoch;
                    _remoteLevelToken = levelToken;
                }

                _remoteNotes[slot] = notes;
            }

            HUDManager hud = HUDManager.Instance;
            if (hud == null)
                return;

            try
            {
                hud.StartCoroutine(WriteRemoteAfterDelayedWriters(hud, slot));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning(
                    $"[Progression] Could not schedule the report row for slot {slot}: {ex.Message}");
            }
        }

        /// <summary>
        /// The report is over (ship made ready to land): every Notes label this restyled gets its
        /// stock font settings back, and no stored crewmate line may reach a later report.
        /// </summary>
        internal static void CloseRound()
        {
            int restored = NoteSlotStock.Restore();
            if (restored > 0)
                Plugin.Log?.LogDebug($"[Progression] Restored {restored} report Notes label(s) to their stock font settings.");
            ClearRemoteNotes();
        }

        /// <summary>
        /// The session ended: the HUD and its labels are gone, so nothing is written back, and no
        /// stored crewmate line may reach a later session.
        /// </summary>
        internal static void Disconnect()
        {
            NoteSlotStock.Forget();
            ClearRemoteNotes();
        }

        private static void ClearRemoteNotes()
        {
            _remoteNotes.Clear();
            _remoteEpoch = 0;
            _remoteLevelToken = 0;
            _filledEpoch = 0;
            _filledLevelToken = 0;
        }

        /// <summary>
        /// Stamps the round whose report is being filled, and drops stored lines from any other
        /// round. Without a round epoch nothing is filled: no share can be admitted for it either.
        /// </summary>
        private static void MarkReportFilled()
        {
            if (!Patches.CctvEmployeeStatisticsNetwork.TryGetRoundEpoch(out ulong epoch, out ulong levelToken))
            {
                epoch = 0;
                levelToken = 0;
            }

            _filledEpoch = epoch;
            _filledLevelToken = levelToken;
            if (!IsRemoteRoundFilled())
            {
                _remoteNotes.Clear();
                _remoteEpoch = 0;
                _remoteLevelToken = 0;
            }
        }

        private static bool IsRemoteRoundFilled()
        {
            return _filledEpoch != 0
                && _remoteEpoch == _filledEpoch
                && _remoteLevelToken == _filledLevelToken;
        }

        private static IEnumerator WriteRemoteAfterDelayedWriters(HUDManager hud, int slot)
        {
            yield return WaitForCompanyReportWriter();
            if (hud == null)
                yield break;

            // Contracted renders a share it recorded and declines with no report of its own up.
            if (DecideRowWriter() != CompanyReportWriterLink.RowWriter.Upgrades)
                CompanyReportXpBridge.TryApplyNotes(hud, slot);
            else if (IsRemoteRoundFilled() && _remoteNotes.TryGetValue(slot, out IReadOnlyList<string> notes))
                ComposeRemoteSlot(hud, slot, notes);
        }

        /// <summary>Composes every stored crewmate slot of the filled round, after the local slot.</summary>
        private static void ComposeStoredRemoteSlots(HUDManager hud)
        {
            if (hud == null || _remoteNotes.Count == 0 || !IsRemoteRoundFilled())
                return;

            foreach (KeyValuePair<int, IReadOnlyList<string>> entry in _remoteNotes)
                ComposeRemoteSlot(hud, entry.Key, entry.Value);
        }

        private static void ComposeRemoteSlot(HUDManager hud, int slotIndex, IReadOnlyList<string> notes)
        {
            TextMeshProUGUI[] slots = hud.statsUIElements?.playerNotesText;
            if (OptionalPluginCapabilities.BetterExp
                || slots == null
                || slotIndex < 0
                || slotIndex >= slots.Length
                || slotIndex == GetLocalPlayerIndex())
            {
                return;
            }

            // Vanilla sets an unoccupied slot to "": a share never fills a row nobody plays.
            TextMeshProUGUI slot = slots[slotIndex];
            if (slot == null || string.IsNullOrWhiteSpace(slot.text))
                return;

            string composed = WriteNotes(slot, notes);
            Plugin.Log?.LogDebug(
                $"[Progression] Rendered {ProgressionReportNotePlan.CountXpLines(composed, notes)}/{notes.Count} "
                + $"shared XP note(s) for crew report slot {slotIndex}.");
        }

        private static IEnumerator ApplyAfterDelayedWriters(
            HUDManager hud,
            int roundSequence,
            IReadOnlyList<string> notes)
        {
            yield return WaitForCompanyReportWriter();
            WriteRows(hud, roundSequence, notes, DecideRowWriter());
        }

        /// <summary>
        /// The writer at a write after the writer wait; one Debug line per round names it.
        /// </summary>
        private static CompanyReportWriterLink.RowWriter DecideRowWriter()
        {
            CompanyReportWriterLink.RowWriter writer = ReportWriter.DecideRowWriter(CompanyReportXpBridge.HasNoteOwner);
            if (LogGate.Once("Y4NGZUpgrades.Progression.reportRowWriter"))
                Plugin.Log?.LogDebug($"[Y4NGZUpgrades.Progression] This round's report Notes rows are written by {writer}.");
            return writer;
        }

        /// <summary>
        /// The local row, then, when Upgrades writes, every stored crewmate row of the filled round.
        /// Contracted's own pass renders the crewmates' rows it writes.
        /// </summary>
        private static void WriteRows(
            HUDManager hud,
            int roundSequence,
            IReadOnlyList<string> notes,
            CompanyReportWriterLink.RowWriter writer)
        {
            ApplyNow(hud, roundSequence, notes, writer);
            if (writer == CompanyReportWriterLink.RowWriter.Upgrades)
                ComposeStoredRemoteSlots(hud);
        }

        private static IEnumerator WaitForCompanyReportWriter()
        {
            // Contracted begins with WaitForEndOfFrame and may then retry for 90 frames while its
            // hierarchy becomes ready. Wait while its report-writer probe answers pending, or the
            // whole budget when Contracted offers no supported probe, and compose once afterwards;
            // repeatedly overwriting the slot every frame would create a mod fight.
            yield return new WaitForEndOfFrame();
            int framesRemaining = CompanyWriterWaitFrames;
            while (ReportWriter.KeepWaiting(ref framesRemaining))
                yield return null;

            if (ReportWriter.IsPending())
            {
                Plugin.Log?.LogWarning(
                    "[Progression] Contracted's performance-report writer remained pending "
                    + $"after {CompanyWriterWaitFrames} frames; it writes the report's XP lines when it applies.");
            }
        }

        private static void ApplyNow(
            HUDManager hud,
            int roundSequence,
            IReadOnlyList<string> notes,
            CompanyReportWriterLink.RowWriter writer)
        {
            RoundXpBreakdown current = ProgressionManager.LastRoundBreakdown;
            if (hud == null
                || current == null
                || current.RoundSequence != roundSequence
                || hud.statsUIElements?.playerNotesText == null)
            {
                return;
            }

            int playerIndex = GetLocalPlayerIndex();
            TextMeshProUGUI[] slots = hud.statsUIElements.playerNotesText;
            if (playerIndex < 0 || playerIndex >= slots.Length || slots[playerIndex] == null)
                return;

            if (writer != CompanyReportWriterLink.RowWriter.Upgrades
                && CompanyReportXpBridge.TryApplyNotes(hud, playerIndex))
            {
                return;
            }

            // A pending Contracted writes this slot itself when it applies, from the ledger Upgrades
            // already recorded; text written now would be captured as the slot's stock.
            if (writer == CompanyReportWriterLink.RowWriter.ContractedPending)
                return;

            TextMeshProUGUI slot = slots[playerIndex];
            string composed = WriteNotes(slot, notes);

            if (_lastLoggedRound != roundSequence)
            {
                _lastLoggedRound = roundSequence;
                Plugin.Log?.LogInfo(
                    $"[Progression] Rendered {ProgressionReportNotePlan.CountXpLines(composed, notes)}/{notes.Count} "
                    + $"XP note(s) for local report slot {playerIndex} (round {roundSequence}).");
            }
        }

        /// <summary>
        /// Composes <paramref name="notes"/> into the slot's current text (at most one cause-of-death
        /// line first, then XP lines, then a joke line when one fits, three lines under the heading)
        /// and writes only a changed result. A slot this changes has its stock font settings captured
        /// first and written back by <see cref="CloseRound"/>; a slot this leaves untouched keeps
        /// vanilla's settings; re-running on our own output is a no-op.
        /// </summary>
        private static string WriteNotes(TextMeshProUGUI slot, IReadOnlyList<string> notes)
        {
            string existing = slot.text;
            string composed = ProgressionReportNotePlan.ComposeNotes(existing, notes);
            if (!string.Equals(existing, composed, StringComparison.Ordinal))
            {
                NoteSlotStock.Capture(slot);
                ConfigureNoteSlot(slot);
                slot.text = composed;
            }

            return composed;
        }

        private static void ConfigureNoteSlot(TextMeshProUGUI slot)
        {
            if (slot == null)
                return;

            // Standalone/older-Company fallback only; the paired presenter owns its geometry.
            // #671, measured offline on vanilla's level3 Notes labels: the rect is 168.70 x 50.83
            // units with zero margins (authored at 11 units, lineSpacing -17.76, word wrap on,
            // overflow Truncate). At a fixed 10 units the first line is 10.00 units and each
            // further line 9.12, so the heading plus three lines is 37.37 (13.46 spare) and six
            // lines (55.62) would not fit. Glyphs advance 5.25 units: 32 characters fit a line,
            // and the longest realistic XP line (19-character label + ": 99999 XP", 29 characters)
            // is 152.30 wide. A 4-line block cannot exceed the slot, so nothing measures or
            // shrinks. Truncate is vanilla's authored mode: a line past the rect bottom is hidden
            // whole, never drawn into the next player's slot, and never cut to an ellipsis.
            slot.enableAutoSizing = false;
            slot.fontSize = ReportNotesFontSize;
            slot.richText = false;
            slot.enableWordWrapping = true;
            slot.overflowMode = TextOverflowModes.Truncate;
        }

        internal static int GetLocalPlayerIndex()
        {
            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            if (local == null)
                return -1;

            ulong id = local.playerClientId;
            return id > int.MaxValue ? -1 : (int)id;
        }
    }
}
