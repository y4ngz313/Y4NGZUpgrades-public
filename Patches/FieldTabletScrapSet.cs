using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Patches
{
    // Unity-free membership rule for the OPS tablet's scrap set (#806). The explicit sweep
    // (BeginSweep, then Add per found item) makes the set live; while live, an item that appears
    // later (a GrabbableObject.Start hook on every peer) is added with the same Add call. Add
    // before the first sweep or after a Clear is ignored, so nothing is held across rounds, a
    // disconnect or a destroy: every one of those calls Clear. A list and a hash set are kept
    // side by side, so an item the sweep found that then runs Start is never counted twice, and
    // both buffers are reused (no allocation once they have grown).
    internal sealed class FieldTabletScrapSet<T> where T : class
    {
        private readonly List<T> _items;
        private readonly HashSet<T> _members;

        public FieldTabletScrapSet(int capacity)
        {
            _items = new List<T>(capacity);
            _members = new HashSet<T>();
        }

        public bool Live { get; private set; }

        public int Count => _items.Count;

        // Drops the previous membership and goes live; the sweep then Adds each qualifying item.
        public void BeginSweep()
        {
            _items.Clear();
            _members.Clear();
            Live = true;
        }

        // Back to the not-live state with nothing held.
        public void Clear()
        {
            _items.Clear();
            _members.Clear();
            Live = false;
        }

        // True when the item was newly added. Ignored (false) when not live, null or already present.
        public bool Add(T item)
        {
            if (!Live || item == null || !_members.Add(item))
                return false;
            _items.Add(item);
            return true;
        }

        // Sum of value(item) over the members. Members for which isGone is true (destroyed) are
        // dropped here, so the set stays bounded within a round. Order is not preserved.
        public int Sum(Func<T, int> value, Func<T, bool> isGone)
        {
            int total = 0;
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                T item = _items[i];
                if (isGone(item))
                {
                    _members.Remove(item);
                    int last = _items.Count - 1;
                    _items[i] = _items[last];
                    _items.RemoveAt(last);
                    continue;
                }
                total += value(item);
            }
            return total;
        }
    }
}
