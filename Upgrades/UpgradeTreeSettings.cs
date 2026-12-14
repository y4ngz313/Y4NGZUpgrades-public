using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>One catalog row's tree settings and prices, as one catalog pass used them (#806).</summary>
    internal sealed class UpgradeRowSettings
    {
        internal const int MaxRequires = 32;
        internal const int MaxLevelPrices = 64;
        internal const int MaxPrice = 999;

        /// <summary>
        /// Prices are clamped to 0..999 and the lists capped to what the wire form carries, so a
        /// host's own catalog pass uses exactly what it sends.
        /// </summary>
        internal UpgradeRowSettings(UpgradeTree tree, IReadOnlyList<string> requires, int unlockPrice, IReadOnlyList<int> levelPrices)
        {
            Tree = tree;
            int requireCount = Math.Min(MaxRequires, requires?.Count ?? 0);
            var copiedRequires = new string[requireCount];
            for (int i = 0; i < requireCount; i++)
                copiedRequires[i] = requires[i] ?? string.Empty;
            Requires = copiedRequires;

            UnlockPrice = ClampPrice(unlockPrice);
            int levelCount = Math.Min(MaxLevelPrices, levelPrices?.Count ?? 0);
            var copiedLevels = new int[levelCount];
            for (int i = 0; i < levelCount; i++)
                copiedLevels[i] = ClampPrice(levelPrices[i]);
            LevelPrices = copiedLevels;
        }

        internal UpgradeTree Tree { get; }

        /// <summary>The parsed Requires setting, in listed order.</summary>
        internal string[] Requires { get; }

        /// <summary>`Prices - Unlock Cost`: the first rank's price, which also sets the tier.</summary>
        internal int UnlockPrice { get; }

        /// <summary>`Prices - Level N Cost` for N = 2 and up.</summary>
        internal int[] LevelPrices { get; }

        internal bool ContentEquals(UpgradeRowSettings other)
        {
            if (other == null)
                return false;
            if (Tree != other.Tree || UnlockPrice != other.UnlockPrice)
                return false;
            if (Requires.Length != other.Requires.Length || LevelPrices.Length != other.LevelPrices.Length)
                return false;

            for (int i = 0; i < Requires.Length; i++)
            {
                if (!string.Equals(Requires[i], other.Requires[i], StringComparison.Ordinal))
                    return false;
            }

            for (int i = 0; i < LevelPrices.Length; i++)
            {
                if (LevelPrices[i] != other.LevelPrices[i])
                    return false;
            }

            return true;
        }

        internal static int ClampPrice(int price)
        {
            return Math.Max(0, Math.Min(MaxPrice, price));
        }
    }

    /// <summary>
    /// The settings one catalog pass ran on (#806): the LGU layout and every catalog row's Tree,
    /// Requires and prices. In a lobby the host's snapshot is what every player's catalog uses;
    /// it travels in the versioned binary form below and is never written to anyone's config.
    ///
    /// Unity-free on purpose: the deterministic checks round-trip this exact codec.
    /// </summary>
    internal sealed class UpgradeTreeSettings
    {
        internal const byte FormatVersion = 1;
        internal const int MaxRows = 512;
        internal const int MaxIdLength = UpgradeTreeRules.MaxIdLength;

        private readonly List<string> _order;
        private readonly Dictionary<string, UpgradeRowSettings> _rows;

        /// <summary>The first row for an id wins; the order given is the order encoded.</summary>
        internal UpgradeTreeSettings(
            LguUpgradeLayout layout,
            IEnumerable<KeyValuePair<string, UpgradeRowSettings>> rows)
        {
            Layout = layout;
            _order = new List<string>();
            _rows = new Dictionary<string, UpgradeRowSettings>(StringComparer.OrdinalIgnoreCase);
            if (rows == null)
                return;

            foreach (KeyValuePair<string, UpgradeRowSettings> row in rows)
            {
                if (string.IsNullOrEmpty(row.Key) || row.Value == null || _rows.ContainsKey(row.Key))
                    continue;

                _order.Add(row.Key);
                _rows.Add(row.Key, row.Value);
            }
        }

        internal LguUpgradeLayout Layout { get; }

        /// <summary>Every catalog row, keyed by id (ignore-case).</summary>
        internal IReadOnlyDictionary<string, UpgradeRowSettings> Rows => _rows;

        internal bool ContentEquals(UpgradeTreeSettings other)
        {
            if (other == null)
                return false;
            if (Layout != other.Layout || _rows.Count != other._rows.Count)
                return false;

            foreach (KeyValuePair<string, UpgradeRowSettings> row in _rows)
            {
                if (!other._rows.TryGetValue(row.Key, out UpgradeRowSettings theirs)
                    || !row.Value.ContentEquals(theirs))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Wire form v1, little-endian: byte version; byte layout; ushort rowCount; then per row
        /// string id; byte tree; byte requiresCount; string[] requires; ushort unlockPrice;
        /// byte levelCount; ushort[] levelPrices. Strings are length-prefixed UTF-8.
        /// </summary>
        internal byte[] Encode()
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
                {
                    int rowCount = Math.Min(MaxRows, _order.Count);
                    writer.Write(FormatVersion);
                    writer.Write((byte)Layout);
                    writer.Write((ushort)rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        string id = _order[i];
                        UpgradeRowSettings row = _rows[id];
                        writer.Write(id);
                        writer.Write((byte)row.Tree);
                        writer.Write((byte)row.Requires.Length);
                        for (int r = 0; r < row.Requires.Length; r++)
                            writer.Write(row.Requires[r]);
                        writer.Write((ushort)row.UnlockPrice);
                        writer.Write((byte)row.LevelPrices.Length);
                        for (int l = 0; l < row.LevelPrices.Length; l++)
                            writer.Write((ushort)row.LevelPrices[l]);
                    }
                }

                return stream.ToArray();
            }
        }

        /// <summary>
        /// Reads wire form v1. Any other version, an undefined layout or tree, more than 512 rows,
        /// 32 requirements or 64 level prices, or an id (row or requirement) that is not 1-64
        /// lower-case letters, digits and underscores rejects the whole snapshot. An id's declared
        /// length is checked against that cap and the bytes left before it is read, so a hostile
        /// length allocates nothing. Prices are clamped to 0..999 and trailing bytes are ignored.
        /// </summary>
        internal static bool TryDecode(byte[] data, out UpgradeTreeSettings settings, out string error)
        {
            settings = null;
            error = null;
            if (data == null || data.Length == 0)
            {
                error = "the snapshot is empty";
                return false;
            }

            try
            {
                using (var stream = new MemoryStream(data, writable: false))
                using (var reader = new BinaryReader(stream, Encoding.UTF8))
                {
                    byte version = reader.ReadByte();
                    if (version != FormatVersion)
                    {
                        error = $"unsupported snapshot version {version}";
                        return false;
                    }

                    byte layoutByte = reader.ReadByte();
                    if (!Enum.IsDefined(typeof(LguUpgradeLayout), (int)layoutByte))
                    {
                        error = $"undefined layout {layoutByte}";
                        return false;
                    }

                    int rowCount = reader.ReadUInt16();
                    if (rowCount > MaxRows)
                    {
                        error = $"{rowCount} rows is more than {MaxRows}";
                        return false;
                    }

                    var rows = new List<KeyValuePair<string, UpgradeRowSettings>>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        if (!TryReadWireId(reader, out string id))
                        {
                            error = $"row {i} has an invalid id";
                            return false;
                        }

                        byte treeByte = reader.ReadByte();
                        if (treeByte > (byte)UpgradeTree.General
                            && !(layoutByte == (byte)LguUpgradeLayout.SingleTree && treeByte == (byte)UpgradeTree.Single))
                        {
                            error = $"{id} has undefined tree {treeByte}";
                            return false;
                        }

                        int requiresCount = reader.ReadByte();
                        if (requiresCount > UpgradeRowSettings.MaxRequires)
                        {
                            error = $"{id} lists {requiresCount} requirements, more than {UpgradeRowSettings.MaxRequires}";
                            return false;
                        }

                        var requires = new string[requiresCount];
                        for (int r = 0; r < requiresCount; r++)
                        {
                            if (!TryReadWireId(reader, out string requirement))
                            {
                                error = $"{id} lists an invalid requirement id";
                                return false;
                            }
                            requires[r] = requirement;
                        }

                        int unlockPrice = reader.ReadUInt16();
                        int levelCount = reader.ReadByte();
                        if (levelCount > UpgradeRowSettings.MaxLevelPrices)
                        {
                            error = $"{id} has {levelCount} level prices, more than {UpgradeRowSettings.MaxLevelPrices}";
                            return false;
                        }

                        var levelPrices = new int[levelCount];
                        for (int l = 0; l < levelCount; l++)
                            levelPrices[l] = reader.ReadUInt16();

                        rows.Add(new KeyValuePair<string, UpgradeRowSettings>(
                            id,
                            new UpgradeRowSettings((UpgradeTree)treeByte, requires, unlockPrice, levelPrices)));
                    }

                    settings = new UpgradeTreeSettings((LguUpgradeLayout)layoutByte, rows);
                    return true;
                }
            }
            catch (Exception exception)
            {
                settings = null;
                error = exception.Message;
                return false;
            }
        }

        /// <summary>
        /// Reads one id as <see cref="BinaryWriter.Write(string)"/> wrote it: a length prefix, then
        /// UTF-8 bytes. An id is 1-64 ASCII characters, so its prefix is the single byte 1..64; any
        /// other first byte (a longer string's prefix included) is rejected before a byte of the
        /// string is read or allocated, as is a length that runs past the end of the data.
        /// </summary>
        private static bool TryReadWireId(BinaryReader reader, out string id)
        {
            id = null;
            int length = reader.ReadByte();
            Stream stream = reader.BaseStream;
            if (length < 1 || length > MaxIdLength || length > stream.Length - stream.Position)
                return false;

            string value = Encoding.UTF8.GetString(reader.ReadBytes(length));
            if (!UpgradeTreeRules.IsIdForm(value))
                return false;

            id = value;
            return true;
        }
    }
}
