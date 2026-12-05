using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>
    /// Marks a token coin and carries its kind. It rides on the registered prefab, so every spawner
    /// (the level's scrap roll, a stash, a debug spawn) and every late joiner gets the same coin.
    /// Only the host's copy is ever claimed, by the first accepted collect, just before the host
    /// despawns it.
    /// </summary>
    internal sealed class TokenCoin : MonoBehaviour
    {
        /// <summary>The coin's <see cref="TokenCoinDenomination.Id"/>; serialized so instances keep it.</summary>
        public string DenominationId;

        /// <summary>Host only: an accepted collect owns this coin and it is being despawned.</summary>
        [NonSerialized]
        internal bool Claimed;

        private static readonly List<TokenCoin> Live = new List<TokenCoin>();

        private GrabbableObject _grabbable;
        private Collider _collider;

        internal GrabbableObject Grabbable => _grabbable;

        private void Awake()
        {
            _grabbable = GetComponent<GrabbableObject>();
            _collider = GetComponent<Collider>();
        }

        private void OnEnable() => Live.Add(this);

        private void OnDisable() => Live.Remove(this);

        /// <summary>
        /// The spawned coin <paramref name="player"/> most likely just collected, as this machine sees
        /// it: in front of the player's eye, within the host's reach, and nearest the line of the
        /// player's aim. Another player's machine learns only the picker from the sound message; the
        /// host sends that message before it despawns the coin, so the coin is normally still here
        /// when it arrives. Null when no coin is in front and in reach.
        /// </summary>
        internal static TokenCoin FindAimedAt(PlayerControllerB player)
        {
            Transform eye = player.gameplayCamera != null ? player.gameplayCamera.transform : player.transform;
            Vector3 origin = eye.position;
            Vector3 forward = eye.forward;
            float reach = TokenCoinRules.ReachLimit(player.grabDistance);
            TokenCoin best = null;
            float bestOffset = float.PositiveInfinity;
            for (int i = 0; i < Live.Count; i++)
            {
                TokenCoin coin = Live[i];
                if (coin._grabbable == null || !coin._grabbable.IsSpawned || coin._collider == null)
                    continue;

                Vector3 toCoin = coin._collider.bounds.center - origin;
                float along = Vector3.Dot(forward, toCoin);
                if (along <= 0f || toCoin.sqrMagnitude > reach * reach)
                    continue;

                // Distance from the aim line: a lagging remote aim still favours the near coin it was on.
                float offset = (toCoin - forward * along).sqrMagnitude;
                if (offset < bestOffset)
                {
                    bestOffset = offset;
                    best = coin;
                }
            }
            return best;
        }

        /// <summary>True for a token coin. A component lookup; callers test it after their cheaper clauses.</summary>
        internal static bool Is(GrabbableObject item) => item != null && item.TryGetComponent(out TokenCoin _);

        /// <summary>
        /// A coin never enters a hand, but a grab that some other mod started on it would still run
        /// vanilla's grab coroutine, which throws once the coin it waits on is destroyed and leaves the
        /// player stuck mid-grab. When this coin goes away under the local player's unvalidated grab,
        /// the grab ends here the way vanilla ends an invalidated one; the host's refusal that may
        /// still be on its way only sets the flag the next grab clears.
        /// </summary>
        private void OnDestroy()
        {
            try
            {
                EndLocalGrabOfThisCoin();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.TokenCoins.grab-end", LogScope.Round))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TokenCoins] Ending a grab on a despawned coin failed: {e.Message}; " +
                        "the local player may stay in the grab pose; check other mods that grab items.");
                }
            }
        }

        private void EndLocalGrabOfThisCoin()
        {
            GrabbableObject coin = _grabbable;
            PlayerControllerB local = GameNetworkManager.Instance != null
                ? GameNetworkManager.Instance.localPlayerController
                : null;
            if (local == null
                || ReferenceEquals(coin, null)
                || !ReferenceEquals(local.currentlyGrabbingObject, coin)
                || !local.isGrabbingObjectAnimation
                || local.grabbedObjectValidated)
            {
                return;
            }

            if (local.grabObjectCoroutine != null)
            {
                local.StopCoroutine(local.grabObjectCoroutine);
                local.grabObjectCoroutine = null;
            }

            local.twoHanded = false;
            local.SetSpecialGrabAnimationBool(setTrue: false, coin);
            if (local.currentlyHeldObjectServer != null)
                local.playerBodyAnimator.SetBool("Grab", value: true);
            local.playerBodyAnimator.SetBool("GrabInvalidated", value: true);
            local.carryWeight = Mathf.Clamp(local.carryWeight - (coin.itemProperties.weight - 1f), 1f, 10f);
            if (StartOfRound.Instance != null)
                StartOfRound.Instance.SendChangedWeightEvent();
            local.isGrabbingObjectAnimation = false;
            local.currentlyGrabbingObject = null;
            local.queueDiscardObject = false;
        }
    }
}
