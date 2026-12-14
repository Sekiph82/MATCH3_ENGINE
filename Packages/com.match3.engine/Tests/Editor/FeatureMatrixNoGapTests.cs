using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Match3.Engine.Runtime;
using Match3.Engine.Runtime.Economy;
using Match3.Engine.Runtime.Identity;
using Match3.Engine.Runtime.LiveOps;
using Match3.Engine.Runtime.Privacy;
using NUnit.Framework;
using Ads = Match3.Engine.Runtime.Commerce;
using An = Match3.Engine.Runtime.Analytics;
using CR = Match3.Engine.Runtime.LiveOps.ConfigReleaseReasons;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M24-011 five-game feature matrix and no-gap acceptance (IMPLEMENTED_PARTIAL; acceptance still needs real
    // ad/IAP/analytics/Game Center/Play Games/friends SDKs or backends, devices and independent QA).
    //
    // Every feature row is classified only from real runtime behaviour, never from a hand-written table:
    //   shipped  = what the shipped policy does: GameProfileCatalog.LoadPlaceholders() (all optional capabilities OFF),
    //              GameBusinessProfileCatalog, and each gate's Default policy / default-off LiveOps flag record;
    //   works    = the implementation path, exercised with an explicitly built test profile/flag/policy that turns the
    //              capability on (positive path), or - for disabled-path-only rows - every refusal path the gate owns.
    // Class = works ? (shipped ? IMPLEMENTED_AND_ENABLED_BY_POLICY : IMPLEMENTED_BUT_DISABLED_BY_POLICY) : FAIL.
    // A row that is not produced is NOT_TESTED and fails both this fixture (case 00 + per-case Expected table) and
    // Tools/AssertM24FeatureMatrixTests.py (union of rows per profile must equal the required set exactly).
    // Ads, IAP, telemetry, friends/invites, Game Center and Play Games are verified at the disabled-path level only;
    // public_rankings is scope FULL (positive path: in-engine TournamentService.Leaderboard standings under an adult social
    // opt-in; shipped-off, child and Wonder_Pop refusal paths) but it ships OFF and its leaderboard backend is
    // SDK_NOT_VERIFIED, as are all the other SDK/backends. Two further classes keep gates honest
    // (QA B1/B2): GATE_PERMITS_ADULT_CONSENT_ACTIVATION_NOT_VERIFIED (ad-eligibility and analytics-consent gates permit an
    // adult with consent under the owner business profile; no SDK/serving; activation owner-reserved) and
    // GATE_ONLY_FEATURE_NOT_IMPLEMENTED (refusal gates exist, the feature runtime does not). Neither passes go-live alone. Nothing monetization-related is
    // implemented or enabled here; no policy value is changed and no age band is encoded. Wonder_Pop is the
    // general/family-friendly title whose ads, tracking, IAP and public social must stay OFF.
    // Each passing case ends with Assert.Pass(receipt) (schema M24F1: the M24R4/M17R1 source facts plus matrix=).
    public sealed class FeatureMatrixNoGapTests
    {
        public const string ReceiptSchema = "M24F1";
        private const string WonderPop = "Wonder_Pop";
        private const string Player = "p1";
        private static readonly string[] ExpectedProfiles =
            { "Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop" };

        public const string On = "IMPLEMENTED_AND_ENABLED_BY_POLICY";
        public const string Off = "IMPLEMENTED_BUT_DISABLED_BY_POLICY";
        public const string Fail = "FAIL";
        // Gate rows (QA B1/B2): a gate that permits is not a feature that is enabled, and a gate without a runtime is not
        // an implemented feature. These classes never satisfy the go-live gate on their own.
        public const string GatePermits = "GATE_PERMITS_ADULT_CONSENT_ACTIVATION_NOT_VERIFIED";
        public const string GateOnly = "GATE_ONLY_FEATURE_NOT_IMPLEMENTED";
        public const string OwnerBusinessGate = "PERMITS_ADULT_CONSENT_PER_OWNER_BUSINESS_PROFILE(TASKS:44 2026-10-23)";
        public const string ActivationOwnerReserved = "NOT_VERIFIED_OWNER_RESERVED";
        private const string AlwaysOnCore = "always-on core; no gate";
        private const string Full = "FULL";
        private const string DisabledPathOnly = "DISABLED_PATH_ONLY";
        private const string NoSdk = "NO_SDK";
        private const string SdkNotVerified = "SDK_NOT_VERIFIED";

        // [eligible, Wonder_Pop] digests per case.
        private static class Golden
        {
            public const string Coverage = "97a6c47966abe905f256736ae9d64e28b0f7ee2e45801ef89e3d9fd321dcc9a9";
            public static readonly string[] Core =
                { "bdf629d202dad3c62dd05d7a8aab008ddfd8eaa4bcd2d48ef975d434eb28eb98", "bdf629d202dad3c62dd05d7a8aab008ddfd8eaa4bcd2d48ef975d434eb28eb98" };
            public static readonly string[] Meta =
                { "f89f0e2f7d7f4e18bf2880f3a74146ede5330b339d460ee43c5b682c1f89af53", "0cbe8d938f680229e1e4d2a7c97579b6e7c49329a5e56cdf004f1e7c5c0ca332" };
            public static readonly string[] OptionalModes =
                { "fada23012e54ed6a6be17c23250cd7f22f8c6b393244a338466174dfec862dfc", "f8d7e55da9db4d8dceed8ba8ca35c1a8b2a93076b65f501884e65cb0443cc477" };
            public static readonly string[] DisabledPaths =
                { "62d2457d51dea0174f684096cc47f71e9a5400002a628e163ecb7db54bcca8cf", "34b76be8c91e579a4da6726a9c188d2524aca353eeb2f8bc8590d714b1be6dcd" };
            public static readonly string[] ChildForcedOn =
                { "a06ae2b9f4e72a34ced37d3bef5dd348a419ed178001f7d01ee02eb8bc3f0d54", "74e03adb82c5e6da1795e22e36d3bbd997f9bf98cd6e8ba2d013b1abf8bd33ee" };
            public static readonly string[] UiAndRollback =
                { "7fbb25c8290bfa5ebda7a28bbafd50910d0e7c66121dd352148c800599807c7b", "2073d20d8e82e1ad1212ebb69e4f1ceda6da8c639fc545b838012758280cf72d" };
        }

        // Expected class per row: [eligible title, Wonder_Pop]. The rows the cases emit must match exactly.
        private static readonly Dictionary<string, string[]> Expected = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["special_match"] = new[] { On, On },
            ["special_2x2"] = new[] { Off, Off },
            ["transport_conveyor"] = new[] { Off, Off },
            ["transport_portal"] = new[] { Off, Off },
            ["obstacle_countdown_bomb"] = new[] { Off, Off },
            ["hint"] = new[] { On, On },
            ["ftue"] = new[] { On, On },
            ["win_streak"] = new[] { On, On },
            ["star_chest"] = new[] { On, On },
            ["seasonal_collections"] = new[] { Off, Off },
            ["events"] = new[] { On, On },
            ["fail_recovery"] = new[] { On, On },
            ["achievements"] = new[] { Off, Off },
            ["achievements_game_center"] = new[] { Off, Off },
            ["achievements_play_games"] = new[] { Off, Off },
            ["endless"] = new[] { Off, Off },
            ["time_attack"] = new[] { Off, Off },
            ["weekly_personal_best"] = new[] { Off, Off },
            ["catch_up"] = new[] { Off, Off },
            ["tournament"] = new[] { Off, Off },
            ["ads_eligibility_gate"] = new[] { GatePermits, Off },
            ["recovery_rewarded_ad"] = new[] { Off, Off },
            ["iap"] = new[] { Off, Off },
            ["analytics_consent_gate"] = new[] { GatePermits, Off },
            ["friends_invites"] = new[] { GateOnly, GateOnly },
            ["public_rankings"] = new[] { Off, Off },
            ["no_dead_button"] = new[] { On, On },
            ["content_rollback"] = new[] { On, On },
        };

        private static readonly DateTime Now = new DateTime(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc); // Wed, ISO 2026-W46
        private static readonly DateTime LastActive = Now.AddDays(-20);
        private static readonly string Cfg = new string('c', 64);
        private static readonly string Brd = new string('b', 64);
        private static readonly WeeklyPersonalRecordPolicy WeeklyPolicy = new WeeklyPersonalRecordPolicy(2, 10, "Coins", 25, 1);
        private static readonly ModeMatcher Matcher = new ModeMatcher("m24-011-row-col-matcher", Runs);
        private static readonly ChildAccountPolicy AdultOptIn = new ChildAccountPolicy(true, true, "M24-011 adult opt-in test policy");
        private static readonly FeatureFlagPolicy Permissive = FeatureFlagPolicy.Permissive("M24-011 backend flags forced ON");

        private static readonly ConfigEnvironment[] Envs = { ConfigEnvironment.Dev, ConfigEnvironment.Staging, ConfigEnvironment.Prod };
        private static readonly Dictionary<ConfigEnvironment, byte[]> SignKey = new Dictionary<ConfigEnvironment, byte[]>();
        private static readonly Dictionary<ConfigEnvironment, byte[]> PinKey = new Dictionary<ConfigEnvironment, byte[]>();
        private static readonly string[] Owner = { "owner-1" };
        private const string Author = "liveops-1";
        private static readonly DateTime T0 = new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

        static FeatureMatrixNoGapTests()
        {
            // Test-only keys generated at runtime; nothing persisted.
            foreach (var e in Envs)
            {
                EcdsaP256.GenerateKey(out var priv, out var pub);
                SignKey[e] = priv;
                PinKey[e] = pub;
            }
        }

        private static IEnumerable<string> Profiles => GameProfileCatalog.Ids;

        // ---------------- 00: coverage ----------------

        [Test]
        public void M24_011_00_MatrixCoversFiveProfilesAndEveryRequiredFeature()
        {
            CollectionAssert.AreEquivalent(ExpectedProfiles, GameProfileCatalog.Ids.ToArray());
            CollectionAssert.AreEquivalent(ExpectedProfiles, GameProfileCatalog.LoadPlaceholders().Select(p => p.Id).ToArray());
            foreach (var p in GameProfileCatalog.LoadPlaceholders())
                Assert.AreEqual(0, p.EnabledFeatures.Count, p.Id + ": shipped placeholder enables no optional capability");
            var log = new StringBuilder();
            Log(log, "profiles", ExpectedProfiles);
            Log(log, "capabilities", FeatureCatalog.SupportedIds);
            Log(log, "rows", Expected.OrderBy(k => k.Key, StringComparer.Ordinal)
                .Select(k => k.Key + "=" + k.Value[0] + "/" + k.Value[1]));
            Finish("M24_011_00_MatrixCoversFiveProfilesAndEveryRequiredFeature", "ALL", log, Golden.Coverage, null);
        }

        // ---------------- 01: core gameplay (specials, transport, advanced obstacle, hint, FTUE) ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_011_01_CoreGameplayFeaturesClassifiedByRuntimePolicy(string game)
        {
            var log = new StringBuilder();
            var m = new Matrix(game, log);
            var shipped = Shipped(game);

            // Specials: core rule, no capability gate.
            var four = SpecialMatchPlanner.Plan(new[] { H("A", 1, 1, 2, 3, 4) }).Single();
            var five = SpecialMatchPlanner.Plan(new[] { H("B", 2, 0, 1, 2, 3, 4) }).Single();
            var three = SpecialMatchPlanner.Plan(new[] { V("C", 0, 0, 1, 2) }).Single();
            m.Row("special_match", AlwaysOnCore, Full, NoSdk,
                four.Special == MatchSpecialKind.HorizontalLine && five.Special == MatchSpecialKind.Color &&
                three.Special == MatchSpecialKind.None, true, "-");
            Log(log, "special.kinds", new[] { four.Special.ToString(), five.Special.ToString(), three.Special.ToString() });

            // 2x2 square special: OptionalSquareSpecialDetector needs match_2x2 AND targeted_missile.
            var square = Full3("A");
            var shippedSquare = OptionalSquareSpecialDetector.Detect(square, shipped).Count;
            var onlyOne = OptionalSquareSpecialDetector.Detect(square, Caps(game, "match_2x2")).Count;
            var enabledSquare = OptionalSquareSpecialDetector.Detect(square, Caps(game, "match_2x2", "targeted_missile"),
                preferredAnchors: new[] { P(1, 1) });
            m.Row("special_2x2", "capability:match_2x2+targeted_missile", Full, NoSdk,
                enabledSquare.Count >= 1 && enabledSquare[0].Anchor.Equals(P(1, 1)) && onlyOne == 0, shippedSquare > 0,
                "OptionalSquareSpecialDetector:empty");
            Log(log, "special_2x2", new[] { "shipped=" + shippedSquare, "oneCap=" + onlyOne, "enabled=" + enabledSquare.Count });

            // Transport and advanced obstacle plugins: PluginRegistry.Create refuses a disabled capability.
            var registry = new PluginRegistry();
            registry.Register(Plugin(PluginKind.Obstacle, "transport.conveyor", "conveyor"));
            registry.Register(Plugin(PluginKind.Obstacle, "transport.portal", "portal"));
            registry.Register(Plugin(PluginKind.Obstacle, "obstacle.countdown_bomb", "countdown_bomb"));

            var conveyorBoard = new BoardTopology(1, 4, occupants: new[] { new BoardOccupant(P(0, 0), "A"), new BoardOccupant(P(0, 1), "B") });
            var conveyor = ConveyorPlanner.Plan(conveyorBoard, conveyorBoard.Occupants,
                new[] { new ConveyorEdge(P(0, 0), P(0, 1)), new ConveyorEdge(P(0, 1), P(0, 2)) });
            var conveyorWorks = conveyor.Moves.Count == 2 && conveyor.Occupants[P(0, 1)] == "A" && conveyor.Occupants[P(0, 2)] == "B";
            PluginRow(m, registry, game, "transport_conveyor", "transport.conveyor", "conveyor", conveyorWorks);

            var portalBoard = new BoardTopology(2, 3, occupants: new[] { new BoardOccupant(P(0, 0), "A") });
            var portal = PortalPlanner.Plan(portalBoard, portalBoard.Occupants, new PortalRegistry(new[] { new PortalPair("p1", P(0, 0), P(1, 2)) }));
            var portalWorks = portal.Moves.Count == 1 && portal.Occupants.Single().Key.Equals(P(1, 2));
            PluginRow(m, registry, game, "transport_portal", "transport.portal", "portal", portalWorks);

            var bomb = new CountdownState("bomb-1", P(0, 0), 1, CountdownZeroRule.Lose);
            var tick = CountdownPlanner.Plan(new[] { bomb }, new TurnReceipt("t1", TurnMutationKind.PlayerMove, true), null, false);
            var replay = CountdownPlanner.Plan(tick.States, new TurnReceipt("t1", TurnMutationKind.PlayerMove, true), tick.ProcessedTurnIds, false);
            var goalFirst = CountdownPlanner.Plan(new[] { bomb }, new TurnReceipt("t2", TurnMutationKind.PlayerMove, true), null, true);
            var bombWorks = tick.Outcome == CountdownOutcome.Loss && tick.States[0].FuseRemaining == 0 &&
                            replay.Outcome == CountdownOutcome.None && goalFirst.Outcome == CountdownOutcome.GoalWinPrecedence;
            PluginRow(m, registry, game, "obstacle_countdown_bomb", "obstacle.countdown_bomb", "countdown_bomb", bombWorks);
            Log(log, "countdown", new[] { tick.Outcome.ToString(), replay.Outcome.ToString(), goalFirst.Outcome.ToString() });

            // Hint: always available (SafeInteractionPolicy), deterministic, suppressed while an ad/modal/tutorial shows.
            var hint = new IdleHintPolicy(5000, 20261014u);
            hint.RecordAction(10000);
            var early = hint.TrySelect(14999, EnginePhase.Ready, true, false, false, false, false, true, HintCandidates(), out _);
            var duringModal = hint.TrySelect(15000, EnginePhase.Ready, true, false, true, false, false, true, HintCandidates(), out _);
            var shown = hint.TrySelect(15000, EnginePhase.Ready, true, false, false, false, false, true, HintCandidates(), out var picked);
            var hintGate = SafeInteractionPolicy.Evaluate(shipped, GuardedUiFeature.Hint);
            m.Row("hint", "SafeInteractionPolicy:Hint(always)", Full, NoSdk, !early && !duringModal && shown, hintGate.Enabled,
                hintGate.DisabledReasonKey ?? "-");
            Log(log, "hint", new[] { early.ToString(), duringModal.ToString(), shown.ToString(), picked.Source + ">" + picked.Target });

            // FTUE: catalog-ordered, Presented before Completed, idempotent receipts.
            var ftue = FtueCatalog.ThreeLevel(game);
            var s0 = new FtueSnapshot(game, ftue.Version);
            var skip = FtuePlanner.Apply(ftue, s0, "intro", "r0", FtueReceiptKind.Completed, 0);
            var presented = FtuePlanner.Apply(ftue, s0, "intro", "r1", FtueReceiptKind.Presented, 0);
            var completed = FtuePlanner.Apply(ftue, presented.Result, "intro", "r2", FtueReceiptKind.Completed, 0);
            var again = FtuePlanner.Apply(ftue, completed.Result, "intro", "r2", FtueReceiptKind.Completed, 0);
            var outOfOrder = FtuePlanner.Apply(ftue, completed.Result, "special", "r3", FtueReceiptKind.Presented, 2);
            var tutorialGate = SafeInteractionPolicy.Evaluate(shipped, GuardedUiFeature.Tutorial);
            m.Row("ftue", "SafeInteractionPolicy:Tutorial(always)", Full, NoSdk,
                !skip.Applied && presented.Applied && completed.Applied && !again.Applied && !outOfOrder.Applied &&
                completed.Result.Completed.Contains("intro"), tutorialGate.Enabled, tutorialGate.DisabledReasonKey ?? "-");
            Log(log, "ftue", new[] { skip.Applied, presented.Applied, completed.Applied, again.Applied, outOfOrder.Applied }.Select(b => b.ToString()));

            m.Finish("M24_011_01_CoreGameplayFeaturesClassifiedByRuntimePolicy", Golden.Core,
                "special_match", "special_2x2", "transport_conveyor", "transport_portal", "obstacle_countdown_bomb", "hint", "ftue");
        }

        // ---------------- 02: meta (streak, chest, seasonal collections, events, fail recovery, achievements) ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_011_02_MetaFeaturesClassifiedByRuntimePolicy(string game)
        {
            var log = new StringBuilder();
            var m = new Matrix(game, log);
            var shipped = Shipped(game);

            // Win streak.
            var policy = new WinStreakPolicy(10, 3);
            var st0 = new WinStreakSnapshot(game, Player, "classic");
            var w1 = WinStreakPlanner.ApplyResult(st0, Progress(game, "s1", "lvl.1", true, 1, firstClear: true), policy);
            var w2 = WinStreakPlanner.ApplyResult(w1.Result, Progress(game, "s2", "lvl.2", true, 2, firstClear: true), policy);
            var dup = WinStreakPlanner.ApplyResult(w2.Result, Progress(game, "s2", "lvl.2", true, 2, firstClear: true), policy);
            var loss = WinStreakPlanner.ApplyResult(w2.Result, Progress(game, "s3", "lvl.3", false, 3), policy);
            m.Row("win_streak", AlwaysOnCore, Full, NoSdk,
                w1.Applied && w2.Result.Streak == 2 && w2.BonusTier == 2 && !dup.Applied && loss.Applied && loss.Result.Streak == 0, true, "-");
            Log(log, "streak", new[] { w1.Result.Streak.ToString(), w2.Result.Streak.ToString(), w2.RewardSourceId, loss.Result.Streak.ToString() });

            // Star chest.
            var chest = new ProgressMeterDefinition("chest", ProgressMeterKind.StarChest, 3, 3, ProgressMeterExpiryPolicy.Never);
            var c0 = new ProgressMeterSnapshot("chest", "p0", 0);
            var c1 = ProgressMeterPlanner.Add(chest, c0, "e1", "p0", 0, 2);
            var early = Throws(() => ProgressMeterPlanner.Claim(chest, c1.Result, "k0", "p0", 0));
            var c2 = ProgressMeterPlanner.Add(chest, c1.Result, "e2", "p0", 0, 5);
            var claim = ProgressMeterPlanner.Claim(chest, c2.Result, "k1", "p0", 0);
            var reclaim = ProgressMeterPlanner.Claim(chest, claim.Result, "k2", "p0", 0);
            m.Row("star_chest", AlwaysOnCore, Full, NoSdk,
                c1.Result.State == ProgressMeterState.Locked && early != null && c2.Result.Progress == 3 &&
                c2.Result.State == ProgressMeterState.Claimable && claim.Applied && !reclaim.Applied, true, "-");
            Log(log, "chest", new[] { c1.Result.State.ToString(), early, c2.Result.Progress.ToString(), claim.Result.State.ToString(), reclaim.Applied.ToString() });

            // Seasonal content / collections: planner works; visibility needs the "collection" capability.
            var catalog = new CollectionCatalog(game,
                new[] { new CollectionItemDefinition("I1", "S1", CollectionItemKind.Card, "season.1"),
                        new CollectionItemDefinition("I2", "S1", CollectionItemKind.Card, "season.1") },
                new[] { new CollectionSetDefinition("S1", new[] { "I1", "I2" }, "collection.s1", "season.1", true) });
            var col = CollectionPlanner.Earn(catalog, new CollectionSnapshot(game), "e1", "I1").Result;
            col = CollectionPlanner.Earn(catalog, col, "e2", "I2").Result;
            var expired = Throws(() => CollectionPlanner.ClaimSetReward(catalog, col, "S1", "season.2"));
            var inSeason = CollectionPlanner.ClaimSetReward(catalog, col, "S1", "season.1");
            var intro = new FeatureIntroductionSnapshot(game, new[] { new FeatureIntroductionReceipt("intro.collection", "collection") });
            var shippedVisible = FeatureIntroductionPlanner.IsVisible(shipped, intro, "collection");
            var enabledVisible = FeatureIntroductionPlanner.IsVisible(Caps(game, "collection"), intro, "collection");
            m.Row("seasonal_collections", "capability:collection(FeatureIntroductionPlanner.IsVisible)", Full, NoSdk,
                col.CompletedSetIds.Contains("S1") && expired != null && inSeason.Applied && enabledVisible, shippedVisible,
                "FeatureIntroductionPlanner.IsVisible:false");
            Log(log, "collection", new[] { expired, inSeason.Applied.ToString(), shippedVisible.ToString(), enabledVisible.ToString() });

            // Events: limited-time challenge + weekly calendar (no relaxable rules).
            var okEvent = LimitedTimeChallengeGate.CanActivateEvent(game,
                ChallengeEventRecord.Create(game, ChallengeEventType.ThemeCollection, true, true, false), ChallengeEventPolicy.Default, out var evReason);
            var permanent = LimitedTimeChallengeGate.CanActivateEvent(game,
                ChallengeEventRecord.Create(game, ChallengeEventType.EventReward, true, true, true), ChallengeEventPolicy.Default, out var permReason);
            var expiredEvent = LimitedTimeChallengeGate.CanActivateEvent(game,
                ChallengeEventRecord.Create(game, ChallengeEventType.SeasonalContent, false, true, false), ChallengeEventPolicy.Default, out var expReason);
            var claimOk = WeeklyChallengeCalendarGate.CanClaimReward(game,
                CalendarEventRecord.Create(game, CalendarEventType.WeeklyChallenge, "2026-W46", false, false, true), CalendarEventPolicy.Default, out var calReason);
            var claimDup = WeeklyChallengeCalendarGate.CanClaimReward(game,
                CalendarEventRecord.Create(game, CalendarEventType.WeeklyChallenge, "2026-W46", true, false, true), CalendarEventPolicy.Default, out var dupReason);
            m.Row("events", "ChallengeEventPolicy.Default+CalendarEventPolicy.Default", Full, NoSdk,
                !permanent && !expiredEvent && !claimDup && expReason == LimitedTimeChallengeGate.UseLastKnownGoodReason, okEvent && claimOk,
                evReason + "/" + calReason);
            Log(log, "events", new[] { okEvent.ToString(), permReason, expReason, claimOk.ToString(), dupReason });

            // Fail recovery (non-ad): owned boosters only; rewarded offers need a provider; purchase is never suggested here.
            var fr = new FailRecoverySnapshot(game, Player, "classic", "lvl.3");
            var candidates = new[]
            {
                new BoosterRecommendationCandidate("hammer", 1, 2, true, false),
                new BoosterRecommendationCandidate("bomb", 2, 0, true, false)
            };
            var rec = new FailRecoveryPolicy(); // constructor default (threshold 3); the runtime ships no catalog policy object
            FailRecoveryPlan plan = null;
            for (var i = 1; i <= 3; i++)
            {
                plan = FailRecoveryPlanner.ApplyResult(fr, Progress(game, "f" + i, "lvl.3", false, 10 + i), rec, candidates, false);
                fr = plan.Result;
            }
            var recs = plan.Recommendations;
            m.Row("fail_recovery", AlwaysOnCore + " (FailRecoveryPolicy() ctor default threshold 3, no rewarded provider)", Full, NoSdk,
                fr.ConsecutiveFailures == 3 && recs.Count == 1 && recs[0].BoosterId == "hammer" && recs[0].OwnedReady &&
                !recs.Any(r => r.RewardedOfferAvailable || r.PurchaseOfferAvailable), true, "-");
            Log(log, "recovery", recs.Select(r => r.BoosterId + ":" + r.OwnedReady + ":" + r.RewardedOfferAvailable + ":" + r.PurchaseOfferAvailable));

            // Achievements: planner works; visibility needs the "achievements" capability; platform projection needs a
            // native sign-in (Game Center / Play Games SDKs are not part of this engine: SDK_NOT_VERIFIED).
            var defs = new[] { new AchievementDefinition("ach.first_win", 1, "gc.first_win", "gpg.first_win") };
            var unlocked = AchievementPlanner.Apply(new AchievementSnapshot(), defs, new AchievementProgressEvent("a1", "ach.first_win", 1));
            var replayed = AchievementPlanner.Apply(unlocked.Result, defs, new AchievementProgressEvent("a1", "ach.first_win", 1));
            var achIntro = new FeatureIntroductionSnapshot(game, new[] { new FeatureIntroductionReceipt("intro.achievements", "achievements") });
            var achShipped = FeatureIntroductionPlanner.IsVisible(shipped, achIntro, "achievements");
            var achEnabled = FeatureIntroductionPlanner.IsVisible(Caps(game, "achievements"), achIntro, "achievements");
            m.Row("achievements", "capability:achievements(FeatureIntroductionPlanner.IsVisible)", Full, NoSdk,
                unlocked.NewlyUnlocked && !replayed.Applied && achEnabled, achShipped, "FeatureIntroductionPlanner.IsVisible:false");
            foreach (var platform in new[] { AchievementPlatform.AppleGameCenter, AchievementPlatform.GooglePlayGames })
            {
                var signedOut = AchievementPlatformProjector.ProjectUnlocked(unlocked.Result, defs, platform, false);
                var signedIn = AchievementPlatformProjector.ProjectUnlocked(unlocked.Result, defs, platform, true);
                var id = platform == AchievementPlatform.AppleGameCenter ? "gc.first_win" : "gpg.first_win";
                m.Row(platform == AchievementPlatform.AppleGameCenter ? "achievements_game_center" : "achievements_play_games",
                    "capability:achievements + native sign-in", DisabledPathOnly, SdkNotVerified,
                    signedOut.Count == 0 && signedIn.SequenceEqual(new[] { id }) && achEnabled, achShipped && signedIn.Count > 0,
                    "not-visible;signedOut=empty");
                Log(log, platform.ToString(), new[] { signedOut.Count.ToString(), string.Join(",", signedIn) });
            }

            m.Finish("M24_011_02_MetaFeaturesClassifiedByRuntimePolicy", Golden.Meta,
                "win_streak", "star_chest", "seasonal_collections", "events", "fail_recovery", "achievements",
                "achievements_game_center", "achievements_play_games");
        }

        // ---------------- 03: owner-locked optional modes (Endless, Time Attack, weekly PB, catch-up, tournament) ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_011_03_OptionalModesAreImplementedAndDisabledByShippedPolicy(string game)
        {
            var log = new StringBuilder();
            var m = new Matrix(game, log);
            var shipped = Shipped(game);
            var modes = Caps(game, "timed", "endless");

            foreach (var kind in new[] { GameModeKind.Endless, GameModeKind.TimeAttack })
            {
                var feature = kind == GameModeKind.Endless ? LiveOpsFeature.EndlessMode : LiveOpsFeature.TimedMode;
                var flagOn = FeatureFlagRecord.Create(game, feature, 1, true, false);
                var flagOff = FeatureFlagRecord.Create(game, feature, 1, false, false);
                // Shipped profile refuses even with the backend flag forced ON.
                var shippedOn = AlternativeModeGate.CanStart(shipped, kind, flagOn, FeatureFlagPolicy.Default, out var shippedReason);
                var killSwitch = AlternativeModeGate.CanStart(modes, kind, flagOff, FeatureFlagPolicy.Default, out var killReason);
                var enabled = AlternativeModeGate.CanStart(modes, kind, flagOn, FeatureFlagPolicy.Default, out var enabledReason);
                var refusedStart = Throws(() => ModeSession.Start(shipped, kind == GameModeKind.Endless ? Endless() : Sprint(), 7, 1000,
                    Matcher, flagOn, FeatureFlagPolicy.Default));
                var session = PlayOneMatch(modes, kind == GameModeKind.Endless ? Endless() : Sprint(), 7, flagOn);
                var ended = kind == GameModeKind.Endless || session.Phase == ModePhase.Ended;
                m.Row(kind == GameModeKind.Endless ? "endless" : "time_attack",
                    "capability:" + (kind == GameModeKind.Endless ? "endless" : "timed") + "+LiveOps flag", Full, NoSdk,
                    !killSwitch && enabled && refusedStart != null && session.Score >= 30 && ended, shippedOn, shippedReason);
                Log(log, kind.ToString(), new[] { shippedReason, killReason, enabled + enabledReason, refusedStart ?? "none", (session.Score >= 30).ToString(), ended.ToString() });
            }

            // Weekly personal best: restricted LiveOps feature (needs consent check), default-off record ships.
            var weekly = new WeeklyPersonalRecordService(game, Player, WeeklyPolicy, new RewardLedger(game, Player));
            var off = weekly.Submit(Progress(game, "r0", "lvl.1", true, 1, 100), Trace(game, 1), Now, TrustedUtcAnchor.Server(Now),
                FeatureFlagRecord.Create(game, LiveOpsFeature.WeeklyPersonalBest, 1, false, false), FeatureFlagPolicy.Default);
            var noConsent = weekly.Submit(Progress(game, "r1", "lvl.1", true, 1, 100), Trace(game, 2), Now, TrustedUtcAnchor.Server(Now),
                FeatureFlagRecord.Create(game, LiveOpsFeature.WeeklyPersonalBest, 1, true, false), FeatureFlagPolicy.Default);
            var weeklyFlag = FeatureFlagRecord.Create(game, LiveOpsFeature.WeeklyPersonalBest, 1, true, true);
            var first = weekly.Submit(Progress(game, "r2", "lvl.1", true, 1, 100), Trace(game, 3), Now, TrustedUtcAnchor.Server(Now),
                weeklyFlag, FeatureFlagPolicy.Default);
            var better = weekly.Submit(Progress(game, "r3", "lvl.1", true, 1, 140), Trace(game, 4), Now.AddMinutes(5),
                TrustedUtcAnchor.Server(Now.AddMinutes(10)), weeklyFlag, FeatureFlagPolicy.Default);
            m.Row("weekly_personal_best", "restricted LiveOps flag (consent check) default-off", Full, NoSdk,
                noConsent.Status == WeeklyRecordStatus.NotEligible && first.Status == WeeklyRecordStatus.Participated &&
                better.Status == WeeklyRecordStatus.Improved && better.View.ImprovementDelta == 40,
                off.Status != WeeklyRecordStatus.NotEligible, off.Reason);
            Log(log, "weekly", new[] { off.Status + ":" + off.Reason, noConsent.Status + ":" + noConsent.Reason, first.Status.ToString(), better.Status + ":" + better.View.ImprovementDelta });

            // Capped catch-up.
            var shippedCatchUp = new ComebackCatchUpService(shipped, new RewardLedger(game, Player), CatchUpPolicy.Standard, false,
                TrustedUtcAnchor.Server(LastActive)).Evaluate(TrustedUtcAnchor.Server(Now), TrustedUtcAnchor.Server(LastActive));
            var ledger = new RewardLedger(game, Player);
            var cu = new ComebackCatchUpService(Caps(game, "catch_up"), ledger, CatchUpPolicy.Standard, false, TrustedUtcAnchor.Server(LastActive));
            var open = cu.Evaluate(TrustedUtcAnchor.Server(Now), TrustedUtcAnchor.Server(LastActive));
            var wins = Enumerable.Range(1, 4).Select(i => cu.RecordWin(TrustedUtcAnchor.Server(Now.AddHours(2)),
                Progress(game, "w" + i, "lvl." + i, true, 1, 100), Now.AddMinutes(10 * i))).ToList();
            var applied = wins.Count(w => w.Outcome == RewardLedgerOutcome.Applied);
            m.Row("catch_up", "capability:catch_up", Full, NoSdk,
                open.Status == CatchUpStatus.Active && applied == CatchUpPolicy.MaxRecoveryWins &&
                wins[3].Reason == CatchUpReasons.WinCapReached &&
                open.EmitEligibleSignal == (game != WonderPop), shippedCatchUp.Status != CatchUpStatus.Off, shippedCatchUp.Reason);
            Log(log, "catchup", new[] { shippedCatchUp.Status + ":" + shippedCatchUp.Reason, open.Status.ToString(), "signal=" + open.EmitEligibleSignal,
                "applied=" + applied, wins[3].Reason });

            // Optional tournament: disabled by default; Wonder_Pop structurally prohibited.
            var start = Now.AddDays(1);
            if (game == WonderPop)
            {
                var ctor = Throws(() => new TournamentService(game, TournamentTemplateFor("t.wp", start), Matcher));
                FeatureFlagGate.CanEnableFlag(game, FeatureFlagRecord.Create(game, LiveOpsFeature.TournamentMode, 1, true, true), Permissive, out var wpFlag);
                Assert.AreEqual("InvalidOperationException:WonderPopTournamentProhibited", ctor);
                Assert.AreEqual("WonderPopTournamentProhibited", wpFlag);
                // Implementation exists (proven on the four other profiles); Wonder_Pop shipped policy cannot enable it.
                m.Row("tournament", "WonderPopTournamentProhibited (structural)", Full, NoSdk, ctor != null, false, ctor);
                Log(log, "tournament", new[] { ctor, wpFlag });
            }
            else
            {
                var svc = new TournamentService(game, TournamentTemplateFor("t.default", start), Matcher);
                var defaultOff = svc.IsEligible(Elig(game, AgeCategory.Adult), FeatureFlagRecord.Create(game, LiveOpsFeature.TournamentMode, 1, false, false),
                    FeatureFlagPolicy.Default, out var offReason);
                var noOptInPolicy = svc.IsEligible(new TournamentEligibility(ChildProfile.Create(game, AgeCategory.Adult, false),
                        ConsentRecord.Create(game, ConsentState.Granted, false, false), "DE", ChildAccountPolicy.Default),
                    Flag(game, LiveOpsFeature.TournamentMode), FeatureFlagPolicy.Default, out var policyReason);
                var won = RunTournament(game, "t.won", start, AdultOptIn, "qa").Leaderboard().Count == 1;
                m.Row("tournament", "restricted LiveOps flag default-off + ChildAccountPolicy opt-in", Full, NoSdk,
                    won && !noOptInPolicy && policyReason == "SocialFeaturesDisabled", defaultOff, offReason);
                Log(log, "tournament", new[] { offReason, policyReason, "won=" + won });
            }

            m.Finish("M24_011_03_OptionalModesAreImplementedAndDisabledByShippedPolicy", Golden.OptionalModes,
                "endless", "time_attack", "weekly_personal_best", "catch_up", "tournament");
        }

        // ---------------- 04: disabled paths (ads, rewarded recovery, IAP, telemetry, friends, public rankings) ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_011_04_MonetizationTelemetryAndSocialDisabledPathsVerified(string game)
        {
            var log = new StringBuilder();
            var m = new Matrix(game, log);
            var shipped = Shipped(game);
            var business = GameBusinessProfileCatalog.Require(game);
            Log(log, "business", new[] { "ads=" + business.AdsEnabled, "formats=" + business.AllowedAdFormats.Count,
                "monetization=" + business.MonetizationEnabled, "telemetry=" + business.TelemetryEnabled,
                "iapDefaultRestricted=" + !Ads.IapRestrictionPolicy.Default.PurchasesAllowed });
            if (game == WonderPop)
            {
                Assert.IsFalse(business.AdsEnabled, "Wonder_Pop ads OFF");
                Assert.IsFalse(business.MonetizationEnabled, "Wonder_Pop monetization/IAP OFF");
                Assert.IsFalse(business.TelemetryEnabled, "Wonder_Pop tracking OFF");
                Assert.AreEqual(0, business.AllowedAdFormats.Count, "Wonder_Pop has no ad format");
                Assert.IsTrue(EconomyBalanceSimulator.IsFamilySafeProfile(game));
            }

            // Ads (no ad SDK in the engine): only the gate's refusal paths are acceptance evidence.
            var adultGranted = Ads.AdEligibilityGate.Check(game, Ads.AdConsentStatus.Granted, false);
            var kid = Ads.AdEligibilityGate.Check(game, Ads.AdConsentStatus.Granted, true);
            var noConsent = Ads.AdEligibilityGate.Check(game, Ads.AdConsentStatus.Unknown, false);
            var denied = Ads.AdEligibilityGate.Check(game, Ads.AdConsentStatus.Denied, false);
            var adsRefuse = game == WonderPop
                ? new[] { adultGranted, kid, noConsent, denied }.All(r => !r.IsEligible && r.Reason == "WonderPopExcluded")
                : kid.Reason == "KidProfileAdsProhibited" && noConsent.Reason == "ConsentNotGranted" && denied.Reason == "ConsentNotGranted" &&
                  !kid.IsEligible && !noConsent.IsEligible && !denied.IsEligible;
            // QA B1: this proves only that the eligibility gate permits adult+consent under the recorded owner business
            // profile; there is no ad SDK or serving in the engine and activation is owner-reserved (NOT_VERIFIED).
            m.GateRow("ads_eligibility_gate", "AdEligibilityGate.Check over GameBusinessProfileCatalog (AdsEnabled+MonetizationEnabled)+consent+kid",
                adsRefuse, adultGranted.IsEligible, adultGranted.Reason);
            Log(log, "ads", new[] { adultGranted.Reason, kid.Reason, noConsent.Reason, denied.Reason });

            // Rewarded recovery ad: RecoveryOfferPolicy.Default is disabled for every title.
            var recDefault = Ads.RecoveryAdGate.CheckRecoveryEligibility(game, Ads.AdConsentStatus.Granted, Ads.RecoveryOfferPolicy.Default, false);
            var recEnabledKid = Ads.RecoveryAdGate.CheckRecoveryEligibility(game, Ads.AdConsentStatus.Granted,
                Ads.RecoveryOfferPolicy.Enabled(Ads.RewardPlacementKind.ExtraMoves, "M24-011 test-only enabled policy"), true);
            m.Row("recovery_rewarded_ad", "RecoveryOfferPolicy.Default", DisabledPathOnly, SdkNotVerified,
                recDefault.Reason == "RecoveryOfferDisabled" &&
                recEnabledKid.Reason == (game == WonderPop ? "WonderPopRecoveryProhibited" : "KidProfileAdsProhibited") && !recEnabledKid.IsEligible,
                recDefault.IsEligible, recDefault.Reason);
            Log(log, "recoveryAd", new[] { recDefault.Reason, recEnabledKid.Reason });

            // IAP: IapRestrictionPolicy.Default restricts purchases for every title.
            var iapDefault = Ads.ChildIapGate.CheckIapEligibility(game, Ads.IapRestrictionPolicy.Default, false);
            var iapKid = Ads.ChildIapGate.CheckIapEligibility(game, Ads.IapRestrictionPolicy.Unrestricted("M24-011 test-only unrestricted"), true);
            m.Row("iap", "IapRestrictionPolicy.Default", DisabledPathOnly, SdkNotVerified,
                iapDefault.Reason == "IapPurchasesRestricted" &&
                iapKid.Reason == (game == WonderPop ? "WonderPopIapProhibited" : "KidProfileIapProhibited") && !iapKid.IsEligible,
                iapDefault.IsEligible, iapDefault.Reason);
            Log(log, "iap", new[] { iapDefault.Reason, iapKid.Reason });

            // Telemetry / tracking: explicit consent only; child-safe basis, revoked consent and opt-out always refuse.
            bool Analytics(An.ConsentBasis basis, out string why) =>
                An.ConsentAnalyticsGate.CanCollectAnalytics(game, An.ConsentRecord.Create(game, basis), An.ConsentPolicy.Default, out why);
            var explicitOk = Analytics(An.ConsentBasis.ExplicitConsent, out var explicitWhy);
            Analytics(An.ConsentBasis.ChildSafe, out var childWhy);
            Analytics(An.ConsentBasis.LegitimateInterest, out var liWhy);
            Analytics(An.ConsentBasis.NoneRequired, out var noneWhy);
            An.ConsentAnalyticsGate.CanCollectAnalytics(game, An.ConsentRecord.Revoke(An.ConsentRecord.Create(game, An.ConsentBasis.ExplicitConsent)),
                An.ConsentPolicy.Default, out var revokedWhy);
            var optOut = An.TrackingDenialGate.CanTrack(game, An.DenialRecord.Create(game, An.DenialReason.UserOptOut, false), An.DenialPolicy.Default, out var optOutWhy);
            var att = An.TrackingDenialGate.CanTrack(game, An.DenialRecord.Create(game, An.DenialReason.AttDenied, false), An.DenialPolicy.Default, out var attWhy);
            var telemetryRefuse = game == WonderPop
                ? new[] { explicitWhy, childWhy, liWhy, noneWhy, revokedWhy }.All(r => r == "WonderPopAnalyticsProhibited") &&
                  optOutWhy == "WonderPopTrackingProhibited" && attWhy == "WonderPopTrackingProhibited"
                : childWhy == "ChildSafeAnalyticsDisabled" && liWhy == "ExplicitConsentRequired" && noneWhy == "ExplicitConsentRequired" &&
                  revokedWhy == "ConsentRevoked" && optOutWhy == "UserOptedOut" && !att;
            // QA B1: the gate result alone; ConsentAnalyticsGate never reads GameBusinessProfile.TelemetryEnabled (recorded
            // runtime gap, QA N1), so the profile flag is only logged, not combined into the result.
            m.GateRow("analytics_consent_gate", "ConsentAnalyticsGate(ConsentPolicy.Default)+TrackingDenialGate(DenialPolicy.Default)",
                telemetryRefuse && !optOut, explicitOk, explicitWhy);
            Log(log, "telemetry", new[] { explicitWhy, childWhy, liWhy, noneWhy, revokedWhy, optOutWhy, attWhy });

            // Friends and invites: there is no friends/invite runtime service in the engine; only the gates exist and
            // all refuse under the shipped policy (opt-in requires ChildAccountPolicy, owner approval and verification).
            var adult = ChildProfile.Create(game, AgeCategory.Adult, false);
            var social = ChildAccountGate.CanUseSocialFeatures(game, adult, ChildAccountPolicy.Default);
            var friendsUi = SafeInteractionPolicy.Evaluate(shipped, GuardedUiFeature.Friends);
            var friendsUiOptInOff = SafeInteractionPolicy.Evaluate(shipped, GuardedUiFeature.Friends, true, true, false);
            ChildProfileRestrictionsGate.CanEnableFeature(game, ChildRestrictionRecord.Create(game, ChildProfileFeature.SocialInvite, true, false),
                ChildProfilePolicy.Default, out var inviteWhy);
            var socialOptIn = ChildAccountGate.CanUseSocialFeatures(game, adult, AdultOptIn);
            var friendsRefuse = game == WonderPop
                ? social.reason == "WonderPopSocialProhibited" && friendsUi.DisabledReasonKey == "ui.disabled.child_safety" &&
                  friendsUiOptInOff.DisabledReasonKey == "ui.disabled.child_safety" && inviteWhy == "WonderPopOwnerApprovalRequired" &&
                  socialOptIn.reason == "WonderPopSocialProhibited"
                : social.reason == "SocialFeaturesDisabled" && friendsUi.DisabledReasonKey == "ui.disabled.age_unverified" &&
                  friendsUiOptInOff.DisabledReasonKey == "ui.disabled.feature_unavailable" && inviteWhy == "OwnerApprovalRequired" &&
                  socialOptIn.eligible;
            // QA B2: no friends/invite runtime exists in the engine; only the refusal gates are verified.
            m.GateOnlyRow("friends_invites", "ChildAccountPolicy.Default+SafeInteractionPolicy+ChildProfilePolicy.Default (gate-only, no runtime)",
                friendsRefuse && !social.eligible && !friendsUi.Enabled, social.reason + "/" + friendsUi.DisabledReasonKey);
            Log(log, "friends", new[] { social.reason, friendsUi.DisabledReasonKey, friendsUiOptInOff.DisabledReasonKey, inviteWhy, socialOptIn.eligible + socialOptIn.reason });

            // Public rankings / public handle.
            var handle = ChildAccountGate.CanUsePublicHandle(game, adult, ChildAccountPolicy.Default);
            var handleOptIn = ChildAccountGate.CanUsePublicHandle(game, adult, AdultOptIn);
            var board = SafeInteractionPolicy.Evaluate(shipped, GuardedUiFeature.Leaderboard);
            var rankingsRefuse = game == WonderPop
                ? handle.reason == "WonderPopHandleProhibited" && handleOptIn.reason == "WonderPopHandleProhibited" &&
                  board.DisabledReasonKey == "ui.disabled.child_safety"
                : handle.reason == "PublicHandleDisabled" && handleOptIn.eligible && board.DisabledReasonKey == "ui.disabled.age_unverified";
            // QA B2: real positive path = the async tournament leaderboard (TournamentService.Leaderboard). Shipped
            // ChildAccountPolicy.Default refuses admission; an adult opt-in shows the public handle, a handle-off policy
            // ranks the player anonymously. Wonder_Pop: TournamentService is structurally prohibited.
            bool rankingPath;
            string[] rankingLog;
            if (game == WonderPop)
            {
                var ctor = Throws(() => new TournamentService(game, TournamentTemplateFor("t.rank", Now.AddDays(1)), Matcher));
                rankingPath = ctor == "InvalidOperationException:WonderPopTournamentProhibited";
                rankingLog = new[] { ctor };
            }
            else
            {
                var start = Now.AddDays(1);
                var shippedSvc = new TournamentService(game, TournamentTemplateFor("t.shipped", start), Matcher);
                var shippedAdmit = shippedSvc.TryAdmit(Player, Elig(game, AgeCategory.Adult, ChildAccountPolicy.Default), true, "qa",
                    Flag(game, LiveOpsFeature.TournamentMode), FeatureFlagPolicy.Default, start.AddHours(1), out var shippedWhy);
                var named = RunTournament(game, "t.named", start, AdultOptIn, "qa").Leaderboard();
                var anonymous = RunTournament(game, "t.anon", start,
                    new ChildAccountPolicy(true, false, "M24-011 social on, public handle off"), "qa").Leaderboard();
                rankingPath = !shippedAdmit && shippedWhy == "SocialFeaturesDisabled" &&
                              named.Count == 1 && named[0].Rank == 1 && named[0].DisplayHandle == "qa" && named[0].Score >= 30 &&
                              anonymous.Count == 1 && anonymous[0].DisplayHandle == null;
                rankingLog = new[] { shippedAdmit + ":" + shippedWhy, named[0].Rank + ":" + named[0].DisplayHandle,
                    "anonymous=" + (anonymous[0].DisplayHandle == null) };
            }
            m.Row("public_rankings", "ChildAccountPolicy.Default+SafeInteractionPolicy:Leaderboard+TournamentService.Leaderboard", Full,
                SdkNotVerified, rankingsRefuse && !board.Enabled && rankingPath, handle.eligible || board.Enabled,
                handle.reason + "/" + board.DisabledReasonKey);
            Log(log, "rankings", new[] { handle.reason, handleOptIn.eligible + handleOptIn.reason, board.DisabledReasonKey }.Concat(rankingLog));

            m.Finish("M24_011_04_MonetizationTelemetryAndSocialDisabledPathsVerified", Golden.DisabledPaths,
                "ads_eligibility_gate", "recovery_rewarded_ad", "iap", "analytics_consent_gate", "friends_invites", "public_rankings");
        }

        // ---------------- 05: child profiles suppress social/rankings/tournaments/comeback with backend flags forced ON ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_011_05_ChildProfilesSuppressSocialRankingsTournamentsAndComebackWithFlagsForcedOn(string game)
        {
            var log = new StringBuilder();
            var children = new[]
            {
                ChildProfile.Create(game, AgeCategory.MinorWithParent, false),
                ChildProfile.Create(game, AgeCategory.MinorUnverified, false),
                ChildProfile.Create(game, AgeCategory.Adult, true) // local-only is restricted too
            };
            var expectSocial = game == WonderPop ? "WonderPopSocialProhibited" : "RestrictedProfileProhibited";
            var expectHandle = game == WonderPop ? "WonderPopHandleProhibited" : "RestrictedProfileProhibited";
            var allowAll = new ChildAccountPolicy(true, true, "M24-011 backend forced allow-all");
            foreach (var child in children)
            {
                var social = ChildAccountGate.CanUseSocialFeatures(game, child, allowAll);
                var handle = ChildAccountGate.CanUsePublicHandle(game, child, allowAll);
                Assert.IsFalse(social.eligible, child.Category + " social");
                Assert.IsFalse(handle.eligible, child.Category + " handle");
                Assert.AreEqual(expectSocial, social.reason);
                Assert.AreEqual(expectHandle, handle.reason);
                Log(log, "social." + child.Category + "." + child.LocalOnly, new[] { social.reason, handle.reason });
            }

            // UI: friends / leaderboard / tournament stay disabled without independent adult verification even when the
            // backend says consent granted and the feature enabled.
            var flagsOnProfile = Caps(game, FeatureCatalog.SupportedIds.ToArray());
            foreach (var f in new[] { GuardedUiFeature.Friends, GuardedUiFeature.Leaderboard, GuardedUiFeature.Tournament,
                         GuardedUiFeature.RewardedAd, GuardedUiFeature.Purchase, GuardedUiFeature.ExternalLink })
            {
                var d = SafeInteractionPolicy.Evaluate(flagsOnProfile, f, adultVerified: false, consentGranted: true, featureEnabled: true);
                Assert.IsFalse(d.Enabled, f.ToString());
                Assert.AreEqual(game == WonderPop ? "ui.disabled.child_safety" : "ui.disabled.age_unverified", d.DisabledReasonKey);
                Log(log, "ui." + f, new[] { d.DisabledReasonKey });
            }
            // Control (QA N3): with independent adult verification the same social UI opens on the four titles, so the
            // refusal above is the age-verification gate; Wonder_Pop stays child_safety even when adult=true.
            foreach (var f in new[] { GuardedUiFeature.Friends, GuardedUiFeature.Leaderboard, GuardedUiFeature.Tournament })
            {
                var d = SafeInteractionPolicy.Evaluate(flagsOnProfile, f, adultVerified: true, consentGranted: true, featureEnabled: true);
                Assert.AreEqual(game != WonderPop, d.Enabled, f + " adult-verified control");
                Assert.AreEqual(game == WonderPop ? "ui.disabled.child_safety" : null, d.DisabledReasonKey);
                Log(log, "ui.adultVerified." + f, new[] { d.Enabled + ":" + (d.DisabledReasonKey ?? "-") });
            }

            // Tournaments: flag ON, permissive policy, opt-in policy, granted consent - a child is still refused.
            var start = Now.AddDays(1);
            if (game == WonderPop)
            {
                var ctor = Throws(() => new TournamentService(game, TournamentTemplateFor("t.child", start), Matcher));
                Assert.AreEqual("InvalidOperationException:WonderPopTournamentProhibited", ctor);
                Log(log, "tournament", new[] { ctor });
            }
            else
            {
                var svc = new TournamentService(game, TournamentTemplateFor("t.child", start), Matcher);
                foreach (var child in children)
                {
                    var e = new TournamentEligibility(child, ConsentRecord.Create(game, ConsentState.Granted, false, false), "DE", AdultOptIn);
                    var eligible = svc.IsEligible(e, Flag(game, LiveOpsFeature.TournamentMode), Permissive, out var why);
                    var admitted = svc.TryAdmit(Player, e, true, "kid", Flag(game, LiveOpsFeature.TournamentMode), Permissive, start.AddHours(1), out var admitWhy);
                    Assert.IsFalse(eligible);
                    Assert.IsFalse(admitted);
                    Assert.AreEqual("RestrictedProfileProhibited", why);
                    Assert.AreEqual("RestrictedProfileProhibited", admitWhy);
                    Log(log, "tournament." + child.Category + "." + child.LocalOnly, new[] { why, admitWhy });
                }
                // Control: the same flags admit an adult opt-in profile (the refusal above is the child gate, not the flag).
                Assert.IsTrue(svc.IsEligible(Elig(game, AgeCategory.Adult), Flag(game, LiveOpsFeature.TournamentMode), Permissive, out var adultWhy), adultWhy);
            }

            // Targeted comeback: capability ON, flags irrelevant - child catch-up is Off before anything else.
            var ledger = new RewardLedger(game, Player);
            var childCu = new ComebackCatchUpService(flagsOnProfile, ledger, CatchUpPolicy.Standard, true, TrustedUtcAnchor.Server(LastActive));
            var ev = childCu.Evaluate(TrustedUtcAnchor.Server(Now), TrustedUtcAnchor.Server(LastActive));
            var win = childCu.RecordWin(TrustedUtcAnchor.Server(Now.AddHours(2)), Progress(game, "cw1", "lvl.1", true, 1, 100), Now.AddMinutes(10));
            Assert.AreEqual(CatchUpStatus.Off, ev.Status);
            Assert.AreEqual(CatchUpReasons.ChildProfileOff, ev.Reason);
            Assert.IsFalse(ev.EmitEligibleSignal);
            Assert.AreNotEqual(RewardLedgerOutcome.Applied, win.Outcome);
            Assert.AreEqual(0, ledger.Count, "child comeback grants nothing");
            Log(log, "catchup", new[] { ev.Status + ":" + ev.Reason, "signal=" + ev.EmitEligibleSignal, win.Outcome + ":" + win.Reason });

            // Ads / IAP / analytics for a kid profile with every policy relaxed.
            var adKid = Ads.AdEligibilityGate.Check(game, Ads.AdConsentStatus.Granted, true);
            var iapKid = Ads.ChildIapGate.CheckIapEligibility(game, Ads.IapRestrictionPolicy.Unrestricted("M24-011 forced"), true);
            An.ConsentAnalyticsGate.CanCollectAnalytics(game, An.ConsentRecord.Create(game, An.ConsentBasis.ChildSafe), An.ConsentPolicy.Default, out var anKid);
            Assert.IsFalse(adKid.IsEligible);
            Assert.IsFalse(iapKid.IsEligible);
            Assert.AreEqual(game == WonderPop ? "WonderPopExcluded" : "KidProfileAdsProhibited", adKid.Reason);
            Assert.AreEqual(game == WonderPop ? "WonderPopIapProhibited" : "KidProfileIapProhibited", iapKid.Reason);
            Assert.AreEqual(game == WonderPop ? "WonderPopAnalyticsProhibited" : "ChildSafeAnalyticsDisabled", anKid);
            Log(log, "kidCommerce", new[] { adKid.Reason, iapKid.Reason, anKid });

            Finish("M24_011_05_ChildProfilesSuppressSocialRankingsTournamentsAndComebackWithFlagsForcedOn", game, log,
                Golden.ChildForcedOn[game == WonderPop ? 1 : 0], "-");
        }

        // ---------------- 06: no dead button + verified content rollback ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_011_06_NoDeadButtonAndVerifiedContentRollback(string game)
        {
            var log = new StringBuilder();
            var m = new Matrix(game, log);
            var shipped = Shipped(game);

            // UI graph: 17 surfaces reachable, every disabled action carries a reason, no unregistered command.
            var report = UiGraphAuditor.Validate(EverySurface(), new string[0], true, true);
            var unregistered = Throws(() => UiGraphAuditor.Validate(EverySurface(addUnregisteredCommand: true), new string[0], true, true));
            var orphan = Throws(() => UiGraphAuditor.Validate(EverySurface(omitLastRoute: true), new string[0], true, true));
            var noBack = Throws(() => UiGraphAuditor.Validate(EverySurface(), new string[0], false, true));
            // Guarded features under the shipped profile: each is either enabled or disabled with a reason key.
            var guarded = Enum.GetValues(typeof(GuardedUiFeature)).Cast<GuardedUiFeature>()
                .Select(f => SafeInteractionPolicy.Evaluate(shipped, f)).ToList();
            var noDeadGuarded = guarded.All(d => d.Enabled || !string.IsNullOrEmpty(d.DisabledReasonKey));
            m.Row("no_dead_button", AlwaysOnCore + " (UiGraphAuditor+SafeInteractionPolicy)", Full, NoSdk,
                report.Reachable.Count == 17 && unregistered != null && orphan != null && noBack != null && noDeadGuarded, true, "-");
            Log(log, "ui", new[] { "reachable=" + report.Reachable.Count, "enabled=" + report.EnabledActionCount, "disabled=" + report.DisabledActionCount,
                unregistered, orphan, noBack });
            Log(log, "guarded", guarded.Select(d => d.Enabled + ":" + (d.DisabledReasonKey ?? "-")));

            // Content rollback: Dev -> Staging -> Prod (owner approval), bad v2, owner-approved rollback restores v1 exactly.
            var p = Pipeline(game);
            var op1 = ToProd(p, Bundle(game, 1, "normal"), 1);
            var s1 = Accept(op1, new ConfigClientState(game, ConfigEnvironment.Prod), 1.1, null);
            var op2 = ToProd(p, Bundle(game, 2, "hard"), 2);
            var r2 = Accept(op2, s1.State, 2.1, op1.BundleText);
            var noOwner = p.Rollback(ConfigEnvironment.Prod, 1, Author, null, At(3));
            var op3 = p.Rollback(ConfigEnvironment.Prod, 1, Author, Owner, At(3));
            var r3 = Accept(op3, r2.State, 3.1, op2.BundleText);
            var replayBad = Accept(op2, r3.State, 3.2, null);
            var rollbackWorks = s1.Accepted && r2.Accepted && noOwner.Reason == CR.InsufficientApprovals && op3.Succeeded && r3.Accepted &&
                                r3.State.BundleVersion == 1 && r3.State.BundleSha256 == s1.State.BundleSha256 &&
                                r3.Bundle.RemoteConfig(RemoteConfigKey.GameplayDifficulty) == "normal" && replayBad.Reason == CR.StaleSequence;
            m.Row("content_rollback", AlwaysOnCore + " (ConfigReleasePipeline owner-approved Prod+ConfigBundleVerifier)", Full, NoSdk, rollbackWorks, true, "-");
            Log(log, "rollback", new[] { s1.Accepted.ToString(), r2.Accepted.ToString(), noOwner.Reason, op3.Succeeded.ToString(),
                "v=" + r3.State.BundleVersion, "hi=" + r3.State.HighestBundleVersion, "seq=" + r3.State.Sequence,
                r3.Bundle.RemoteConfig(RemoteConfigKey.GameplayDifficulty), replayBad.Reason });

            m.Finish("M24_011_06_NoDeadButtonAndVerifiedContentRollback", Golden.UiAndRollback, "no_dead_button", "content_rollback");
        }

        // ---------------- matrix ----------------

        private sealed class Matrix
        {
            private readonly string _game;
            private readonly StringBuilder _log;
            private readonly List<string> _rows = new List<string>();
            private readonly HashSet<string> _ids = new HashSet<string>(StringComparer.Ordinal);

            public Matrix(string game, StringBuilder log)
            {
                _game = game;
                _log = log;
            }

            /// <summary>works: implementation (or, for disabled-path-only rows, every refusal path) behaves as specified.
            /// shippedOn: the shipped policy lets the feature run.</summary>
            public void Row(string id, string policySource, string scope, string sdk, bool works, bool shippedOn, string offReason) =>
                Emit(id, policySource, scope, sdk, !works ? Fail : shippedOn ? On : Off, offReason, null);

            /// <summary>Monetization/analytics gate row (QA B1): refusalsWork = every refusal path of the gate behaves;
            /// permits = the gate admits an adult with consent under the shipped owner business profile. Permitting is
            /// recorded as GATE_PERMITS_ADULT_CONSENT_ACTIVATION_NOT_VERIFIED, never as an enabled feature.</summary>
            public void GateRow(string id, string policySource, bool refusalsWork, bool permits, string offReason) =>
                Emit(id, policySource, DisabledPathOnly, SdkNotVerified, !refusalsWork ? Fail : permits ? GatePermits : Off, offReason,
                    "/gate=" + (permits ? OwnerBusinessGate : "REFUSES") + "/activation=" + ActivationOwnerReserved);

            /// <summary>Feature with refusal gates but no runtime implementation (QA B2).</summary>
            public void GateOnlyRow(string id, string policySource, bool refusalsWork, string offReason) =>
                Emit(id, policySource, DisabledPathOnly, SdkNotVerified, refusalsWork ? GateOnly : Fail, offReason, null);

            private void Emit(string id, string policySource, string scope, string sdk, string cls, string offReason, string gateFields)
            {
                Assert.IsTrue(Expected.ContainsKey(id), "unknown matrix row " + id);
                Assert.IsTrue(_ids.Add(id), "duplicate matrix row " + id);
                var expected = Expected[id][_game == WonderPop ? 1 : 0];
                Assert.AreEqual(expected, cls, _game + " " + id + " (reason=" + offReason + ")");
                if (scope == DisabledPathOnly) Assert.AreEqual(SdkNotVerified, sdk, id + ": disabled-path-only rows must mark the SDK NOT_VERIFIED");
                _rows.Add(id + "/" + cls + "/" + scope + "/" + sdk + (gateFields ?? string.Empty));
                _log.Append("row.").Append(id).Append('=').Append(cls).Append(';').Append(scope).Append(';').Append(sdk).Append(';')
                    .Append(gateFields ?? "-").Append(';').Append(policySource).Append(';').Append(cls == On || cls == GatePermits ? "-" : offReason)
                    .Append('\n');
            }

            public void Finish(string caseName, string[] golden, params string[] required)
            {
                var missing = required.Where(r => !_ids.Contains(r)).ToList();
                Assert.IsEmpty(missing, "NOT_TESTED rows: " + string.Join(",", missing));
                Assert.AreEqual(required.Length, _ids.Count, "unexpected extra rows");
                FeatureMatrixNoGapTests.Finish(caseName, _game, _log, golden[_game == WonderPop ? 1 : 0], string.Join(",", _rows));
            }
        }

        // ---------------- helpers ----------------

        private static GameProfile Shipped(string game) => GameProfileCatalog.RequireProfile(GameProfileCatalog.LoadPlaceholders(), game);

        private static GameProfile Caps(string game, params string[] caps) =>
            new GameProfile(game, "placeholder." + game.ToLowerInvariant(), ProfileAgeRule.General, ProfileContentChannel.Development,
                caps.Select(c => new FeatureFlag(c, EngineCompatibility.MinimumCapability)).ToArray());

        private static BoardPosition P(int r, int c) => new BoardPosition(r, c);

        private static MatchRunProjection H(string id, int row, params int[] columns) =>
            new MatchRunProjection(MatchRunAxis.Horizontal, id, columns.Select(c => P(row, c)));

        private static MatchRunProjection V(string id, int column, params int[] rows) =>
            new MatchRunProjection(MatchRunAxis.Vertical, id, rows.Select(r => P(r, column)));

        private static SpecialBoardSnapshot Full3(string content)
        {
            var cells = new List<SpecialCellState>();
            for (var r = 0; r < 3; r++)
                for (var c = 0; c < 3; c++)
                    cells.Add(new SpecialCellState(P(r, c), content, goalPriority: r == 1 && c == 1 ? 5 : 0));
            return new SpecialBoardSnapshot(3, 3, cells);
        }

        private sealed class Unit : IPluginUnit
        {
            public Unit(string id) { Id = id; }
            public string Id { get; }
        }

        private sealed class Factory : IPluginFactory
        {
            private readonly string _id;
            public Factory(string id) { _id = id; }
            public IPluginUnit Create() => new Unit(_id);
        }

        private static PluginDescriptor Plugin(PluginKind kind, string id, string capability) =>
            new PluginDescriptor(kind, id, capability, EngineCompatibility.MinimumCapability, new Factory(id));

        private static void PluginRow(Matrix m, PluginRegistry registry, string game, string row, string pluginId, string capability, bool plannerWorks)
        {
            var shippedRefusal = Throws(() => registry.Create(Shipped(game), PluginKind.Obstacle, pluginId));
            var otherCap = Throws(() => registry.Create(Caps(game, capability == "portal" ? "conveyor" : "portal"), PluginKind.Obstacle, pluginId));
            var unit = registry.Create(Caps(game, capability), PluginKind.Obstacle, pluginId);
            m.Row(row, "capability:" + capability + "(PluginRegistry.Create)", Full, NoSdk,
                plannerWorks && unit != null && unit.Id == pluginId && otherCap != null, shippedRefusal == null,
                shippedRefusal ?? "none");
        }

        private static CandidateScanResult HintCandidates()
        {
            var first = P(0, 0);
            var second = P(0, 1);
            var third = P(1, 0);
            var b = new BoardTopology(2, 2, occupants: new[]
            {
                new BoardOccupant(first, "A"), new BoardOccupant(second, "B"),
                new BoardOccupant(third, "C"), new BoardOccupant(P(1, 1), "D")
            });
            return CanonicalMoveCandidates.Find(b, move => move.Target.Equals(second) || move.Target.Equals(third));
        }

        private static VerifiedProgressionResult Progress(string game, string id, string level, bool won, long day, int score = 100,
            bool firstClear = false) =>
            new VerifiedProgressionResult(id, game, Player, "classic", level, level, won, firstClear, false, score, won ? 1 : 0, 1, day,
                IsoWeekWindow.WeekId(Now), true);

        private static ReplayTrace Trace(string game, uint seed) =>
            new ReplayTrace(game, Cfg, seed, new[] { new ReplayStep(1, P(0, 0), P(0, 1), Brd) });

        private static FeatureFlagRecord Flag(string game, LiveOpsFeature feature) => FeatureFlagRecord.Create(game, feature, 1, true, true);

        private static TournamentEligibility Elig(string game, AgeCategory category) => Elig(game, category, AdultOptIn);

        private static TournamentEligibility Elig(string game, AgeCategory category, ChildAccountPolicy policy) =>
            new TournamentEligibility(ChildProfile.Create(game, category, false),
                ConsentRecord.Create(game, ConsentState.Granted, false, false), "DE", policy);

        private static ModeTemplate Sprint() => ModeTemplate.FromJson(
            "{\"schema\":\"alt-mode/1\",\"templateId\":\"m24.sprint\",\"version\":1,\"kind\":\"timeAttack\",\"rows\":6,\"columns\":6," +
            "\"palette\":[\"A\",\"B\",\"C\",\"D\"],\"startColors\":4,\"rampEveryTurns\":0,\"timeLimitMs\":5000,\"moveLimit\":0," +
            "\"shuffleLives\":3,\"backgroundGraceMs\":3000,\"pointsPerCell\":10,\"maxTurns\":500,\"targetScore\":0,\"rewardId\":\"Coins\"," +
            "\"rewardTiers\":[{\"score\":10,\"amount\":5},{\"score\":20,\"amount\":10},{\"score\":30,\"amount\":20}]," +
            "\"perRunRewardCap\":25,\"perDayRewardCap\":40}");

        private static ModeTemplate Endless() => ModeTemplate.FromJson(
            "{\"schema\":\"alt-mode/1\",\"templateId\":\"m24.endless\",\"version\":1,\"kind\":\"endless\",\"rows\":6,\"columns\":6," +
            "\"palette\":[\"A\",\"B\",\"C\",\"D\"],\"startColors\":4,\"rampEveryTurns\":0,\"timeLimitMs\":0,\"moveLimit\":0," +
            "\"shuffleLives\":3,\"backgroundGraceMs\":3000,\"pointsPerCell\":10,\"maxTurns\":500,\"targetScore\":0,\"rewardId\":\"Coins\"," +
            "\"rewardTiers\":[{\"score\":10,\"amount\":5},{\"score\":20,\"amount\":10},{\"score\":30,\"amount\":20}]," +
            "\"perRunRewardCap\":25,\"perDayRewardCap\":40}");

        /// <summary>Test match authority: maximal same-content row/column runs of length >= 3.</summary>
        private static IReadOnlyList<MatchRunProjection> Runs(IReadOnlyDictionary<BoardPosition, string> board)
        {
            var runs = new List<MatchRunProjection>();
            if (board.Count == 0) return runs;
            var rows = board.Keys.Max(p => p.Row) + 1;
            var cols = board.Keys.Max(p => p.Column) + 1;
            foreach (var horizontal in new[] { true, false })
                for (var a = 0; a < (horizontal ? rows : cols); a++)
                {
                    var run = new List<BoardPosition>();
                    string color = null;
                    for (var b = 0; b <= (horizontal ? cols : rows); b++)
                    {
                        string c = null;
                        var at = horizontal ? new BoardPosition(a, Math.Min(b, cols)) : new BoardPosition(Math.Min(b, rows), a);
                        if (b < (horizontal ? cols : rows)) board.TryGetValue(at, out c);
                        if (c != null && c == color) { run.Add(at); continue; }
                        if (run.Count >= 3) runs.Add(new MatchRunProjection(horizontal ? MatchRunAxis.Horizontal : MatchRunAxis.Vertical, color, run));
                        run = c == null ? new List<BoardPosition>() : new List<BoardPosition> { at };
                        color = c;
                    }
                }
            return runs;
        }

        /// <summary>Starts a session on the given profile and applies the first legal 3-match; Time Attack is then ticked
        /// past its limit so it ends.</summary>
        private static ModeSession PlayOneMatch(GameProfile profile, ModeTemplate t, uint seed, FeatureFlagRecord flag)
        {
            var s = ModeSession.Start(profile, t, seed, 1000, Matcher, flag, FeatureFlagPolicy.Default);
            var board = s.Board;
            foreach (var p in board.Keys.OrderBy(p => p.Row).ThenBy(p => p.Column))
                foreach (var q in new[] { new BoardPosition(p.Row, p.Column + 1), new BoardPosition(p.Row + 1, p.Column) })
                {
                    if (!board.ContainsKey(q)) continue;
                    var swapped = board.ToDictionary(kv => kv.Key, kv => kv.Value);
                    swapped[p] = board[q];
                    swapped[q] = board[p];
                    if (Runs(swapped).Count == 0) continue;
                    Assert.AreEqual(ModeInputStatus.Applied, s.Apply(ModeInput.Swap(1200, p, q)));
                    if (t.Kind == GameModeKind.TimeAttack) s.Apply(ModeInput.Of(ModeInputKind.Tick, 1000 + t.TimeLimitMs + 1));
                    return s;
                }
            Assert.Fail("no legal opening move");
            return null;
        }

        private static TournamentTemplate TournamentTemplateFor(string id, DateTime start) =>
            new TournamentTemplate(id, Sprint(), start, start.AddDays(2), new[] { "DE" }, 5, TimeSpan.Zero, 2, "Coins",
                new[] { new TournamentPrizeTier(1, 100) }, 777, 2000, TimeSpan.FromDays(7));

        /// <summary>Adult single-player tournament [start, start+2d) under the given social policy, entered with a verified
        /// run that is accepted; returns the service so its public leaderboard can be read.</summary>
        private static TournamentService RunTournament(string game, string id, DateTime start, ChildAccountPolicy policy, string handle)
        {
            var svc = new TournamentService(game, TournamentTemplateFor(id, start), Matcher);
            var flag = Flag(game, LiveOpsFeature.TournamentMode);
            var elig = Elig(game, AgeCategory.Adult, policy);
            Assert.IsTrue(svc.TryAdmit(Player, elig, true, handle, flag, FeatureFlagPolicy.Default, start.AddHours(1), out var why), why);
            var ticket = svc.IssueAttempt(Player, elig, flag, FeatureFlagPolicy.Default, start.AddHours(1), out why);
            Assert.IsNotNull(ticket, why);
            var run = PlayOneMatch(Caps(game, "timed", "endless"), svc.Template.Mode, ticket.Seed,
                FeatureFlagRecord.Create(game, LiveOpsFeature.TimedMode, 1, true, false));
            Assert.AreEqual(TournamentSubmitStatus.Accepted, svc.Submit(ticket, 1000, run.Inputs, run.Score, ticket.ServerIssuedUtc.AddMinutes(2),
                _ => elig, flag, FeatureFlagPolicy.Default));
            return svc;
        }

        private static UiSurfaceState[] EverySurface(bool addUnregisteredCommand = false, bool omitLastRoute = false)
        {
            var all = Enum.GetValues(typeof(UiSurfaceKind)).Cast<UiSurfaceKind>().ToArray();
            var actions = all.Where(s => s != UiSurfaceKind.Home)
                .Where(s => !omitLastRoute || s != UiSurfaceKind.Consent)
                .Select(s => new UiActionDefinition("open." + s, UiSurfaceKind.Home, UiActionKind.Navigate, true, true, destination: s)).ToList();
            if (addUnregisteredCommand)
                actions.Add(new UiActionDefinition("claim", UiSurfaceKind.Home, UiActionKind.Command, true, true, commandKey: "purchase.unhandled"));
            var result = new List<UiSurfaceState> { new UiSurfaceState("home.ready", UiSurfaceKind.Home, actions) };
            result.AddRange(all.Where(s => s != UiSurfaceKind.Home).Select(s =>
                new UiSurfaceState("neutral." + s, s, new[]
                {
                    new UiActionDefinition("back", s, UiActionKind.Back, true, true),
                    new UiActionDefinition("future", s, UiActionKind.Command, true, false, commandKey: "feature.future",
                        disabledReason: "ui.disabled.feature_unavailable")
                })));
            return result.ToArray();
        }

        private static string KeyId(ConfigEnvironment e) => "ops-m24-011-" + e.ToString().ToLowerInvariant();

        private static ConfigTrustedKeys Pins() => new ConfigTrustedKeys(Envs.Select(e => new ConfigTrustedKey(KeyId(e), e, PinKey[e])));

        private static ConfigReleasePipeline Pipeline(string game) =>
            new ConfigReleasePipeline(game, Envs.Select(e => new ConfigReleaseSigner(e, KeyId(e), payload => EcdsaP256.Sign(SignKey[e], payload))), Pins());

        private static TrustedUtcAnchor At(double hours) => TrustedUtcAnchor.Server(T0.AddHours(hours));

        private static string Bundle(string game, long version, string difficulty) =>
            CanonicalJson.Serialize(new Dictionary<string, object>
            {
                ["format"] = ConfigBundle.Format,
                ["gameId"] = game,
                ["version"] = version,
                ["schemaVersion"] = 1L,
                ["remoteConfig"] = new Dictionary<string, object> { ["GameplayDifficulty"] = difficulty },
                ["featureFlags"] = new Dictionary<string, object> { ["SeasonalEvent"] = false }
            });

        private static ConfigOperationResult ToProd(ConfigReleasePipeline p, string bundle, double hours)
        {
            var dev = p.Promote(bundle, ConfigEnvironment.Dev, Author, null, At(hours));
            Assert.IsTrue(dev.Succeeded, dev.Reason);
            var staging = p.Promote(bundle, ConfigEnvironment.Staging, Author, null, At(hours));
            Assert.IsTrue(staging.Succeeded, staging.Reason);
            var prod = p.Promote(bundle, ConfigEnvironment.Prod, Author, Owner, At(hours));
            Assert.IsTrue(prod.Succeeded, prod.Reason);
            return prod;
        }

        private static ConfigAcceptResult Accept(ConfigOperationResult op, ConfigClientState state, double hours, string current) =>
            ConfigBundleVerifier.TryAccept(op.BundleText, op.SignatureBlock, Pins(), state, At(hours), current);

        /// <summary>Returns the exception message (CR/LF normalised) or null when nothing was thrown.</summary>
        private static string Throws(Action a)
        {
            try { a(); return null; }
            catch (Exception e) { return e.GetType().Name + ":" + e.Message.Replace("\r", "").Split('\n')[0]; }
        }

        private static void Log(StringBuilder log, string name, IEnumerable<string> items) =>
            log.Append(name).Append('=').Append(string.Join(";", items)).Append('\n');

        private static void Finish(string caseName, string profileId, StringBuilder log, string golden, string matrix)
        {
            var digest = Sha(log.ToString());
            if (!StringComparer.Ordinal.Equals(golden, digest))
                Assert.Fail("Golden digest mismatch for " + caseName + " actual=" + digest + " expected=" + golden + " log:" +
                            log.ToString().Replace('\n', '|'));
            var tree = M24ReceiptSource.Tree.Value;
            Assert.Pass(string.Join("|", ReceiptSchema, "case=" + caseName, "profile=" + profileId,
                "engineApi=" + EngineCompatibility.Api, "sha=" + M24ReceiptSource.HeadSha(), "tree=" + tree.State,
                "why=" + tree.Why, "gen=" + tree.UnityGenerated, "defs=" + tree.SettingsHash, "src=" + tree.SourceHash,
                "matrix=" + (matrix ?? "-"), "digest=" + digest));
        }

        private static string Sha(string value)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(b => b.ToString("x2")));
        }
    }
}
