using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Match3.Engine.Runtime;
using Match3.Engine.Runtime.Economy;
using Match3.Engine.Runtime.Identity;
using Match3.Engine.Runtime.LiveOps;
using NUnit.Framework;
using R = Match3.Engine.Runtime.Identity.ProgressMergeReasons;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M17-012 / ENG-M17-006 field-level progress merge matrix (IMPLEMENTED_PARTIAL; acceptance still needs a real
    // cloud provider/backend, two real devices, redacted Drive evidence and independent QA).
    //
    // Every case runs once per real GameProfileCatalog ID through real engine types only: ProgressionGraph +
    // UnlockPlanner.ApplyVerifiedWin build the star/unlock states, CollectionCatalog + CollectionPlanner.Earn build the
    // collections, RewardLedger.TryGrant/Prune build the grant ledgers, and ProgressMergeGate.TryAutoMerge (which runs
    // MergeConflictGate first) merges them. Wonder_Pop must stay ManualRequired (WonderPopMergeProhibited) in every case,
    // so its digests are pinned separately; the four merge-eligible profiles must produce one identical digest per case.
    // Each passing case ends with Assert.Pass(receipt) (schema M17R1, same source facts as ENG-M24-001's M24R4);
    // Tools/AssertM17MergeIntegrityTests.py fails closed on missing/skipped/failed/duplicated cases, receipts, SHA, tree,
    // compile settings and sources, and on eligible-profile digest drift.
    public sealed class ProgressMergeIntegrityMatrixTests
    {
        public const string ReceiptSchema = "M17R1";
        private const string WonderPop = "Wonder_Pop";
        private static readonly string[] ExpectedProfiles =
            { "Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop" };

        // [eligible, Wonder_Pop] digests per case.
        private static class Golden
        {
            public const string Coverage = "f8f17754cf94b43282853420227fa8886e75df39d60e71294345bdf9d3d805fb";
            public static readonly string[] FieldMerge =
                { "d392b7f90c25b06496559566e462287391b739bf453cc7b188fc0a131777ccf5", "ac1f78024fd5cbf30dad8c04891efa3c2bc46c347f98ece6a45ce48413a1ee04" };
            public static readonly string[] Properties =
                { "60566a3e7cf7e0258d31a5abedc190de8b53fcd22cfa6de31cb114b7a8506d74", "d53ff0b763ddaefbfd094f7e159d4650723b5feb8e6cf45cfc0eb9f104e4f36c" };
            public static readonly string[] FailClosed =
                { "4400b1c65e2eeb15f4a4866ef519f49926e4516d398848ec8fcc9ec71ad9f81f", "c01ff0d89d2f2887b6f75ceaf96748eb1d9104624334b5da9ffdda27d2debf4e" };
            public static readonly string[] NoDoubleAward =
                { "4f7138c5e96e7ff6f755cf00b9f5469c24374dab56b0a8dcd9286137384f2c01", "158b7161df1ea07d59436ff26d5cecc6173ed746fe4142b80ea904398a937744" };
            public static readonly string[] Collections =
                { "a4db82c703c943e1c246de5d761f202a99d08b96d21d7e95ce5852b1b795d6c4", "e3c009b1bb3582bc9bbfc95ab70a35db4872013dd3e86de4e29c048bf50f3ad3" };
            public static readonly string[] PaidSourceSet =
                { "b0230cc2013a7e0003d72a1e31b37796c5e6a6c76679861ead4794fb791524a1", "a0527f361e43ab52e04992e1cd699df4be229652882c8accde4d9cba05bcc560" };
            public static readonly string[] PremiumOnHold =
                { "774f827719a2bc08d787c1f7aafa955b93f62aeda91ebd64ddadf67775dd8f64", "c9e11febeb2f4a309b56b6e3cc26bae5b15eb14273f472fae1131c29ad4ddf9e" };
        }

        private static readonly DateTime T0 = new DateTime(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc);
        private static readonly TrustedUtcAnchor Now = TrustedUtcAnchor.Server(T0.AddHours(3));
        private static readonly StarThresholds Thresholds = new StarThresholds(100, 200, 300);
        private const string Player = "player-m17";

        private static IEnumerable<string> Profiles => GameProfileCatalog.Ids;

        // ---------------- 00: coverage ----------------

        [Test]
        public void M17_012_00_MatrixCoversExactlyTheFiveCatalogProfiles()
        {
            CollectionAssert.AreEquivalent(ExpectedProfiles, GameProfileCatalog.Ids.ToArray());
            var log = new StringBuilder();
            Log(log, "profiles", ExpectedProfiles);
            Log(log, "mergeEligible", ExpectedProfiles.Where(p => p != WonderPop));
            Finish("M17_012_00_MatrixCoversExactlyTheFiveCatalogProfiles", "ALL", log, Golden.Coverage);
        }

        // ---------------- 01: divergent progress merges field by field ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M17_012_01_DivergentProgressMergesFieldByField(string game)
        {
            var log = new StringBuilder();
            var graph = Graph(game);
            var catalog = Catalog(game);
            var baseUnlocks = Win(graph, Start(), "a0", "L1", 120);
            var baseCollection = Earn(catalog, new CollectionSnapshot(game), "e1", "I1");
            var baseLedger = NewLedger(game);
            Grant(baseLedger, game, RewardSources.FirstClear, "L1", 20, T0);

            var localLedger = Copy(baseLedger);
            Grant(localLedger, game, RewardSources.FirstClear, "L2", 50, T0.AddMinutes(30));
            var local = State(game, 5, 3, T0.AddHours(1), T0, Win(graph, baseUnlocks, "a1", "L2", 210),
                Earn(catalog, baseCollection, "e2", "I2"), localLedger);

            var remoteLedger = Copy(baseLedger);
            Grant(remoteLedger, game, RewardSources.FirstClear, "L4", 30, T0.AddMinutes(40));
            var remoteUnlocks = Win(graph, Win(graph, baseUnlocks, "a2", "L2", 320), "a3", "L4", 110);
            var remote = State(game, 4, 3, T0.AddHours(2), T0, remoteUnlocks, baseCollection, remoteLedger);

            var conflict = ConflictRecord.Create(game, local.Revision, remote.Revision);
            var oldGate = MergeConflictGate.CanAutoResolve(game, conflict, MergePolicy.Default);
            Assert.IsFalse(oldGate.IsEligible, "the existing gate never auto-resolves");
            var result = Merge(game, local, remote, graph, catalog);
            if (game == WonderPop)
            {
                Assert.AreEqual("WonderPopMergeProhibited", oldGate.Reason);
                Assert.IsFalse(result.Merged);
                Assert.AreEqual(MergeStrategy.ManualRequired, result.Strategy);
                Assert.AreEqual("WonderPopMergeProhibited", result.Reason);
                Assert.IsNull(result.Result);
                Log(log, "gate", new[] { oldGate.Reason, result.Strategy + ":" + result.Reason });
            }
            else
            {
                Assert.AreEqual("UserConfirmationRequired", oldGate.Reason, "CanAutoResolve behaviour is unchanged");
                Assert.IsTrue(result.Merged, result.Reason);
                Assert.IsNull(result.Strategy, "a merged result does not report ManualRequired");
                Assert.IsNull(result.Reason);
                var m = result.Result;
                CollectionAssert.AreEquivalent(new[] { "L1", "L2", "L3", "L4" }, m.Unlocks.UnlockedLevelIds.ToArray(),
                    "union of unlocks; L5 stays locked (needs 3 prerequisite stars)");
                Assert.AreEqual(1, m.Unlocks.HighestStars["L1"]);
                Assert.AreEqual(3, m.Unlocks.HighestStars["L2"], "per-level maximum stars");
                Assert.AreEqual(1, m.Unlocks.HighestStars["L4"]);
                CollectionAssert.AreEqual(new[] { "a0", "a1", "a2", "a3" }, m.Unlocks.ProcessedAttemptIds.ToArray());
                Assert.AreEqual(Key(local.Collection), Key(m.Collection), "the collection whose history contains the other's");
                var ledger = RewardLedger.FromSnapshot(m.RewardLedgerSnapshot).Ledger;
                Assert.AreEqual(100, ledger.Balance(CurrencyType.Coins), "20 + 50 + 30, each grant once");
                Assert.AreEqual(3, ledger.Count);
                Assert.AreEqual(5, m.Revision);
                Assert.AreEqual(3, m.BaseRevision);
                Assert.AreEqual(T0.AddHours(2), m.SavedUtc);
                Assert.IsTrue(ProgressSaveState.TryParse(result.ResultCanonical, out var reparsed, out var why), why);
                Assert.AreEqual(result.ResultCanonical, reparsed.ToCanonical());
                Log(log, "gate", new[] { oldGate.Reason, "merged" });
                Log(log, "stars", m.Unlocks.HighestStars.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value));
                Log(log, "unlocked", m.Unlocks.UnlockedLevelIds);
                Log(log, "attempts", m.Unlocks.ProcessedAttemptIds);
                Log(log, "collection", m.Collection.ProcessedEarnIds.Concat(m.Collection.Counts.OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => x.Key + "=" + x.Value)));
                Log(log, "ledger", new[] { "coins=" + ledger.Balance(CurrencyType.Coins), "keys=" + ledger.Count,
                    "rev=" + m.Revision + "/" + m.BaseRevision });
            }
            Finish("M17_012_01_DivergentProgressMergesFieldByField", game, log, Pick(Golden.FieldMerge, game));
        }

        // ---------------- 02: seeded merge properties ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M17_012_02_MergeIsIdempotentCommutativeAndAssociativeOnSeededStates(string game)
        {
            var log = new StringBuilder();
            var graph = Graph(game);
            var catalog = Catalog(game);
            var rng = new Random(1217);
            var states = Enumerable.Range(0, 24).Select(i => RandomState(game, graph, catalog, rng, i)).ToList();

            int idempotent = 0, pairsMerged = 0, pairsManual = 0, triplesAssociative = 0, triplesUndecided = 0, mixedBaseMerged = 0;
            var manualReasons = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var s in states)
            {
                var self = Merge(game, s, s, graph, catalog);
                if (game == WonderPop)
                {
                    Assert.AreEqual("WonderPopMergeProhibited", self.Reason);
                    continue;
                }
                Assert.IsTrue(self.Merged, self.Reason);
                Assert.AreEqual(s.ToCanonical(), self.ResultCanonical, "merge(a, a) == a");
                idempotent++;
            }
            for (var i = 0; i < states.Count; i++)
            for (var j = i + 1; j < states.Count; j++)
            {
                var ab = Merge(game, states[i], states[j], graph, catalog);
                var ba = Merge(game, states[j], states[i], graph, catalog);
                Assert.AreEqual(ab.Merged, ba.Merged, "commutative decision " + i + "," + j);
                Assert.AreEqual(ab.Reason, ba.Reason, "commutative reason " + i + "," + j);
                Assert.AreEqual(ab.ResultCanonical, ba.ResultCanonical, "merge(a, b) == merge(b, a) " + i + "," + j);
                if (ab.Merged)
                {
                    pairsMerged++;
                    var later = states[i].BaseRevision >= states[j].BaseRevision ? states[i] : states[j];
                    Assert.AreEqual(later.BaseRevision, ab.Result.BaseRevision, "base = the later sync point");
                    Assert.AreEqual(later.BaseSavedUtc, ab.Result.BaseSavedUtc);
                    if (states[i].BaseRevision != states[j].BaseRevision) mixedBaseMerged++;
                }
                else
                {
                    pairsManual++;
                    manualReasons.Add(ab.Reason);
                }
            }
            for (var t = 0; t < 150; t++)
            {
                var a = states[rng.Next(states.Count)];
                var b = states[rng.Next(states.Count)];
                var c = states[rng.Next(states.Count)];
                var ab = Merge(game, a, b, graph, catalog);
                var bc = Merge(game, b, c, graph, catalog);
                if (!ab.Merged || !bc.Merged)
                {
                    triplesUndecided++;
                    continue;
                }
                var left = Merge(game, ab.Result, c, graph, catalog);
                var right = Merge(game, a, bc.Result, graph, catalog);
                Assert.AreEqual(left.Merged, right.Merged, "associative decision at triple " + t);
                if (!left.Merged)
                {
                    triplesUndecided++;
                    continue;
                }
                Assert.AreEqual(left.ResultCanonical, right.ResultCanonical, "(a+b)+c == a+(b+c) at triple " + t);
                triplesAssociative++;
            }
            if (game != WonderPop)
            {
                Assert.GreaterOrEqual(pairsMerged, 100, "the property test must exercise many successful merges");
                Assert.GreaterOrEqual(pairsManual, 10, "and some undecidable pairs");
                Assert.GreaterOrEqual(triplesAssociative, 20, "and many fully decided triples");
                Assert.GreaterOrEqual(mixedBaseMerged, 10, "and merged pairs from different sync points");
                CollectionAssert.IsSubsetOf(new[] { R.CollectionDivergent, R.GrantConflict }, manualReasons.ToArray(),
                    "the seeded states include divergent collections and conflicting grants: " + string.Join(",", manualReasons) +
                    " merged=" + pairsMerged + " manual=" + pairsManual);
            }
            Log(log, "counts", new[] { "states=" + states.Count, "idempotent=" + idempotent, "pairsMerged=" + pairsMerged,
                "pairsManual=" + pairsManual, "associative=" + triplesAssociative, "undecided=" + triplesUndecided,
                "mixedBaseMerged=" + mixedBaseMerged });
            Log(log, "manualReasons", manualReasons);
            Finish("M17_012_02_MergeIsIdempotentCommutativeAndAssociativeOnSeededStates", game, log, Pick(Golden.Properties, game));
        }

        // ---------------- 03: undecidable cases stay ManualRequired ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M17_012_03_UndecidableConflictsStayManualRequired(string game)
        {
            var log = new StringBuilder();
            var graph = Graph(game);
            var catalog = Catalog(game);
            var (a, b) = ValidPair(game, graph, catalog);
            Assert.AreEqual(game != WonderPop, Merge(game, a, b, graph, catalog).Merged, "the unmodified pair is the control");
            var other = ExpectedProfiles.First(x => x != game && x != WonderPop);
            var outcomes = new List<string>();

            void Expect(string name, string expected, Func<ProgressMergeResult> merge)
            {
                var r = merge();
                Assert.IsFalse(r.Merged, name + " must not merge");
                Assert.AreEqual(MergeStrategy.ManualRequired, r.Strategy, name);
                Assert.IsNull(r.Result, name + " returns no merged state");
                Assert.AreEqual(game == WonderPop ? "WonderPopMergeProhibited" : expected, r.Reason, name);
                outcomes.Add(name + "=" + r.Reason);
            }
            ProgressMergeResult Raw(string left, string right, int lr, int rr, TrustedUtcAnchor? anchor = null,
                CollectionCatalog cat = null) =>
                ProgressMergeGate.TryAutoMerge(game, ConflictRecord.Create(game, lr, rr), left, right, graph, cat ?? catalog,
                    anchor ?? Now);
            ProgressMergeResult With(ProgressSaveState l, ProgressSaveState r) => Merge(game, l, r, graph, catalog);
            string Edit(ProgressSaveState s, Action<Dictionary<string, object>> edit)
            {
                var d = (Dictionary<string, object>)CanonicalJson.Parse(s.ToCanonical());
                edit(d);
                return CanonicalJson.Serialize(d);
            }

            var ac = a.ToCanonical();
            var bc = b.ToCanonical();
            Expect("unknown-top-field", R.UnknownField, () => Raw(ac, Edit(b, d => d["cloudOnlyFlag"] = true), a.Revision, b.Revision));
            Expect("unknown-collection-field", R.UnknownField,
                () => Raw(ac, Edit(b, d => ((Dictionary<string, object>)d["collection"])["shards"] = 3L), a.Revision, b.Revision));
            Expect("missing-field", R.MissingField, () => Raw(ac, Edit(b, d => d.Remove("attempts")), a.Revision, b.Revision));
            Expect("schema-version-2", R.SchemaVersionMismatch, () => Raw(ac, Edit(b, d => d["schemaVersion"] = 2L), a.Revision, b.Revision));
            Expect("non-canonical-text", R.NonCanonicalState, () => Raw(ac, bc.Replace(",\"gameId\"", ", \"gameId\""), a.Revision, b.Revision));
            Expect("garbage", R.MalformedState, () => Raw(ac, "{\"format\":", a.Revision, b.Revision));
            Expect("conflict-record-revision", R.RevisionMismatch, () => Raw(ac, bc, a.Revision, b.Revision + 1));
            Expect("device-clock-anchor", R.TrustedTimeAnchorRequired,
                () => Raw(ac, bc, a.Revision, b.Revision, TrustedUtcAnchor.DeviceClock(T0.AddHours(3))));
            Expect("other-title-state", R.StateGameMismatch, () => With(a, Rebrand(b, other, graph, catalog)));
            Expect("other-player", R.PlayerMismatch, () => With(a, Reown(b, "player-other")));
            Expect("revision-below-base", R.RevisionRegression, () => With(a, Retime(b, revision: 2, baseRevision: 3)));
            Expect("rolled-back-copy", R.RevisionRegression, () => With(a, Retime(b, revision: 2, baseRevision: 1,
                baseSaved: T0.AddHours(-1))));
            Expect("saved-before-base", R.ClockRegression, () => With(a, Retime(b, saved: T0.AddMinutes(-1))));
            Expect("base-order-vs-time", R.ClockRegression, () => With(a, Retime(b, baseRevision: 2, baseSaved: T0.AddMinutes(5))));
            Expect("saved-in-future", R.SavedInFuture, () => With(a, Retime(b, saved: Now.UtcNow + ProgressMergeGate.MaxClockSkew
                + TimeSpan.FromTicks(1))));
            Expect("same-base-different-time", R.BaseMismatch, () => With(a, Retime(b, baseSaved: T0.AddSeconds(1))));
            Expect("unlock-without-prerequisites", R.UnlockGraphGap,
                () => With(a, Reunlock(b, new UnlockSnapshot(b.Unlocks.HighestStars, b.Unlocks.UnlockedLevelIds.Concat(new[] { "L5" }),
                    b.Unlocks.ProcessedAttemptIds))));
            Expect("stars-on-locked-level", R.UnlockGraphGap,
                () => With(a, Reunlock(b, new UnlockSnapshot(b.Unlocks.HighestStars.Concat(new[] { new KeyValuePair<string, int>("L5", 1) }),
                    b.Unlocks.UnlockedLevelIds, b.Unlocks.ProcessedAttemptIds))));
            Expect("not-enough-prerequisite-stars", R.UnlockGraphGap,
                () => With(a, Reunlock(b, new UnlockSnapshot(new[] { new KeyValuePair<string, int>("L1", 1), new KeyValuePair<string, int>("L2", 1) },
                    new[] { "L1", "L2", "L3" }, b.Unlocks.ProcessedAttemptIds))));
            Expect("unknown-level", R.UnknownLevel,
                () => With(a, Reunlock(b, new UnlockSnapshot(b.Unlocks.HighestStars, b.Unlocks.UnlockedLevelIds.Concat(new[] { "L99" }),
                    b.Unlocks.ProcessedAttemptIds))));
            Expect("same-grant-different-amount", R.GrantConflict, () => With(a, Regrant(b, game, 51, T0.AddMinutes(30))));
            Expect("same-grant-different-reference", R.GrantConflict,
                () => With(a, Regrant(b, game, 50, T0.AddMinutes(30), "order-other")));
            Expect("tampered-ledger", R.LedgerInvalid + ":" + RewardLedgerReasons.IntegrityMismatch,
                () => Raw(ac, Edit(b, d => d["rewardLedger"] = ((string)d["rewardLedger"]).Replace("\"Coins\":20", "\"Coins\":2000")),
                    a.Revision, b.Revision));
            Expect("ledger-opening-differs", RewardLedgerReasons.OpeningBalanceMismatch,
                () => With(a, Reledger(b, new RewardLedger(game, Player, new Dictionary<string, long> { ["Coins"] = 5 }))));
            Expect("ledger-of-other-player", R.LedgerOwnerMismatch, () => With(a, Reledger(b, new RewardLedger(game, "player-other"))));
            Expect("collections-diverged", R.CollectionDivergent,
                () => With(a, Recollect(b, Earn(catalog, b.Collection, "e-remote", "I3"))));
            Expect("same-earns-different-counts", R.CollectionDivergent,
                () => With(Recollect(a, b.Collection), Recollect(b, new CollectionSnapshot(game,
                    b.Collection.Counts.ToDictionary(x => x.Key, x => x.Value + 1), b.Collection.ProcessedEarnIds,
                    b.Collection.CompletedSetIds, b.Collection.ClaimedSetRewardIds))));
            Expect("unknown-collection-item", R.UnknownCollectionEntry,
                () => With(a, Recollect(b, new CollectionSnapshot(game, new[] { new KeyValuePair<string, int>("I99", 1) }, new[] { "e9" }))));
            Expect("catalog-of-other-title", R.CatalogGameMismatch, () => Raw(ac, bc, a.Revision, b.Revision, cat: Catalog(other)));
            Expect("catch-up-grant-time-differs", R.GrantTimeConflict, () => With(CatchUp(a, game, T0.AddMinutes(5)),
                CatchUp(b, game, T0.AddMinutes(65))));
            Expect("merged-state-too-large", R.MergedStateTooLarge, () => With(ManyAttempts(a, "lo"), ManyAttempts(b, "hi")));

            if (game != WonderPop)
            {
                var big = ManyAttempts(a, "lo");
                Assert.Less(Encoding.UTF8.GetByteCount(big.ToCanonical()), CanonicalJson.MaxUtf8Bytes, "each input is loadable");
                var withBig = With(big, b);
                Assert.IsTrue(withBig.Merged, withBig.Reason);
                Assert.IsTrue(ProgressSaveState.TryParse(withBig.ResultCanonical, out _, out var bigWhy), bigWhy);
                var sameCatchUp = With(CatchUp(a, game, T0.AddMinutes(5)), CatchUp(b, game, T0.AddMinutes(5)));
                Assert.IsTrue(sameCatchUp.Merged, sameCatchUp.Reason);
                outcomes.Add("controls=large-one-side-merged,same-catch-up-time-merged");
            }

            // MergeConflictGate guards keep their reasons.
            var unknown = ProgressMergeGate.TryAutoMerge("Unknown_Title", ConflictRecord.Create("Unknown_Title", 1, 2), ac, bc,
                graph, catalog, Now);
            Assert.AreEqual("UnknownGame", unknown.Reason);
            var mismatch = ProgressMergeGate.TryAutoMerge(game, ConflictRecord.Create(other, 1, 2), ac, bc, graph, catalog, Now);
            Assert.AreEqual("GameIdMismatch", mismatch.Reason);
            Assert.Throws<ArgumentNullException>(() => ProgressMergeGate.TryAutoMerge(game, ConflictRecord.Create(game, 1, 2), ac, bc,
                null, catalog, Now));
            outcomes.Add("unknown-game=" + unknown.Reason);
            outcomes.Add("record-game-mismatch=" + mismatch.Reason);
            CollectionAssert.AllItemsAreUnique(outcomes);
            Log(log, "manual", outcomes);
            Finish("M17_012_03_UndecidableConflictsStayManualRequired", game, log, Pick(Golden.FailClosed, game));
        }

        // ---------------- 04: grants are counted exactly once ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M17_012_04_GrantsAreCountedExactlyOnceAcrossDevices(string game)
        {
            var log = new StringBuilder();
            var graph = Graph(game);
            var catalog = Catalog(game);
            var (a, b) = ValidPair(game, graph, catalog);
            var outcomes = new List<string>();
            long Coins(ProgressSaveState s) => RewardLedger.FromSnapshot(s.RewardLedgerSnapshot).Ledger.Balance(CurrencyType.Coins);
            long Boosters(ProgressSaveState s) => RewardLedger.FromSnapshot(s.RewardLedgerSnapshot).Ledger.Balance(CurrencyType.Boosters);

            // Same grant key with the same payload on both devices (e.g. already synced): counted once.
            var shared = NewLedger(game);
            Grant(shared, game, RewardSources.FirstClear, "L1", 20, T0);
            Grant(shared, game, RewardSources.Chest, "chest-7", 4, T0.AddMinutes(1), CurrencyType.Boosters);
            var l = Reledger(a, shared);
            var r = Reledger(b, Copy(shared));
            var both = Merge(game, l, r, graph, catalog);
            // The existing exactly-once ledger merge itself (in memory, before any snapshot round trip).
            var direct = RewardLedger.Merge(shared, Copy(shared));
            Assert.IsTrue(direct.Succeeded, direct.Reason);
            Assert.AreEqual(0, direct.ConflictedKeys.Count);
            Assert.AreEqual(20, direct.Ledger.Balance(CurrencyType.Coins), "RewardLedger.Merge counts a shared key once");
            Assert.AreEqual(4, direct.Ledger.Balance(CurrencyType.Boosters));

            // The same first clear granted on each device at a different time (same amounts/reference). RewardLedger payload
            // identity excludes the grant time, but ComebackCatchUpService reads GrantedUtc, so no time is picked: ManualRequired.
            var earlyLedger = NewLedger(game);
            Grant(earlyLedger, game, RewardSources.FirstClear, "L3", 40, T0.AddMinutes(10));
            var lateLedger = NewLedger(game);
            Grant(lateLedger, game, RewardSources.FirstClear, "L3", 40, T0.AddMinutes(90));
            var sameGrantTwoTimes = Merge(game, Reledger(a, lateLedger), Reledger(b, earlyLedger), graph, catalog);

            // Live on one device, settled (pruned) on the other: still once.
            var windowed = NewLedger(game);
            Assert.AreEqual(RewardLedgerOutcome.Applied, windowed.TryGrant(new RewardLedgerRequest(game, Player, RewardSources.Daily,
                "day-2026-12-01", new Dictionary<string, long> { ["Coins"] = 15 }, T0.AddDays(-20), T0.AddDays(-19)),
                TrustedUtcAnchor.Server(T0.AddDays(-20))).Outcome);
            var settled = Copy(windowed);
            Assert.AreEqual(1, settled.Prune(TrustedUtcAnchor.Server(T0.AddDays(200))));
            var liveVsSettled = Merge(game, Reledger(a, windowed), Reledger(b, settled), graph, catalog);

            // Different keys: both count.
            var onlyLocal = NewLedger(game);
            Grant(onlyLocal, game, RewardSources.FirstClear, "L1", 20, T0);
            var onlyRemote = NewLedger(game);
            Grant(onlyRemote, game, RewardSources.FirstClear, "L2", 50, T0);
            var distinct = Merge(game, Reledger(a, onlyLocal), Reledger(b, onlyRemote), graph, catalog);

            if (game == WonderPop)
            {
                foreach (var x in new[] { both, sameGrantTwoTimes, liveVsSettled, distinct })
                    Assert.AreEqual("WonderPopMergeProhibited", x.Reason);
                outcomes.Add("all=WonderPopMergeProhibited");
            }
            else
            {
                Assert.IsTrue(both.Merged, both.Reason);
                Assert.AreEqual(20, Coins(both.Result), "shared grant counted once");
                Assert.AreEqual(4, Boosters(both.Result));
                var again = Merge(game, both.Result, r, graph, catalog);
                Assert.IsTrue(again.Merged, again.Reason);
                Assert.AreEqual(20, Coins(again.Result), "re-merging the same device copy adds nothing");
                Assert.IsFalse(sameGrantTwoTimes.Merged, "differing GrantedUtc under one key is not decided silently");
                Assert.AreEqual(R.GrantTimeConflict, sameGrantTwoTimes.Reason);
                Assert.AreEqual(MergeStrategy.ManualRequired, sameGrantTwoTimes.Strategy);
                Assert.IsTrue(liveVsSettled.Merged, liveVsSettled.Reason);
                var lvs = RewardLedger.FromSnapshot(liveVsSettled.Result.RewardLedgerSnapshot).Ledger;
                Assert.AreEqual(15, lvs.Balance(CurrencyType.Coins), "live + settled copy of one key counted once");
                Assert.AreEqual(0, lvs.Count);
                Assert.AreEqual(1, lvs.SettledCount, "the settled copy wins, so the key cannot be granted again");
                Assert.IsTrue(distinct.Merged, distinct.Reason);
                Assert.AreEqual(70, Coins(distinct.Result), "independent grants both count");
                outcomes.Add("shared=coins" + Coins(both.Result) + ",boosters" + Boosters(both.Result));
                outcomes.Add("remerge=coins" + Coins(again.Result));
                outcomes.Add("sameGrantTwoTimes=" + sameGrantTwoTimes.Reason);
                outcomes.Add("liveVsSettled=coins" + lvs.Balance(CurrencyType.Coins) + ",settled" + lvs.SettledCount);
                outcomes.Add("distinct=coins" + Coins(distinct.Result));
            }
            Log(log, "grants", outcomes);
            Finish("M17_012_04_GrantsAreCountedExactlyOnceAcrossDevices", game, log, Pick(Golden.NoDoubleAward, game));
        }

        // ---------------- 05: collections merge only along one history ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M17_012_05_CollectionsMergeOnlyWhenOneHistoryContainsTheOther(string game)
        {
            var log = new StringBuilder();
            var graph = Graph(game);
            var catalog = Catalog(game);
            var (a, b) = ValidPair(game, graph, catalog);
            var c1 = Earn(catalog, new CollectionSnapshot(game), "e1", "I1");
            var c2 = Earn(catalog, c1, "e2", "I2");
            var c3 = Earn(catalog, c2, "e3", "I1");
            Assert.AreEqual(1, c2.CompletedSetIds.Count, "S1 completed by I1 + I2");
            var outcomes = new List<string>();
            foreach (var (name, left, right) in new[] { ("prefix", c1, c3), ("equal", c2, c2), ("reverse", c3, c1),
                         ("diverged", c2, Earn(catalog, c1, "e2-other", "I3")) })
            {
                var res = Merge(game, Recollect(a, left), Recollect(b, right), graph, catalog);
                if (game == WonderPop) Assert.AreEqual("WonderPopMergeProhibited", res.Reason);
                else if (name == "diverged") Assert.AreEqual(R.CollectionDivergent, res.Reason);
                else
                {
                    Assert.IsTrue(res.Merged, res.Reason);
                    var expected = left.ProcessedEarnIds.Count >= right.ProcessedEarnIds.Count ? left : right;
                    Assert.AreEqual(Key(expected), Key(res.Result.Collection));
                }
                outcomes.Add(name + "=" + (res.Merged
                    ? "earns" + res.Result.Collection.ProcessedEarnIds.Count + ",I1x" + res.Result.Collection.Counts["I1"] +
                      ",sets" + res.Result.Collection.CompletedSetIds.Count
                    : res.Reason));
            }
            Log(log, "collection", outcomes);
            Finish("M17_012_05_CollectionsMergeOnlyWhenOneHistoryContainsTheOther", game, log, Pick(Golden.Collections, game));
        }

        // ---------------- 06: premium/purchase/ad grants are never auto-merged ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M17_012_06_PremiumPurchaseAndAdGrantsStayManualRequired(string game)
        {
            var log = new StringBuilder();
            var graph = Graph(game);
            var catalog = Catalog(game);
            var (a, b) = ValidPair(game, graph, catalog);
            var outcomes = new List<string>();
            if (game == WonderPop)
            {
                // The family-safe profile cannot hold any of these grants (non-relaxable ledger rule); merge stays prohibited.
                var l = NewLedger(game);
                foreach (var (name, source, asset, expected) in new[]
                         {
                             ("iap", RewardSources.Purchase, "Coins", RewardLedgerReasons.PaidGrantNotAllowed),
                             ("gems", RewardSources.Chest, "PremiumGems", RewardLedgerReasons.PaidGrantNotAllowed),
                             ("ad-ssv", RewardSources.AdServerSideVerified, "Boosters", RewardLedgerReasons.AdRewardNotAllowed)
                         })
                {
                    var res = l.TryGrant(new RewardLedgerRequest(game, Player, source, name + "-1",
                        new Dictionary<string, long> { [asset] = 5 }, T0), TrustedUtcAnchor.Server(T0));
                    Assert.AreEqual(RewardLedgerOutcome.Rejected, res.Outcome, name);
                    Assert.AreEqual(expected, res.Reason, name);
                    outcomes.Add(name + "=" + res.Reason);
                }
                var r = Merge(game, a, b, graph, catalog);
                Assert.AreEqual("WonderPopMergeProhibited", r.Reason);
                outcomes.Add("merge=" + r.Reason);
            }
            else
            {
                var control = Merge(game, a, b, graph, catalog);
                Assert.IsTrue(control.Merged, control.Reason);
                outcomes.Add("control=merged");
                var settledGems = AddGrant(b, game, RewardSources.Daily, "day-gems", "PremiumGems", 5, T0.AddDays(-20), T0.AddDays(-19));
                var settledLedger = RewardLedger.FromSnapshot(settledGems.RewardLedgerSnapshot).Ledger;
                Assert.AreEqual(1, settledLedger.Prune(TrustedUtcAnchor.Server(T0.AddDays(200))));
                settledGems = Reledger(settledGems, settledLedger);
                var gemOpening = new Dictionary<string, long> { ["PremiumGems"] = 10 };
                var openingA = NewLedger(game, gemOpening);
                Grant(openingA, game, RewardSources.FirstClear, "L1", 20, T0);
                var openingB = Copy(openingA);
                foreach (var (name, left, right) in new[]
                         {
                             ("iap-remote", a, AddGrant(b, game, RewardSources.Purchase, "txn-1", "Coins", 100, T0.AddMinutes(40))),
                             ("iap-local", AddGrant(a, game, RewardSources.Purchase, "txn-1", "Coins", 100, T0.AddMinutes(40)), b),
                             ("iap-same-transaction-both", AddGrant(a, game, RewardSources.Purchase, "txn-1", "Coins", 100, T0.AddMinutes(40)),
                                 AddGrant(b, game, RewardSources.Purchase, "txn-1", "Coins", 100, T0.AddMinutes(40))),
                             ("iap-restore-other-transaction", AddGrant(a, game, RewardSources.Purchase, "txn-1", "Coins", 100, T0.AddMinutes(40)),
                                 AddGrant(b, game, RewardSources.Purchase, "txn-restore-2", "Coins", 100, T0.AddMinutes(50))),
                             ("ad-ssv-remote", a, AddGrant(b, game, RewardSources.AdServerSideVerified, "ad-1", "Boosters", 1, T0.AddMinutes(41))),
                             ("ad-ssv-local", AddGrant(a, game, RewardSources.AdServerSideVerified, "ad-1", "Boosters", 1, T0.AddMinutes(41)), b),
                             ("gems-live", a, AddGrant(b, game, RewardSources.Chest, "gem-chest", "PremiumGems", 5, T0.AddMinutes(42))),
                             ("gems-settled", a, settledGems),
                             ("gems-opening", Reledger(a, openingA), Reledger(b, openingB))
                         })
                {
                    foreach (var (l, r) in new[] { (left, right), (right, left) })
                    {
                        var res = Merge(game, l, r, graph, catalog);
                        Assert.IsFalse(res.Merged, name + " must not merge");
                        Assert.AreEqual(MergeStrategy.ManualRequired, res.Strategy, name);
                        Assert.IsNull(res.Result, name);
                        Assert.AreEqual(R.PremiumReconciliationOnHold, res.Reason, name);
                    }
                    outcomes.Add(name + "=" + R.PremiumReconciliationOnHold);
                }
            }
            Log(log, "premium", outcomes);
            Finish("M17_012_06_PremiumPurchaseAndAdGrantsStayManualRequired", game, log, Pick(Golden.PremiumOnHold, game));
        }

        // ---------------- 07: the paid-flow source set is closed ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M17_012_07_PaidFlowSourceSetIsClosed(string game)
        {
            var log = new StringBuilder();
            var graph = Graph(game);
            var catalog = Catalog(game);
            var (a, b) = ValidPair(game, graph, catalog);
            // Any new reward source must be classified here before it can be merged: the set is pinned exactly.
            CollectionAssert.AreEqual(new[]
            {
                "first_clear", "level_win", "streak", "chest", "earned_pack", "daily", "weekly", "weekly_personal_best",
                "seasonal_collection", "tournament", "catch_up", "iap", "ad_ssv", "alt_mode"
            }, RewardSources.All.ToArray());
            CollectionAssert.AreEqual(new[]
            {
                "daily", "weekly", "weekly_personal_best", "seasonal_collection", "tournament", "catch_up", "alt_mode"
            }, RewardSources.Windowed.ToArray());
            var paidFlow = new[] { RewardSources.Purchase, RewardSources.AdServerSideVerified };
            var outcomes = new List<string>();
            foreach (var source in RewardSources.All)
            {
                var windowed = RewardSources.IsWindowed(source);
                var asset = source == RewardSources.AdServerSideVerified ? "Boosters" : "Coins";
                if (game == WonderPop)
                {
                    if (paidFlow.Contains(source))
                    {
                        var rejected = NewLedger(game).TryGrant(new RewardLedgerRequest(game, Player, source, "src-" + source,
                            new Dictionary<string, long> { [asset] = 7 }, T0, windowed ? T0.AddHours(12) : (DateTime?)null),
                            TrustedUtcAnchor.Server(T0));
                        Assert.AreEqual(RewardLedgerOutcome.Rejected, rejected.Outcome, source);
                        outcomes.Add(source + "=" + rejected.Reason);
                    }
                    continue;
                }
                var withGrant = AddGrant(b, game, source, "src-" + source, asset, 7, T0.AddMinutes(45),
                    windowed ? T0.AddMinutes(45).AddHours(12) : (DateTime?)null);
                var res = Merge(game, a, withGrant, graph, catalog);
                if (paidFlow.Contains(source))
                    Assert.AreEqual(R.PremiumReconciliationOnHold, res.Reason, source + " is a paid-flow source");
                else
                    Assert.IsTrue(res.Merged, source + " is a free source: " + res.Reason);
                outcomes.Add(source + "=" + (res.Merged ? "merged" : res.Reason));
            }
            if (game != WonderPop)
            {
                // earned_pack, chest and tournament must never record paid flows; a paid currency recorded under them is
                // still held back by the PremiumGems amount check.
                foreach (var source in new[] { RewardSources.EarnedPack, RewardSources.Chest, RewardSources.Tournament })
                {
                    var gems = AddGrant(b, game, source, "gems-" + source, "PremiumGems", 3, T0.AddMinutes(46),
                        RewardSources.IsWindowed(source) ? T0.AddMinutes(46).AddHours(12) : (DateTime?)null);
                    var res = Merge(game, a, gems, graph, catalog);
                    Assert.AreEqual(R.PremiumReconciliationOnHold, res.Reason, source + " with PremiumGems");
                    outcomes.Add(source + "+PremiumGems=" + res.Reason);
                }
            }
            Log(log, "sources", outcomes);
            Finish("M17_012_07_PaidFlowSourceSetIsClosed", game, log, Pick(Golden.PaidSourceSet, game));
        }

        // ---------------- helpers ----------------

        private static ProgressionGraph Graph(string game) => new ProgressionGraph(
            new[] { new WorldDefinition("w1", game) },
            new[] { new ChapterDefinition("c1", "w1") },
            new[]
            {
                new LevelDefinition("L1", "c1"),
                new LevelDefinition("L2", "c1", new[] { "L1" }),
                new LevelDefinition("L3", "c1", new[] { "L2" }, 2),
                new LevelDefinition("L4", "c1", new[] { "L2" }),
                new LevelDefinition("L5", "c1", new[] { "L3", "L4" }, 3)
            });

        private static CollectionCatalog Catalog(string game) => new CollectionCatalog(game,
            new[]
            {
                new CollectionItemDefinition("I1", "S1", CollectionItemKind.Card),
                new CollectionItemDefinition("I2", "S1", CollectionItemKind.Card),
                new CollectionItemDefinition("I3", "S2", CollectionItemKind.Card),
                new CollectionItemDefinition("I4", "S2", CollectionItemKind.Card)
            },
            new[]
            {
                new CollectionSetDefinition("S1", new[] { "I1", "I2" }, "set-s1"),
                new CollectionSetDefinition("S2", new[] { "I3", "I4" }, "set-s2")
            });

        private static UnlockSnapshot Start() => new UnlockSnapshot(null, new[] { "L1" });

        private static UnlockSnapshot Win(ProgressionGraph graph, UnlockSnapshot s, string attemptId, string level, int score) =>
            UnlockPlanner.ApplyVerifiedWin(graph, s,
                new LevelResultAttempt(attemptId, level, true, score, Thresholds.StarsFor(score)), Thresholds).Result;

        private static CollectionSnapshot Earn(CollectionCatalog catalog, CollectionSnapshot s, string earnId, string item) =>
            CollectionPlanner.Earn(catalog, s, earnId, item).Result;

        private static RewardLedger NewLedger(string game, IReadOnlyDictionary<string, long> opening = null) =>
            new RewardLedger(game, Player, opening);

        private static ProgressSaveState AddGrant(ProgressSaveState s, string game, string source, string instance, string asset,
            long amount, DateTime at, DateTime? expires = null)
        {
            var l = RewardLedger.FromSnapshot(s.RewardLedgerSnapshot).Ledger;
            var res = l.TryGrant(new RewardLedgerRequest(game, Player, source, instance,
                new Dictionary<string, long> { [asset] = amount }, at, expires), TrustedUtcAnchor.Server(at));
            Assert.AreEqual(RewardLedgerOutcome.Applied, res.Outcome, res.Reason);
            return Reledger(s, l);
        }

        private static RewardLedger Copy(RewardLedger l) => RewardLedger.FromSnapshot(l.ToSnapshot()).Ledger;

        private static void Grant(RewardLedger l, string game, string source, string instance, long amount, DateTime at,
            CurrencyType asset = CurrencyType.Coins, string reference = null)
        {
            var res = l.TryGrant(new RewardLedgerRequest(game, Player, source, instance,
                new Dictionary<string, long> { [asset.ToString()] = amount }, at, null, reference), TrustedUtcAnchor.Server(at));
            Assert.AreEqual(RewardLedgerOutcome.Applied, res.Outcome, res.Reason);
        }

        private static ProgressSaveState State(string game, int revision, int baseRevision, DateTime saved, DateTime baseSaved,
            UnlockSnapshot unlocks, CollectionSnapshot collection, RewardLedger ledger) =>
            new ProgressSaveState(game, Player, revision, baseRevision, saved, baseSaved, unlocks, collection, ledger.ToSnapshot());

        private static ProgressMergeResult Merge(string game, ProgressSaveState a, ProgressSaveState b, ProgressionGraph graph,
            CollectionCatalog catalog) =>
            ProgressMergeGate.TryAutoMerge(game, ConflictRecord.Create(game, a.Revision, b.Revision), a.ToCanonical(),
                b.ToCanonical(), graph, catalog, Now);

        /// <summary>Two valid divergent saves from base revision 3 (T0), both merge-safe.</summary>
        private static (ProgressSaveState, ProgressSaveState) ValidPair(string game, ProgressionGraph graph, CollectionCatalog catalog)
        {
            var baseUnlocks = Win(graph, Start(), "a0", "L1", 120);
            var baseCollection = Earn(catalog, new CollectionSnapshot(game), "e1", "I1");
            var baseLedger = NewLedger(game);
            Grant(baseLedger, game, RewardSources.FirstClear, "L1", 20, T0);
            var la = Copy(baseLedger);
            Grant(la, game, RewardSources.FirstClear, "L2", 50, T0.AddMinutes(30));
            var a = State(game, 5, 3, T0.AddHours(1), T0, Win(graph, baseUnlocks, "a1", "L2", 210),
                Earn(catalog, baseCollection, "e2", "I2"), la);
            var b = State(game, 4, 3, T0.AddHours(2), T0, Win(graph, baseUnlocks, "a2", "L2", 320), baseCollection, Copy(la));
            return (a, b);
        }

        private static ProgressSaveState RandomState(string game, ProgressionGraph graph, CollectionCatalog catalog, Random rng, int index)
        {
            var unlocks = Win(graph, Start(), "base-a0", "L1", 150);
            var wins = rng.Next(0, 5);
            for (var w = 0; w < wins; w++)
            {
                var playable = unlocks.UnlockedLevelIds.ToList();
                unlocks = Win(graph, unlocks, "s" + index + "-a" + w, playable[rng.Next(playable.Count)], rng.Next(100, 360));
            }
            // Collections follow one of two histories so that some pairs diverge.
            var history = rng.Next(4) == 0 ? new[] { ("x1", "I3"), ("x2", "I4") } : new[] { ("e1", "I1"), ("e2", "I2"), ("e3", "I3"), ("e4", "I4") };
            var collection = new CollectionSnapshot(game);
            foreach (var (earn, item) in history.Take(rng.Next(0, history.Length + 1)))
                collection = Earn(catalog, collection, earn, item);
            // Grants come from a fixed pool (one payload and grant time per key), except that the L3 first clear pays 41
            // instead of 40 in about one state in six: those keys conflict (GrantConflict) with the normal payload.
            var ledger = NewLedger(game);
            var pool = new[] { ("L1", 20L), ("L2", 50L), ("L3", 40L), ("L4", 30L), ("L5", 60L) };
            foreach (var (level, coins) in pool)
                if (rng.Next(2) == 0)
                    Grant(ledger, game, RewardSources.FirstClear, level, level == "L3" && rng.Next(3) == 0 ? 41 : coins,
                        T0.AddMinutes(coins));
            // Two consistent sync points (revision 3 at T0, or revision 4 ten minutes later), so the later-base rule and
            // mixed-base pairs are exercised.
            var laterBase = rng.Next(3) == 0;
            var baseRevision = laterBase ? 4 : 3;
            var baseSaved = laterBase ? T0.AddMinutes(10) : T0;
            return State(game, baseRevision + wins + rng.Next(1, 3), baseRevision, baseSaved.AddMinutes(rng.Next(1, 120)),
                baseSaved, unlocks, collection, ledger);
        }

        private static ProgressSaveState Rebuild(ProgressSaveState s, string game = null, string player = null, int? revision = null,
            int? baseRevision = null, DateTime? saved = null, DateTime? baseSaved = null, UnlockSnapshot unlocks = null,
            CollectionSnapshot collection = null, string ledger = null) =>
            new ProgressSaveState(game ?? s.GameId, player ?? s.PlayerId, revision ?? s.Revision, baseRevision ?? s.BaseRevision,
                saved ?? s.SavedUtc, baseSaved ?? s.BaseSavedUtc, unlocks ?? s.Unlocks, collection ?? s.Collection,
                ledger ?? s.RewardLedgerSnapshot);

        private static ProgressSaveState Retime(ProgressSaveState s, int? revision = null, int? baseRevision = null,
            DateTime? saved = null, DateTime? baseSaved = null) =>
            Rebuild(s, revision: revision, baseRevision: baseRevision, saved: saved, baseSaved: baseSaved);

        private static ProgressSaveState Reown(ProgressSaveState s, string player) => Rebuild(s, player: player);
        private static ProgressSaveState Reunlock(ProgressSaveState s, UnlockSnapshot u) => Rebuild(s, unlocks: u);
        private static ProgressSaveState Recollect(ProgressSaveState s, CollectionSnapshot c) => Rebuild(s, collection: c);
        private static ProgressSaveState Reledger(ProgressSaveState s, RewardLedger l) => Rebuild(s, ledger: l.ToSnapshot());

        private static ProgressSaveState Rebrand(ProgressSaveState s, string game, ProgressionGraph graph, CollectionCatalog catalog)
        {
            var ledger = new RewardLedger(game, s.PlayerId);
            return Rebuild(s, game: game, collection: new CollectionSnapshot(game), ledger: ledger.ToSnapshot());
        }

        /// <summary>Replaces the base grant set with first_clear L1 (20) plus first_clear L2 with the given payload.</summary>
        private static ProgressSaveState Regrant(ProgressSaveState s, string game, long amount, DateTime at, string reference = null)
        {
            var l = NewLedger(game);
            Grant(l, game, RewardSources.FirstClear, "L1", 20, T0);
            Grant(l, game, RewardSources.FirstClear, "L2", amount, at, reference: reference);
            return Reledger(s, l);
        }

        /// <summary>Adds one live catch_up grant (same key, amounts and expiry on both devices) granted at the given time.</summary>
        private static ProgressSaveState CatchUp(ProgressSaveState s, string game, DateTime grantedAt)
        {
            var l = RewardLedger.FromSnapshot(s.RewardLedgerSnapshot).Ledger;
            var res = l.TryGrant(new RewardLedgerRequest(game, Player, RewardSources.CatchUp, "comeback-w1",
                new Dictionary<string, long> { ["Coins"] = 25 }, grantedAt, T0.AddDays(3)), TrustedUtcAnchor.Server(grantedAt));
            Assert.AreEqual(RewardLedgerOutcome.Applied, res.Outcome, res.Reason);
            return Reledger(s, l);
        }

        /// <summary>Adds 9000 distinct processed attempt ids (about 150 KiB): one side loads, the union does not.</summary>
        private static ProgressSaveState ManyAttempts(ProgressSaveState s, string tag) =>
            Reunlock(s, new UnlockSnapshot(s.Unlocks.HighestStars, s.Unlocks.UnlockedLevelIds,
                s.Unlocks.ProcessedAttemptIds.Concat(Enumerable.Range(0, 9000).Select(i => "bulk-" + tag + "-" + i.ToString("D6")))));

        private static string Key(CollectionSnapshot c) =>
            string.Join(",", c.ProcessedEarnIds) + "|" + string.Join(",", c.Counts.OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => x.Key + "=" + x.Value)) + "|" + string.Join(",", c.CompletedSetIds) + "|" + string.Join(",", c.ClaimedSetRewardIds);

        private static string Pick(string[] goldens, string game) => game == WonderPop ? goldens[1] : goldens[0];

        private static void Log(StringBuilder log, string name, IEnumerable<string> items) =>
            log.Append(name).Append('=').Append(string.Join(";", items)).Append('\n');

        private static void Finish(string caseName, string profileId, StringBuilder log, string golden)
        {
            var digest = Sha(log.ToString());
            if (!StringComparer.Ordinal.Equals(golden, digest))
                Assert.Fail("Golden digest mismatch for " + caseName + " actual=" + digest + " expected=" + golden + " log:" +
                            log.ToString().Replace('\n', '|'));
            var tree = M24ReceiptSource.Tree.Value;
            Assert.Pass(string.Join("|", ReceiptSchema, "case=" + caseName, "profile=" + profileId,
                "engineApi=" + EngineCompatibility.Api, "sha=" + M24ReceiptSource.HeadSha(), "tree=" + tree.State,
                "why=" + tree.Why, "gen=" + tree.UnityGenerated, "defs=" + tree.SettingsHash, "src=" + tree.SourceHash,
                "digest=" + digest));
        }

        private static string Sha(string value)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(b => b.ToString("x2")));
        }
    }
}
