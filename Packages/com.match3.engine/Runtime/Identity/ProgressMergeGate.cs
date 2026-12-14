using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Match3.Engine.Runtime.Economy;
using Match3.Engine.Runtime.LiveOps;

namespace Match3.Engine.Runtime.Identity
{
    // ENG-M17-012 / ENG-M17-006: field-level merge of two divergent saves of one player's progress (for example the
    // local device and the cloud copy). It is a new, opt-in entry point; MergeConflictGate.CanAutoResolve is unchanged
    // and still never auto-resolves anything.
    //
    // The merge is applied only when it is provably lossless; every case it cannot decide returns ManualRequired with a
    // reason and the inputs untouched (nothing silently picks a side):
    //   - MergeConflictGate guards first: missing/unknown game, game mismatch, and Wonder_Pop (WonderPopMergeProhibited)
    //     stay ManualRequired exactly as before;
    //   - strict canonical state documents: unknown or missing fields, wrong types, non-canonical text and any schema
    //     version other than the supported one are rejected;
    //   - revision/clock consistency against the ConflictRecord and a server-anchored time;
    //   - stars and unlocks must be graph-consistent in both inputs and in the result (no unlock-graph gap);
    //   - collections merge only when one side's history contains the other's (otherwise the per-item counts of the two
    //     sides cannot be combined without knowing each earn's item);
    //   - grants merge only through RewardLedger.Merge (exactly-once by ledger key); any key with differing payloads on
    //     the two sides (amount, reference or expiry) is GrantConflict, and the same key live on both sides with a
    //     different GrantedUtc is GrantTimeConflict (ComebackCatchUpService derives catch-up windows from GrantedUtc, so
    //     no grant time is chosen silently);
    //   - premium/purchase reconciliation is on hold (owner-reserved, monetization-adjacent): any ledger holding an
    //     `iap` or `ad_ssv` key or any PremiumGems amount (live, settled or opening) is PremiumReconciliationOnHold;
    //   - a merged document larger than CanonicalJson.MaxUtf8Bytes (which TryParse would reject) is MergedStateTooLarge.
    // Join rules when merged: per-level maximum stars, union of unlocked levels, processed attempts and grant keys, the
    // dominating collection, revision/saved time = maximum, base = the later sync point. The join is idempotent and
    // commutative, and associative whenever every intermediate merge is decidable.
    public static class ProgressMergeReasons
    {
        public const string TrustedTimeAnchorRequired = "TrustedTimeAnchorRequired";
        public const string MalformedState = "MalformedState";
        public const string UnknownField = "UnknownField";
        public const string MissingField = "MissingField";
        public const string NonCanonicalState = "NonCanonicalState";
        public const string SchemaVersionMismatch = "SchemaVersionMismatch";
        public const string StateGameMismatch = "StateGameMismatch";
        public const string PlayerMismatch = "PlayerMismatch";
        public const string RevisionMismatch = "RevisionMismatch";
        public const string RevisionRegression = "RevisionRegression";
        public const string ClockRegression = "ClockRegression";
        public const string SavedInFuture = "SavedInFuture";
        public const string BaseMismatch = "BaseMismatch";
        public const string UnknownLevel = "UnknownLevel";
        public const string UnlockGraphGap = "UnlockGraphGap";
        public const string CatalogGameMismatch = "CatalogGameMismatch";
        public const string UnknownCollectionEntry = "UnknownCollectionEntry";
        public const string CollectionDivergent = "CollectionDivergent";
        public const string LedgerInvalid = "LedgerInvalid";
        public const string LedgerOwnerMismatch = "LedgerOwnerMismatch";
        public const string GrantConflict = "GrantConflict";
        public const string LedgerBalanceMismatch = "LedgerBalanceMismatch";
        public const string GrantTimeConflict = "GrantTimeConflict";
        public const string PremiumReconciliationOnHold = "PremiumReconciliationOnHold";
        public const string MergedStateTooLarge = "MergedStateTooLarge";
    }

    /// <summary>One canonical, strictly parsed save document of a player's progress for one title.</summary>
    public sealed class ProgressSaveState
    {
        public const string Format = "m3-progress-save";
        public const int SupportedSchemaVersion = 1;

        private static readonly string[] TopFields =
        {
            "attempts", "baseRevision", "baseSavedTicks", "collection", "format", "gameId", "playerId", "revision",
            "rewardLedger", "savedTicks", "schemaVersion", "stars", "unlocked"
        };
        private static readonly string[] CollectionFields = { "claimedSetRewards", "completedSets", "counts", "earns" };

        public int SchemaVersion { get; }
        public string GameId { get; }
        public string PlayerId { get; }
        public int Revision { get; }
        public int BaseRevision { get; }
        public DateTime SavedUtc { get; }
        public DateTime BaseSavedUtc { get; }
        public UnlockSnapshot Unlocks { get; }
        public CollectionSnapshot Collection { get; }
        /// <summary>Canonical RewardLedger snapshot text (see RewardLedger.ToSnapshot).</summary>
        public string RewardLedgerSnapshot { get; }

        public ProgressSaveState(string gameId, string playerId, int revision, int baseRevision, DateTime savedUtc,
            DateTime baseSavedUtc, UnlockSnapshot unlocks, CollectionSnapshot collection, string rewardLedgerSnapshot,
            int schemaVersion = SupportedSchemaVersion)
        {
            if (!GameProfileCatalog.IsKnownId(gameId)) throw new ArgumentException("Unknown game profile.", nameof(gameId));
            if (string.IsNullOrWhiteSpace(playerId)) throw new ArgumentException("Player id required.", nameof(playerId));
            if (revision < 0 || baseRevision < 0) throw new ArgumentOutOfRangeException(nameof(revision));
            if (schemaVersion < 1) throw new ArgumentOutOfRangeException(nameof(schemaVersion));
            if (savedUtc.Kind != DateTimeKind.Utc || baseSavedUtc.Kind != DateTimeKind.Utc)
                throw new ArgumentException("Save times must be UTC.");
            Collection = collection ?? throw new ArgumentNullException(nameof(collection));
            if (!string.Equals(collection.GameId, gameId, StringComparison.Ordinal))
                throw new ArgumentException("Collection belongs to another game.", nameof(collection));
            Unlocks = unlocks ?? throw new ArgumentNullException(nameof(unlocks));
            RewardLedgerSnapshot = rewardLedgerSnapshot ?? throw new ArgumentNullException(nameof(rewardLedgerSnapshot));
            GameId = gameId;
            PlayerId = playerId;
            Revision = revision;
            BaseRevision = baseRevision;
            SavedUtc = savedUtc;
            BaseSavedUtc = baseSavedUtc;
            SchemaVersion = schemaVersion;
        }

        public string ToCanonical() => CanonicalJson.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["format"] = Format,
            ["schemaVersion"] = (long)SchemaVersion,
            ["gameId"] = GameId,
            ["playerId"] = PlayerId,
            ["revision"] = (long)Revision,
            ["baseRevision"] = (long)BaseRevision,
            ["savedTicks"] = SavedUtc.Ticks,
            ["baseSavedTicks"] = BaseSavedUtc.Ticks,
            ["stars"] = Unlocks.HighestStars.ToDictionary(x => x.Key, x => (object)(long)x.Value, StringComparer.Ordinal),
            ["unlocked"] = Unlocks.UnlockedLevelIds.Cast<object>().ToList(),
            ["attempts"] = Unlocks.ProcessedAttemptIds.Cast<object>().ToList(),
            ["collection"] = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["counts"] = Collection.Counts.ToDictionary(x => x.Key, x => (object)(long)x.Value, StringComparer.Ordinal),
                ["earns"] = Collection.ProcessedEarnIds.Cast<object>().ToList(),
                ["completedSets"] = Collection.CompletedSetIds.Cast<object>().ToList(),
                ["claimedSetRewards"] = Collection.ClaimedSetRewardIds.Cast<object>().ToList()
            },
            ["rewardLedger"] = RewardLedgerSnapshot
        });

        /// <summary>Strict parse: exact field set, exact types, supported format, canonical text. Never throws.</summary>
        public static bool TryParse(string text, out ProgressSaveState state, out string reason)
        {
            state = null;
            try
            {
                if (!(CanonicalJson.Parse(text) is Dictionary<string, object> d))
                {
                    reason = ProgressMergeReasons.MalformedState;
                    return false;
                }
                if (d.Keys.Any(k => !TopFields.Contains(k, StringComparer.Ordinal)))
                {
                    reason = ProgressMergeReasons.UnknownField;
                    return false;
                }
                if (TopFields.Any(k => !d.ContainsKey(k)))
                {
                    reason = ProgressMergeReasons.MissingField;
                    return false;
                }
                if (!Equals(d["format"], Format))
                {
                    reason = ProgressMergeReasons.MalformedState;
                    return false;
                }
                if (!(d["schemaVersion"] is long schema) || schema != SupportedSchemaVersion)
                {
                    reason = ProgressMergeReasons.SchemaVersionMismatch;
                    return false;
                }
                var collection = (Dictionary<string, object>)d["collection"];
                if (collection.Keys.Any(k => !CollectionFields.Contains(k, StringComparer.Ordinal)))
                {
                    reason = ProgressMergeReasons.UnknownField;
                    return false;
                }
                if (CollectionFields.Any(k => !collection.ContainsKey(k)))
                {
                    reason = ProgressMergeReasons.MissingField;
                    return false;
                }
                var gameId = (string)d["gameId"];
                var unlocks = new UnlockSnapshot(IntMap(d["stars"]), Ids(d["unlocked"]), Ids(d["attempts"]));
                var snapshot = new CollectionSnapshot(gameId, IntMap(collection["counts"]), Ids(collection["earns"]),
                    Ids(collection["completedSets"]), Ids(collection["claimedSetRewards"]));
                state = new ProgressSaveState(gameId, (string)d["playerId"], Int(d["revision"]), Int(d["baseRevision"]),
                    new DateTime((long)d["savedTicks"], DateTimeKind.Utc), new DateTime((long)d["baseSavedTicks"], DateTimeKind.Utc),
                    unlocks, snapshot, (string)d["rewardLedger"], (int)schema);
                if (!string.Equals(state.ToCanonical(), text, StringComparison.Ordinal))
                {
                    state = null;
                    reason = ProgressMergeReasons.NonCanonicalState;
                    return false;
                }
                reason = null;
                return true;
            }
            catch (Exception e) when (e is FormatException || e is ArgumentException || e is InvalidCastException ||
                                      e is NullReferenceException || e is OverflowException || e is KeyNotFoundException)
            {
                state = null;
                reason = ProgressMergeReasons.MalformedState;
                return false;
            }
        }

        private static int Int(object o) => checked((int)(long)o);

        private static List<KeyValuePair<string, int>> IntMap(object o) =>
            ((Dictionary<string, object>)o).Select(kv => new KeyValuePair<string, int>(kv.Key, Int(kv.Value))).ToList();

        private static List<string> Ids(object o)
        {
            var list = ((List<object>)o).Select(x => (string)x).ToList();
            if (list.Any(x => x == null)) throw new FormatException("null id");
            return list;
        }
    }

    public sealed class ProgressMergeResult
    {
        /// <summary>True only when the field-level merge was provably safe and produced <see cref="Result"/>.</summary>
        public bool Merged { get; }
        /// <summary>
        /// ManualRequired whenever <see cref="Merged"/> is false; null when <see cref="Merged"/> is true (a field-level
        /// merge is neither LocalWins nor RemoteWins, and the shared MergeStrategy enum is deliberately not extended).
        /// </summary>
        public MergeStrategy? Strategy => Merged ? (MergeStrategy?)null : MergeStrategy.ManualRequired;
        public string Reason { get; }
        /// <summary>
        /// The merged state. Its Revision is max(local, remote) and SavedUtc is the later save time, i.e. values that
        /// already exist on one side: the gate does not commit anything. The caller MUST commit the merged state as a new
        /// revision (for example max(local, remote) + 1, saved at trusted server time) so that it is never confused with
        /// either input; the base fields are the later of the two sync points.
        /// </summary>
        public ProgressSaveState Result { get; }
        public string ResultCanonical { get; }

        private ProgressMergeResult(bool merged, string reason, ProgressSaveState result, string canonical)
        {
            Merged = merged;
            Reason = reason;
            Result = result;
            ResultCanonical = canonical;
        }

        internal static ProgressMergeResult Manual(string reason) => new ProgressMergeResult(false, reason, null, null);
        internal static ProgressMergeResult Success(ProgressSaveState state, string canonical) =>
            new ProgressMergeResult(true, null, state, canonical);
    }

    public static class ProgressMergeGate
    {
        public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Field-level merge of the local and remote save documents described by <paramref name="conflict"/>. Returns a
        /// merged state only when every check passes; otherwise ManualRequired with the first failing reason.
        /// </summary>
        public static ProgressMergeResult TryAutoMerge(string gameId, ConflictRecord conflict, string localState,
            string remoteState, ProgressionGraph graph, CollectionCatalog catalog, TrustedUtcAnchor anchor)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            var gate = MergeConflictGate.CanAutoResolve(gameId, conflict, MergePolicy.Default);
            if (gate.IsEligible || !string.Equals(gate.Reason, "UserConfirmationRequired", StringComparison.Ordinal))
                return ProgressMergeResult.Manual(gate.Reason);
            if (!anchor.IsServerAnchored || anchor.UtcNow.Kind != DateTimeKind.Utc)
                return ProgressMergeResult.Manual(ProgressMergeReasons.TrustedTimeAnchorRequired);

            if (!ProgressSaveState.TryParse(localState, out var a, out var why) ||
                !ProgressSaveState.TryParse(remoteState, out var b, out why))
                return ProgressMergeResult.Manual(why);
            if (a.Revision != conflict.LocalRevision || b.Revision != conflict.RemoteRevision)
                return ProgressMergeResult.Manual(ProgressMergeReasons.RevisionMismatch);
            return Merge(gameId, a, b, graph, catalog, anchor);
        }

        internal static ProgressMergeResult Merge(string gameId, ProgressSaveState a, ProgressSaveState b,
            ProgressionGraph graph, CollectionCatalog catalog, TrustedUtcAnchor anchor)
        {
            if (!string.Equals(a.GameId, gameId, StringComparison.Ordinal) || !string.Equals(b.GameId, gameId, StringComparison.Ordinal))
                return ProgressMergeResult.Manual(ProgressMergeReasons.StateGameMismatch);
            if (!string.Equals(a.PlayerId, b.PlayerId, StringComparison.Ordinal))
                return ProgressMergeResult.Manual(ProgressMergeReasons.PlayerMismatch);

            var clock = CheckClock(a, b, anchor);
            if (clock != null) return ProgressMergeResult.Manual(clock);

            var unlockReason = CheckUnlocks(gameId, graph, a.Unlocks) ?? CheckUnlocks(gameId, graph, b.Unlocks);
            if (unlockReason != null) return ProgressMergeResult.Manual(unlockReason);
            var stars = a.Unlocks.HighestStars.Keys.Union(b.Unlocks.HighestStars.Keys, StringComparer.Ordinal)
                .ToDictionary(k => k, k => Math.Max(StarsOf(a.Unlocks, k), StarsOf(b.Unlocks, k)), StringComparer.Ordinal);
            var unlocks = new UnlockSnapshot(stars,
                a.Unlocks.UnlockedLevelIds.Union(b.Unlocks.UnlockedLevelIds, StringComparer.Ordinal),
                a.Unlocks.ProcessedAttemptIds.Union(b.Unlocks.ProcessedAttemptIds, StringComparer.Ordinal));
            unlockReason = CheckUnlocks(gameId, graph, unlocks);
            if (unlockReason != null) return ProgressMergeResult.Manual(unlockReason);

            if (!string.Equals(catalog.GameId, gameId, StringComparison.Ordinal))
                return ProgressMergeResult.Manual(ProgressMergeReasons.CatalogGameMismatch);
            var collectionReason = CheckCollection(catalog, a.Collection) ?? CheckCollection(catalog, b.Collection);
            if (collectionReason != null) return ProgressMergeResult.Manual(collectionReason);
            CollectionSnapshot collection;
            if (Contains(b.Collection, a.Collection)) collection = b.Collection;
            else if (Contains(a.Collection, b.Collection)) collection = a.Collection;
            else return ProgressMergeResult.Manual(ProgressMergeReasons.CollectionDivergent);

            var la = RewardLedger.FromSnapshot(a.RewardLedgerSnapshot);
            var lb = RewardLedger.FromSnapshot(b.RewardLedgerSnapshot);
            if (!la.Succeeded) return ProgressMergeResult.Manual(ProgressMergeReasons.LedgerInvalid + ":" + la.Reason);
            if (!lb.Succeeded) return ProgressMergeResult.Manual(ProgressMergeReasons.LedgerInvalid + ":" + lb.Reason);
            foreach (var l in new[] { la.Ledger, lb.Ledger })
                if (!string.Equals(l.GameId, gameId, StringComparison.Ordinal) ||
                    !string.Equals(l.PlayerId, a.PlayerId, StringComparison.Ordinal))
                    return ProgressMergeResult.Manual(ProgressMergeReasons.LedgerOwnerMismatch);
            if (HoldsPremiumOrAdGrant(la.Ledger) || HoldsPremiumOrAdGrant(lb.Ledger))
                return ProgressMergeResult.Manual(ProgressMergeReasons.PremiumReconciliationOnHold);
            var ledger = RewardLedger.Merge(la.Ledger, lb.Ledger);
            if (!ledger.Succeeded) return ProgressMergeResult.Manual(ledger.Reason);
            if (ledger.ConflictedKeys.Count > 0) return ProgressMergeResult.Manual(ProgressMergeReasons.GrantConflict);
            if (GrantTimesDiffer(la.Ledger, lb.Ledger)) return ProgressMergeResult.Manual(ProgressMergeReasons.GrantTimeConflict);
            // Exactly-once cross-check: the merged balances must equal the balances rebuilt from the merged grant keys.
            var mergedSnapshot = ledger.Ledger.ToSnapshot();
            var rebuilt = RewardLedger.FromSnapshot(mergedSnapshot);
            if (!rebuilt.Succeeded || RewardLedger.KnownAssets.Any(asset => rebuilt.Ledger.Balance(asset) != ledger.Ledger.Balance(asset)))
                return ProgressMergeResult.Manual(ProgressMergeReasons.LedgerBalanceMismatch);

            var later = a.BaseRevision >= b.BaseRevision ? a : b;
            var merged = new ProgressSaveState(gameId, a.PlayerId, Math.Max(a.Revision, b.Revision),
                later.BaseRevision, a.SavedUtc >= b.SavedUtc ? a.SavedUtc : b.SavedUtc, later.BaseSavedUtc, unlocks,
                collection, mergedSnapshot);
            var canonical = merged.ToCanonical();
            // The union can outgrow the document limit that TryParse enforces; never hand back an unloadable save.
            if (canonical.Length > CanonicalJson.MaxUtf8Bytes || Encoding.UTF8.GetByteCount(canonical) > CanonicalJson.MaxUtf8Bytes)
                return ProgressMergeResult.Manual(ProgressMergeReasons.MergedStateTooLarge);
            return ProgressMergeResult.Success(merged, canonical);
        }

        /// <summary>Every granted key (live and settled) of a ledger, with its source.</summary>
        private static IEnumerable<(string Source, string Key)> Keys(RewardLedger l) =>
            RewardSources.All.SelectMany(source => l.InstanceIds(source)
                .Select(instance => (source, RewardLedgerKey.Derive(l.GameId, l.PlayerId, source, instance))));

        /// <summary>
        /// Premium/purchase reconciliation is on hold: any iap or ad_ssv key, or any PremiumGems amount.
        /// The paid-flow source set is closed: <c>iap</c> (purchases and restores) and <c>ad_ssv</c> (server-verified ad
        /// rewards) are the only sources that may record a paid flow. Every other RewardSources entry - in particular
        /// <c>earned_pack</c>, <c>chest</c> and <c>tournament</c> - must never record a purchase, restore or ad reward:
        /// their keys are merged as free grants, and only the PremiumGems amount checks would still hold them back.
        /// ProgressMergeIntegrityMatrixTests case 07 pins the source set and this classification.
        /// </summary>
        private static bool HoldsPremiumOrAdGrant(RewardLedger l)
        {
            if (l.Balance(CurrencyType.PremiumGems) != 0) return true;
            foreach (var (source, key) in Keys(l))
            {
                if (string.Equals(source, RewardSources.Purchase, StringComparison.Ordinal)) return true;
                if (string.Equals(source, RewardSources.AdServerSideVerified, StringComparison.Ordinal)) return true;
                var amounts = l.TryGetRecord(key, out var r) ? r.Amounts : l.TryGetTombstone(key, out var t) ? t.Amounts : null;
                if (amounts != null && amounts.ContainsKey(RewardLedger.PaidAssetId)) return true;
            }
            return false;
        }

        /// <summary>The same key live on both sides with different GrantedUtc (payload identity excludes grant time).</summary>
        private static bool GrantTimesDiffer(RewardLedger a, RewardLedger b)
        {
            foreach (var (_, key) in Keys(a))
                if (a.TryGetRecord(key, out var ra) && b.TryGetRecord(key, out var rb) && ra.GrantedUtc != rb.GrantedUtc)
                    return true;
            return false;
        }

        private static string CheckClock(ProgressSaveState a, ProgressSaveState b, TrustedUtcAnchor anchor)
        {
            foreach (var s in new[] { a, b })
            {
                if (s.Revision < s.BaseRevision) return ProgressMergeReasons.RevisionRegression;
                if (s.SavedUtc < s.BaseSavedUtc) return ProgressMergeReasons.ClockRegression;
                if (s.SavedUtc.Ticks > anchor.UtcNow.Ticks + MaxClockSkew.Ticks) return ProgressMergeReasons.SavedInFuture;
            }
            // One side older than the sync point the other side already has: a rolled-back copy.
            if (a.Revision < b.BaseRevision || b.Revision < a.BaseRevision) return ProgressMergeReasons.RevisionRegression;
            if (a.BaseRevision == b.BaseRevision && a.BaseSavedUtc != b.BaseSavedUtc) return ProgressMergeReasons.BaseMismatch;
            if (a.BaseRevision != b.BaseRevision &&
                (a.BaseRevision > b.BaseRevision) != (a.BaseSavedUtc > b.BaseSavedUtc))
                return ProgressMergeReasons.ClockRegression;
            return null;
        }

        private static int StarsOf(UnlockSnapshot s, string level) => s.HighestStars.TryGetValue(level, out var v) ? v : 0;

        /// <summary>Every starred level is unlocked; every unlocked level is a root or has all prerequisites unlocked
        /// and enough prerequisite stars (the UnlockPlanner rule).</summary>
        private static string CheckUnlocks(string gameId, ProgressionGraph graph, UnlockSnapshot s)
        {
            foreach (var id in s.UnlockedLevelIds.Concat(s.HighestStars.Keys))
                if (!graph.Levels.ContainsKey(id) || !string.Equals(graph.GameIdForLevel(id), gameId, StringComparison.Ordinal))
                    return ProgressMergeReasons.UnknownLevel;
            var unlocked = new HashSet<string>(s.UnlockedLevelIds, StringComparer.Ordinal);
            if (s.HighestStars.Keys.Any(k => !unlocked.Contains(k))) return ProgressMergeReasons.UnlockGraphGap;
            foreach (var id in s.UnlockedLevelIds)
            {
                var level = graph.Levels[id];
                if (level.PrerequisiteLevelIds.Count == 0) continue;
                if (!level.PrerequisiteLevelIds.All(unlocked.Contains) ||
                    level.PrerequisiteLevelIds.Sum(p => StarsOf(s, p)) < level.RequiredStars)
                    return ProgressMergeReasons.UnlockGraphGap;
            }
            return null;
        }

        private static string CheckCollection(CollectionCatalog catalog, CollectionSnapshot s)
        {
            if (s.Counts.Keys.Any(k => !catalog.Items.ContainsKey(k)) ||
                s.CompletedSetIds.Concat(s.ClaimedSetRewardIds).Any(k => !catalog.Sets.ContainsKey(k)))
                return ProgressMergeReasons.UnknownCollectionEntry;
            return null;
        }

        /// <summary>True when <paramref name="big"/>'s history contains <paramref name="small"/>'s.</summary>
        private static bool Contains(CollectionSnapshot big, CollectionSnapshot small) =>
            small.ProcessedEarnIds.All(big.ProcessedEarnIds.Contains) &&
            small.CompletedSetIds.All(big.CompletedSetIds.Contains) &&
            small.ClaimedSetRewardIds.All(big.ClaimedSetRewardIds.Contains) &&
            small.Counts.All(kv => kv.Value <= (big.Counts.TryGetValue(kv.Key, out var v) ? v : 0)) &&
            // Same earn history must mean the same counts, else the two copies disagree about what an earn gave.
            (small.ProcessedEarnIds.Count != big.ProcessedEarnIds.Count ||
             small.Counts.Count == big.Counts.Count && small.Counts.All(kv => big.Counts.TryGetValue(kv.Key, out var w) && w == kv.Value));
    }
}
