using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>
    /// The coin pop-up's rules over vanilla's scrap pop-up queue (<c>HUDManager.itemsToBeDisplayed</c>),
    /// which real scrap shares. They never clear or reorder the queue: they only find, and on cleanup
    /// remove, the entries <c>owned</c> marks as coin stand-ins. Free of Unity so the checks run them on
    /// plain lists.
    /// </summary>
    internal static class TokenCoinDropOffQueue
    {
        /// <summary>Vanilla's add queues up to 17 entries and silently drops the rest, so the entry was
        /// admitted only when the count rose by one and the entry is last.</summary>
        internal static bool Admitted<T>(IList<T> queue, int countBefore, T entry) where T : class =>
            queue.Count == countBefore + 1 && ReferenceEquals(queue[queue.Count - 1], entry);

        /// <summary>
        /// One display call showed <paramref name="head"/>, the queue's first entry before the call, and
        /// that entry is owned: the box index advanced and the head left the front. A call that cleared
        /// the queue or returned early leaves the index where it was.
        /// </summary>
        internal static bool ServicedOwnedHead<T>(
            IList<T> queueAfter, T head, Predicate<T> owned, int boxIndexBefore, int boxIndexAfter) where T : class =>
            head != null
            && owned(head)
            && boxIndexBefore != boxIndexAfter
            && (queueAfter.Count == 0 || !ReferenceEquals(queueAfter[0], head));

        /// <summary>Moves every entry of <paramref name="owned"/> the queue no longer holds into
        /// <paramref name="released"/> (cleared first); an entry still queued stays owned.</summary>
        internal static void TakeUnqueued<T>(List<T> owned, IList<T> queue, List<T> released) where T : class
        {
            released.Clear();
            for (int i = owned.Count - 1; i >= 0; i--)
            {
                if (Holds(queue, owned[i]))
                    continue;

                released.Add(owned[i]);
                owned.RemoveAt(i);
            }
        }

        /// <summary>Removes every owned entry from the queue; every other entry keeps its order.</summary>
        internal static int RemoveOwned<T>(IList<T> queue, Predicate<T> owned) where T : class
        {
            int removed = 0;
            for (int i = queue.Count - 1; i >= 0; i--)
            {
                T entry = queue[i];
                if (entry == null || !owned(entry))
                    continue;

                queue.RemoveAt(i);
                removed++;
            }
            return removed;
        }

        private static bool Holds<T>(IList<T> queue, T entry) where T : class
        {
            for (int i = 0; i < queue.Count; i++)
            {
                if (ReferenceEquals(queue[i], entry))
                    return true;
            }
            return false;
        }
    }
}
