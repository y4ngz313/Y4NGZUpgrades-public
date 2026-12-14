using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

/// <summary>
/// What a suit picture was rendered for: the appearance signature the menu compares
/// (<see cref="CosmeticStateSnapshot.Signature"/>) and the backdrop colour the render cleared to,
/// as 8-bit RGB.
/// </summary>
internal readonly struct SuitPictureKey : IEquatable<SuitPictureKey>
{
    internal readonly string Signature;
    internal readonly int Backdrop;

    internal SuitPictureKey(string signature, float r, float g, float b)
    {
        Signature = signature ?? string.Empty;
        Backdrop = (Channel(r) << 16) | (Channel(g) << 8) | Channel(b);
    }

    public bool Equals(SuitPictureKey other) =>
        Backdrop == other.Backdrop && string.Equals(Signature, other.Signature, StringComparison.Ordinal);

    public override bool Equals(object obj) => obj is SuitPictureKey other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Signature ?? string.Empty) * 31 + Backdrop;

    private static int Channel(float value)
    {
        if (!(value > 0f)) return 0;
        if (value >= 1f) return 255;
        return (int)Math.Round(value * 255f, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// Unity-free bookkeeping of the suit card pictures: one picture per suit id, the bound cards that
/// show them, which picture is due (none yet, or rendered for another key), at most one render per
/// frame, and the timing of one run of renders. A picture whose key changed stays shown until its
/// re-render replaces it.
/// </summary>
internal sealed class SuitPictureCache<TPicture, TSlot> where TPicture : class
{
    private sealed class Entry
    {
        internal TPicture Picture;
        internal SuitPictureKey Key;
    }

    private readonly Dictionary<int, Entry> _entries = new Dictionary<int, Entry>();
    private readonly List<(int suitId, TSlot slot)> _slots = new List<(int suitId, TSlot slot)>();
    private int _lastTakenFrame = int.MinValue;
    private bool _idle = true;
    private int _runRenders;
    private int _runFirstFrame;
    private int _runLastFrame;
    private double _runFrameMs;
    private double _runMaxFrameMs;

    internal int SlotCount => _slots.Count;

    /// <summary>A bound card that shows the picture of <paramref name="suitId"/>.</summary>
    internal void Register(int suitId, TSlot slot) => _slots.Add((suitId, slot));

    internal void ClearSlots() => _slots.Clear();

    /// <summary>The picture a card shows: once rendered it stays shown, stale or not, until released.</summary>
    internal bool TryGetShown(int suitId, out TPicture picture)
    {
        picture = _entries.TryGetValue(suitId, out Entry entry) ? entry.Picture : null;
        return picture != null;
    }

    internal bool IsDue(int suitId, in SuitPictureKey key) =>
        !_entries.TryGetValue(suitId, out Entry entry) || !entry.Key.Equals(key);

    /// <summary>
    /// The first live bound card, in bind order, whose picture is due for the key <paramref name="keyOf"/>
    /// reads off it; at most one per frame. A card <paramref name="isLive"/> rejects (destroyed or hidden)
    /// is skipped before its key is read and is never due; idle means no live card is due.
    /// </summary>
    internal bool TryTakeDue(
        int frame,
        Func<TSlot, bool> isLive,
        Func<TSlot, SuitPictureKey> keyOf,
        out int suitId,
        out TSlot slot,
        out SuitPictureKey key)
    {
        suitId = -1;
        slot = default;
        key = default;
        if (frame == _lastTakenFrame)
            return false;

        for (int i = 0; i < _slots.Count; i++)
        {
            if (!isLive(_slots[i].slot))
                continue;

            SuitPictureKey slotKey = keyOf(_slots[i].slot);
            if (!IsDue(_slots[i].suitId, in slotKey))
                continue;

            _lastTakenFrame = frame;
            _idle = false;
            suitId = _slots[i].suitId;
            slot = _slots[i].slot;
            key = slotKey;
            return true;
        }

        _idle = true;
        return false;
    }

    /// <summary>
    /// Records one render for <paramref name="key"/>: <paramref name="picture"/> is what the suit's cards
    /// show from now on (the previous picture when the render failed, so a failure waits for the next
    /// key change instead of retrying every frame).
    /// </summary>
    internal void Store(int suitId, TPicture picture, in SuitPictureKey key, double milliseconds, int frame)
    {
        if (!_entries.TryGetValue(suitId, out Entry entry))
        {
            entry = new Entry();
            _entries[suitId] = entry;
        }
        entry.Picture = picture;
        entry.Key = key;

        if (_runRenders == 0)
        {
            _runFirstFrame = frame;
            _runLastFrame = frame;
            _runFrameMs = 0d;
            _runMaxFrameMs = 0d;
        }
        if (frame != _runLastFrame)
            _runFrameMs = 0d;
        _runRenders++;
        _runLastFrame = frame;
        _runFrameMs += milliseconds;
        _runMaxFrameMs = Math.Max(_runMaxFrameMs, _runFrameMs);
    }

    /// <summary>
    /// Once nothing is due after a run of renders: how many renders it took, over how many frames, and
    /// the most milliseconds spent in one frame. Reports each run once.
    /// </summary>
    internal bool TryTakeFinishedRun(out int renders, out int frames, out double maxFrameMs)
    {
        renders = _runRenders;
        frames = _runRenders > 0 ? _runLastFrame - _runFirstFrame + 1 : 0;
        maxFrameMs = _runMaxFrameMs;
        if (!_idle || _runRenders == 0)
            return false;

        _runRenders = 0;
        return true;
    }

    /// <summary>Hands every picture to <paramref name="release"/> and forgets pictures and cards.</summary>
    internal void ReleaseAll(Action<TPicture> release)
    {
        foreach (Entry entry in _entries.Values)
        {
            if (entry.Picture != null)
                release(entry.Picture);
        }
        _entries.Clear();
        _slots.Clear();
        _lastTakenFrame = int.MinValue;
        _idle = true;
        _runRenders = 0;
    }
}
