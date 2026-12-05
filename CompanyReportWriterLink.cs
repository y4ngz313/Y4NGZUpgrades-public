using System;
using System.Globalization;
using System.Reflection;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Contracted's public report-writer probe, <c>PerformanceReportXpPresenter.IsReportWritePending()</c>,
    /// and its report-applied member, <c>IsReportApplied()</c>, bound once per session as delegates. The
    /// round-end Notes pass waits on the probe so it composes once, after Contracted's delayed writer has
    /// finished, and then asks <see cref="DecideRowWriter"/> who writes the rows.
    /// - Absent: Contracted is not loaded; nothing waits and nothing is logged.
    /// - Bound: protocol <see cref="SupportedProtocolVersion"/> with the probe; the wait ends when it
    ///   answers not pending or the frame budget runs out. The applied member is optional: a build
    ///   without it is bound all the same, and nothing is logged for it.
    /// - Full cap: Contracted is loaded without that protocol and probe; every wait runs its whole frame
    ///   budget, which outlasts Contracted's writer, and one Warning names the plugin.
    /// </summary>
    internal sealed class CompanyReportWriterLink
    {
        internal const string PresenterTypeName =
            "Y4NGZCompany.Contracts._Shared.PerformanceReportXpPresenter, Y4NGZCompany";
        internal const int SupportedProtocolVersion = 1;

        private const string FullCapLoss =
            "the XP lines on the round-end report arrive about a second and a half later.";

        /// <summary>Who writes the report's Notes rows at one write.</summary>
        internal enum RowWriter
        {
            /// <summary>Upgrades writes every row, from its own lines and its crew store.</summary>
            Upgrades,

            /// <summary>
            /// Contracted writes the crewmates' rows; the local row falls back to Upgrades when
            /// Contracted declines it.
            /// </summary>
            Contracted,

            /// <summary>
            /// Contracted's writer is still pending: it owns every row, the local one included, and
            /// writes them when it applies.
            /// </summary>
            ContractedPending
        }

        private enum Mode
        {
            Unresolved,
            Absent,
            Bound,
            FullCap
        }

        private readonly Func<bool> _contractedLoaded;
        private readonly Func<Type> _findPresenter;
        private readonly Func<string> _label;
        private readonly Action<string> _warn;
        private readonly Action<string> _debug;

        private Mode _mode;
        private Func<bool> _isWritePending;
        private Func<bool> _isReportApplied;
        private bool _probeFailureWarned;
        private bool _appliedFailureWarned;

        internal CompanyReportWriterLink(
            Func<bool> contractedLoaded,
            Func<Type> findPresenter,
            Func<string> label,
            Action<string> warn,
            Action<string> debug)
        {
            _contractedLoaded = contractedLoaded;
            _findPresenter = findPresenter;
            _label = label;
            _warn = warn;
            _debug = debug;
        }

        /// <summary>
        /// One frame of the wait: true while the caller should yield another frame, counting
        /// <paramref name="framesRemaining"/> down once per call that reaches the budget test.
        /// </summary>
        internal bool KeepWaiting(ref int framesRemaining)
        {
            switch (Resolve())
            {
                case Mode.Bound:
                    return framesRemaining-- > 0 && IsPending();
                case Mode.FullCap:
                    return framesRemaining-- > 0;
                default:
                    return false;
            }
        }

        /// <summary>The bound probe's answer; false in every other mode and when the probe throws.</summary>
        internal bool IsPending()
        {
            if (Resolve() != Mode.Bound)
                return false;

            try
            {
                return _isWritePending();
            }
            catch (Exception ex)
            {
                if (!_probeFailureWarned)
                {
                    _probeFailureWarned = true;
                    _warn($"[Progression] {_label()} failed to report whether its performance-report writer is "
                        + "pending; the XP lines on the round-end report may be written before it finishes.");
                    _debug("[Progression] Report-writer probe exception: " + ex);
                }

                return false;
            }
        }

        /// <summary>
        /// Who writes the crewmates' Notes rows, and the local row, at this write; read after the writer
        /// wait, so a later write reads it again. Upgrades with Contracted absent, without Contracted's
        /// note seams (<paramref name="hasNoteOwner"/> false: it holds none of these lines to write), and
        /// when Contracted's writer is not pending and its report is not on the live HUD.
        /// ContractedPending while its writer is pending. Contracted while its report is applied, in
        /// full cap, without the applied member, and when that member throws (one Warning per session).
        /// </summary>
        internal RowWriter DecideRowWriter(bool hasNoteOwner)
        {
            Mode mode = Resolve();
            if (mode == Mode.Absent || !hasNoteOwner)
                return RowWriter.Upgrades;
            if (mode != Mode.Bound)
                return RowWriter.Contracted;
            if (IsPending())
                return RowWriter.ContractedPending;
            if (_isReportApplied == null)
                return RowWriter.Contracted;

            try
            {
                return _isReportApplied() ? RowWriter.Contracted : RowWriter.Upgrades;
            }
            catch (Exception ex)
            {
                if (!_appliedFailureWarned)
                {
                    _appliedFailureWarned = true;
                    _warn($"[Y4NGZUpgrades.Progression] {_label()} failed to report whether its performance report is "
                        + "applied; the crewmates' XP lines on the round-end report are left to it.");
                    _debug("[Y4NGZUpgrades.Progression] Report-applied member exception: " + ex);
                }

                return RowWriter.Contracted;
            }
        }

        private Mode Resolve()
        {
            if (_mode != Mode.Unresolved)
                return _mode;

            if (!_contractedLoaded())
                return _mode = Mode.Absent;

            string problem;
            bool protocolMismatch = false;
            try
            {
                problem = Bind(_findPresenter(), out protocolMismatch);
            }
            catch (Exception ex)
            {
                problem = "binding threw " + ex;
            }

            if (problem == null)
                return _mode = Mode.Bound;

            _mode = Mode.FullCap;
            if (protocolMismatch)
            {
                _warn($"[Progression] {_label()} performance-report protocol is {problem}, Y4NGZUpgrades supports "
                    + $"{SupportedProtocolVersion}; {FullCapLoss}");
                return _mode;
            }

            _warn($"[Progression] {_label()} does not offer the performance-report writer state Y4NGZUpgrades "
                + $"waits on; {FullCapLoss}");
            _debug("[Progression] Report-writer bind: " + problem + ".");
            return _mode;
        }

        /// <summary>
        /// Binds the probe. Null when bound; otherwise what is wrong, which is the protocol found when
        /// <paramref name="protocolMismatch"/> is set.
        /// </summary>
        private string Bind(Type presenter, out bool protocolMismatch)
        {
            protocolMismatch = false;
            if (presenter == null)
                return "PerformanceReportXpPresenter not found";

            FieldInfo version = presenter.GetField("ProtocolVersion", BindingFlags.Public | BindingFlags.Static);
            if (version == null)
                return "PerformanceReportXpPresenter.ProtocolVersion not found";

            if (!version.IsLiteral || !(version.GetRawConstantValue() is int protocol))
            {
                protocolMismatch = true;
                return "not an int constant";
            }

            if (protocol != SupportedProtocolVersion)
            {
                protocolMismatch = true;
                return protocol.ToString(CultureInfo.InvariantCulture);
            }

            MethodInfo probe = presenter.GetMethod(
                "IsReportWritePending",
                BindingFlags.Public | BindingFlags.Static,
                null,
                Type.EmptyTypes,
                null);
            if (probe == null || probe.ReturnType != typeof(bool))
                return "PerformanceReportXpPresenter.IsReportWritePending is missing or not public static bool()";

            _isWritePending = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), probe);

            // Optional: anything but a public static bool() is missing.
            MethodInfo applied = presenter.GetMethod(
                "IsReportApplied",
                BindingFlags.Public | BindingFlags.Static,
                null,
                Type.EmptyTypes,
                null);
            _isReportApplied = applied != null && applied.ReturnType == typeof(bool)
                ? (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), applied)
                : null;
            return null;
        }
    }
}
