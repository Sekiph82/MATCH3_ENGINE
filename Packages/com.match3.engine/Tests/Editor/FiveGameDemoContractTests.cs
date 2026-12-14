using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Match3.Engine.Runtime;
using Match3.Engine.Runtime.LiveOps;
using NUnit.Framework;
using Ads = Match3.Engine.Runtime.Commerce;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M24-009 five-game demo contract (IMPLEMENTED_PARTIAL; acceptance still needs the game repositories' own
    // Home/World/Chapter/Level/Results screens, a tested device/editor build, redacted Drive evidence and independent
    // read-only QA).
    //
    // Engine-authored canonical fixture level packs (Tests/Editor/Fixtures/DemoPacks/demo_pack_<game>.json, producer
    // "engine-fixture/m24-009"; NOT Level Factory output) are neutral and branding-independent: the five files are
    // identical except gameId. Each pack is accepted by the shipped ContentMetadataReceiver (ENG-M20-010) and then
    // drives only shipped engine runtime types:
    //   graph and navigation (ProgressionGraph, NavigationPlanner: Home -> World -> Chapter -> Level -> Result -> Map),
    //   level play (GoalRegistry/LevelGoalValidator, GoalProgressPlanner, LevelBudgetPlanner, DeterministicScorePlanner,
    //   LevelTerminalArbitrator), 1-3 stars (StarThresholds, FirstClearProgressionPlanner, UnlockPlanner), tasks and
    //   daily rewards (TaskProgressPlanner, DailyRewardPlanner), soft economy (GameEconomyPlanner), and the ads/IAP
    //   gates with their shipped Default policies (AdEligibilityGate, RecoveryAdGate, ChildIapGate).
    //
    // TEST-SIDE stand-ins, not engine runtime: the content schema has no chapter kind, so each world maps to one chapter
    // "<world>.chapter.1"; level prerequisites (previous level) and the star gate on each later world's first level;
    // star thresholds (R*10/R*15/R*20, R = sum of objective counts); the scripted moves (which goal a move advances, by
    // how much, at which combo depth) instead of a real board (board mechanics are ENG-M24-001); the verified flag of a
    // result (server/replay verification is not part of this test); goal capacities for LevelGoalValidator; task and
    // daily definitions and policy; and the coin amounts per reward source. The "daily" and "weekly" capabilities stay
    // OFF in GameProfileCatalog.LoadPlaceholders(): the demo shows the planners work, not that a title enables them.
    // No runtime policy value is changed. Wonder_Pop runs the same neutral flow (no gate refuses gameplay or
    // progression) and is assert-only for ads/IAP: its prohibitions are asserted, nothing is enabled. Each passing case
    // ends with Assert.Pass(receipt) (schema M24D1: the M24R4/M17R1 source facts plus inv=);
    // Tools/AssertM24DemoContractTests.py fails closed on the receipts.
    public sealed class FiveGameDemoContractTests
    {
        public const string ReceiptSchema = "M24D1";
        private const string WonderPop = "Wonder_Pop";
        private const string Producer = "engine-fixture/m24-009";
        private const int StarGate = 2;
        private const int MaxPerMove = 4;
        private static readonly string[] ExpectedProfiles =
            { "Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop" };
        private static readonly EngineVersion V1 = new EngineVersion(1, 0, 0);

        // [eligible, Wonder_Pop] digests per case.
        private static class Golden
        {
            public const string Coverage = "83cfc5bf15c613aa1ce235075bd6ea26268d40d15fa5aad17e5219cfc30d1147";
            public static readonly string[] Pack =
                { "cd52f8eb735a922a606a0710b98cbed8fa054dc7c7e253e0b0ca71dd9d63ec2c", "cd52f8eb735a922a606a0710b98cbed8fa054dc7c7e253e0b0ca71dd9d63ec2c" };
            public static readonly string[] Flow =
                { "af6570d7b7835a4f33619f848b402c1fabcdd0627abeb6118a6c145cc422b57f", "af6570d7b7835a4f33619f848b402c1fabcdd0627abeb6118a6c145cc422b57f" };
            public static readonly string[] Stars =
                { "4b3320aad84737c65dc91a88270564a0d48340f8feeecfd13922570b686a386f", "4b3320aad84737c65dc91a88270564a0d48340f8feeecfd13922570b686a386f" };
            public static readonly string[] TasksDailyEconomy =
                { "79126fab4d9d85a991c731e33f06207a119c26115788885dc9cb673b91a28e94", "79126fab4d9d85a991c731e33f06207a119c26115788885dc9cb673b91a28e94" };
            public static readonly string[] AdsIapIsolation =
                { "020fcb0e6cfe72988a7e7434637a7ad9ffbb6180a2a2e9fc57f9bd129629f8d8", "380b1308434add491936a16a364096fb40b58673d225f676f58167a5ed77f2d2" };
            public static readonly string[] EndToEnd =
                { "55c81a361d3ea578806e5b614ec604429bd35a9f654c25b698428fc9851d055c", "55c81a361d3ea578806e5b614ec604429bd35a9f654c25b698428fc9851d055c" };
        }

        public static IEnumerable<string> Profiles => GameProfileCatalog.Ids;

        // ---------------- 00: coverage, neutral packs, shipped defaults ----------------

        [Test]
        public void M24_009_00_FiveNeutralEngineAuthoredPacksAndShippedDefaults()
        {
            CollectionAssert.AreEqual(ExpectedProfiles, GameProfileCatalog.Ids.ToArray());
            var log = new StringBuilder();
            var dir = Path.GetDirectoryName(PackPath(ExpectedProfiles[0]));
            var files = Directory.GetFiles(dir, "*.json").Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(ExpectedProfiles.Select(g => "demo_pack_" + g + ".json").OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                files, "exactly one pack per catalog profile");
            var neutral = new List<string>();
            var reference = Neutralize(PackText(ExpectedProfiles[0]), ExpectedProfiles[0]);
            foreach (var game in ExpectedProfiles)
            {
                var text = PackText(game);
                Assert.AreEqual(reference, Neutralize(text, game), game + ": packs are identical except gameId (branding-independent)");
                StringAssert.Contains("\"producerId\": \"" + Producer + "\"", text);
                var lower = Neutralize(text, game).Replace("RescueDrop", "GOALKIND").ToLowerInvariant(); // a GoalKind name, not a title
                foreach (var brand in ExpectedProfiles.SelectMany(p => p.ToLowerInvariant().Split('_')).Where(w => w.Length > 3))
                    Assert.IsFalse(lower.Contains(brand), game + ": pack content names a title: " + brand);
                StringAssert.DoesNotContain("factory", lower, "Engine-authored fixture, not claimed Factory output");
                neutral.Add(game + "=" + Sha(text).Substring(0, 12));
            }
            var placeholders = GameProfileCatalog.LoadPlaceholders();
            var capabilities = new List<string>();
            foreach (var game in ExpectedProfiles)
            {
                var profile = GameProfileCatalog.RequireProfile(placeholders, game);
                Assert.IsFalse(profile.IsEnabled("daily", V1) || profile.IsEnabled("weekly", V1),
                    game + ": daily/weekly capability stays OFF in the shipped placeholders");
                capabilities.Add(game + ":daily=" + profile.IsEnabled("daily", V1) + ",weekly=" + profile.IsEnabled("weekly", V1));
            }
            Assert.IsFalse(Ads.RecoveryOfferPolicy.Default.IsEnabled);
            Assert.IsFalse(Ads.IapRestrictionPolicy.Default.PurchasesAllowed);
            Log(log, "packs", neutral);
            Log(log, "neutral_sha", new[] { Sha(reference) });
            Log(log, "capabilities", capabilities);
            Log(log, "defaults", new[] { "recovery_offer=" + Ads.RecoveryOfferPolicy.Default.IsEnabled, "iap_purchases=" + Ads.IapRestrictionPolicy.Default.PurchasesAllowed });
            Finish("M24_009_00_FiveNeutralEngineAuthoredPacksAndShippedDefaults", "ALL", log, Golden.Coverage,
                "profiles=5,packs=5,identical_except_game=true,producer=engine_fixture,factory_produced=false,daily_weekly_capability=OFF");
        }

        // ---------------- 01: the pack is accepted by the runtime receiver; tampering is refused ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_009_01_CanonicalPackIsAcceptedAndTamperingIsRefused(string game)
        {
            var log = new StringBuilder();
            var pack = Pack.Load(game);
            Assert.IsTrue(pack.Batch.Accepted, pack.Batch.Summary);
            Assert.AreEqual(8, pack.Batch.Items.Count);
            Assert.IsTrue(pack.Batch.Items.All(i => i.Accepted && i.Integrity == ContentIntegrity.DigestVerified), pack.Batch.Summary);
            Assert.AreEqual(2, pack.Worlds.Count);
            Assert.AreEqual(6, pack.Levels.Count);
            Assert.IsTrue(pack.Levels.All(l => l.ProducerId == Producer));

            var other = ExpectedProfiles.First(x => x != game);
            var foreign = NewReceiver(other).Receive(PackText(game));
            Assert.IsFalse(foreign.Accepted);
            Assert.AreEqual(ContentMetadataReasons.GameMismatch, foreign.Reason);

            var tamperedReceiver = NewReceiver(game);
            var tampered = tamperedReceiver.Receive(PackText(game).Replace("\"moves\": 12,", "\"moves\": 13,"));
            Assert.IsFalse(tampered.Accepted);
            Assert.AreEqual(ContentMetadataReasons.ItemRejected, tampered.Reason);
            Assert.AreEqual(ContentMetadataReasons.DigestMismatch, tampered.Items.Single(i => !i.Accepted).Reason);
            Assert.AreEqual(0, tamperedReceiver.Applied.Count, "a rejected item rejects the whole batch: nothing applied");

            var again = pack.Receiver.Receive(PackText(game));
            Assert.IsTrue(again.Accepted);
            Assert.IsTrue(again.Items.All(i => i.Reason == ContentMetadataReasons.Unchanged), again.Summary);

            var chapterKey = NewReceiver(game).Receive(MiniDoc(game, ",\"chapterId\":\"demo.chapter.1\""));
            Assert.AreEqual(ContentMetadataReasons.ItemRejected, chapterKey.Reason);
            Assert.AreEqual(ContentMetadataReasons.UnknownPayloadField, chapterKey.Items.Single(i => !i.Accepted).Reason,
                "the content schema has no chapter field; chapters are mapped test-side");

            Log(log, "summary", new[] { pack.Batch.Summary.Replace(game, "GAME").Replace('\n', '/') });
            Log(log, "refusals", new[] { foreign.Reason, tampered.Items.Single(i => !i.Accepted).Reason, "chapterId=" + chapterKey.Items.Single(i => !i.Accepted).Reason });
            Log(log, "replay", new[] { string.Join(",", again.Items.Select(i => i.Reason)) });
            Finish("M24_009_01_CanonicalPackIsAcceptedAndTamperingIsRefused", game, log, Pick(Golden.Pack, game),
                "accepted=8,digest_verified=8,foreign_game=GameMismatch,tamper=DigestMismatch,applied_on_reject=0,replay=Unchanged,chapter_field=UnknownPayloadField");
        }

        // ---------------- 02: Home -> World -> Chapter -> Level -> Result -> Map ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_009_02_HomeWorldChapterLevelResultsFlow(string game)
        {
            var log = new StringBuilder();
            var pack = Pack.Load(game);
            var g = pack.Graph;
            Assert.AreEqual(2, g.Worlds.Count);
            Assert.AreEqual(2, g.Chapters.Count);
            Assert.AreEqual(6, g.Levels.Count);
            Assert.IsTrue(g.Levels.Keys.All(l => g.GameIdForLevel(l) == game));

            var nav = new NavigationState(new NavigationRoute(NavigationRouteKind.Home, "r-home"));
            var path = new List<string> { "Home" };
            void Go(NavigationRoute next)
            {
                var plan = NavigationPlanner.Transition(g, nav, next);
                Assert.IsTrue(plan.Applied, "route " + next.RouteId);
                nav = plan.Result;
                path.Add(next.Kind + (next.LevelId != null ? ":" + next.LevelId : next.ChapterId != null ? ":" + next.ChapterId : next.WorldId != null ? ":" + next.WorldId : ""));
            }
            var n = 0;
            string Id() => "r-" + (++n);
            foreach (var world in pack.Worlds)
            {
                var w = world.ContentId;
                var c = pack.ChapterOf(w);
                Go(new NavigationRoute(NavigationRouteKind.World, Id(), w));
                Go(new NavigationRoute(NavigationRouteKind.Chapter, Id(), w, c));
                foreach (var level in pack.Levels.Where(l => l.WorldId == w))
                {
                    Go(new NavigationRoute(NavigationRouteKind.Level, Id(), w, c, level.ContentId));
                    Go(new NavigationRoute(NavigationRouteKind.Result, Id(), w, c, level.ContentId));
                    Go(new NavigationRoute(NavigationRouteKind.Map, Id(), w, c));
                }
            }
            Assert.AreEqual(NavigationRouteKind.Map, nav.Current.Kind);

            // Illegal transitions and foreign routes are refused by the runtime planner.
            var refusals = new List<string>();
            var w1 = pack.Worlds[0].ContentId;
            var c1 = pack.ChapterOf(w1);
            var l1 = pack.Levels[0].ContentId;
            var w2 = pack.Worlds[1].ContentId;
            var home = new NavigationState(new NavigationRoute(NavigationRouteKind.Home, "x-home"));
            var atLevel = new NavigationState(new NavigationRoute(NavigationRouteKind.Level, "x-level", w1, c1, l1));
            var atResult = new NavigationState(new NavigationRoute(NavigationRouteKind.Result, "x-result", w1, c1, l1));
            refusals.Add("home->level=" + Refused(() => NavigationPlanner.Transition(g, home, new NavigationRoute(NavigationRouteKind.Level, "x1", w1, c1, l1))));
            refusals.Add("home->result=" + Refused(() => NavigationPlanner.Transition(g, home, new NavigationRoute(NavigationRouteKind.Result, "x2", w1, c1, l1))));
            refusals.Add("level->home=" + Refused(() => NavigationPlanner.Transition(g, atLevel, new NavigationRoute(NavigationRouteKind.Home, "x3"))));
            refusals.Add("result->level=" + Refused(() => NavigationPlanner.Transition(g, atResult, new NavigationRoute(NavigationRouteKind.Level, "x4", w1, c1, l1))));
            refusals.Add("chapter_of_other_world=" + Refused(() => NavigationPlanner.Transition(g, home, new NavigationRoute(NavigationRouteKind.World, "x5", w2))
                .Result.Let(s => NavigationPlanner.Transition(g, s, new NavigationRoute(NavigationRouteKind.Chapter, "x6", w2, c1)))));
            refusals.Add("unknown_level=" + Refused(() => NavigationPlanner.Transition(g, home, new NavigationRoute(NavigationRouteKind.World, "x7", w1))
                .Result.Let(s => NavigationPlanner.Transition(g, s, new NavigationRoute(NavigationRouteKind.Chapter, "x8", w1, c1)))
                .Result.Let(s => NavigationPlanner.Transition(g, s, new NavigationRoute(NavigationRouteKind.Level, "x9", w1, c1, "demo.level.9999")))));
            CollectionAssert.AreEqual(new[]
            {
                "home->level=InvalidOperationException", "home->result=InvalidOperationException", "level->home=InvalidOperationException",
                "result->level=InvalidOperationException", "chapter_of_other_world=ArgumentException", "unknown_level=ArgumentException"
            }, refusals, string.Join(";", refusals));
            // QA nit (b): a graph-construction refusal, not a navigation refusal, so it is counted separately.
            var graphRefusals = new List<string>
            {
                "missing_prerequisite=" + Refused(() => new ProgressionGraph(new[] { new WorldDefinition(w1, game) },
                    new[] { new ChapterDefinition(c1, w1) }, new[] { new LevelDefinition(l1, c1, new[] { "demo.level.0000" }) }))
            };
            CollectionAssert.AreEqual(new[] { "missing_prerequisite=ArgumentException" }, graphRefusals, string.Join(";", graphRefusals));

            // Route IDs are idempotent and bound to their payload.
            var replay = NavigationPlanner.Transition(g, nav, new NavigationRoute(NavigationRouteKind.Map, "r-" + n, w2, pack.ChapterOf(w2)));
            Assert.IsFalse(replay.Applied, "replayed route ID is a no-op");
            var rebind = Refused(() => NavigationPlanner.Transition(g, nav, new NavigationRoute(NavigationRouteKind.Map, "r-" + n, w1, c1)));
            Assert.AreEqual("InvalidOperationException", rebind);

            // Observed: NavigationPlanner does not consult unlock state; locks are enforced by UnlockPlanner/the caller.
            var lockedLevel = pack.Levels.Last();
            var toLocked = NavigationPlanner.Transition(g, nav, new NavigationRoute(NavigationRouteKind.Level, "r-locked",
                lockedLevel.WorldId, pack.ChapterOf(lockedLevel.WorldId), lockedLevel.ContentId));
            Assert.IsTrue(toLocked.Applied);

            Log(log, "path", path);
            Log(log, "refusals", refusals);
            Log(log, "graph_refusals", graphRefusals);
            Log(log, "route_ids", new[] { "replay=" + replay.Applied, "rebind=" + rebind, "nav_to_locked_level=" + toLocked.Applied });
            Finish("M24_009_02_HomeWorldChapterLevelResultsFlow", game, log, Pick(Golden.Flow, game),
                "routes=" + (path.Count - 1) + ",levels=6,illegal_refused=6,graph_refused=1,route_replay=noop,route_rebind=refused,nav_checks_unlock=false");
        }

        // ---------------- 03: 1-3 stars, first clear, unlock ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_009_03_OneToThreeStarsFirstClearAndUnlock(string game)
        {
            var log = new StringBuilder();
            var pack = Pack.Load(game);
            var l1 = pack.Levels[0];
            var t = pack.Thresholds[l1.ContentId];
            var r = l1.Objectives.Sum(o => o.Count);
            Assert.AreEqual(new[] { 0, 1, 1, 2, 2, 3 }, new[] { r * 10 - 1, r * 10, r * 15 - 1, r * 15, r * 20 - 1, r * 20 }.Select(t.StarsFor).ToArray());

            var lose = Play(pack, l1, 0, 0);
            var one = Play(pack, l1, MaxPerMove, 0);
            var mid = Play(pack, l1, MaxPerMove, 1);
            var two = Play(pack, l1, MaxPerMove, 2);
            var three = Play(pack, l1, MaxPerMove, 4);
            Assert.AreEqual(LevelTerminalOutcome.LoseMoves, lose.Outcome);
            Assert.AreEqual(new[] { 0, 1, 1, 2, 3 }, new[] { lose, one, mid, two, three }.Select(p => p.Stars).ToArray());
            Assert.IsTrue(new[] { one, mid, two, three }.All(p => p.Outcome == LevelTerminalOutcome.Win));

            // First clear is granted once; best score and highest stars only improve; replay is a no-op.
            var progress = new LevelProgressionSnapshot(l1.ContentId);
            var steps = new List<string>();
            FirstClearProgressionPlan Apply(string attemptId, PlayResult p, bool verified = true)
            {
                var plan = FirstClearProgressionPlanner.Apply(progress, p.Attempt(attemptId, verified), t);
                progress = plan.Result;
                steps.Add(attemptId + ":first=" + plan.FirstClearApplied + ",best=" + plan.PersonalBestImproved + ",stars=" + plan.HighestStarsImproved +
                          ",sources=" + plan.RewardSourceIds.Count);
                return plan;
            }
            Apply("a-lose", lose);
            Assert.IsFalse(progress.FirstClearGranted);
            var first = Apply("a-one", one);
            Assert.IsTrue(first.FirstClearApplied);
            CollectionAssert.AreEqual(new[] { "firstclear:demo.level.0001:coins", "firstclear:demo.level.0001:tasks",
                "firstclear:demo.level.0001:album", "firstclear:demo.level.0001:progression" }, first.RewardSourceIds);
            Assert.IsFalse(Apply("a-three", three).FirstClearApplied);
            Assert.IsFalse(Apply("a-two", two).HighestStarsImproved, "a lower result never lowers the record");
            Assert.IsFalse(FirstClearProgressionPlanner.Apply(progress, three.Attempt("a-three"), t).Applied, "replayed attempt");
            Assert.AreEqual(3, progress.HighestStars);
            Assert.AreEqual(three.Score, progress.BestScore);
            var refusals = new List<string>
            {
                "stars_mismatch=" + Refused(() => FirstClearProgressionPlanner.Apply(progress, new LevelResultAttempt("a-x", l1.ContentId, true, two.Score, 3), t)),
                "unverified=" + Refused(() => FirstClearProgressionPlanner.Apply(progress, two.Attempt("a-y", false), t))
            };

            // Unlock: a verified win unlocks the next level; the next world's first level needs StarGate stars.
            var unlock = new UnlockSnapshot(null, new[] { l1.ContentId });
            var unlockSteps = new List<string>();
            void Win(string attemptId, ContentMetadataItem level, PlayResult p)
            {
                var plan = UnlockPlanner.ApplyVerifiedWin(pack.Graph, unlock, p.Attempt(attemptId), pack.Thresholds[level.ContentId]);
                unlock = plan.Result;
                unlockSteps.Add(attemptId + ":" + plan.Applied + ":" + string.Join("+", plan.NewlyUnlockedLevelIds));
            }
            refusals.Add("lost_attempt_unlock=" + Refused(() => UnlockPlanner.ApplyVerifiedWin(pack.Graph, unlock, lose.Attempt("u-lose"), t)));
            refusals.Add("locked_level_result=" + Refused(() => UnlockPlanner.ApplyVerifiedWin(pack.Graph, unlock,
                Play(pack, pack.Levels[1], MaxPerMove, 0).Attempt("u-locked"), pack.Thresholds[pack.Levels[1].ContentId])));
            Win("u-1", l1, one);
            Win("u-1", l1, one);
            Win("u-2", pack.Levels[1], Play(pack, pack.Levels[1], MaxPerMove, 0));
            Win("u-3a", pack.Levels[2], Play(pack, pack.Levels[2], MaxPerMove, 0));
            Assert.IsFalse(unlock.UnlockedLevelIds.Contains(pack.Levels[3].ContentId), "1 star on the last level of world 1 is below the star gate");
            Win("u-3b", pack.Levels[2], Play(pack, pack.Levels[2], MaxPerMove, 2));
            Assert.IsTrue(unlock.UnlockedLevelIds.Contains(pack.Levels[3].ContentId), "2 stars open world 2");
            CollectionAssert.AreEqual(new[]
            {
                "u-1:True:demo.level.0002", "u-1:False:", "u-2:True:demo.level.0003", "u-3a:True:", "u-3b:True:demo.level.0004"
            }, unlockSteps.Take(5).ToArray(), string.Join(";", unlockSteps));
            // Observed runtime rule (finding, no change): UnlockPlanner counts a prerequisite as met when it is UNLOCKED,
            // not cleared. With RequiredStars=0 one verified win therefore unlocks the whole chain; the demo graph uses
            // RequiredStars=1 per level (a cleared predecessor) and StarGate for each later world's first level.
            const string cw = "demo.world.c";
            var cascadeGraph = new ProgressionGraph(new[] { new WorldDefinition(cw, game) }, new[] { new ChapterDefinition(cw + ".chapter.1", cw) },
                new[]
                {
                    new LevelDefinition("demo.cascade.1", cw + ".chapter.1"),
                    new LevelDefinition("demo.cascade.2", cw + ".chapter.1", new[] { "demo.cascade.1" }),
                    new LevelDefinition("demo.cascade.3", cw + ".chapter.1", new[] { "demo.cascade.2" })
                });
            var cascade = UnlockPlanner.ApplyVerifiedWin(cascadeGraph, new UnlockSnapshot(null, new[] { "demo.cascade.1" }),
                new LevelResultAttempt("k-1", "demo.cascade.1", true, 120, 1), new StarThresholds(100, 200, 300));
            CollectionAssert.AreEqual(new[] { "demo.cascade.2", "demo.cascade.3" }, cascade.NewlyUnlockedLevelIds,
                "observed: RequiredStars=0 prerequisites cascade through unplayed levels");
            unlockSteps.Add("cascade_required_stars_0=" + string.Join("+", cascade.NewlyUnlockedLevelIds));
            CollectionAssert.AreEqual(new[]
            {
                "stars_mismatch=InvalidOperationException", "unverified=InvalidOperationException",
                "lost_attempt_unlock=InvalidOperationException", "locked_level_result=InvalidOperationException"
            }, refusals, string.Join(";", refusals));

            Log(log, "plays", new[] { lose, one, mid, two, three }.Select(p => p.Summary));
            Log(log, "progression", steps);
            Log(log, "unlock", unlockSteps);
            Log(log, "refusals", refusals);
            Finish("M24_009_03_OneToThreeStarsFirstClearAndUnlock", game, log, Pick(Golden.Stars, game),
                "stars=0_1_1_2_3,first_clear_once=true,record_only_improves=true,star_gate=" + StarGate + ",refused=4,unlock_cascade_when_required_stars_0=true");
        }

        // ---------------- 04: tasks, daily reward, soft economy ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_009_04_TasksDailyAndEconomyGrantExactlyOnce(string game)
        {
            var log = new StringBuilder();
            var pack = Pack.Load(game);
            var run = Campaign.Execute(pack);

            // Tasks: progress from verified results, replay-safe, claim once, incomplete claim refused, period reset.
            var refusals = new List<string>();
            var tasks = run.DailyTasks;
            Assert.AreEqual(3, tasks.Counts["t.win3"]);
            Assert.AreEqual(6, tasks.Counts["t.stars6"]);
            CollectionAssert.AreEquivalent(new[] { "t.win3", "t.stars6" }, tasks.ClaimedTaskIds);
            Assert.IsFalse(TaskProgressPlanner.ApplyEvent(tasks, Campaign.TaskDefs, new TaskProgressEvent("ev-win-c-1", "day-1", "level_won", 1)).Applied,
                "replayed task event");
            Assert.IsFalse(TaskProgressPlanner.Claim(tasks, Campaign.TaskDefs, "t.win3").Applied, "second claim");
            refusals.Add("incomplete_claim=" + Refused(() => TaskProgressPlanner.Claim(new TaskPeriodSnapshot(TaskPeriodKind.Daily, "day-9", 9),
                Campaign.TaskDefs, "t.win3")));
            refusals.Add("foreign_period_event=" + Refused(() => TaskProgressPlanner.ApplyEvent(tasks, Campaign.TaskDefs,
                new TaskProgressEvent("ev-z", "day-2", "level_won", 1))));
            var next = TaskProgressPlanner.Reset(tasks, "day-2", 2);
            Assert.IsTrue(next.Applied);
            Assert.AreEqual(0, next.Result.Counts.Count);
            refusals.Add("period_rollback=" + Refused(() => TaskProgressPlanner.Reset(next.Result, "day-1", 1)));
            Assert.IsTrue(run.WeeklyTasks.ClaimedTaskIds.Contains("w.world1"));

            // Daily reward: streak, same-day no-op, missed day reset, clock rollback and far jump refused.
            CollectionAssert.AreEqual(new[] { "c-100:True:1:daily:100", "c-100b:False:1:-", "c-101:True:2:daily:101", "c-104:True:1:daily:104" },
                run.DailySteps);
            refusals.Add("clock_rollback=" + Refused(() => DailyRewardPlanner.Claim(run.Daily, 103, "c-103", Campaign.DailyPolicy)));
            refusals.Add("clock_jump=" + Refused(() => DailyRewardPlanner.Claim(run.Daily, 104 + 32, "c-136", Campaign.DailyPolicy)));
            Assert.IsFalse(DailyRewardPlanner.Claim(run.Daily, 105, "c-100", Campaign.DailyPolicy).Applied, "replayed claim ID");

            // Economy: every reward source credits soft coins exactly once; overspend is refused.
            var coins = run.Economy.Balance(game, "coins");
            Assert.AreEqual(run.ExpectedCoins, coins);
            foreach (var tx in run.Economy.Ledger.Values.ToList())
                Assert.IsFalse(GameEconomyPlanner.Apply(run.Economy, tx).Applied, "replayed source " + tx.SourceId);
            var anySource = run.Economy.Ledger.Keys.First();
            refusals.Add("source_rebind=" + Refused(() => GameEconomyPlanner.Apply(run.Economy,
                new GameEconomyTransaction(anySource, game, "coins", 999, GameEconomyMutationKind.Credit))));
            refusals.Add("overspend=" + Refused(() => GameEconomyPlanner.Apply(run.Economy,
                new GameEconomyTransaction("spend:too-much", game, "coins", coins + 1, GameEconomyMutationKind.Debit))));
            refusals.Add("foreign_game_balance=" + run.Economy.Balance(ExpectedProfiles.First(x => x != game), "coins"));
            CollectionAssert.AreEqual(new[]
            {
                "incomplete_claim=InvalidOperationException", "foreign_period_event=InvalidOperationException",
                "period_rollback=InvalidOperationException", "clock_rollback=InvalidOperationException",
                "clock_jump=InvalidOperationException", "source_rebind=InvalidOperationException",
                "overspend=InvalidOperationException", "foreign_game_balance=0"
            }, refusals, string.Join(";", refusals));

            Log(log, "tasks", new[] { Counts(tasks), Counts(run.WeeklyTasks), string.Join(",", tasks.ClaimedTaskIds) });
            Log(log, "daily", run.DailySteps);
            Log(log, "ledger", run.Economy.Ledger.Values.OrderBy(x => x.SourceId, StringComparer.Ordinal)
                .Select(x => x.SourceId + ":" + x.Kind + ":" + x.ResourceId + ":" + x.Amount));
            Log(log, "refusals", refusals);
            Finish("M24_009_04_TasksDailyAndEconomyGrantExactlyOnce", game, log, Pick(Golden.TasksDailyEconomy, game),
                "tasks_claimed=3,task_replay=noop,daily_streak=1_2_reset,coins=" + coins + ",double_grant=0,refused=7");
        }

        // ---------------- 05: ads and IAP isolation ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_009_05_DemoFlowNeedsNoAdsOrIapAndPacksCarryNoMonetization(string game)
        {
            var log = new StringBuilder();
            var pack = Pack.Load(game);
            var run = Campaign.Execute(pack);

            // The whole demo completed: every level cleared, after one plain retry, with no ad or IAP step.
            Assert.AreEqual(6, run.Cleared.Count);
            Assert.AreEqual(1, run.Retries);
            Assert.AreEqual("RecoveryOfferDisabled", run.RecoveryAtFail, "a failed level offers no rewarded continue under shipped defaults");
            Assert.IsTrue(run.Economy.Ledger.Values.All(x => x.ResourceId == "coins"), "soft coins only");
            var prefixes = run.Economy.Ledger.Keys.Select(k => k.Substring(0, k.IndexOf(':'))).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(new[] { "daily", "firstclear", "spend", "task" }, prefixes, "no ad or purchase source in the ledger");

            // Shipped ads/IAP gates (Default policies), recorded as observed; the demo calls none of them to progress.
            var adultGranted = Ads.AdEligibilityGate.Check(game, Ads.AdConsentStatus.Granted, false);
            var kid = Ads.AdEligibilityGate.Check(game, Ads.AdConsentStatus.Granted, true);
            var noConsent = Ads.AdEligibilityGate.Check(game, Ads.AdConsentStatus.Unknown, false);
            var recDefault = Ads.RecoveryAdGate.CheckRecoveryEligibility(game, Ads.AdConsentStatus.Granted, Ads.RecoveryOfferPolicy.Default, false);
            var iapDefault = Ads.ChildIapGate.CheckIapEligibility(game, Ads.IapRestrictionPolicy.Default, false);
            var iapKid = Ads.ChildIapGate.CheckIapEligibility(game, Ads.IapRestrictionPolicy.Unrestricted("M24-009 test-only unrestricted"), true);
            Assert.IsFalse(recDefault.IsEligible);
            Assert.AreEqual("RecoveryOfferDisabled", recDefault.Reason);
            Assert.IsFalse(iapDefault.IsEligible);
            Assert.AreEqual("IapPurchasesRestricted", iapDefault.Reason);
            Assert.IsFalse(Ads.ChildIapGate.CanShowPurchaseUi(game, Ads.IapRestrictionPolicy.Default, false));
            Assert.IsFalse(kid.IsEligible || noConsent.IsEligible || iapKid.IsEligible);
            var business = GameBusinessProfileCatalog.Require(game);
            string inv;
            if (game == WonderPop)
            {
                Assert.IsTrue(new[] { adultGranted, kid, noConsent }.All(x => x.Reason == "WonderPopExcluded"));
                Assert.AreEqual("WonderPopIapProhibited", iapKid.Reason);
                Assert.IsFalse(business.AdsEnabled || business.MonetizationEnabled);
                inv = "ads=WonderPopExcluded,iap=WonderPopIapProhibited,recovery_ad=RecoveryOfferDisabled,ledger=soft_only,demo_complete=true";
            }
            else
            {
                Assert.AreEqual("KidProfileAdsProhibited", kid.Reason);
                Assert.AreEqual("ConsentNotGranted", noConsent.Reason);
                Assert.AreEqual("KidProfileIapProhibited", iapKid.Reason);
                // QA nit (c): as in ENG-M24-011, the eligibility gate permits adult + consent under the recorded business
                // profile, but nothing is activated: there is no ad SDK or serving in the engine, the demo never calls the
                // gate to progress, and activation is owner-reserved.
                Assert.IsTrue(business.AdsEnabled && business.MonetizationEnabled, "recorded business profile");
                Assert.IsTrue(adultGranted.IsEligible, adultGranted.Reason);
                inv = "ads_gate=permits_adult_consent,ads_activated=false,ads_gate_called_by_demo=false,iap=IapPurchasesRestricted," +
                      "recovery_ad=RecoveryOfferDisabled,ledger=soft_only,demo_complete=true";
            }

            // Packs cannot carry monetization: forbidden keys reject the batch; x- extensions are dropped, not exposed.
            var keys = new[] { "priceTier", "x-iapSku", "x-offerId", "productId", "rewardedAdSlot", "x-adPlacement", "x-coinCost" };
            var keyResults = new List<string>();
            foreach (var key in keys)
            {
                var receiver = NewReceiver(game);
                var batch = receiver.Receive(MiniDoc(game, ",\"" + key + "\":1"));
                keyResults.Add(key + "=" + (batch.Accepted ? "Accepted" : batch.Items.Count == 0 ? batch.Reason : batch.Items.First(i => !i.Accepted).Reason));
            }
            CollectionAssert.AreEqual(new[]
            {
                "priceTier=ForbiddenMonetizationField", "x-iapSku=ForbiddenMonetizationField", "x-offerId=ForbiddenMonetizationField",
                "productId=ForbiddenMonetizationField", "rewardedAdSlot=UnknownPayloadField", "x-adPlacement=Accepted", "x-coinCost=Accepted"
            }, keyResults, string.Join(";", keyResults));
            var extensionHolder = typeof(ContentMetadataItem).GetProperties().Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.IsFalse(extensionHolder.Any(p => p.IndexOf("Ext", StringComparison.Ordinal) >= 0 || p.IndexOf("Extra", StringComparison.Ordinal) >= 0),
                "accepted x- fields are dropped: ContentMetadataItem exposes no extension values");

            Log(log, "run", new[] { "cleared=" + run.Cleared.Count, "retries=" + run.Retries, "recovery=" + run.RecoveryAtFail, string.Join(",", prefixes) });
            Log(log, "gates", new[] { "adult=" + adultGranted.IsEligible + ":" + adultGranted.Reason, kid.Reason, noConsent.Reason, recDefault.Reason,
                iapDefault.Reason, iapKid.Reason });
            Log(log, "pack_keys", keyResults);
            Log(log, "item_properties", extensionHolder);
            Finish("M24_009_05_DemoFlowNeedsNoAdsOrIapAndPacksCarryNoMonetization", game, log, Pick(Golden.AdsIapIsolation, game), inv);
        }

        // ---------------- 06: whole demo, deterministic ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_009_06_EndToEndDemoIsDeterministic(string game)
        {
            var log = new StringBuilder();
            var first = Campaign.Execute(Pack.Load(game));
            var second = Campaign.Execute(Pack.Load(game));
            Assert.AreEqual(first.Transcript, second.Transcript, "same pack, same inputs, same demo");
            Assert.AreEqual(6, first.Cleared.Count);
            Assert.IsTrue(first.Unlock.UnlockedLevelIds.Count == 6);
            Assert.AreEqual(first.Route.Count, first.Route.Distinct().Count(), "every route ID used once");
            Assert.AreEqual(NavigationRouteKind.Map, first.Nav.Current.Kind);
            var stars = first.Unlock.HighestStars.Values.Sum();
            Log(log, "transcript", new[] { first.Transcript.Replace(game, "GAME").Replace('\n', '/') });
            Finish("M24_009_06_EndToEndDemoIsDeterministic", game, log, Pick(Golden.EndToEnd, game),
                "levels_cleared=6,stars=" + stars + ",retries=1,coins=" + first.ExpectedCoins + ",deterministic=true,ads_iap_steps=0");
        }

        // ---------------- pack, play and campaign helpers (test-side) ----------------

        private sealed class Pack
        {
            public string Game;
            public ContentMetadataReceiver Receiver;
            public ContentBatchResult Batch;
            public List<ContentMetadataItem> Worlds;
            public List<ContentMetadataItem> Levels;
            public ProgressionGraph Graph;
            public Dictionary<string, StarThresholds> Thresholds;

            public string ChapterOf(string worldId) => worldId + ".chapter.1";

            public static Pack Load(string game)
            {
                var p = new Pack { Game = game, Receiver = NewReceiver(game) };
                p.Batch = p.Receiver.Receive(PackText(game));
                Assert.IsTrue(p.Batch.Accepted, p.Batch.Summary);
                var applied = p.Receiver.Applied.Values.ToList();
                p.Worlds = applied.Where(x => x.Kind == ContentKind.World).OrderBy(x => x.Order).ToList();
                var worldOrder = p.Worlds.ToDictionary(x => x.ContentId, x => x.Order, StringComparer.Ordinal);
                p.Levels = applied.Where(x => x.Kind == ContentKind.Level).OrderBy(x => worldOrder[x.WorldId]).ThenBy(x => x.Order).ToList();
                var levels = new List<LevelDefinition>();
                for (var i = 0; i < p.Levels.Count; i++)
                {
                    var l = p.Levels[i];
                    var firstOfLaterWorld = i > 0 && p.Levels[i - 1].WorldId != l.WorldId;
                    levels.Add(new LevelDefinition(l.ContentId, p.ChapterOf(l.WorldId),
                        i == 0 ? null : new[] { p.Levels[i - 1].ContentId }, i == 0 ? 0 : firstOfLaterWorld ? StarGate : 1));
                }
                p.Graph = new ProgressionGraph(p.Worlds.Select(w => new WorldDefinition(w.ContentId, game)),
                    p.Worlds.Select(w => new ChapterDefinition(p.ChapterOf(w.ContentId), w.ContentId)), levels);
                p.Thresholds = p.Levels.ToDictionary(l => l.ContentId, l =>
                {
                    var r = l.Objectives.Sum(o => o.Count);
                    return new StarThresholds(r * 10, r * 15, r * 20);
                }, StringComparer.Ordinal);
                return p;
            }
        }

        private sealed class PlayResult
        {
            public string LevelId;
            public LevelTerminalOutcome Outcome;
            public int Score, Stars, MovesUsed, MovesLeft;
            public string Summary;

            public LevelResultAttempt Attempt(string attemptId, bool verified = true) =>
                new LevelResultAttempt(attemptId, LevelId, Outcome == LevelTerminalOutcome.Win, Score, Stars, verified);
        }

        /// <summary>Scripted play (test-side moves) through the runtime goal, budget, score and terminal planners.</summary>
        private static PlayResult Play(Pack pack, ContentMetadataItem level, int perMove, int combo)
        {
            var goals = level.Objectives.Select((o, i) => new GoalDefinition("g" + (i + 1), o.Kind, o.TargetId, o.Count)).ToList();
            var registry = new GoalRegistry(goals);
            LevelGoalValidator.RequirePlayable(registry,
                goals.GroupBy(x => ((int)x.Kind) + "|" + x.TargetId).Select(x => new GoalCapacity(x.First().Kind, x.First().TargetId, level.Moves * MaxPerMove)));
            var progress = GoalProgressPlanner.Create(registry);
            var budget = new LevelBudgetSnapshot(level.Moves);
            var resolution = LevelTerminalArbitrator.Resolve(true, registry, progress, budget);
            int move = 0, seq = 0;
            while (resolution.Outcome == LevelTerminalOutcome.None)
            {
                move++;
                var spent = LevelBudgetPlanner.ApplyCommittedTurn(budget, new TurnReceipt("turn-" + move, TurnMutationKind.PlayerMove, true));
                Assert.IsTrue(spent.Applied);
                budget = spent.Result;
                Assert.IsFalse(LevelBudgetPlanner.ApplyCommittedTurn(budget, new TurnReceipt("turn-" + move, TurnMutationKind.PlayerMove, true)).Applied);
                var goal = goals.First(x => !GoalProgressPlanner.IsComplete(registry, progress, x.GoalId));
                var delta = Math.Min(perMove, goal.RequiredCount - progress.Counts[goal.GoalId]);
                seq++;
                progress = GoalProgressPlanner.Apply(registry, progress,
                    new GoalProgressEvent("ev-" + seq, seq, goal.GoalId, delta, DeterministicScorePlanner.ScoreEvent(delta * 10, combo))).Result;
                resolution = LevelTerminalArbitrator.Resolve(true, registry, progress, budget);
            }
            var won = resolution.Outcome == LevelTerminalOutcome.Win;
            var stars = won ? pack.Thresholds[level.ContentId].StarsFor(progress.Score) : 0;
            return new PlayResult
            {
                LevelId = level.ContentId, Outcome = resolution.Outcome, Score = progress.Score, Stars = stars, MovesUsed = move,
                MovesLeft = budget.MovesRemaining,
                Summary = level.ContentId + ":" + resolution.Outcome + ":score=" + progress.Score + ":stars=" + stars + ":moves=" + move + "/" + level.Moves
            };
        }

        /// <summary>The whole demo for one profile: navigate, play all six levels (one failure then a plain retry),
        /// record results, progress tasks, claim daily rewards and credit soft coins.</summary>
        private sealed class Campaign
        {
            public static readonly TaskDefinition[] TaskDefs =
            {
                new TaskDefinition("t.win3", TaskPeriodKind.Daily, "level_won", 3),
                new TaskDefinition("t.stars6", TaskPeriodKind.Daily, "stars_earned", 6),
                new TaskDefinition("w.world1", TaskPeriodKind.Weekly, "world_cleared", 1)
            };
            public static readonly DailyRewardPolicy DailyPolicy = new DailyRewardPolicy(7, MissedDayPolicy.ResetStreak);
            private static readonly Dictionary<string, int> CoinsBySource = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                { "firstclear", 50 }, { "task", 100 }, { "daily", 20 }
            };
            // Per level: combo depth of the winning play (stars 1/2/3 by the test-side thresholds).
            private static readonly int[] WinCombo = { 4, 2, 2, 0, 4, 2 };

            public NavigationState Nav;
            public List<string> Route = new List<string>();
            public UnlockSnapshot Unlock;
            public TaskPeriodSnapshot DailyTasks, WeeklyTasks;
            public DailyRewardSnapshot Daily = new DailyRewardSnapshot(100);
            public List<string> DailySteps = new List<string>();
            public GameEconomySnapshot Economy = new GameEconomySnapshot();
            public List<string> Cleared = new List<string>();
            public int Retries, ExpectedCoins;
            public string RecoveryAtFail;
            public string Transcript;

            public static Campaign Execute(Pack pack)
            {
                var game = pack.Game;
                var c = new Campaign
                {
                    Nav = new NavigationState(new NavigationRoute(NavigationRouteKind.Home, "c-home")),
                    Unlock = new UnlockSnapshot(null, new[] { pack.Levels[0].ContentId }),
                    DailyTasks = new TaskPeriodSnapshot(TaskPeriodKind.Daily, "day-1", 1),
                    WeeklyTasks = new TaskPeriodSnapshot(TaskPeriodKind.Weekly, "week-1", 1)
                };
                var t = new StringBuilder();
                var n = 0;
                var attempt = 0;
                void Go(NavigationRoute r)
                {
                    var plan = NavigationPlanner.Transition(pack.Graph, c.Nav, r);
                    Assert.IsTrue(plan.Applied);
                    c.Nav = plan.Result;
                    c.Route.Add(r.RouteId);
                    t.Append("nav ").Append(r.Kind).Append(' ').Append(r.LevelId ?? r.ChapterId ?? r.WorldId ?? "-").Append('\n');
                }
                void Credit(string source, int amount)
                {
                    var plan = GameEconomyPlanner.Apply(c.Economy, new GameEconomyTransaction(source, game, "coins", amount, GameEconomyMutationKind.Credit));
                    Assert.IsTrue(plan.Applied, source);
                    c.Economy = plan.Result;
                    c.ExpectedCoins += amount;
                    t.Append("coins +").Append(amount).Append(' ').Append(source).Append('\n');
                }
                void TaskEvent(string id, string type, int delta)
                {
                    var plan = TaskProgressPlanner.ApplyEvent(c.DailyTasks, TaskDefs, new TaskProgressEvent(id, "day-1", type, delta));
                    Assert.IsTrue(plan.Applied);
                    c.DailyTasks = plan.Result;
                }
                void Claim(string taskId, bool weekly = false)
                {
                    var plan = TaskProgressPlanner.Claim(weekly ? c.WeeklyTasks : c.DailyTasks, TaskDefs, taskId);
                    Assert.IsTrue(plan.Applied, taskId);
                    if (weekly) c.WeeklyTasks = plan.Result; else c.DailyTasks = plan.Result;
                    Credit(plan.RewardSourceId, CoinsBySource["task"]);
                }
                void DailyClaim(long day, string claimId)
                {
                    var plan = DailyRewardPlanner.Claim(c.Daily, day, claimId, DailyPolicy);
                    c.Daily = plan.Result;
                    c.DailySteps.Add(claimId + ":" + plan.Applied + ":" + c.Daily.Streak + ":" + (plan.RewardSourceId ?? "-"));
                    if (plan.Applied) Credit(plan.RewardSourceId, CoinsBySource["daily"]);
                }

                DailyClaim(100, "c-100");
                DailyClaim(100, "c-100b");
                var progress = pack.Levels.ToDictionary(l => l.ContentId, l => new LevelProgressionSnapshot(l.ContentId), StringComparer.Ordinal);
                for (var i = 0; i < pack.Levels.Count; i++)
                {
                    var level = pack.Levels[i];
                    var w = level.WorldId;
                    var ch = pack.ChapterOf(w);
                    if (i == 0 || pack.Levels[i - 1].WorldId != w)
                    {
                        Go(new NavigationRoute(NavigationRouteKind.World, "c-" + (++n), w));
                        Go(new NavigationRoute(NavigationRouteKind.Chapter, "c-" + (++n), w, ch));
                    }
                    Assert.IsTrue(c.Unlock.UnlockedLevelIds.Contains(level.ContentId), level.ContentId + " must be unlocked before play");
                    var plays = new List<PlayResult>();
                    if (i == 1) plays.Add(Play(pack, level, 1, 0)); // one failed attempt (out of moves), then a plain retry
                    plays.Add(Play(pack, level, MaxPerMove, WinCombo[i]));
                    foreach (var p in plays)
                    {
                        Go(new NavigationRoute(NavigationRouteKind.Level, "c-" + (++n), w, ch, level.ContentId));
                        var id = "c-" + (++attempt);
                        var result = p.Attempt(id);
                        Go(new NavigationRoute(NavigationRouteKind.Result, "c-" + (++n), w, ch, level.ContentId));
                        t.Append("result ").Append(p.Summary).Append('\n');
                        var fc = FirstClearProgressionPlanner.Apply(progress[level.ContentId], result, pack.Thresholds[level.ContentId]);
                        Assert.IsTrue(fc.Applied);
                        progress[level.ContentId] = fc.Result;
                        if (p.Outcome != LevelTerminalOutcome.Win)
                        {
                            c.RecoveryAtFail = Ads.RecoveryAdGate.CheckRecoveryEligibility(game, Ads.AdConsentStatus.Granted,
                                Ads.RecoveryOfferPolicy.Default, false).Reason;
                            c.Retries++;
                            Go(new NavigationRoute(NavigationRouteKind.Map, "c-" + (++n), w, ch));
                            continue;
                        }
                        foreach (var source in fc.RewardSourceIds.Where(s => s.EndsWith(":coins", StringComparison.Ordinal)))
                            Credit(source, CoinsBySource["firstclear"]);
                        var unlock = UnlockPlanner.ApplyVerifiedWin(pack.Graph, c.Unlock, result, pack.Thresholds[level.ContentId]);
                        Assert.IsTrue(unlock.Applied);
                        c.Unlock = unlock.Result;
                        t.Append("unlock ").Append(string.Join("+", unlock.NewlyUnlockedLevelIds)).Append('\n');
                        c.Cleared.Add(level.ContentId);
                        TaskEvent("ev-win-" + id, "level_won", 1);
                        TaskEvent("ev-stars-" + id, "stars_earned", p.Stars);
                        Go(new NavigationRoute(NavigationRouteKind.Map, "c-" + (++n), w, ch));
                    }
                    if (i == 2)
                    {
                        Claim("t.win3");
                        Claim("t.stars6");
                        var weekly = TaskProgressPlanner.ApplyEvent(c.WeeklyTasks, TaskDefs, new TaskProgressEvent("ev-world-1", "week-1", "world_cleared", 1));
                        Assert.IsTrue(weekly.Applied);
                        c.WeeklyTasks = weekly.Result;
                        Claim("w.world1", true);
                        DailyClaim(101, "c-101");
                    }
                }
                DailyClaim(104, "c-104");
                var spend = GameEconomyPlanner.Apply(c.Economy, new GameEconomyTransaction("spend:booster-1", game, "coins", 30, GameEconomyMutationKind.Debit));
                Assert.IsTrue(spend.Applied);
                c.Economy = spend.Result;
                c.ExpectedCoins -= 30;
                t.Append("coins -30 spend:booster-1\n");
                t.Append("tasks ").Append(Counts(c.DailyTasks)).Append(" claimed=").Append(string.Join(",", c.DailyTasks.ClaimedTaskIds)).Append('\n');
                t.Append("stars ").Append(string.Join(",", c.Unlock.HighestStars.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value))).Append('\n');
                t.Append("balance ").Append(c.Economy.Balance(game, "coins")).Append('\n');
                c.Transcript = t.ToString();
                return c;
            }
        }

        // ---------------- helpers ----------------

        private static string PackPath(string game) =>
            Path.Combine(M24ReceiptSource.RepositoryRoot(), "Packages", "com.match3.engine", "Tests", "Editor", "Fixtures", "DemoPacks",
                "demo_pack_" + game + ".json");

        private static string PackText(string game) => File.ReadAllText(PackPath(game));

        private static string Neutralize(string text, string game) =>
            text.Replace("\r\n", "\n").Replace("\"gameId\": \"" + game + "\"", "\"gameId\": \"GAME\"");

        private static ContentMetadataReceiver NewReceiver(string game) =>
            new ContentMetadataReceiver(game, new[] { ContentKind.World, ContentKind.Level });

        /// <summary>A one-world, one-level batch (no digest) with an extra payload key appended to the level.</summary>
        private static string MiniDoc(string game, string extraLevelField) =>
            "{\"schemaVersion\":\"1.0\",\"producerId\":\"" + Producer + "\",\"gameId\":\"" + game + "\",\"items\":[" +
            "{\"contentKind\":\"World\",\"contentId\":\"demo.world.9\",\"contentVersion\":1,\"payload\":{\"order\":9}}," +
            "{\"contentKind\":\"Level\",\"contentId\":\"demo.level.0901\",\"contentVersion\":1,\"payload\":{\"worldId\":\"demo.world.9\"," +
            "\"order\":1,\"moves\":10,\"objectives\":[{\"kind\":\"CollectPiece\",\"targetId\":\"piece.a\",\"count\":5}],\"obstacleIds\":[]" +
            extraLevelField + "}}]}";

        private static string Counts(TaskPeriodSnapshot s) =>
            s.PeriodId + ":" + string.Join(",", s.Counts.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value));

        private static string Refused(Func<object> action)
        {
            try
            {
                action();
                return "allowed";
            }
            catch (Exception e)
            {
                return e.GetType().Name;
            }
        }

        private static string Pick(string[] goldens, string game) => game == WonderPop ? goldens[1] : goldens[0];

        private static void Log(StringBuilder log, string name, IEnumerable<string> items) =>
            log.Append(name).Append('=').Append(string.Join(";", items)).Append('\n');

        private static void Finish(string caseName, string profileId, StringBuilder log, string golden, string invariants)
        {
            log.Append("inv=").Append(invariants).Append('\n');
            var digest = Sha(log.ToString());
            if (!StringComparer.Ordinal.Equals(golden, digest))
                Assert.Fail("Golden digest mismatch for " + caseName + " actual=" + digest + " expected=" + golden + " log:" +
                            log.ToString().Replace('\n', '|'));
            var tree = M24ReceiptSource.Tree.Value;
            Assert.Pass(string.Join("|", ReceiptSchema, "case=" + caseName, "profile=" + profileId,
                "engineApi=" + EngineCompatibility.Api, "sha=" + M24ReceiptSource.HeadSha(), "tree=" + tree.State,
                "why=" + tree.Why, "gen=" + tree.UnityGenerated, "defs=" + tree.SettingsHash, "src=" + tree.SourceHash,
                "inv=" + invariants, "digest=" + digest));
        }

        private static string Sha(string value)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(b => b.ToString("x2")));
        }
    }

    internal static class DemoContractFlowExtensions
    {
        public static TResult Let<T, TResult>(this T value, Func<T, TResult> f) => f(value);
    }
}
