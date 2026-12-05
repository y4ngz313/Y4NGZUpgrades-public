using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Config
{
    internal enum HostXpKind : byte
    {
        Bool = 1,
        Int = 2,
        Float = 3
    }

    /// <summary>One decoded table entry. Bool and int values are held in <see cref="IntValue"/>, floats in <see cref="FloatValue"/>.</summary>
    internal readonly struct HostXpEntry
    {
        internal HostXpEntry(string section, string key, HostXpKind kind, int intValue, float floatValue)
        {
            Section = section;
            Key = key;
            Kind = kind;
            IntValue = intValue;
            FloatValue = floatValue;
        }

        internal string Section { get; }
        internal string Key { get; }
        internal HostXpKind Kind { get; }
        internal int IntValue { get; }
        internal float FloatValue { get; }
    }

    /// <summary>The non-generic face of one priced setting, which <see cref="HostXpTable"/> lists.</summary>
    internal abstract class HostXpSetting
    {
        protected HostXpSetting(string section, string key)
        {
            Section = section;
            Key = key;
        }

        /// <summary>The config section and key this setting is bound to, verbatim.</summary>
        internal string Section { get; }
        internal string Key { get; }
        internal abstract HostXpKind Kind { get; }

        /// <summary>Writes the value in use in the wire form of <see cref="Kind"/>.</summary>
        internal abstract void Write(BinaryWriter writer);

        /// <summary>
        /// Takes the host's value from a decoded entry. False, with nothing changed, when the entry is
        /// skipped: its kind differs, a bool byte is not 0 or 1, or a float is NaN or infinite.
        /// <paramref name="changed"/> reports whether the value in use changed, <paramref name="clamped"/>
        /// whether the host's value lay outside this setting's range and was clamped into it.
        /// </summary>
        internal abstract bool TryUseHost(in HostXpEntry entry, out bool changed, out bool clamped);

        /// <summary>Drops the host's value. True when the value in use changed.</summary>
        internal abstract bool UseOwn();
    }

    /// <summary>
    /// The value the game reads is the host's while a lobby's table is in use, else this player's own,
    /// read live. Nothing here writes a config entry.
    /// </summary>
    internal abstract class HostXpSetting<T> : HostXpSetting where T : struct, IEquatable<T>
    {
        private readonly Func<T> _own;
        private T _host;
        private bool _usingHost;

        protected HostXpSetting(string section, string key, Func<T> own)
            : base(section, key)
        {
            _own = own ?? throw new ArgumentNullException(nameof(own));
        }

        internal T Value => _usingHost ? _host : _own();

        protected abstract T Clamp(T value);

        protected bool Adopt(T value, out bool clamped)
        {
            T before = Value;
            _host = Clamp(value);
            clamped = !_host.Equals(value);
            _usingHost = true;
            return !before.Equals(_host);
        }

        internal sealed override bool UseOwn()
        {
            T before = Value;
            _usingHost = false;
            return !before.Equals(_own());
        }
    }

    internal sealed class HostXpBoolSetting : HostXpSetting<bool>
    {
        internal HostXpBoolSetting(string section, string key, Func<bool> own)
            : base(section, key, own)
        {
        }

        internal override HostXpKind Kind => HostXpKind.Bool;

        protected override bool Clamp(bool value) => value;

        internal override void Write(BinaryWriter writer) => writer.Write((byte)(Value ? 1 : 0));

        internal override bool TryUseHost(in HostXpEntry entry, out bool changed, out bool clamped)
        {
            changed = false;
            clamped = false;
            if (entry.Kind != HostXpKind.Bool || (entry.IntValue != 0 && entry.IntValue != 1))
                return false;
            changed = Adopt(entry.IntValue == 1, out clamped);
            return true;
        }
    }

    internal sealed class HostXpIntSetting : HostXpSetting<int>
    {
        private readonly int _min;
        private readonly int _max;

        internal HostXpIntSetting(string section, string key, Func<int> own, int min, int max)
            : base(section, key, own)
        {
            _min = min;
            _max = max;
        }

        internal override HostXpKind Kind => HostXpKind.Int;

        protected override int Clamp(int value) => Math.Min(_max, Math.Max(_min, value));

        internal override void Write(BinaryWriter writer) => writer.Write(Value);

        internal override bool TryUseHost(in HostXpEntry entry, out bool changed, out bool clamped)
        {
            changed = false;
            clamped = false;
            if (entry.Kind != HostXpKind.Int)
                return false;
            changed = Adopt(entry.IntValue, out clamped);
            return true;
        }
    }

    internal sealed class HostXpFloatSetting : HostXpSetting<float>
    {
        private readonly float _min;
        private readonly float _max;

        internal HostXpFloatSetting(string section, string key, Func<float> own, float min, float max)
            : base(section, key, own)
        {
            _min = min;
            _max = max;
        }

        internal override HostXpKind Kind => HostXpKind.Float;

        protected override float Clamp(float value) => Math.Min(_max, Math.Max(_min, value));

        internal override void Write(BinaryWriter writer) => writer.Write(Value);

        internal override bool TryUseHost(in HostXpEntry entry, out bool changed, out bool clamped)
        {
            changed = false;
            clamped = false;
            if (entry.Kind != HostXpKind.Float || float.IsNaN(entry.FloatValue) || float.IsInfinity(entry.FloatValue))
                return false;
            changed = Adopt(entry.FloatValue, out clamped);
            return true;
        }
    }

    /// <summary>A decoded table not yet matched to local settings.</summary>
    internal sealed class HostXpValues
    {
        private HostXpValues(List<HostXpEntry> entries)
        {
            Entries = entries;
        }

        internal IReadOnlyList<HostXpEntry> Entries { get; }

        /// <summary>Decodes a whole table or rejects all of it: <paramref name="values"/> is null and <paramref name="problem"/> names why.</summary>
        internal static bool TryDecode(byte[] data, out HostXpValues values, out string problem)
        {
            values = null;
            problem = ReadEntries(data, out List<HostXpEntry> entries);
            if (problem != null)
                return false;
            values = new HostXpValues(entries);
            return true;
        }

        private static string ReadEntries(byte[] data, out List<HostXpEntry> entries)
        {
            entries = null;
            if (data == null || data.Length == 0)
                return "empty table";
            if (data.Length > HostXpTable.MaxBytes)
                return "table too large";

            try
            {
                using (var stream = new MemoryStream(data, false))
                using (var reader = new BinaryReader(stream, Encoding.UTF8))
                {
                    if (reader.ReadByte() != HostXpTable.FormatVersion)
                        return "unknown table version";
                    int count = reader.ReadInt32();
                    if (count < 0 || count > data.Length)
                        return "bad entry count";

                    var read = new List<HostXpEntry>(count);
                    var seen = new HashSet<(string, string)>();
                    for (int i = 0; i < count; i++)
                    {
                        string section = reader.ReadString();
                        string key = reader.ReadString();
                        var kind = (HostXpKind)reader.ReadByte();
                        switch (kind)
                        {
                            case HostXpKind.Bool:
                                read.Add(new HostXpEntry(section, key, kind, reader.ReadByte(), 0f));
                                break;
                            case HostXpKind.Int:
                                read.Add(new HostXpEntry(section, key, kind, reader.ReadInt32(), 0f));
                                break;
                            case HostXpKind.Float:
                                read.Add(new HostXpEntry(section, key, kind, 0, reader.ReadSingle()));
                                break;
                            default:
                                return "unknown value kind";
                        }

                        if (!seen.Add((section, key)))
                            return "duplicate key";
                    }

                    if (stream.Position != stream.Length)
                        return "bytes after the last entry";
                    entries = read;
                    return null;
                }
            }
            catch (Exception e) when (e is IOException || e is FormatException || e is ArgumentException)
            {
                return "table ends early";
            }
        }
    }

    /// <summary>
    /// The XP-pricing settings of one player, in registration order. The host sends the value in use of
    /// each; a client applies them in memory for the lobby's lifetime. As the lobby's
    /// <see cref="IHostRules{TSnapshot}"/>, it is moved between this player's own values and the host's
    /// by <c>HostRulesClient</c>; a waiting client prices XP with its own values. Every member runs on the
    /// main thread.
    /// </summary>
    internal sealed class HostXpTable : IHostRules<HostXpValues>
    {
        internal const byte FormatVersion = 1;
        internal const int MaxBytes = 65536;

        /// <summary>Keys of the XP section deliberately left off the wire; a coverage check reads this.</summary>
        internal static readonly IReadOnlyList<(string Section, string Key)> NotSent = Array.Empty<(string Section, string Key)>();

        private readonly List<HostXpSetting> _settings = new List<HostXpSetting>();
        private readonly Dictionary<(string, string), int> _indexByKey = new Dictionary<(string, string), int>();
        private readonly Action<string> _info;
        private readonly Action<string> _warning;
        private readonly Action<string> _debug;

        // Whether this lobby already logged its first host table at Info; later tables log at Debug.
        private bool _announcedHost;

        /// <param name="info">Writes the once-per-lobby receipt of the host's table.</param>
        /// <param name="warning">Writes one line per fallback to this player's own values.</param>
        /// <param name="debug">Writes a later table's receipt.</param>
        internal HostXpTable(Action<string> info, Action<string> warning, Action<string> debug)
        {
            _info = info ?? throw new ArgumentNullException(nameof(info));
            _warning = warning ?? throw new ArgumentNullException(nameof(warning));
            _debug = debug ?? throw new ArgumentNullException(nameof(debug));
        }

        internal IReadOnlyList<HostXpSetting> Settings => _settings;

        /// <summary>Where the values in use come from in the current lobby.</summary>
        internal UpgradeRulesSource Source { get; private set; } = UpgradeRulesSource.Local;

        /// <summary>True while a host's table is in use.</summary>
        internal bool UsingHost { get; private set; }

        /// <summary>How many keys the table in use set.</summary>
        internal int HostKeyCount { get; private set; }

        /// <summary>How many entries the table in use carried that were skipped.</summary>
        internal int SkippedCount { get; private set; }

        /// <summary>How many keys of the table in use were clamped into this player's range.</summary>
        internal int ClampedCount { get; private set; }

        /// <summary>Raised on each change of this player's own values; the host resends on a change.</summary>
        internal int OwnRevision { get; private set; }

        internal void OwnValueChanged() => OwnRevision++;

        /// <summary>A lobby client waits for the host's table; the host and a client with progression off never do.</summary>
        internal static bool WaitsForHost(bool isServer, bool progressionEnabled) => !isServer && progressionEnabled;

        internal HostXpBoolSetting Add(string section, string key, Func<bool> own) =>
            Register(new HostXpBoolSetting(section, key, own));

        internal HostXpIntSetting Add(string section, string key, Func<int> own, int min, int max) =>
            Register(new HostXpIntSetting(section, key, own, min, max));

        internal HostXpFloatSetting Add(string section, string key, Func<float> own, float min, float max) =>
            Register(new HostXpFloatSetting(section, key, own, min, max));

        private T Register<T>(T setting) where T : HostXpSetting
        {
            if (_indexByKey.ContainsKey((setting.Section, setting.Key)))
                throw new ArgumentException("Duplicate XP setting " + setting.Section + " / " + setting.Key);
            _indexByKey.Add((setting.Section, setting.Key), _settings.Count);
            _settings.Add(setting);
            return setting;
        }

        /// <summary>The value in use of every setting, in registration order.</summary>
        internal byte[] Encode()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                writer.Write(FormatVersion);
                writer.Write(_settings.Count);
                foreach (HostXpSetting setting in _settings)
                {
                    writer.Write(setting.Section);
                    writer.Write(setting.Key);
                    writer.Write((byte)setting.Kind);
                    setting.Write(writer);
                }

                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>
        /// Uses the host's values, matched by exact section and key. An unknown key or a skipped entry is
        /// counted in <see cref="SkippedCount"/>, a value clamped into range in <see cref="ClampedCount"/>;
        /// a setting the table did not carry uses its own value. True when any value in use changed or no
        /// host table was in use before.
        /// </summary>
        internal bool Apply(HostXpValues values)
        {
            bool wasUsingHost = UsingHost;
            bool changed = false;
            int keys = 0;
            int skipped = 0;
            int clamped = 0;
            var carried = new bool[_settings.Count];
            foreach (HostXpEntry entry in values.Entries)
            {
                if (_indexByKey.TryGetValue((entry.Section, entry.Key), out int index)
                    && _settings[index].TryUseHost(entry, out bool entryChanged, out bool entryClamped))
                {
                    carried[index] = true;
                    changed |= entryChanged;
                    keys++;
                    if (entryClamped)
                        clamped++;
                }
                else
                {
                    skipped++;
                }
            }

            for (int i = 0; i < _settings.Count; i++)
            {
                if (!carried[i])
                    changed |= _settings[i].UseOwn();
            }

            UsingHost = true;
            HostKeyCount = keys;
            SkippedCount = skipped;
            ClampedCount = clamped;
            return changed || !wasUsingHost;
        }

        /// <summary>Drops every host value. True when a host table was in use or any value in use changed.</summary>
        internal bool UseOwn()
        {
            bool changed = UsingHost;
            foreach (HostXpSetting setting in _settings)
                changed |= setting.UseOwn();
            UsingHost = false;
            HostKeyCount = 0;
            SkippedCount = 0;
            ClampedCount = 0;
            return changed;
        }

        /// <summary>The lobby was left, or a new one starts: this player's own values, and the next host table logs at Info.</summary>
        public void ResetToLocal()
        {
            UseOwn();
            Source = UpgradeRulesSource.Local;
            _announcedHost = false;
        }

        /// <summary>A client joined: it waits for the host's table and prices XP with its own values meanwhile.</summary>
        public void BeginWaitingForHost()
        {
            Source = UpgradeRulesSource.WaitingForHost;
        }

        /// <summary>
        /// The host's table arrived: use it, also after a fallback. Does nothing and returns false for null
        /// or outside a lobby (a table that lands after leaving). Returns whether any value in use changed;
        /// a change logs the counts, at Info the first time in this lobby and at Debug after that.
        /// </summary>
        public bool ApplyHostSnapshot(HostXpValues values)
        {
            if (values == null || Source == UpgradeRulesSource.Local)
                return false;

            bool changed = Apply(values);
            Source = UpgradeRulesSource.Host;
            if (!changed)
                return false;

            string line = "[Y4NGZUpgrades.XpTable] Using the host's XP settings in this lobby (" + HostKeyCount
                          + " keys, " + SkippedCount + " skipped, " + ClampedCount + " clamped).";
            if (_announcedHost)
            {
                _debug(line);
            }
            else
            {
                _announcedHost = true;
                _info(line);
            }
            return true;
        }

        /// <summary>
        /// The host sent nothing usable (no answer, or a table that would not decode): this player's own
        /// values, with one warning per fallback. Does nothing outside a lobby or when already fallen back.
        /// </summary>
        public void FallBackToLocal(string reason)
        {
            if (Source == UpgradeRulesSource.Local || Source == UpgradeRulesSource.LocalFallback)
                return;

            UseOwn();
            Source = UpgradeRulesSource.LocalFallback;
            _warning("[Y4NGZUpgrades.XpTable] The host's XP settings are not in use: " + reason
                     + " This lobby's XP is priced by this player's own [XP Sources] settings; check that the host runs this Y4NGZUpgrades version.");
        }
    }
}
