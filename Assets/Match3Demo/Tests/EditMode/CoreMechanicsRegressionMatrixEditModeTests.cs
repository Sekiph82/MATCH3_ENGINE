using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Match3.Engine.Runtime;
using Match3.Engine.Runtime.LiveOps;
using NUnit.Framework;

namespace Match3.Engine.Demo.Tests
{
    // ENG-M24-001 core mechanics regression matrix (IMPLEMENTED_PARTIAL; final acceptance needs a rerun at the
    // release-candidate SHA plus independent QA).
    //
    // Every case runs once per real GameProfileCatalog ID. Match detection comes ONLY from the pinned LibraStack SDK
    // solver (NeutralSdkSnapshotValidator); clears, gravity, refill, specials, obstacles, boosters, scoring and replay
    // use the real engine planners. Nothing is mocked. Core mechanics are profile-neutral, so each case also pins a
    // golden digest that must be identical for all five profiles; profile identity must still bind replays and run IDs.
    //
    // Each passing case ends with Assert.Pass(receipt). Tools/AssertM24CoreRegressionTests.py reads those receipts from
    // the NUnit XML and fails closed on a missing, skipped, inconclusive, duplicated or failed case, a missing profile,
    // a profile-dependent digest, a source SHA other than the expected one, a dirty tree (only Unity's rewrite of the
    // named SourceInfo.UnityGeneratedFiles is excused; why= says which check fired), or compile settings/sources that
    // differ from the expected commit.
    public sealed class CoreMechanicsRegressionMatrixEditModeTests
    {
        public const string ReceiptSchema = "M24R4";
        private const int N = 7;

        // Golden digests (ENG-M24-001; 02/05/07/08 re-pinned by the hardening round because their logs gained new fields).
        // A change here is a mechanics change and needs review. Semantic assertions run before every golden check.
        internal static class Golden
        {
            public const string Shapes = "5e69f7190087b7c18dd2cd98ffe58dd9f349736f6eb6aa3e669376bfb08a3521";
            public const string SolverParity = "07df322131257a52ba3a73bf05eeb4924234146de68317b515e0e8b61aea2f47";
            public const string Specials = "66d1b2b25b1c8302544aaed0f20ee5ff49f37624bd39c6b39a5aab5d0096eef3";
            public const string Obstacles = "8aa53a6dbf39cfe6ab92097ceeeee5d50dc3dcc1faad255955cdc9bf4d023658";
            public const string GravityRefill = "19331c0948a9790d8d1d7b2be37cae6278ddd41b8d1c6f3a6f136f3bde9c2a6c";
            public const string Boosters = "a8bd792767532075dfac671c37506170fe355ae763a05470984e0d116eca7f49";
            public const string CascadeReplay = "7a54437d34ad39c2e777f8af3d8e92305582d227f3ae1916c104e6a8d7a703de";
            public const string FailClosed = "2cc43ee791b2652b9e1bfcc9edca932fc5b855f80d11271aacd60dcd8db4ba42";
        }

        public static IEnumerable<string> Profiles => GameProfileCatalog.Ids;

        private static BoardPosition P(int row, int column) => new BoardPosition(row, column);

        // ---------------- 00: matrix coverage ----------------

        [Test]
        public void M24_001_00_MatrixCoversExactlyTheFiveCatalogProfilesAndThePinnedSdk()
        {
            var expected = new[] { "Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop" };
            CollectionAssert.AreEqual(expected, GameProfileCatalog.Ids.ToArray());
            CollectionAssert.AreEqual(expected, Profiles.ToArray());
            var placeholders = GameProfileCatalog.LoadPlaceholders();
            Assert.AreEqual(5, placeholders.Count);
            foreach (var id in expected)
                Assert.AreEqual(id, GameProfileCatalog.RequireProfile(placeholders, id).Id);

            // The SDK pin used as matcher ID must be the commit actually pinned in Packages/manifest.json.
            var root = SourceInfo.RepositoryRoot();
            Assert.IsNotNull(root, "Repository root (with Packages/manifest.json) not found.");
            var manifest = File.ReadAllText(Path.Combine(root, "Packages", "manifest.json"));
            var pin = AlternativeModesEditModeTests.SdkPin.Substring(AlternativeModesEditModeTests.SdkPin.IndexOf('@') + 1);
            StringAssert.Contains("LibraStack/Match3-SDK.git?path=src/Match3.UnityPackage/Assets/Plugins/Match3#" + pin, manifest);

            Pass("M24_001_00_MatrixCoversExactlyTheFiveCatalogProfilesAndThePinnedSdk", "ALL", "-",
                Sha(string.Join(",", expected) + "|" + pin));
        }

        // ---------------- 01: 3 / 4 / 5 / L / T from real SDK runs ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_001_01_SdkRunsClassifyThreeFourFiveLAndT(string profileId)
        {
            RequirePlaceholder(profileId);
            var sdk = Sdk();
            var log = new StringBuilder();

            // Background (r+c)%3 over B/C/D has no run of three; every run below is the overlaid A shape.
            Assert.AreEqual(0, sdk.GetSdkMatchRuns(Shape()).Count, "background must be match-free");

            var three = Classify(sdk, Shape(P(3, 1), P(3, 2), P(3, 3)), null, log, "three");
            AssertPlan(three.Single(), MatchShapeKind.Three, MatchSpecialKind.None, P(3, 1), 3);

            var fourH = Classify(sdk, Shape(P(3, 1), P(3, 2), P(3, 3), P(3, 4)), new[] { P(3, 3) }, log, "fourH");
            AssertPlan(fourH.Single(), MatchShapeKind.StraightFour, MatchSpecialKind.HorizontalLine, P(3, 3), 4);

            var fourV = Classify(sdk, Shape(P(1, 3), P(2, 3), P(3, 3), P(4, 3)), null, log, "fourV");
            AssertPlan(fourV.Single(), MatchShapeKind.StraightFour, MatchSpecialKind.VerticalLine, P(1, 3), 4);

            var five = Classify(sdk, Shape(P(3, 1), P(3, 2), P(3, 3), P(3, 4), P(3, 5)), new[] { P(3, 2) }, log, "five");
            AssertPlan(five.Single(), MatchShapeKind.StraightFivePlus, MatchSpecialKind.Color, P(3, 2), 5);

            var l = Classify(sdk, Shape(P(3, 1), P(4, 1), P(5, 1), P(5, 2), P(5, 3)), null, log, "L");
            AssertPlan(l.Single(), MatchShapeKind.L, MatchSpecialKind.Area, P(5, 1), 5);

            var t = Classify(sdk, Shape(P(1, 1), P(1, 2), P(1, 3), P(2, 2), P(3, 2)), null, log, "T");
            AssertPlan(t.Single(), MatchShapeKind.T, MatchSpecialKind.Area, P(1, 2), 5);

            // Two disjoint groups stay two plans; a 3x3 plus (5 cells, cross in both interiors) is a T.
            var two = Classify(sdk, Shape(P(0, 0), P(0, 1), P(0, 2), P(4, 6), P(5, 6), P(6, 6)), null, log, "two");
            Assert.AreEqual(2, two.Count);
            Assert.IsTrue(two.All(x => x.Shape == MatchShapeKind.Three));
            var plus = Classify(sdk, Shape(P(2, 3), P(3, 2), P(3, 3), P(3, 4), P(4, 3)), null, log, "plus");
            AssertPlan(plus.Single(), MatchShapeKind.T, MatchSpecialKind.Area, P(3, 3), 5);

            // A real swap creates the run: the SDK accepts it as a legal move and the swapped board classifies as 4.
            var preSwap = Shape(P(3, 1), P(3, 2), P(2, 3), P(3, 4));
            var swap = new SwapCandidate(P(2, 3), P(3, 3));
            Assert.IsTrue(sdk.FindRealLegalMoves(preSwap).Accepted.Contains(swap), "SDK must accept the shape-making swap");
            var swapped = Swap(preSwap, swap);
            var made = Classify(sdk, swapped, new[] { swap.Target }, log, "swapMade4");
            AssertPlan(made.Single(), MatchShapeKind.StraightFour, MatchSpecialKind.HorizontalLine, P(3, 3), 4);

            Finish("M24_001_01_SdkRunsClassifyThreeFourFiveLAndT", profileId, "-", log, Golden.Shapes);
        }

        // ---------------- 02: solver parity ----------------

        private static readonly uint[] ParitySeeds = { 1u, 7u, 42u, 1013u, 20261013u, 20261214u };

        [TestCaseSource(nameof(Profiles))]
        public void M24_001_02_SdkCandidateSolveMatchesFullBoardSolveOnSpawnedBoards(string profileId)
        {
            RequirePlaceholder(profileId);
            var sdk = Sdk();
            var log = new StringBuilder();
            int legalTotal = 0, illegalTotal = 0;
            foreach (var seed in ParitySeeds)
            {
                // Real opening board: engine seeded spawn, SDK-settled cascade and SDK-validated reshuffle.
                var board = Opening(profileId, seed);
                Assert.AreEqual(0, sdk.GetSdkMatchRuns(board).Count);
                Assert.IsFalse(sdk.HasInitialMatch(board));

                var accepted = new HashSet<SwapCandidate>(sdk.FindRealLegalMoves(board).Accepted);
                var geometric = Geometric();
                var legalForSeed = 0;
                Assert.AreEqual(2 * N * (N - 1), geometric.Count);
                foreach (var c in geometric)
                {
                    var runs = sdk.GetSdkMatchRuns(Swap(board, c));
                    var full = runs.Count > 0;
                    Assert.AreEqual(full, accepted.Contains(c),
                        "SDK parity mismatch seed " + seed + " swap " + c.Source + ">" + c.Target);
                    if (!full) { illegalTotal++; continue; }
                    legalTotal++;
                    legalForSeed++;
                    // Every new run must pass through a swapped cell, and the planner conserves run cells.
                    Assert.IsTrue(runs.All(r => r.Cells.Contains(c.Source) || r.Cells.Contains(c.Target)));
                    var plans = SpecialMatchPlanner.Plan(runs, new[] { c.Target, c.Source });
                    CollectionAssert.AreEquivalent(runs.SelectMany(r => r.Cells).Distinct().ToArray(),
                        plans.SelectMany(p => p.MatchedCells).ToArray());
                    log.Append(seed).Append(':').Append(c.Source).Append('>').Append(c.Target).Append('=')
                        .Append(SpecialGoldenHasher.HashMatchPlans(plans)).Append(';');
                }
                Assert.AreEqual(legalForSeed, accepted.Count, "SDK legal-move count must equal full-board legal count, seed " + seed);
                log.Append('#').Append(legalForSeed).Append('#').Append(Snapshot(board)).Append('\n');
            }
            Assert.Greater(legalTotal, 0);
            Assert.Greater(illegalTotal, 0);
            Finish("M24_001_02_SdkCandidateSolveMatchesFullBoardSolveOnSpawnedBoards", profileId,
                string.Join(",", ParitySeeds), log, Golden.SolverParity);
        }

        // ---------------- 03: specials and special pairs ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_001_03_SpecialEffectsAndPairsResolveCanonically(string profileId)
        {
            var placeholder = RequirePlaceholder(profileId);
            var log = new StringBuilder();
            var board = SpecialBoard();
            var center = P(3, 3);
            int bCount = board.Cells.Values.Count(x => x.ContentId == "B");

            Effect(log, "H", board, new SpecialActivation(SpecialActivationKind.HorizontalLine, center), null, 7);
            Effect(log, "V", board, new SpecialActivation(SpecialActivationKind.VerticalLine, center), null, 7);
            Effect(log, "A1", board, new SpecialActivation(SpecialActivationKind.Area, center), null, 9);
            Effect(log, "A1corner", board, new SpecialActivation(SpecialActivationKind.Area, P(0, 0)), null, 4);
            Effect(log, "A2", board, new SpecialActivation(SpecialActivationKind.Area, center, 2), null, 25);
            Effect(log, "Cb", board, new SpecialActivation(SpecialActivationKind.Color, center, targetColor: "B"), null, bCount);

            // Pairs.
            Effect(log, "HV", board, new SpecialActivation(SpecialActivationKind.HorizontalLine, center),
                new SpecialActivation(SpecialActivationKind.VerticalLine, P(3, 4)), 13);
            Effect(log, "AA", board, new SpecialActivation(SpecialActivationKind.Area, center),
                new SpecialActivation(SpecialActivationKind.Area, P(3, 4)), 25);
            Effect(log, "CC", board, new SpecialActivation(SpecialActivationKind.Color, center),
                new SpecialActivation(SpecialActivationKind.Color, P(3, 4)), N * N);
            var ch = Effect(log, "CH", board, new SpecialActivation(SpecialActivationKind.Color, center, targetColor: "B"),
                new SpecialActivation(SpecialActivationKind.HorizontalLine, P(3, 4)), -1);
            Assert.AreEqual(bCount, ch.Conversions.Count, "color+line converts every B cell");
            Assert.IsTrue(ch.Conversions.All(x => x.ToKind == SpecialActivationKind.HorizontalLine));

            // Chains: a line hitting a stored vertical special triggers it at stage 1.
            var chained = SpecialBoard(special: (P(3, 5), SpecialActivationKind.VerticalLine));
            var chain = Effect(log, "Hchain", chained, new SpecialActivation(SpecialActivationKind.HorizontalLine, center), null, 13);
            Assert.AreEqual(2, chain.Activations.Count);
            Assert.IsTrue(chain.Hits.Any(h => h.Stage == 1 && h.Source == SpecialActivationKind.VerticalLine));

            // A stopper ends line propagation after being hit; a locked cell is skipped (not hit) but does not stop the line.
            var stopped = SpecialBoard(stopper: P(3, 5), locked: P(3, 1));
            var stop = Effect(log, "Hstop", stopped, new SpecialActivation(SpecialActivationKind.HorizontalLine, center), null, 5);
            CollectionAssert.AreEquivalent(new[] { P(3, 0), P(3, 2), P(3, 3), P(3, 4), P(3, 5) }, stop.Hits.Select(h => h.Position).ToArray());

            // Targeted is seeded: same seed same target.
            var t1 = SpecialEffectPlanner.Resolve(board, new SpecialActivation(SpecialActivationKind.Targeted, center), null, 99u);
            var t2 = SpecialEffectPlanner.Resolve(board, new SpecialActivation(SpecialActivationKind.Targeted, center), null, 99u);
            Assert.AreEqual(1, t1.Hits.Count);
            Assert.AreEqual(SpecialGoldenHasher.HashEffectPlan(t1), SpecialGoldenHasher.HashEffectPlan(t2));
            log.Append("T99=").Append(SpecialGoldenHasher.HashEffectPlan(t1)).Append('\n');

            // Optional 2x2 square is profile-gated: placeholder profiles never detect it, an opted-in profile does.
            var square = SpecialBoard(squareAt: P(0, 0));
            Assert.AreEqual(0, OptionalSquareSpecialDetector.Detect(square, placeholder).Count);
            var optedIn = new GameProfile(profileId, placeholder.ThemeBindingKey, placeholder.AgeRule, placeholder.ContentChannel,
                new[] { new FeatureFlag("match_2x2", EngineCompatibility.MinimumCapability),
                        new FeatureFlag("targeted_missile", EngineCompatibility.MinimumCapability) });
            var found = OptionalSquareSpecialDetector.Detect(square, optedIn);
            Assert.AreEqual(1, found.Count);
            CollectionAssert.AreEquivalent(new[] { P(0, 0), P(0, 1), P(1, 0), P(1, 1) }, found[0].Cells.ToArray());
            log.Append("SQ=").Append(found.Count).Append('@').Append(found[0].Anchor).Append('\n');

            Finish("M24_001_03_SpecialEffectsAndPairsResolveCanonically", profileId, "1,99", log, Golden.Specials);
        }

        // ---------------- 04: obstacles ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_001_04_ObstacleDamageBeamsSpreadAndCountdown(string profileId)
        {
            RequirePlaceholder(profileId);
            var log = new StringBuilder();
            var defs = new[]
            {
                new ObstacleDefinition("crate", 2, goalKey: "crate"),
                new ObstacleDefinition("ice", 1, goalKey: "ice"),
                new ObstacleDefinition("chain", 1, immobilizesPiece: true, lineInteraction: LineInteraction.StopAfterDamage),
                new ObstacleDefinition("stone", 3, areaDamageAllowed: false, lineInteraction: LineInteraction.AbsorbWithoutDamage),
                new ObstacleDefinition("slime", 1, spreads: true)
            };
            var snapshot = new ObstacleSnapshot(5, 5, new[]
            {
                new ObstacleState("crate1", "crate", P(0, 0), ObstacleLayerKind.Piece, 2),
                new ObstacleState("ice1", "ice", P(0, 0), ObstacleLayerKind.Underlay, 1),
                new ObstacleState("chain1", "chain", P(2, 2), ObstacleLayerKind.Overlay, 1),
                new ObstacleState("stone1", "stone", P(4, 4), ObstacleLayerKind.Cell, 3),
                new ObstacleState("slime1", "slime", P(4, 0), ObstacleLayerKind.Overlay, 1)
            });

            // Multi-hit + phase dedup + exactly-once goal receipts.
            var first = ObstacleDamagePlanner.Plan(snapshot, defs, new[]
            {
                new ObstacleHitRequest(P(0, 0), ObstacleDamageKind.Normal, "phase1"),
                new ObstacleHitRequest(P(0, 0), ObstacleDamageKind.Normal, "phase1")
            });
            Assert.AreEqual(1, first.Result.ByInstanceId["crate1"].Durability, "one hit per instance per phase");
            Assert.IsFalse(first.Result.ByInstanceId.ContainsKey("ice1"));
            Assert.AreEqual(new[] { "ice" }, first.GoalReceipts.Select(g => g.GoalKey).ToArray());
            var second = ObstacleDamagePlanner.Plan(first.Result, defs,
                new[] { new ObstacleHitRequest(P(0, 0), ObstacleDamageKind.Normal, "phase2") }, first.ProcessedGoalReceiptIds);
            Assert.IsFalse(second.Result.ByInstanceId.ContainsKey("crate1"));
            Assert.AreEqual(new[] { "crate" }, second.GoalReceipts.Select(g => g.GoalKey).ToArray());
            var replayed = ObstacleDamagePlanner.Plan(first.Result, defs,
                new[] { new ObstacleHitRequest(P(0, 0), ObstacleDamageKind.Normal, "phase2") }, second.ProcessedGoalReceiptIds);
            Assert.AreEqual(0, replayed.GoalReceipts.Count, "goal progress is exactly once");
            Log(log, "dmg", first.DamageReceipts.Concat(second.DamageReceipts)
                .Select(r => r.InstanceId + "@" + r.PhaseId + ":" + r.Before + ">" + r.After));

            // Area and line rules.
            var area = ObstacleDamagePlanner.Plan(snapshot, defs, new[] { new ObstacleHitRequest(P(4, 4), ObstacleDamageKind.Area, "a") });
            Assert.AreEqual(0, area.DamageReceipts.Count, "stone ignores area damage");
            var line = ObstacleDamagePlanner.Plan(snapshot, defs, new[] { new ObstacleHitRequest(P(4, 4), ObstacleDamageKind.Line, "l") });
            Assert.AreEqual(0, line.DamageReceipts.Count, "stone absorbs line damage");
            var normal = ObstacleDamagePlanner.Plan(snapshot, defs, new[] { new ObstacleHitRequest(P(4, 4), ObstacleDamageKind.Normal, "n", 2) });
            Assert.AreEqual(1, normal.Result.ByInstanceId["stone1"].Durability);

            // Beams: chain stops after damage, stone absorbs without damage.
            var beam = ObstacleBeamPlanner.PlanLine(snapshot, defs, Enumerable.Range(0, 5).Select(c => P(2, c)), "beam1");
            Assert.IsTrue(beam.Stopped);
            Assert.AreEqual(P(2, 2), beam.StopPosition.Value);
            Assert.AreEqual(1, beam.Hits.Count);
            var beam2 = ObstacleBeamPlanner.PlanLine(snapshot, defs, Enumerable.Range(0, 5).Select(c => P(4, c)), "beam2");
            Assert.IsTrue(beam2.Stopped);
            Assert.AreEqual(P(4, 4), beam2.StopPosition.Value);
            Assert.IsTrue(beam2.Hits.All(h => !h.Position.Equals(P(4, 4))));
            Assert.IsTrue(ObstacleDamagePlanner.IsPieceImmobilized(snapshot, defs, P(2, 2)));
            Assert.IsFalse(ObstacleDamagePlanner.IsPieceImmobilized(snapshot, defs, P(1, 1)));
            Log(log, "beam", beam.Hits.Concat(beam2.Hits).Select(h => h.Position + "|" + h.PhaseId));

            // Spread only after a committed player turn, seeded, once per turn ID.
            var turn = new TurnReceipt("turn1", TurnMutationKind.PlayerMove, true);
            var spread = ObstacleSpreadPlanner.Plan(snapshot, defs, turn, 31u);
            var spreadAgain = ObstacleSpreadPlanner.Plan(snapshot, defs, turn, 31u);
            Assert.AreEqual(1, spread.Spawned.Count);
            Assert.AreEqual(spread.Spawned[0].Position, spreadAgain.Spawned[0].Position);
            Assert.AreEqual(0, ObstacleSpreadPlanner.Plan(snapshot, defs,
                new TurnReceipt("c1", TurnMutationKind.Cascade, true), 31u).Spawned.Count);
            Assert.AreEqual(0, ObstacleSpreadPlanner.Plan(snapshot, defs,
                new TurnReceipt("p1", TurnMutationKind.PlayerMove, false), 31u).Spawned.Count);
            Assert.AreEqual(0, ObstacleSpreadPlanner.Plan(spread.Result, defs, turn, 31u,
                processedTurnIds: spread.ProcessedTurnIds).Spawned.Count);
            log.Append("spread=").Append(spread.Spawned[0].Position).Append('\n');

            // Countdown: loss, goal-win precedence, detonate, and no tick on non-player turns.
            var fuses = new[] { new CountdownState("bomb1", P(1, 1), 1, CountdownZeroRule.Lose) };
            Assert.AreEqual(CountdownOutcome.Loss, CountdownPlanner.Plan(fuses, turn, null, false).Outcome);
            Assert.AreEqual(CountdownOutcome.GoalWinPrecedence, CountdownPlanner.Plan(fuses, turn, null, true).Outcome);
            Assert.AreEqual(CountdownOutcome.Detonate, CountdownPlanner.Plan(
                new[] { new CountdownState("bomb2", P(1, 1), 1, CountdownZeroRule.Detonate) }, turn, null, false).Outcome);
            var idle = CountdownPlanner.Plan(fuses, new TurnReceipt("b1", TurnMutationKind.Booster, true), null, false);
            Assert.AreEqual(CountdownOutcome.None, idle.Outcome);
            Assert.AreEqual(1, idle.States[0].FuseRemaining);
            log.Append("countdown=ok\n");

            Finish("M24_001_04_ObstacleDamageBeamsSpreadAndCountdown", profileId, "31", log, Golden.Obstacles);
        }

        // ---------------- 05: gravity and refill ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_001_05_GravityAndSeededRefillAfterSdkClear(string profileId)
        {
            RequirePlaceholder(profileId);
            var sdk = Sdk();
            var log = new StringBuilder();

            // Clear the SDK-detected L run, then engine gravity + seeded refill (the cascade composition).
            var board = Shape(P(3, 1), P(4, 1), P(5, 1), P(5, 2), P(5, 3));
            var runs = sdk.GetSdkMatchRuns(board);
            var cleared = new HashSet<BoardPosition>(runs.SelectMany(r => r.Cells));
            Assert.AreEqual(5, cleared.Count);
            var remaining = board.Where(x => !cleared.Contains(x.Key)).ToList();
            var settled = GravityPlanner.PlanCardinal(new BoardTopology(N, N,
                occupants: remaining.Select(x => new BoardOccupant(x.Key, x.Value))), GravityDirection.Down);
            Assert.AreEqual(N * N - 5, settled.Occupants.Count);
            CollectionAssert.AreEquivalent(remaining.Select(x => x.Value).ToArray(), settled.Occupants.Values.ToArray(),
                "gravity conserves the multiset");
            for (var c = 0; c < N; c++)
            {
                var holes = Enumerable.Range(0, N).Count(r => !settled.Occupants.ContainsKey(P(r, c)));
                for (var r = 0; r < holes; r++) Assert.IsFalse(settled.Occupants.ContainsKey(P(r, c)), "gaps rise to the top");
                for (var r = holes; r < N; r++) Assert.IsTrue(settled.Occupants.ContainsKey(P(r, c)));
            }
            // Column 1 lost rows 3..5; its survivors (rows 0,1,2 = C,D,B by the background formula) fall onto row 6 (C).
            CollectionAssert.AreEqual(new[] { "C", "D", "B", "C" },
                Enumerable.Range(3, 4).Select(r => settled.Occupants[P(r, 1)]).ToArray());
            Assert.AreEqual(Background[(0 + 2) % 3], settled.Occupants[P(1, 2)], "column 2 shifts down by one");
            Assert.AreEqual(Background[(0 + 3) % 3], settled.Occupants[P(1, 3)], "column 3 shifts down by one");
            var catalog = new[] { new WeightedContent("A", 1), new WeightedContent("B", 1), new WeightedContent("C", 1), new WeightedContent("D", 1) };
            var refill = WeightedRefillPlanner.Plan(new BoardTopology(N, N), settled.Occupants, catalog, new SeededRandom(20261214u));
            var refillAgain = WeightedRefillPlanner.Plan(new BoardTopology(N, N), settled.Occupants, catalog, new SeededRandom(20261214u));
            Assert.AreEqual(N * N, refill.Occupants.Count);
            Assert.AreEqual(5, refill.Spawned.Count);
            CollectionAssert.AreEqual(refill.Spawned.Select(s => s.Position + "=" + s.ContentId).ToArray(),
                refillAgain.Spawned.Select(s => s.Position + "=" + s.ContentId).ToArray());
            // Independent oracle: re-implemented xorshift32 + unbiased rejection + cumulative weights, row-major empties.
            CollectionAssert.AreEqual(new[] { P(0, 1), P(0, 2), P(0, 3), P(1, 1), P(2, 1) }, refill.Spawned.Select(x => x.Position).ToArray());
            CollectionAssert.AreEqual(RefillOracle(20261214u, catalog, 5), refill.Spawned.Select(x => x.ContentId).ToArray(),
                "refill colors must match the independent xorshift32 oracle");
            log.Append("cascade=").Append(Snapshot(refill.Occupants)).Append("|runs=").Append(sdk.GetSdkMatchRuns(refill.Occupants).Count).Append('\n');

            // Holes and locks: segments compact independently, locked pieces never move, locked empty never fills.
            var topology = new BoardTopology(5, 3, holes: new[] { P(2, 0) }, locked: new[] { P(3, 1), P(1, 2) },
                occupants: new[]
                {
                    new BoardOccupant(P(0, 0), "A"), new BoardOccupant(P(3, 0), "B"),
                    new BoardOccupant(P(0, 1), "C"), new BoardOccupant(P(3, 1), "LOCK"),
                    new BoardOccupant(P(0, 2), "D")
                });
            var down = GravityPlanner.PlanCardinal(topology, GravityDirection.Down);
            Assert.AreEqual("A", down.Occupants[P(1, 0)]);
            Assert.AreEqual("B", down.Occupants[P(4, 0)]);
            Assert.AreEqual("C", down.Occupants[P(2, 1)]);
            Assert.AreEqual("LOCK", down.Occupants[P(3, 1)]);
            Assert.IsFalse(down.Occupants.ContainsKey(P(2, 0)));
            Assert.IsFalse(down.Occupants.ContainsKey(P(1, 2)));
            Assert.IsFalse(down.Moves.Any(m => m.Source.Equals(P(3, 1))));
            var filled = WeightedRefillPlanner.Plan(topology, down.Occupants, catalog, new SeededRandom(5u));
            Assert.IsFalse(filled.Occupants.ContainsKey(P(2, 0)), "hole stays empty");
            Assert.IsFalse(filled.Occupants.ContainsKey(P(1, 2)), "locked empty cell is never filled");
            Assert.AreEqual(5 * 3 - 2, filled.Occupants.Count);
            Assert.AreEqual("D", down.Occupants[P(0, 2)], "a piece above a locked empty cell cannot fall through it");
            // Uneven weights on a hand-built board: oracle-checked colors, positions in row-major order.
            var weighted = new[] { new WeightedContent("A", 1), new WeightedContent("B", 2), new WeightedContent("C", 3) };
            var handBuilt = new BoardTopology(3, 3, holes: new[] { P(1, 1) }, locked: new[] { P(0, 2), P(2, 0) },
                occupants: new[] { new BoardOccupant(P(2, 0), "L"), new BoardOccupant(P(2, 1), "A") });
            var handFill = WeightedRefillPlanner.Plan(handBuilt, handBuilt.Occupants, weighted, new SeededRandom(12345u));
            CollectionAssert.AreEqual(new[] { P(0, 0), P(0, 1), P(1, 0), P(1, 2), P(2, 2) }, handFill.Spawned.Select(x => x.Position).ToArray());
            CollectionAssert.AreEqual(RefillOracle(12345u, weighted, 5), handFill.Spawned.Select(x => x.ContentId).ToArray(),
                "weighted refill colors must match the independent oracle");
            Assert.AreEqual("L", handFill.Occupants[P(2, 0)]);
            Assert.IsFalse(handFill.Occupants.ContainsKey(P(0, 2)));
            Assert.IsFalse(handFill.Occupants.ContainsKey(P(1, 1)));
            CollectionAssert.AreEqual(RefillOracle(5u, catalog, filled.Spawned.Count), filled.Spawned.Select(x => x.ContentId).ToArray());

            // Every cardinal direction on a hand-built 3x4 board (hole at 1:1, locked X at 2:2), hand-computed.
            var lanes = new BoardTopology(3, 4, holes: new[] { P(1, 1) }, locked: new[] { P(2, 2) },
                occupants: new[]
                {
                    new BoardOccupant(P(0, 0), "A"), new BoardOccupant(P(0, 3), "B"), new BoardOccupant(P(1, 2), "C"),
                    new BoardOccupant(P(2, 0), "D"), new BoardOccupant(P(1, 3), "E"), new BoardOccupant(P(2, 2), "X")
                });
            AssertCells(GravityPlanner.PlanCardinal(lanes, GravityDirection.Down).Occupants,
                "1:0=A", "1:2=C", "1:3=B", "2:0=D", "2:2=X", "2:3=E");
            AssertCells(GravityPlanner.PlanCardinal(lanes, GravityDirection.Up).Occupants,
                "0:0=A", "0:2=C", "0:3=B", "1:0=D", "1:3=E", "2:2=X");
            AssertCells(GravityPlanner.PlanCardinal(lanes, GravityDirection.Left).Occupants,
                "0:0=A", "0:1=B", "1:2=C", "1:3=E", "2:0=D", "2:2=X");
            AssertCells(GravityPlanner.PlanCardinal(lanes, GravityDirection.Right).Occupants,
                "0:2=A", "0:3=B", "1:2=C", "1:3=E", "2:1=D", "2:2=X");

            // Diagonal slide around a locked empty cell, both tie-breaks, hand-computed.
            var diagonal = new BoardTopology(3, 3, locked: new[] { P(2, 1) },
                occupants: new[] { new BoardOccupant(P(1, 1), "X"), new BoardOccupant(P(0, 1), "Y") });
            var lower = GravityPlanner.PlanDiagonal(diagonal, GravityDirection.Down, DiagonalTieBreak.LowerCoordinate, 8);
            var higher = GravityPlanner.PlanDiagonal(diagonal, GravityDirection.Down, DiagonalTieBreak.HigherCoordinate, 8);
            AssertCells(lower.Occupants, "2:0=X", "2:2=Y");
            AssertCells(higher.Occupants, "2:0=Y", "2:2=X");
            Assert.AreEqual(3, lower.Moves.Count);
            Assert.AreEqual(3, higher.Moves.Count);
            Log(log, "down", down.Occupants.OrderBy(x => x.Key.Row).ThenBy(x => x.Key.Column).Select(x => x.Key + "=" + x.Value));
            Log(log, "fill", filled.Spawned.Select(s => s.Position + "=" + s.ContentId));
            foreach (GravityDirection d in Enum.GetValues(typeof(GravityDirection)))
                Log(log, "dir" + (int)d, GravityPlanner.PlanCardinal(topology, d).Occupants
                    .OrderBy(x => x.Key.Row).ThenBy(x => x.Key.Column).Select(x => x.Key + "=" + x.Value));
            Log(log, "diag", lower.Moves.Concat(higher.Moves).Select(m => m.Source + ">" + m.Target + "=" + m.ContentId));
            Log(log, "hand", handFill.Spawned.Select(x => x.Position + "=" + x.ContentId));

            Finish("M24_001_05_GravityAndSeededRefillAfterSdkClear", profileId, "20261214,5,12345", log, Golden.GravityRefill);
        }

        // ---------------- 06: boosters ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_001_06_BoostersShareCanonicalSpecialPathAndSdkValidatedTransforms(string profileId)
        {
            RequirePlaceholder(profileId);
            var sdk = Sdk();
            var log = new StringBuilder();
            var board = SpecialBoard(locked: P(0, 6));
            var center = P(3, 3);

            var hammer = BoosterEffectPlanner.Plan(board, new BoosterActionRequest("h1", BoosterKind.Hammer, center));
            CollectionAssert.AreEqual(new[] { center }, hammer.HitPositions.ToArray());
            log.Append("hammer=").Append(hammer.LogicalHash).Append('\n');

            var kinds = new[]
            {
                (BoosterKind.HorizontalLine, SpecialActivationKind.HorizontalLine, (string)null),
                (BoosterKind.VerticalLine, SpecialActivationKind.VerticalLine, (string)null),
                (BoosterKind.Area, SpecialActivationKind.Area, (string)null),
                (BoosterKind.Color, SpecialActivationKind.Color, "C"),
                (BoosterKind.TargetedMissile, SpecialActivationKind.Targeted, (string)null)
            };
            foreach (var (booster, special, color) in kinds)
            {
                var plan = BoosterEffectPlanner.Plan(board,
                    new BoosterActionRequest("b" + (int)booster, booster, center, targetColor: color, seed: 77u));
                var direct = SpecialEffectPlanner.Resolve(board, new SpecialActivation(special, center, 1, color), null, 77u);
                Assert.AreEqual(SpecialGoldenHasher.HashEffectPlan(direct), plan.LogicalHash, "booster must reuse the canonical special planner: " + booster);
                Assert.IsFalse(plan.HitPositions.Contains(P(0, 6)), "locked cells are never hit");
                log.Append(booster).Append('=').Append(plan.LogicalHash).Append('\n');
            }
            Assert.Throws<InvalidOperationException>(() =>
                BoosterEffectPlanner.Plan(board, new BoosterActionRequest("bad", BoosterKind.Hammer, P(0, 6))));

            // Board transforms against the real SDK.
            var opening = Opening(profileId, 20261214u);
            var topology = new BoardTopology(N, N, occupants: opening.Select(x => new BoardOccupant(x.Key, x.Value)));
            var swap = BoosterBoardTransformPlanner.Plan(topology, new BoosterActionRequest("s1", BoosterKind.Swap, P(0, 0), P(0, 1)));
            Assert.AreEqual(opening[P(0, 1)], swap.Occupants[P(0, 0)]);
            Assert.AreEqual(opening[P(0, 0)], swap.Occupants[P(0, 1)]);
            Assert.Throws<InvalidOperationException>(() =>
                BoosterBoardTransformPlanner.Plan(topology, new BoosterActionRequest("s2", BoosterKind.Swap, P(0, 0), P(2, 2))));

            Func<IReadOnlyDictionary<BoardPosition, string>, bool> sdkValid = b => !sdk.HasInitialMatch(b) && sdk.FindRealLegalMoves(b).HasMoves;
            var shuffle = BoosterBoardTransformPlanner.Plan(topology, new BoosterActionRequest("sh1", BoosterKind.Shuffle, P(0, 0), seed: ShuffleSeed), sdkValid, maximumShuffleAttempts: 256);
            var shuffleAgain = BoosterBoardTransformPlanner.Plan(topology, new BoosterActionRequest("sh2", BoosterKind.Shuffle, P(0, 0), seed: ShuffleSeed), sdkValid, maximumShuffleAttempts: 256);
            Assert.AreEqual(shuffle.LogicalHash, shuffleAgain.LogicalHash);
            CollectionAssert.AreEquivalent(opening.Values.ToArray(), shuffle.Occupants.Values.ToArray(), "shuffle preserves the multiset");
            // When the SDK rejects every bounded candidate the booster fails closed instead of applying a bad board.
            Assert.Throws<InvalidOperationException>(() => BoosterBoardTransformPlanner.Plan(topology,
                new BoosterActionRequest("sh3", BoosterKind.Shuffle, P(0, 0), seed: ShuffleSeed), b => false, maximumShuffleAttempts: 256));
            Assert.Greater(shuffle.ChangedPositions.Count, 0);
            Assert.IsTrue(sdkValid(shuffle.Occupants), "shuffled board is SDK-valid");
            log.Append("swap=").Append(swap.LogicalHash).Append("\nshuffle=").Append(shuffle.LogicalHash).Append('\n');

            Finish("M24_001_06_BoostersShareCanonicalSpecialPathAndSdkValidatedTransforms", profileId, "77,20261214," + ShuffleSeed, log, Golden.Boosters);
        }

        // ---------------- 07: end-to-end cascade + deterministic replay ----------------

        private static readonly uint[] ReplaySeeds = { 20261013u, 20261214u, 314159u };

        // Exact 10-move classic scores per seed (pinned at ENG-M24-001; profile-independent).
        private static readonly Dictionary<uint, int> ExpectedScores = new Dictionary<uint, int>
        {
            { 20261013u, 397 }, { 20261214u, 568 }, { 314159u, 942 }
        };

        [TestCaseSource(nameof(Profiles))]
        public void M24_001_07_SdkCascadeRunReplaysDeterministicallyAndIsProfileBound(string profileId)
        {
            RequirePlaceholder(profileId);
            var sdk = Sdk();
            var ids = GameProfileCatalog.Ids;
            var other = ids[(ids.ToList().IndexOf(profileId) + 1) % ids.Count];
            var template = ClassicTemplate();
            var log = new StringBuilder();
            foreach (var seed in ReplaySeeds)
            {
                var live = Run(profileId, template, seed, out var liveSnapshots);
                Assert.AreEqual(ModePhase.Ended, live.Phase);
                Assert.AreEqual(ModeEndReason.MovesExhausted, live.EndReason);
                Assert.AreEqual(10, live.Turns);
                Assert.Greater(live.Score, 0);

                // Replay from the input log through the same SDK + planners, step by step.
                var matcher = AlternativeModesEditModeTests.Sdk(template);
                var replay = ModeSession.Replay(profileId, template, seed, AlternativeModesEditModeTests.Start,
                    new ModeInput[0], matcher);
                var replaySnapshots = new List<string>();
                var cascadeSwaps = 0;
                foreach (var input in live.Inputs)
                {
                    if (input.Kind != ModeInputKind.Swap)
                    {
                        Assert.AreNotEqual(ModeInputStatus.Rejected, replay.Apply(input));
                        continue;
                    }
                    // Independent first-stage score: SDK runs on the swapped pre-move board, ScoreEvent at depth 0.
                    // Any score beyond it can only come from further cascade stages (each stage clears >= 3 cells).
                    var before = replay.Board.ToDictionary(x => x.Key, x => x.Value);
                    var scoreBefore = replay.Score;
                    var firstStage = new HashSet<BoardPosition>(sdk.GetSdkMatchRuns(
                        Swap(before, new SwapCandidate(input.From, input.To))).SelectMany(r => r.Cells));
                    Assert.GreaterOrEqual(firstStage.Count, 3);
                    Assert.AreEqual(ModeInputStatus.Applied, replay.Apply(input));
                    var delta = replay.Score - scoreBefore;
                    var stage0 = DeterministicScorePlanner.ScoreEvent(firstStage.Count * template.PointsPerCell, 0);
                    Assert.GreaterOrEqual(delta, stage0, "a swap scores at least its first SDK-detected stage");
                    if (delta > stage0)
                    {
                        cascadeSwaps++;
                        Assert.GreaterOrEqual(delta - stage0, DeterministicScorePlanner.ScoreEvent(3 * template.PointsPerCell, 1),
                            "a second stage clears at least three cells at combo depth 1");
                    }
                    replaySnapshots.Add(replay.BoardSnapshot());
                }
                Assert.GreaterOrEqual(cascadeSwaps, 1, "seed " + seed + " must exercise at least one multi-stage cascade");
                Assert.AreEqual(ExpectedScores[seed], live.Score, "exact score for seed " + seed + " actual " + live.Score);
                CollectionAssert.AreEqual(liveSnapshots, replaySnapshots);
                Assert.AreEqual(live.StateHash(), replay.StateHash());
                Assert.AreEqual(live.RunId, replay.RunId);
                Assert.AreEqual(live.StateHash(), ModeSession.Replay(profileId, template, seed,
                    AlternativeModesEditModeTests.Start, live.Inputs, matcher).StateHash());

                // Canonical replay trace bound to profile + matcher-bound template hash.
                var configHash = matcher.TemplateHash(template);
                var swaps = live.Inputs.Where(i => i.Kind == ModeInputKind.Swap).ToList();
                var trace = new ReplayTrace(profileId, configHash, seed, swaps.Select((s, i) =>
                    new ReplayStep(i + 1, s.From, s.To, ReplayCodec.BoardHash(liveSnapshots[i]))));
                var bytes = ReplayCodec.Encode(trace);
                var decoded = ReplayCodec.Decode(bytes, profileId, configHash);
                CollectionAssert.AreEqual(bytes, ReplayCodec.Encode(decoded));
                ReplayCodec.VerifySdkSettledSnapshots(decoded, replaySnapshots);
                Assert.Throws<InvalidOperationException>(() => ReplayCodec.Decode(bytes, other, configHash));
                Assert.Throws<InvalidOperationException>(() => ReplayCodec.Decode(bytes, profileId,
                    AlternativeModesEditModeTests.Sdk(template, "libra-match3-sdk@other").TemplateHash(template)));
                var tampered = replaySnapshots.ToList();
                tampered[tampered.Count - 1] = tampered[0];
                Assert.Throws<InvalidOperationException>(() => ReplayCodec.VerifySdkSettledSnapshots(decoded, tampered));

                // Same seed on another real profile: identical mechanics, different run identity.
                var otherRun = Run(other, template, seed, out var otherSnapshots);
                CollectionAssert.AreEqual(liveSnapshots, otherSnapshots);
                Assert.AreEqual(live.Score, otherRun.Score);
                Assert.AreNotEqual(live.RunId, otherRun.RunId);
                Assert.AreNotEqual(live.StateHash(), otherRun.StateHash());

                log.Append(seed).Append("|cascadeSwaps=").Append(cascadeSwaps).Append("|score=").Append(live.Score).Append("|turns=").Append(live.Turns)
                    .Append("|end=").Append(live.EndReason).Append("|swaps=")
                    .Append(string.Join(";", swaps.Select(s => s.From + ">" + s.To))).Append("|boards=")
                    .Append(string.Join(";", liveSnapshots)).Append('\n');
            }
            Finish("M24_001_07_SdkCascadeRunReplaysDeterministicallyAndIsProfileBound", profileId,
                string.Join(",", ReplaySeeds), log, Golden.CascadeReplay);
        }

        // ---------------- 08: fail-closed negatives ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_001_08_InvalidInputsFailClosed(string profileId)
        {
            RequirePlaceholder(profileId);
            var sdk = Sdk();
            var log = new StringBuilder();
            var fails = new List<string>();
            var board = Shape();
            var bad = new Dictionary<BoardPosition, string>(board) { [P(0, 0)] = "E" };
            Expect<ArgumentException>(fails, () => sdk.GetSdkMatchRuns(bad));
            var incomplete = new Dictionary<BoardPosition, string>(board);
            incomplete.Remove(P(6, 6));
            Expect<ArgumentException>(fails, () => sdk.FindRealLegalMoves(incomplete));
            Expect<NotSupportedException>(fails, () => new NeutralSdkSnapshotValidator(
                new BoardTopology(3, 3, holes: new[] { P(1, 1) })));
            Expect<ArgumentException>(fails, () => new MatchRunProjection(MatchRunAxis.Horizontal, "A", new[] { P(0, 0), P(0, 1) }));
            Expect<ArgumentException>(fails, () => new MatchRunProjection(MatchRunAxis.Horizontal, "A", new[] { P(0, 0), P(0, 1), P(0, 3) }));
            Expect<ArgumentOutOfRangeException>(fails, () => new SeededRandom(0u));
            Expect<ArgumentException>(fails, () => new BoardTopology(3, 3, holes: new[] { P(1, 1) }, locked: new[] { P(1, 1) }));
            Expect<ArgumentException>(fails, () => new ReplayStep(1, P(0, 0), P(1, 1), ReplayCodec.BoardHash("x")));
            Expect<ArgumentException>(fails, () => new ReplayTrace(profileId.ToLowerInvariant(), ReplayCodec.BoardHash("c"), 1u, new ReplayStep[0]));
            var lockedTopology = new BoardTopology(2, 2, locked: new[] { P(0, 0) }, occupants: new[] { new BoardOccupant(P(0, 0), "A") });
            Expect<InvalidOperationException>(fails, () => WeightedRefillPlanner.Plan(lockedTopology,
                new Dictionary<BoardPosition, string> { [P(0, 0)] = "B" }, new[] { new WeightedContent("A", 1) }, new SeededRandom(1u)));
            Expect<ArgumentException>(fails, () => new GameProfile("Coral", "placeholder.coral", ProfileAgeRule.General, ProfileContentChannel.Development));

            // A replay log with a time-reversed input is a protocol violation, never a silently different run.
            var template = ClassicTemplate();
            var live = Run(profileId, template, 20261214u, out _);
            var reversed = live.Inputs.ToList();
            reversed.Insert(2, ModeInput.Of(ModeInputKind.Tick, 0));
            Expect<FormatException>(fails, () => ModeSession.Replay(profileId, template, 20261214u,
                AlternativeModesEditModeTests.Start, reversed, AlternativeModesEditModeTests.Sdk(template)));
            // Exactly 12 distinct fail-closed rejections; the digest covers each exception type, normalized message and
            // parameter name, so a rejection that changes kind or reason (not just one that stops throwing) is caught.
            // Distinctness is checked on (type, message, parameter) itself; the position prefix is only added for the log.
            Assert.AreEqual(12, fails.Count);
            CollectionAssert.AllItemsAreUnique(fails, "each fail-closed rejection must have its own type/message/parameter");
            Log(log, "negatives", fails.Select((f, i) => (i + 1) + ":" + f));

            Finish("M24_001_08_InvalidInputsFailClosed", profileId, "20261214", log, Golden.FailClosed);
        }

        // ---------------- helpers ----------------

        private const uint ShuffleSeed = 9u;

        private static ModeTemplate ClassicTemplate() => ModeTemplate.FromJson(AlternativeModesEditModeTests.Json(
            "classic.m24core", "classic", N, N, 4, 0, 0, 10, 1, 500, 0));

        /// <summary>The engine's real opening board for a seed (no swaps applied).</summary>
        private static IReadOnlyDictionary<BoardPosition, string> Opening(string profileId, uint seed)
        {
            var template = ClassicTemplate();
            return ModeSession.Start(AlternativeModesEditModeTests.ProfileFor(GameModeKind.Classic, profileId), template,
                seed, AlternativeModesEditModeTests.Start, AlternativeModesEditModeTests.Sdk(template),
                AlternativeModesEditModeTests.Flag(GameModeKind.TimeAttack, true, profileId), FeatureFlagPolicy.Default).Board;
        }

        /// <summary>Independent re-implementation of the documented refill contract: xorshift32 (13/17/5), unbiased
        /// rejection below (2^32 - total) % total, then cumulative weight selection in catalog order.</summary>
        private static string[] RefillOracle(uint seed, IReadOnlyList<WeightedContent> catalog, int count)
        {
            var state = seed;
            var total = (uint)catalog.Sum(x => x.Weight);
            var threshold = unchecked((0u - total) % total);
            var result = new string[count];
            for (var i = 0; i < count; i++)
            {
                uint x;
                do
                {
                    x = state;
                    x ^= x << 13;
                    x ^= x >> 17;
                    x ^= x << 5;
                    state = x;
                } while (x < threshold);
                var roll = (int)(x % total);
                var cumulative = 0;
                foreach (var item in catalog)
                {
                    cumulative += item.Weight;
                    if (roll < cumulative) { result[i] = item.ContentId; break; }
                }
            }
            return result;
        }

        private static void AssertCells(IReadOnlyDictionary<BoardPosition, string> actual, params string[] expected) =>
            CollectionAssert.AreEquivalent(expected, actual.Select(x => x.Key.Row + ":" + x.Key.Column + "=" + x.Value).ToArray());

        private static void Expect<T>(List<string> fails, TestDelegate action) where T : Exception
        {
            var e = Assert.Throws<T>(action);
            var message = (e.Message ?? string.Empty).Replace("\r", string.Empty).Split('\n')[0];
            // Mono and CoreCLR format the parameter suffix differently; keep the reason and the parameter name only.
            var suffix = message.IndexOf(" (Parameter '", StringComparison.Ordinal);
            if (suffix >= 0) message = message.Substring(0, suffix);
            var param = e is ArgumentException argument ? argument.ParamName ?? string.Empty : string.Empty;
            fails.Add(typeof(T).Name + ":" + message.Trim() + ":" + param);
        }

        private static NeutralSdkSnapshotValidator Sdk() => new NeutralSdkSnapshotValidator(new BoardTopology(N, N));

        private static GameProfile RequirePlaceholder(string profileId)
        {
            Assert.IsTrue(GameProfileCatalog.IsKnownId(profileId), "unknown profile " + profileId);
            var profile = GameProfileCatalog.RequireProfile(GameProfileCatalog.LoadPlaceholders(), profileId);
            Assert.AreEqual(0, profile.EnabledFeatures.Count, "placeholder profiles keep every optional feature OFF");
            return profile;
        }

        private static readonly string[] Background = { "B", "C", "D" };

        /// <summary>Full 7x7 board, background (r+c)%3 over B/C/D (match-free) with "A" at the given cells.</summary>
        private static Dictionary<BoardPosition, string> Shape(params BoardPosition[] a)
        {
            var board = new Dictionary<BoardPosition, string>();
            for (var r = 0; r < N; r++)
                for (var c = 0; c < N; c++)
                    board[P(r, c)] = Background[(r + c) % 3];
            foreach (var p in a) board[p] = "A";
            return board;
        }

        private static Dictionary<BoardPosition, string> Swap(IReadOnlyDictionary<BoardPosition, string> board, SwapCandidate c)
        {
            var copy = board.ToDictionary(x => x.Key, x => x.Value);
            copy[c.Source] = board[c.Target];
            copy[c.Target] = board[c.Source];
            return copy;
        }

        private static List<SwapCandidate> Geometric()
        {
            var list = new List<SwapCandidate>();
            for (var r = 0; r < N; r++)
                for (var c = 0; c < N; c++)
                {
                    if (c + 1 < N) list.Add(new SwapCandidate(P(r, c), P(r, c + 1)));
                    if (r + 1 < N) list.Add(new SwapCandidate(P(r, c), P(r + 1, c)));
                }
            return list;
        }

        private static IReadOnlyList<MatchGroupPlan> Classify(NeutralSdkSnapshotValidator sdk,
            IReadOnlyDictionary<BoardPosition, string> board, IEnumerable<BoardPosition> anchors, StringBuilder log, string name)
        {
            var runs = sdk.GetSdkMatchRuns(board);
            var plans = SpecialMatchPlanner.Plan(runs, anchors);
            log.Append(name).Append(":runs=").Append(string.Join(";", runs.Select(r => r.Axis + "/" + r.ContentId + "/" +
                string.Join(",", r.Cells.Select(x => x.ToString()))))).Append(":plans=")
                .Append(SpecialGoldenHasher.HashMatchPlans(plans)).Append('\n');
            return plans;
        }

        private static void AssertPlan(MatchGroupPlan plan, MatchShapeKind shape, MatchSpecialKind special,
            BoardPosition anchor, int cells)
        {
            Assert.AreEqual(shape, plan.Shape);
            Assert.AreEqual(special, plan.Special);
            Assert.AreEqual(anchor, plan.Anchor);
            Assert.AreEqual(cells, plan.MatchedCells.Count);
            Assert.AreEqual("A", plan.ContentId);
        }

        private static SpecialBoardSnapshot SpecialBoard(
            (BoardPosition at, SpecialActivationKind kind)? special = null,
            BoardPosition? stopper = null, BoardPosition? locked = null, BoardPosition? squareAt = null)
        {
            var cells = new List<SpecialCellState>();
            for (var r = 0; r < N; r++)
                for (var c = 0; c < N; c++)
                {
                    var p = P(r, c);
                    var content = Background[(r + c) % 3];
                    if (squareAt.HasValue && r - squareAt.Value.Row >= 0 && r - squareAt.Value.Row <= 1 &&
                        c - squareAt.Value.Column >= 0 && c - squareAt.Value.Column <= 1)
                        content = "A";
                    cells.Add(new SpecialCellState(p, content,
                        stopsLinePropagation: stopper.HasValue && stopper.Value.Equals(p),
                        locked: locked.HasValue && locked.Value.Equals(p),
                        special: special.HasValue && special.Value.at.Equals(p) ? special.Value.kind : (SpecialActivationKind?)null));
                }
            return new SpecialBoardSnapshot(N, N, cells);
        }

        private static SpecialEffectPlan Effect(StringBuilder log, string name, SpecialBoardSnapshot board,
            SpecialActivation first, SpecialActivation? second, int expectedHits)
        {
            var plan = SpecialEffectPlanner.Resolve(board, first, second, 1u);
            var again = SpecialEffectPlanner.Resolve(board, first, second, 1u);
            var hash = SpecialGoldenHasher.HashEffectPlan(plan);
            Assert.AreEqual(hash, SpecialGoldenHasher.HashEffectPlan(again), name + " deterministic");
            Assert.AreEqual(plan.Hits.Count, plan.Hits.Select(h => h.Position).Distinct().Count(), name + " no double hits");
            if (expectedHits >= 0) Assert.AreEqual(expectedHits, plan.Hits.Count, name + " hit count");
            log.Append(name).Append('=').Append(plan.Hits.Count).Append('/').Append(hash).Append('\n');
            return plan;
        }

        private static ModeSession Run(string profileId, ModeTemplate template, uint seed, out List<string> snapshots)
        {
            var s = ModeSession.Start(AlternativeModesEditModeTests.ProfileFor(GameModeKind.Classic, profileId), template,
                seed, AlternativeModesEditModeTests.Start, AlternativeModesEditModeTests.Sdk(template),
                AlternativeModesEditModeTests.Flag(GameModeKind.TimeAttack, true, profileId), FeatureFlagPolicy.Default);
            snapshots = new List<string>();
            var now = AlternativeModesEditModeTests.Start;
            for (var i = 0; i < 50 && s.Phase == ModePhase.Running; i++)
            {
                now += 1000;
                s.Apply(ModeInput.Of(ModeInputKind.Tick, now));
                if (s.Phase != ModePhase.Running) break;
                var move = AlternativeModesEditModeTests.FirstLegal(s);
                Assert.AreEqual(ModeInputStatus.Applied, s.Apply(ModeInput.Swap(now, move.Source, move.Target)));
                snapshots.Add(s.BoardSnapshot());
            }
            return s;
        }

        private static string Snapshot(IReadOnlyDictionary<BoardPosition, string> board) =>
            string.Join("/", Enumerable.Range(0, N).Select(r =>
                string.Join(",", Enumerable.Range(0, N).Select(c => board[P(r, c)]))));

        private static void Log(StringBuilder log, string name, IEnumerable<string> items) =>
            log.Append(name).Append('=').Append(string.Join(";", items)).Append('\n');

        private static void Finish(string caseName, string profileId, string seeds, StringBuilder log, string golden)
        {
            var digest = Sha(log.ToString());
            if (!StringComparer.Ordinal.Equals(golden, digest))
                Assert.Fail("Golden digest mismatch for " + caseName + " actual=" + digest + " expected=" + golden);
            Pass(caseName, profileId, seeds, digest);
        }

        private static void Pass(string caseName, string profileId, string seeds, string digest)
        {
            var receipt = string.Join("|", ReceiptSchema, "case=" + caseName, "profile=" + profileId,
                "engineApi=" + EngineCompatibility.Api, "sdk=" + AlternativeModesEditModeTests.SdkPin,
                "sha=" + SourceInfo.HeadSha(), "tree=" + SourceInfo.Tree.Value.State, "why=" + SourceInfo.Tree.Value.Why,
                "gen=" + SourceInfo.Tree.Value.UnityGenerated, "defs=" + SourceInfo.Tree.Value.SettingsHash,
                "src=" + SourceInfo.Tree.Value.SourceHash,
                "seeds=" + seeds, "digest=" + digest);
            Assert.Pass(receipt);
        }

        private static string Sha(string value)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(b => b.ToString("x2")));
        }

        /// <summary>Reads the checked-out commit from git metadata (read-only, no git process). "UNKNOWN" if absent.</summary>
        internal static class SourceInfo
        {
            public static string RepositoryRoot([CallerFilePath] string thisFile = "")
            {
                foreach (var start in new[] { SafeFullDirectory(thisFile), Directory.GetCurrentDirectory() })
                    for (var dir = start; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                        if (File.Exists(Path.Combine(dir, "Packages", "manifest.json")) &&
                            (Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git"))))
                            return dir;
                return null;
            }

            public static string HeadSha()
            {
                try
                {
                    var root = RepositoryRoot();
                    if (root == null) return "UNKNOWN";
                    var dotGit = Path.Combine(root, ".git");
                    var gitDir = dotGit;
                    if (File.Exists(dotGit))
                    {
                        var line = File.ReadAllText(dotGit).Trim();
                        if (!line.StartsWith("gitdir:", StringComparison.Ordinal)) return "UNKNOWN";
                        gitDir = line.Substring(7).Trim();
                        if (!Path.IsPathRooted(gitDir)) gitDir = Path.GetFullPath(Path.Combine(root, gitDir));
                    }
                    var common = gitDir;
                    var commonFile = Path.Combine(gitDir, "commondir");
                    if (File.Exists(commonFile))
                    {
                        common = File.ReadAllText(commonFile).Trim();
                        if (!Path.IsPathRooted(common)) common = Path.GetFullPath(Path.Combine(gitDir, common));
                    }
                    var head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();
                    if (!head.StartsWith("ref:", StringComparison.Ordinal)) return Hex(head);
                    var name = head.Substring(4).Trim();
                    foreach (var dir in new[] { gitDir, common })
                    {
                        var refFile = Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(refFile)) return Hex(File.ReadAllText(refFile).Trim());
                    }
                    var packed = Path.Combine(common, "packed-refs");
                    if (File.Exists(packed))
                        foreach (var l in File.ReadAllLines(packed))
                        {
                            var parts = l.Split(' ');
                            if (parts.Length == 2 && parts[1] == name) return Hex(parts[0]);
                        }
                    return "UNKNOWN";
                }
                catch (Exception) { return "UNKNOWN"; }
            }

            public sealed class TreeInfo
            {
                public string State = "UNKNOWN";
                public string Why = "UNKNOWN";
                public string UnityGenerated = "UNKNOWN";
                public string SettingsHash = "UNKNOWN";
                public string SourceHash = "UNKNOWN";
            }

            public static readonly Lazy<TreeInfo> Tree = new Lazy<TreeInfo>(ReadTree);

            /// <summary>The only tracked file Unity 6000.6.5f1 has been observed to rewrite in this project before the
            /// EditMode tests run (Unity rewrites AddressableAssetsData/* and ProjectSettings.asset later in the run, so run
            /// scripts must restore those before every run). It is excused (and listed in gen=) only as an unstaged
            /// modification; any other change is tree=dirty.</summary>
            public static readonly string[] UnityGeneratedFiles = { "ProjectSettings/ProjectAuditorSettings.asset" };

            /// <summary>ProjectSettings.asset sections that change how the C# sources compile (hashed into defs= and src=,
            /// as defence in depth: ProjectSettings.asset itself is not excused from the clean-tree check).</summary>
            public static readonly string[] CompileSettingsKeys =
            {
                "scriptingDefineSymbols", "additionalCompilerArguments", "allowUnsafeCode", "apiCompatibilityLevel",
                "apiCompatibilityLevelPerPlatform", "editorAssembliesCompatibilityLevel", "useDeterministicCompilation",
                "suppressCommonWarnings", "scriptingRuntimeVersion", "scriptingBackend", "activeInputHandler",
            };

            private static readonly string[] CodeExtensions = { ".cs", ".asmdef", ".asmref", ".rsp" };

            /// <summary>tree=clean only if `git status --porcelain` lists nothing except untracked ServerData/ and unstaged
            /// modifications of the named UnityGeneratedFiles (why=status otherwise), no git-ignored file of any kind exists
            /// under Assets/ and no git-ignored code file or precompiled .dll under Packages/ (why=ignored), and no index entry is marked
            /// skip-worktree or assume-unchanged (why=flags), since those hide edits from `git status`.
            /// src= hashes every working-tree .cs/.asmdef/.asmref/.rsp file under Assets/ and Packages/ (tracked, untracked
            /// or ignored), Packages/manifest.json and the compile settings sections of ProjectSettings.asset (CRLF
            /// normalized); defs= hashes just those settings sections. The assert script recomputes both from the expected
            /// commit, so the tested code and compile settings are proven to be that commit's.</summary>
            private static TreeInfo ReadTree()
            {
                var info = new TreeInfo();
                try
                {
                    var root = RepositoryRoot();
                    if (root == null) return info;
                    info.SourceHash = SourceHash(root, out info.SettingsHash);
                    var status = RunGit(root, "status --porcelain=v1 --untracked-files=all");
                    var ignored = RunGit(root, "ls-files -z --others --ignored --exclude-standard -- Assets Packages");
                    var flags = RunGit(root, "ls-files -z -v");
                    if (status == null || ignored == null || flags == null) return info;
                    var why = new List<string>();
                    var dirty = false;
                    var generated = new List<string>();
                    foreach (var raw in status.Replace("\r", string.Empty).Split('\n'))
                    {
                        if (raw.Length == 0) continue;
                        if (raw.Length < 4) { dirty = true; continue; }
                        var code = raw.Substring(0, 2);
                        var path = raw.Substring(3);
                        if (code == "??" && path.StartsWith("ServerData/", StringComparison.Ordinal)) continue;
                        if (code == " M" && UnityGeneratedFiles.Contains(path, StringComparer.Ordinal))
                        {
                            generated.Add(path);
                            continue;
                        }
                        dirty = true;
                    }
                    if (dirty) why.Add("status");
                    if (ignored.Split('\0').Any(f => f.StartsWith("Assets/", StringComparison.Ordinal) || IsCode(f) ||
                            f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) why.Add("ignored");
                    // `git ls-files -v`: a lowercase tag is assume-unchanged, S/s is skip-worktree.
                    if (flags.Split('\0').Any(e => e.Length > 1 && (char.IsLower(e[0]) || e[0] == 'S'))) why.Add("flags");
                    generated.Sort(StringComparer.Ordinal);
                    info.UnityGenerated = generated.Count == 0 ? "none" : string.Join(",", generated);
                    info.Why = why.Count == 0 ? "none" : string.Join(",", why);
                    info.State = why.Count == 0 ? "clean" : "dirty";
                }
                catch (Exception) { info.State = "UNKNOWN"; }
                return info;
            }

            private static string RunGit(string root, string arguments)
            {
                var psi = new System.Diagnostics.ProcessStartInfo("git", "--no-optional-locks -C \"" + root + "\" " + arguments)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                };
                using (var process = System.Diagnostics.Process.Start(psi))
                {
                    var stderr = process.StandardError.ReadToEndAsync();
                    var output = process.StandardOutput.ReadToEnd();
                    stderr.Wait(30000);
                    return process.WaitForExit(30000) && process.ExitCode == 0 ? output : null;
                }
            }

            private static bool IsCode(string path) =>
                CodeExtensions.Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase));

            public static string SourceHash(string root, out string settingsHash)
            {
                settingsHash = "UNKNOWN";
                var files = new List<string>();
                foreach (var dir in new[] { "Assets", "Packages" })
                {
                    var full = Path.Combine(root, dir);
                    if (!Directory.Exists(full)) return "UNKNOWN";
                    files.AddRange(Directory.GetFiles(full, "*", SearchOption.AllDirectories).Where(IsCode)
                        .Select(f => f.Substring(root.Length + 1).Replace('\\', '/')));
                }
                files.Add("Packages/manifest.json");
                var entries = new List<KeyValuePair<string, byte[]>>();
                foreach (var rel in files) entries.Add(new KeyValuePair<string, byte[]>(rel, Lf(File.ReadAllBytes(Path.Combine(root, rel)))));
                var settings = Encoding.UTF8.GetString(Lf(File.ReadAllBytes(Path.Combine(root, "ProjectSettings", "ProjectSettings.asset"))));
                var settingsEntries = CompileSettingsKeys.Select(key => new KeyValuePair<string, byte[]>(
                    "ProjectSettings/ProjectSettings.asset#" + key, Encoding.UTF8.GetBytes(SettingsSection(settings, key)))).ToList();
                entries.AddRange(settingsEntries);
                settingsHash = HashEntries(settingsEntries);
                return HashEntries(entries);
            }

            /// <summary>The `  key:` line of a Unity YAML asset and every following line indented deeper than it.</summary>
            public static string SettingsSection(string text, string key)
            {
                var lines = text.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!lines[i].StartsWith("  " + key + ":", StringComparison.Ordinal)) continue;
                    var section = new StringBuilder(lines[i]);
                    for (var j = i + 1; j < lines.Length && lines[j].Length - lines[j].TrimStart(' ').Length > 2; j++)
                        section.Append('\n').Append(lines[j]);
                    return section.ToString();
                }
                return "MISSING:" + key;
            }

            private static byte[] Lf(byte[] bytes)
            {
                var normalized = new List<byte>(bytes.Length);
                for (var i = 0; i < bytes.Length; i++)
                    if (!(bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n'))
                        normalized.Add(bytes[i]);
                return normalized.ToArray();
            }

            private static string HashEntries(IEnumerable<KeyValuePair<string, byte[]>> entries)
            {
                var b = new StringBuilder();
                using (var sha = SHA256.Create())
                {
                    foreach (var entry in entries.OrderBy(x => x.Key, StringComparer.Ordinal))
                        b.Append(entry.Key).Append('\0')
                            .Append(string.Concat(sha.ComputeHash(entry.Value).Select(x => x.ToString("x2")))).Append('\n');
                    return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(b.ToString())).Select(x => x.ToString("x2")));
                }
            }

            private static string Hex(string value) =>
                value.Length == 40 && value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')) ? value : "UNKNOWN";

            private static string SafeFullDirectory(string file)
            {
                try { return string.IsNullOrEmpty(file) ? null : Path.GetDirectoryName(Path.GetFullPath(file)); }
                catch (Exception) { return null; }
            }
        }
    }
}
