using System;
using System.Globalization;
using System.Reflection;

namespace Y4NGZUpgrades.UITheme
{
    /// <summary>
    /// Name-only bridge to Y4NGZCore's <c>HudRoundEndRank</c> protocol 1 (#1523). This plugin
    /// replaces vanilla's <c>HUDManager.SetPlayerLevel</c>, so Core's own round-end rank capture never
    /// runs; each peer publishes its own finalized round here instead, for a themed round-end card,
    /// and, through Core's optional <c>PublishLevel</c>, the level its own XP bar shows.
    /// Client-local presentation only: nothing is networked, and Core empties the entry at its round
    /// boundaries. Core is reached by reflection only and never referenced: without Core the bridge
    /// is inert and logs one Info line; a Core older than the type, speaking another protocol or
    /// missing Publish or Clear logs one warning; a Core without a <c>PublishLevel(int, int, int)</c>
    /// gets no level feed and logs nothing. A throwing Publish or Clear logs one warning and leaves
    /// both inert until <see cref="Shutdown"/>; a <c>PublishLevel</c> that throws when bound or
    /// when called logs one warning and stops only the level feed. Members resolve once per
    /// lifetime. No Unity type is named here, so the net8 checks compile this file.
    /// </summary>
    internal static class RoundEndRankBridge
    {
        private const string CoreTypeName = "Y4NGZCompany.Experience.UITheme.HudRoundEndRank, Y4NGZCore";
        internal const int SupportedProtocolVersion = 1;

        private static readonly Func<string, Type> DefaultTypeResolver =
            typeName => Type.GetType(typeName, throwOnError: false);

        private static readonly Type[] PublishParameters =
            { typeof(int), typeof(int), typeof(string), typeof(int), typeof(bool) };

        private static readonly Type[] PublishLevelParameters = { typeof(int), typeof(int), typeof(int) };

        private static bool _resolved;
        private static MethodInfo _publish;
        private static MethodInfo _clear;
        private static Action<int, int, int> _publishLevel;

        /// <summary>Test seam: resolves an assembly-qualified type name, or returns null.</summary>
        internal static Func<string, Type> TypeResolver = DefaultTypeResolver;

        /// <summary>Log seams; the plugin host points them at its logger.</summary>
        internal static Action<string> Info;
        internal static Action<string> Warn;

        /// <summary>True while Core's protocol-1 store is bound. Resolves once per lifetime, on first use.</summary>
        internal static bool Available => Resolve();

        /// <summary>
        /// The round-end entry for a finalized round, worded like the terminal's rank line: the next
        /// rank and the XP left to it (clamped at 0), or no next rank and -1 on the last rank.
        /// <paramref name="vanillaTier"/> passes through as the tier the XP page shows.
        /// </summary>
        internal static RoundEndRankEntry Describe(
            int gain,
            int newXp,
            int newRankIndex,
            int ranksGained,
            int vanillaTier,
            int rankCount,
            Func<int, string> rankName,
            Func<int, int> rankEndXp)
        {
            bool last = newRankIndex >= rankCount - 1;
            return new RoundEndRankEntry(
                gain,
                vanillaTier,
                last ? null : rankName(newRankIndex + 1),
                last ? -1 : Math.Max(0, rankEndXp(newRankIndex) - newXp),
                ranksGained > 0);
        }

        /// <summary>States this peer's entry; it shows until <see cref="Clear"/> or Core's round boundary.</summary>
        internal static void Publish(RoundEndRankEntry entry)
        {
            if (!Resolve())
                return;

            Invoke(_publish, new object[] { entry.Gain, entry.Tier, entry.Next, entry.Remaining, entry.Promoted });
        }

        /// <summary>Drops this peer's entry, so Core falls back to vanilla's, if any.</summary>
        internal static void Clear()
        {
            if (!Resolve())
                return;

            Invoke(_clear, null);
        }

        /// <summary>
        /// States the level the XP bar shows when Core has the optional level entry: the 1-based level,
        /// the XP inside it and its width; the last rank has no next one, so both are 0. Called each time
        /// the bar is written, so it allocates nothing.
        /// </summary>
        internal static void PublishLevel(int rankIndex, int rankCount, int xp, int startXp, int endXp)
        {
            Resolve();
            Action<int, int, int> publishLevel = _publishLevel;
            if (publishLevel == null)
                return;

            bool last = rankIndex >= rankCount - 1;
            try
            {
                publishLevel(rankIndex + 1, last ? 0 : xp - startXp, last ? 0 : Math.Max(1, endXp - startXp));
            }
            catch (Exception ex)
            {
                _publishLevel = null;
                Warn?.Invoke("HudRoundEndRank.PublishLevel failed (" + OptionalHudSurfaces.Describe(ex)
                    + "); the round-end level feed is off for this session.");
            }
        }

        /// <summary>Forgets the resolution; the next use resolves again.</summary>
        internal static void Shutdown()
        {
            _publish = null;
            _clear = null;
            _publishLevel = null;
            _resolved = false;
        }

        /// <summary>Test seam: <see cref="Shutdown"/>, then restore the default resolver and drop the log seams.</summary>
        internal static void ResetForTests()
        {
            Shutdown();
            TypeResolver = DefaultTypeResolver;
            Info = null;
            Warn = null;
        }

        private static bool Resolve()
        {
            if (_resolved)
                return _publish != null;

            _resolved = true;
            try
            {
                Func<string, Type> resolve = TypeResolver ?? DefaultTypeResolver;
                Type store = resolve(CoreTypeName);
                if (store == null)
                {
                    if (OptionalHudSurfaces.CoreIsPresent(resolve))
                        Warn?.Invoke(OptionalHudSurfaces.Tag + "Y4NGZCore has no HudRoundEndRank; the round-end rank publish is off; update Y4NGZCore.");
                    else
                        Info?.Invoke(OptionalHudSurfaces.Tag + "Y4NGZCore not found; the round-end rank publish is off.");
                    return false;
                }

                FieldInfo version = store.GetField("ProtocolVersion", BindingFlags.Public | BindingFlags.Static);
                object raw = version == null ? null : version.IsLiteral ? version.GetRawConstantValue() : version.GetValue(null);
                if (!(raw is int protocol) || protocol != SupportedProtocolVersion)
                {
                    string found = raw is int value ? value.ToString(CultureInfo.InvariantCulture)
                        : raw == null ? "<none>" : Convert.ToString(raw, CultureInfo.InvariantCulture);
                    Warn?.Invoke("Y4NGZCore's HudRoundEndRank speaks protocol " + found + ", this plugin expects "
                        + SupportedProtocolVersion + "; the round-end rank publish is off.");
                    return false;
                }

                MethodInfo publish = store.GetMethod(
                    "Publish", BindingFlags.Public | BindingFlags.Static, null, PublishParameters, null);
                MethodInfo clear = store.GetMethod(
                    "Clear", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (publish == null || clear == null)
                {
                    string missing = publish == null ? "Publish(int, int, string, int, bool)" : "Clear()";
                    Warn?.Invoke("Y4NGZCore's HudRoundEndRank has no " + missing + "; the round-end rank publish is off.");
                    return false;
                }

                _publish = publish;
                _clear = clear;

                _publishLevel = BindPublishLevel(store);
                return true;
            }
            catch (Exception ex)
            {
                _publish = null;
                _clear = null;
                Warn?.Invoke("Y4NGZCore's HudRoundEndRank could not be bound (" + OptionalHudSurfaces.Describe(ex)
                    + "); the round-end rank publish is off.");
                return false;
            }
        }

        // Optional: a Core without the level entry, or with another shape, only has no level feed.
        private static Action<int, int, int> BindPublishLevel(Type store)
        {
            try
            {
                MethodInfo publishLevel = store.GetMethod(
                    "PublishLevel", BindingFlags.Public | BindingFlags.Static, null, PublishLevelParameters, null);
                return publishLevel == null
                    ? null
                    : (Action<int, int, int>)Delegate.CreateDelegate(typeof(Action<int, int, int>), publishLevel, false);
            }
            catch (Exception ex)
            {
                Warn?.Invoke("Y4NGZCore's HudRoundEndRank.PublishLevel could not be bound (" + OptionalHudSurfaces.Describe(ex)
                    + "); the round-end level feed is off.");
                return null;
            }
        }

        private static void Invoke(MethodInfo method, object[] arguments)
        {
            try
            {
                method.Invoke(null, arguments);
            }
            catch (Exception ex)
            {
                // Publish and Clear stay off for the rest of this lifetime; the resolution and the level entry stay.
                _publish = null;
                _clear = null;
                Warn?.Invoke("HudRoundEndRank." + method.Name + " failed (" + OptionalHudSurfaces.Describe(ex)
                    + "); the round-end rank publish is off for this session.");
            }
        }
    }

    /// <summary>One peer's round-end rank entry, in the order of Core's <c>HudRoundEndRank.Publish</c>.</summary>
    internal readonly struct RoundEndRankEntry
    {
        internal readonly int Gain;
        internal readonly int Tier;
        internal readonly string Next;
        internal readonly int Remaining;
        internal readonly bool Promoted;

        internal RoundEndRankEntry(int gain, int tier, string next, int remaining, bool promoted)
        {
            Gain = gain;
            Tier = tier;
            Next = next;
            Remaining = remaining;
            Promoted = promoted;
        }
    }
}
