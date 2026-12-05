using System;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>One coin kind: its DawnLib key, scan and hover name, and the tokens it pays.</summary>
    internal readonly struct TokenCoinDenomination
    {
        internal TokenCoinDenomination(string id, string itemName, int tokens, int defaultSpawnWeight)
        {
            Id = id;
            ItemName = itemName;
            Tokens = tokens;
            DefaultSpawnWeight = defaultSpawnWeight;
        }

        /// <summary>The DawnLib key under <c>y4ngz_upgrades</c>, and the stem of its albedo file.</summary>
        internal string Id { get; }

        internal string ItemName { get; }
        internal int Tokens { get; }
        internal int DefaultSpawnWeight { get; }
    }

    /// <summary>The host's answer to one collect request. Travels as the answer's verdict byte, so
    /// values are appended, never renumbered.</summary>
    internal enum TokenCoinVerdict : byte
    {
        Accepted = 1,
        CoinMissing = 2,
        SenderUnknown = 3,
        SenderNotPlaying = 4,
        AlreadyTaken = 5,
        OutOfReach = 6,
    }

    /// <summary>What the host saw for one collect request. <see cref="TokenCoinNet"/> gathers it from
    /// the live objects so the rules below stay free of Unity and can be checked offline.</summary>
    internal struct TokenCoinFacts
    {
        /// <summary>A spawned NetworkObject carrying a GrabbableObject and a coin marker of a known kind.</summary>
        internal bool CoinFound;

        /// <summary>A controlled player whose <c>actualClientId</c> is the message's sender.</summary>
        internal bool SenderFound;

        internal bool SenderAlive;
        internal bool SenderControlled;

        /// <summary><c>isHeld</c>, <c>isPocketed</c> or <c>isHeldByEnemy</c>: a grab outside the collect path has it.</summary>
        internal bool Held;

        /// <summary>An earlier collect already claimed the coin on the host.</summary>
        internal bool Claimed;

        /// <summary>Host-side distance from the sender's camera to the coin root.</summary>
        internal float Distance;

        /// <summary>The sender's <c>grabDistance</c> as the host sees it.</summary>
        internal float GrabDistance;
    }

    /// <summary>What the host sends the picker: the verdict, the tokens the coin pays and the grant
    /// id the picker's ledger records. A refusal pays nothing and carries no grant id.</summary>
    internal readonly struct TokenCoinAnswer
    {
        internal TokenCoinAnswer(TokenCoinVerdict verdict, int tokens, string grantId)
        {
            Verdict = verdict;
            Tokens = tokens;
            GrantId = grantId ?? string.Empty;
        }

        internal TokenCoinVerdict Verdict { get; }
        internal int Tokens { get; }
        internal string GrantId { get; }
    }

    /// <summary>
    /// Rules for collecting a token coin. The host arbitrates every press: the first valid request
    /// claims the coin, later ones are refused, and the amount always comes from the host's own
    /// coin, never from the request. The picker pays itself once per grant id.
    /// </summary>
    internal static class TokenCoinRules
    {
        internal const string BronzeId = "token_coin_bronze";
        internal const string SilverId = "token_coin_silver";
        internal const string GoldId = "token_coin_gold";

        internal const int DefaultBronzeSpawnWeight = 12;
        internal const int DefaultSilverSpawnWeight = 6;
        internal const int DefaultGoldSpawnWeight = 2;

        internal static readonly TokenCoinDenomination[] Denominations =
        {
            new TokenCoinDenomination(BronzeId, "Bronze Token", 1, DefaultBronzeSpawnWeight),
            new TokenCoinDenomination(SilverId, "Silver Token", 3, DefaultSilverSpawnWeight),
            new TokenCoinDenomination(GoldId, "Gold Token", 5, DefaultGoldSpawnWeight),
        };

        /// <summary>Vanilla <c>PlayerControllerB.grabDistance</c>. Y4NGZUpgrades' reach upgrade
        /// raises it on the owner only, so the host cannot read a remote player's real reach.</summary>
        internal const float VanillaGrabDistance = 5f;

        /// <summary>Covers that upgrade (+3 m at its cap) plus the sender's movement during the
        /// request's flight. The client raycast is the real reach check; this only refuses a
        /// request for a coin across the map.</summary>
        internal const float ReachSlackMeters = 4f;

        /// <summary>Repeat presses inside this window after a request are ignored locally.</summary>
        internal const float DebounceSeconds = 0.2f;

        /// <summary>A request the host has not answered by now is forgotten, so a host without the
        /// handler cannot wedge the local collect path.</summary>
        internal const float PendingTimeoutSeconds = 3f;

        internal const string GrantIdPrefix = "y4ngz_upgrades.token_coin:";

        internal static bool TryGet(string id, out TokenCoinDenomination denomination)
        {
            for (int i = 0; i < Denominations.Length; i++)
            {
                if (string.Equals(Denominations[i].Id, id, StringComparison.Ordinal))
                {
                    denomination = Denominations[i];
                    return true;
                }
            }

            denomination = default;
            return false;
        }

        /// <summary>True for an amount some coin pays.</summary>
        internal static bool IsCoinAmount(int tokens)
        {
            for (int i = 0; i < Denominations.Length; i++)
            {
                if (Denominations[i].Tokens == tokens)
                    return true;
            }

            return false;
        }

        internal static TokenCoinVerdict Judge(TokenCoinFacts facts)
        {
            if (!facts.CoinFound)
                return TokenCoinVerdict.CoinMissing;
            if (!facts.SenderFound)
                return TokenCoinVerdict.SenderUnknown;
            if (!facts.SenderAlive || !facts.SenderControlled)
                return TokenCoinVerdict.SenderNotPlaying;
            if (facts.Held || facts.Claimed)
                return TokenCoinVerdict.AlreadyTaken;
            // Written as !(a <= b) so a NaN distance is refused rather than waved through.
            if (!(facts.Distance <= ReachLimit(facts.GrabDistance)))
                return TokenCoinVerdict.OutOfReach;
            return TokenCoinVerdict.Accepted;
        }

        internal static float ReachLimit(float grabDistance)
        {
            float reach = float.IsNaN(grabDistance) || float.IsInfinity(grabDistance)
                ? VanillaGrabDistance
                : Math.Max(grabDistance, VanillaGrabDistance);
            return reach + ReachSlackMeters;
        }

        /// <summary>
        /// Vanilla's single-item day index after the coin guard: -1, a normal day, when vanilla
        /// picked a coin entry; any other pick, and -1 itself, unchanged.
        /// </summary>
        internal static int SingleItemDayIndex(int pickedIndex, bool pickedIsCoin) =>
            pickedIndex != -1 && pickedIsCoin ? -1 : pickedIndex;

        /// <summary>
        /// The host's answer for a judged request. An accepted request pays the host coin's
        /// <paramref name="hostDenominationId"/> under a grant id built from <paramref name="grant"/>;
        /// a coin of no known kind is answered as missing.
        /// </summary>
        internal static TokenCoinAnswer HostAnswer(TokenCoinVerdict verdict, string hostDenominationId, Guid grant)
        {
            if (verdict != TokenCoinVerdict.Accepted)
                return new TokenCoinAnswer(verdict, 0, string.Empty);
            if (!TryGet(hostDenominationId, out TokenCoinDenomination denomination))
                return new TokenCoinAnswer(TokenCoinVerdict.CoinMissing, 0, string.Empty);
            return new TokenCoinAnswer(TokenCoinVerdict.Accepted, denomination.Tokens, GrantId(grant));
        }

        /// <summary>The picker pays an answer only when the server sent it for the request still
        /// pending under the same save, it accepted the request, and it carries an amount some coin
        /// pays and a well-formed grant id.</summary>
        internal static bool Pays(bool fromServer, TokenCoinAnswerMatch match, TokenCoinAnswer answer)
        {
            return fromServer
                && match == TokenCoinAnswerMatch.Pending
                && answer.Verdict == TokenCoinVerdict.Accepted
                && IsCoinAmount(answer.Tokens)
                && IsGrantId(answer.GrantId);
        }

        internal static string GrantId(Guid grant) => GrantIdPrefix + grant.ToString("N");

        internal static bool IsGrantId(string grantId)
        {
            return grantId != null
                && grantId.Length == GrantIdPrefix.Length + 32
                && grantId.StartsWith(GrantIdPrefix, StringComparison.Ordinal)
                && Guid.TryParseExact(grantId.Substring(GrantIdPrefix.Length), "N", out _);
        }

        /// <summary>The hover line on a coin: <c>Collect Bronze Token (1 token)</c>.</summary>
        internal static string Prompt(TokenCoinDenomination denomination) =>
            $"Collect {denomination.ItemName} ({TokenCount(denomination.Tokens)})";

        /// <summary>The scan node's second line: <c>Worth 3 tokens</c>.</summary>
        internal static string ScanSubText(TokenCoinDenomination denomination) =>
            "Worth " + TokenCount(denomination.Tokens);

        /// <summary>The pop-up's display item name, which Hairline shows as its row: <c>1 Token</c>, <c>3 Tokens</c>.</summary>
        internal static string DropOffItemName(int tokens) => tokens == 1 ? "1 Token" : $"{tokens} Tokens";

        /// <summary>Vanilla's pop-up header in place of "&lt;name&gt; collected!": <c>Gained 3 Tokens</c>.</summary>
        internal static string DropOffHeader(int tokens) => "Gained " + DropOffItemName(tokens);

        /// <summary>The stand-in's scrap value, which Hairline shows as its number (<c>#0003</c>); never
        /// paid or counted anywhere.</summary>
        internal static int DropOffNumber(int tokens) => tokens;

        /// <summary>The config key of a coin's interior spawn weight.</summary>
        internal static string SpawnWeightKey(TokenCoinDenomination denomination) =>
            denomination.ItemName + " Spawn Weight";

        private static string TokenCount(int tokens) => tokens == 1 ? "1 token" : $"{tokens} tokens";
    }

    internal enum TokenCoinBegin
    {
        Started,
        Debounced,
        Busy,
    }

    /// <summary>How an answer from the host relates to the picker's pending request.</summary>
    internal enum TokenCoinAnswerMatch
    {
        /// <summary>The answer is for the pending request, and the save is the one it was sent from.</summary>
        Pending,

        /// <summary>No request is pending for this coin and request number: never sent, already
        /// answered, replaced after its timeout, or cleared.</summary>
        NotPending,

        /// <summary>The request was pending, but the save changed since it was sent.</summary>
        SaveChanged,
    }

    /// <summary>
    /// The local player's single in-flight collect request. One request at a time, a short
    /// debounce against key repeat, and a timeout so an unanswered request cannot block the next.
    /// Each request gets its own number, which the host echoes, and remembers the save it was sent
    /// from, so a late answer to an expired request never clears or pays the one that replaced it,
    /// even for the same coin. Times are whatever clock the caller passes (unscaled seconds in game).
    /// </summary>
    internal sealed class TokenCoinRequestGate
    {
        private bool _pending;
        private ulong _pendingCoinId;
        private uint _pendingRequest;
        private string _pendingSaveKey;
        private float _pendingSince;
        private float _lastStartedAt = float.NegativeInfinity;

        // Never reset, so a request number is never reused this session, across clears too.
        private uint _lastRequest;

        internal TokenCoinBegin TryBegin(ulong coinId, string saveKey, float now, out uint request)
        {
            request = 0;
            if (now - _lastStartedAt < TokenCoinRules.DebounceSeconds)
                return TokenCoinBegin.Debounced;
            if (_pending && now - _pendingSince < TokenCoinRules.PendingTimeoutSeconds)
                return TokenCoinBegin.Busy;

            request = ++_lastRequest;
            _pending = true;
            _pendingCoinId = coinId;
            _pendingRequest = request;
            _pendingSaveKey = saveKey;
            _pendingSince = now;
            _lastStartedAt = now;
            return TokenCoinBegin.Started;
        }

        /// <summary>Clears the pending request when the host's answer names its coin and request
        /// number, and says whether it may pay under <paramref name="currentSaveKey"/>. Any other
        /// answer leaves the pending request as it is.</summary>
        internal TokenCoinAnswerMatch Complete(ulong coinId, uint request, string currentSaveKey)
        {
            if (!_pending || _pendingCoinId != coinId || _pendingRequest != request)
                return TokenCoinAnswerMatch.NotPending;

            _pending = false;
            return !string.IsNullOrEmpty(currentSaveKey)
                && string.Equals(_pendingSaveKey, currentSaveKey, StringComparison.OrdinalIgnoreCase)
                    ? TokenCoinAnswerMatch.Pending
                    : TokenCoinAnswerMatch.SaveChanged;
        }

        internal void Clear()
        {
            _pending = false;
            _pendingCoinId = 0;
            _pendingRequest = 0;
            _pendingSaveKey = null;
            _pendingSince = 0f;
            _lastStartedAt = float.NegativeInfinity;
        }
    }
}
