using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// The stock settings of every label a report pass restyled, kept until the report is over.
    /// A label is captured the first time it is seen and never again, so a second pass over the
    /// same label keeps the values it had before anything restyled it. Unity-free: the label's
    /// read, write and destroyed-object test are delegates, so the checks project exercises the
    /// shipped record without an engine.
    /// </summary>
    internal sealed class ReportNoteSlotStock<TLabel, TSettings> where TLabel : class
    {
        private readonly Func<TLabel, TSettings> _read;
        private readonly Action<TLabel, TSettings> _write;
        private readonly Func<TLabel, bool> _isAlive;
        private readonly Dictionary<TLabel, TSettings> _stock =
            new Dictionary<TLabel, TSettings>(ReferenceComparer.Instance);

        internal ReportNoteSlotStock(
            Func<TLabel, TSettings> read,
            Action<TLabel, TSettings> write,
            Func<TLabel, bool> isAlive)
        {
            _read = read;
            _write = write;
            _isAlive = isAlive;
        }

        /// <summary>Records the label's settings unless this round already did, or it is dead.</summary>
        internal void Capture(TLabel label)
        {
            if (label == null || !_isAlive(label) || _stock.ContainsKey(label))
                return;

            _stock.Add(label, _read(label));
        }

        /// <summary>Writes every live captured label back and empties the record; returns how many it wrote.</summary>
        internal int Restore()
        {
            int written = 0;
            foreach (KeyValuePair<TLabel, TSettings> entry in _stock)
            {
                if (!_isAlive(entry.Key))
                    continue;

                _write(entry.Key, entry.Value);
                written++;
            }

            _stock.Clear();
            return written;
        }

        /// <summary>Empties the record without writing: the labels are gone.</summary>
        internal void Forget()
        {
            _stock.Clear();
        }

        private sealed class ReferenceComparer : IEqualityComparer<TLabel>
        {
            internal static readonly ReferenceComparer Instance = new ReferenceComparer();

            public bool Equals(TLabel x, TLabel y)
            {
                return ReferenceEquals(x, y);
            }

            public int GetHashCode(TLabel obj)
            {
                return RuntimeHelpers.GetHashCode(obj);
            }
        }
    }
}
