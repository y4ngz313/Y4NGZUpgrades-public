using System;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// #806 S6a: this client's device-disable and door-toggle requests still waiting for the host,
    /// and the rule that matches a host reply to one of them. Unity-free, so
    /// <c>verification/FieldTabletChecks</c> drives it; <c>FieldTabletDeviceNet</c> keeps each
    /// request's device reference at the same slot index.
    ///
    /// A fixed set of slots: no allocation per request. A request is only tracked in a free slot,
    /// so a waiting request is never overwritten; with every slot live the request is refused.
    /// A reply counts only once, only for the live request with its seq and action.
    /// </summary>
    internal sealed class FieldTabletRequestRing
    {
        internal const int Slots = 4;
        // An older host never answers, so a request older than this (unscaled seconds) is stale:
        // its slot is free again and a reply to it no longer matches. A real reply comes back
        // within a round trip. At exactly this age a request is still live.
        internal const float OutstandingStaleSeconds = 30f;

        // Seq 0 marks an empty slot: the seq rides back in the result's count byte, so it runs
        // 1..255 and wraps.
        private struct Slot
        {
            internal byte Seq;
            internal byte Action;
            internal float SentAt;
        }

        private readonly Slot[] _slots = new Slot[Slots];
        // Clear leaves it alone, so a request after a lifecycle reset cannot reuse a number still
        // in flight.
        private byte _lastIssuedSeq;

        /// <summary>An empty slot first, else one whose request went stale; -1 while every slot
        /// holds a live request.</summary>
        internal int FindFreeSlot(float now)
        {
            int stale = -1;
            for (int i = 0; i < Slots; i++)
            {
                if (_slots[i].Seq == 0)
                    return i;
                if (stale < 0 && !IsLive(i, now))
                    stale = i;
            }
            return stale;
        }

        /// <summary>Next number in 1..255 that no slot holds, so a reply can only ever match one
        /// request.</summary>
        internal byte NextSeq()
        {
            while (true)
            {
                _lastIssuedSeq = _lastIssuedSeq == byte.MaxValue ? (byte)1 : (byte)(_lastIssuedSeq + 1);
                if (!Holds(_lastIssuedSeq))
                    return _lastIssuedSeq;
            }
        }

        /// <summary>Records a sent request in a slot <see cref="FindFreeSlot"/> returned.</summary>
        internal void Track(int slot, byte seq, byte action, float now)
        {
            _slots[slot] = new Slot { Seq = seq, Action = action, SentAt = now };
        }

        /// <summary>
        /// The slot of the live request this reply answers: same seq and action, sent at most
        /// <see cref="OutstandingStaleSeconds"/> ago. The slot is emptied, so the same reply never
        /// matches twice. False for seq 0, an unknown seq, another action, a stale request, a
        /// duplicate or a reply to a request a reset cleared; the ring is then unchanged.
        /// </summary>
        internal bool TryMatch(byte seq, byte action, float now, out int slot)
        {
            if (seq != 0)
            {
                for (int i = 0; i < Slots; i++)
                {
                    if (_slots[i].Seq != seq || _slots[i].Action != action || !IsLive(i, now))
                        continue;
                    _slots[i] = default;
                    slot = i;
                    return true;
                }
            }
            slot = -1;
            return false;
        }

        /// <summary>Lifecycle reset: every waiting request is forgotten; the seq counter carries on.</summary>
        internal void Clear()
        {
            Array.Clear(_slots, 0, Slots);
        }

        private bool IsLive(int i, float now)
        {
            return _slots[i].Seq != 0 && now - _slots[i].SentAt <= OutstandingStaleSeconds;
        }

        private bool Holds(byte seq)
        {
            for (int i = 0; i < Slots; i++)
            {
                if (_slots[i].Seq == seq)
                    return true;
            }
            return false;
        }
    }
}
