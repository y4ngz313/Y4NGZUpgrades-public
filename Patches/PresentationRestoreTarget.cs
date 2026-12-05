// The value a slide or mantle puts back on a first-person renderer property it overrides.
// No Unity or game types; compile-linked into verification/ArmVisibilityChecks.
using System;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>How a <see cref="PresentationRestoreTarget{T}"/> treats another owner's write during the session.</summary>
    internal enum PresentationRestoreRule
    {
        /// <summary>Any different value another owner writes during the session becomes the value to put back.</summary>
        LastOutsideWrite,

        /// <summary>
        /// As <see cref="LastOutsideWrite"/>, but an outside value the session then writes over counts only if it is
        /// there again at the end; otherwise the end puts back the value it replaced, so an owner that let go unseen
        /// never leaves its value behind.
        /// </summary>
        OutsideWriteWhileHeld,
    }

    /// <summary>
    /// The value a slide or mantle puts back on one first-person renderer property it overrides. It starts as the
    /// value found at begin; a different value another owner writes while the session runs replaces it, so the end
    /// hands the property back to the owner that wrote last instead of a begin value that owner has since released.
    /// The rule decides whether such a value still counts once the session has written over it. A write equal to the
    /// value this session last left there cannot be seen.
    /// </summary>
    internal struct PresentationRestoreTarget<T> where T : struct, IEquatable<T>
    {
        private readonly PresentationRestoreRule _rule;
        private T _restore;
        private T _replaced;
        private T _lastLeft;
        private bool _restoreIsOutside;
        private bool _restoreWrittenOver;

        internal PresentationRestoreTarget(T found, PresentationRestoreRule rule)
        {
            _rule = rule;
            _restore = found;
            _replaced = found;
            _lastLeft = found;
            _restoreIsOutside = false;
            _restoreWrittenOver = false;
        }

        /// <summary>The session leaves the property alone this pass.</summary>
        internal void Observe(T current)
        {
            if (current.Equals(_lastLeft))
                return;

            // An outside value this session wrote over never becomes the value to fall back to.
            if (!_restoreWrittenOver)
                _replaced = _restore;
            _restore = current;
            _lastLeft = current;
            _restoreIsOutside = true;
            _restoreWrittenOver = false;
        }

        /// <summary>The session writes <paramref name="value"/> over <paramref name="current"/>; returns the value to write.</summary>
        internal T Apply(T current, T value)
        {
            Observe(current);
            if (_rule == PresentationRestoreRule.OutsideWriteWhileHeld && _restoreIsOutside && !value.Equals(_restore))
                _restoreWrittenOver = true;
            _lastLeft = value;
            return value;
        }

        /// <summary>The session ends; returns the value to put back.</summary>
        internal T End(T current)
        {
            Observe(current);
            return _restoreWrittenOver ? _replaced : _restore;
        }
    }
}
