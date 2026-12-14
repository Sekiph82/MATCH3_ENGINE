using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Match3.Engine.Runtime;
using NUnit.Framework;
using An = Match3.Engine.Runtime.Analytics;
using Idn = Match3.Engine.Runtime.Identity;
using Pv = Match3.Engine.Runtime.Privacy;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M24-004 telemetry and consent validation, source-only part (IMPLEMENTED_PARTIAL; acceptance still needs backend
    // ingestion, a real analytics SDK/provider, device builds, redacted Drive evidence and independent read-only QA).
    //
    // Five-profile matrix over the shipped runtime gates with their shipped Default policies: EventTaxonomyGate,
    // LevelFunnelGate, KPIDashboardGate, ConsentAnalyticsGate and TrackingDenialGate, plus EventPipelineGate/PipelineQueue,
    // the save-level consent state (PrivacyPlanner/PrivacySnapshot), the age model (Identity.ChildProfile) and the shipped
    // default sink (DisabledCommercialServices as IAnalyticsSink).
    //
    // The engine has no runtime telemetry dispatcher. TEST-SIDE, not engine runtime: TelemetrySession composes the shipped
    // gates the way an integrator would (admit an event only if ConsentAnalyticsGate, TrackingDenialGate, EventTaxonomyGate
    // and, for level events, LevelFunnelGate all permit it; re-check consent and tracking at flush time and drop the whole
    // queue if they no longer permit; flush only if EventPipelineGate permits the batch); the mapping of a privacy decision
    // to an Analytics.ConsentRecord basis (Granted -> ExplicitConsent, Denied/Unknown -> NoneRequired, restricted/child
    // profile -> ChildSafe); DenialReason.PolicyDefault as "no denial recorded"; the payload encoding (taxonomy enum names
    // plus level/attempt numbers only); and TestOnlyCountingTransport, an in-memory IAnalyticsSink that only counts what
    // reaches it (never networked, not shipped, not a provider).
    //
    // For the four non-Wonder_Pop titles the adult + explicit-consent path reaches the test-only transport at gate level
    // only; it is classified exactly as in ENG-M24-011: GATE_PERMITS_ADULT_CONSENT_ACTIVATION_NOT_VERIFIED. No telemetry is
    // activated (the shipped sink stays DisabledCommercialServices, remote flush stays refused) and no policy value is
    // changed. Wonder_Pop is assert-only: every gate refuses it. Each passing case ends with Assert.Pass(receipt) (schema
    // M24T1: the M24R4/M17R1 source facts plus inv=); Tools/AssertM24TelemetryConsentTests.py fails closed on the receipts.
    public sealed class TelemetryConsentMatrixTests
    {
        public const string ReceiptSchema = "M24T1";
        public const string GatePermits = "GATE_PERMITS_ADULT_CONSENT_ACTIVATION_NOT_VERIFIED";
        private const string WonderPop = "Wonder_Pop";
        private static readonly string[] ExpectedProfiles =
            { "Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop" };

        // [eligible, Wonder_Pop] digests per case.
        private static class Golden
        {
            public const string Coverage = "06bf641896f8589280b53e776348ce7d4870bd9b3a0be432588df1275ae140b7";
            public static readonly string[] Taxonomy =
                { "a01c41a59d839d6a620645fc5993abf5ae8afe38b1ab6b4b81c358240bba3898", "427ed1a9c40690cc26865ecbbabfc32b1519e487331e1b3ceaafb16cd0fcc72b" };
            public static readonly string[] Funnel =
                { "133cc3867330cc8452e370acd20c7e4d1c6bf8e6c51e49750640e893374f3d86", "1bbc0078bc16e8affe6007d5ba142e422eb9a35e03c6aed1091532e83d852781" };
            public static readonly string[] Dashboard =
                { "21cb732626f35829162bc8e7bae2bae9d3be9f18d3ed9905c1f0f510d26224a3", "3238e53aa39c88c93acca33e983a36ae764f4c20139d225e77d4d21132acf69c" };
            public static readonly string[] ZeroTransmission =
                { "a6397f08a68cd29d9250ebb50cd00df164d723f7193d77c8ec28ab8158b33449", "4d7d002549c2e14fb551d9ddf4a0fb7d99d27d1d7adb467a95f883686fd6704d" };
            public static readonly string[] AdultConsent =
                { "f8681c5c805955fc1dee4422912735dca58b64fcd1e93a8e320021958e7cd823", "cefb8ed0bc799368ca0e12a751efd6d6d6e32fe8432763b8aefaba03e2eb68ed" };
            public static readonly string[] Withdrawal =
                { "38506c6a9a89e1a9e8ef26a2ce5255149889a7beced8463a06cade4597b77890", "32fc8e132622fe72b0caaf4d4572f75a8f5365a750944a6f1de43f63ae82d77a" };
        }

        public static IEnumerable<string> Profiles => GameProfileCatalog.Ids;

        // ---------------- 00: coverage, shipped defaults, recorded gap ----------------

        [Test]
        public void M24_004_00_FiveProfilesShippedDefaultsAndRecordedGap()
        {
            CollectionAssert.AreEqual(ExpectedProfiles, GameProfileCatalog.Ids.ToArray());
            var log = new StringBuilder();

            Assert.IsTrue(An.ConsentPolicy.Default.RequireExplicitConsent);
            Assert.AreEqual(1, An.EventTaxonomyPolicy.Default.CurrentSchemaVersion);
            Assert.IsFalse(An.EventTaxonomyPolicy.Default.AllowRevenueEvents);
            Assert.AreEqual(50, An.FunnelPolicy.Default.MaxAttemptsToTrack);
            Assert.IsFalse(An.FunnelPolicy.Default.IncludeBoosterMetrics);
            Assert.IsFalse(An.DashboardPolicy.Default.AllowRevenueInDashboard);
            Assert.IsFalse(An.DashboardPolicy.Default.AllowAggregateDashboard);
            Assert.IsTrue(An.DenialPolicy.Default.BlockOnAnyDenial);
            Assert.IsFalse(An.PipelinePolicy.Default.AllowRemoteFlush);
            Assert.AreEqual(50, An.PipelinePolicy.Default.MaxBatchSize);
            Assert.IsFalse(Pv.AgePrivacyPolicy.Default.AllowBehavioralProfiling);
            Log(log, "defaults", new[]
            {
                "consent.require_explicit=" + An.ConsentPolicy.Default.RequireExplicitConsent,
                "taxonomy.schema=" + An.EventTaxonomyPolicy.Default.CurrentSchemaVersion,
                "taxonomy.revenue=" + An.EventTaxonomyPolicy.Default.AllowRevenueEvents,
                "funnel.max_attempts=" + An.FunnelPolicy.Default.MaxAttemptsToTrack,
                "funnel.booster=" + An.FunnelPolicy.Default.IncludeBoosterMetrics,
                "dashboard.revenue=" + An.DashboardPolicy.Default.AllowRevenueInDashboard,
                "dashboard.aggregate=" + An.DashboardPolicy.Default.AllowAggregateDashboard,
                "denial.block_any=" + An.DenialPolicy.Default.BlockOnAnyDenial,
                "pipeline.remote=" + An.PipelinePolicy.Default.AllowRemoteFlush,
                "pipeline.max_batch=" + An.PipelinePolicy.Default.MaxBatchSize,
                "age.behavioral_profiling=" + Pv.AgePrivacyPolicy.Default.AllowBehavioralProfiling,
            });

            // Shipped default services: the analytics sink rejects every event, the consent gate is not configured.
            var placeholders = GameProfileCatalog.LoadPlaceholders();
            var services = new DisabledCommercialServices();
            var shipped = new List<string>();
            var business = new List<string>();
            foreach (var game in ExpectedProfiles)
            {
                var ctx = new GameServiceContext(GameProfileCatalog.RequireProfile(placeholders, game), new PrivacySnapshot(game));
                Assert.AreEqual(AnalyticsConsent.Unknown, ctx.Privacy.Consent);
                Assert.IsFalse(ctx.Privacy.AnalyticsEnabled, game + ": a fresh save has analytics off");
                var record = services.Record(ctx, "SessionStart");
                Assert.IsFalse(record.IsSuccess);
                Assert.AreEqual(ServiceResultStatus.Disabled, record.Status);
                Assert.AreEqual("service.disabled", record.ReasonCode);
                var consent = services.Evaluate(ctx, ConsentPurpose.Analytics);
                Assert.AreEqual(ConsentDecisionStatus.Unknown, consent.Status);
                Assert.AreEqual("consent.not_configured", consent.ReasonCode);
                shipped.Add(game + ":sink=" + record.Status + "/" + record.ReasonCode + ",consent=" + consent.Status + "/" + consent.ReasonCode +
                            ",snapshot=" + ctx.Privacy.Consent + "/" + ctx.Privacy.AnalyticsEnabled);
                var profile = GameBusinessProfileCatalog.Require(game);
                Assert.AreEqual(game != WonderPop, profile.TelemetryEnabled, game + ": recorded owner business profile");
                business.Add(game + ":telemetry=" + profile.TelemetryEnabled + "/" + profile.TelemetryDecision);
            }
            Log(log, "shipped_services", shipped);
            Log(log, "business_profile", business);

            // Recorded gap (ENG-M24-011 QA N1), pinned as a finding only: ConsentAnalyticsGate takes no business profile and
            // never reads GameBusinessProfile.TelemetryEnabled, so the owner telemetry flag is not part of its verdict.
            var gate = typeof(An.ConsentAnalyticsGate).GetMethod(nameof(An.ConsentAnalyticsGate.CanCollectAnalytics));
            var parameters = gate.GetParameters().Select(p => p.ParameterType.Name).ToArray();
            CollectionAssert.AreEqual(new[] { "String", "ConsentRecord", "ConsentPolicy", "String&" }, parameters);
            var source = File.ReadAllText(Path.Combine(M24ReceiptSource.RepositoryRoot(), "Packages", "com.match3.engine", "Runtime",
                "Analytics", "ConsentAnalyticsGate.cs"));
            var readsTelemetryFlag = source.Contains("TelemetryEnabled") || source.Contains("GameBusinessProfile");
            Assert.IsFalse(readsTelemetryFlag, "finding changed: ConsentAnalyticsGate now reads the business profile; update ENG-M24-004/011");
            // Limits of this check (QA N6): it pins only the public signature and the literal text of ConsentAnalyticsGate.cs.
            // It cannot see an indirect read through another helper or file, a caller that combines the gate verdict with
            // the business profile, or behaviour at runtime; it is a change alarm for the recorded finding, not a proof.
            Log(log, "finding.consent_gate", new[] { "params=" + string.Join(",", parameters), "reads_telemetry_enabled=" + readsTelemetryFlag });

            // Finding (QA N4, no runtime change): no runtime path maps the age model (Identity.AgeCategory / ChildProfile)
            // to Analytics.ConsentBasis; only ConsentAnalyticsGate.cs names the type, and ChildSafe comes from the TEST-SIDE
            // mapping in TelemetrySession. Change alarm (source text only, same limits as above): fails if another engine or
            // demo runtime file starts to reference ConsentBasis.
            var root = M24ReceiptSource.RepositoryRoot();
            var basisUsers = new[] { Path.Combine(root, "Packages", "com.match3.engine", "Runtime"), Path.Combine(root, "Assets", "Match3Demo", "Runtime") }
                .Where(Directory.Exists)
                .SelectMany(d => Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories))
                .Where(f => File.ReadAllText(f).Contains("ConsentBasis"))
                .Select(f => Path.GetFileName(f)).OrderBy(f => f, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(new[] { "ConsentAnalyticsGate.cs" }, basisUsers,
                "finding changed: a runtime file now references ConsentBasis; update ENG-M24-004 finding 7");

            Finish("M24_004_00_FiveProfilesShippedDefaultsAndRecordedGap", "ALL", log, Golden.Coverage,
                "profiles=5,shipped_sink=Disabled,shipped_consent=not_configured,fresh_save_analytics=false,remote_flush=false," +
                "revenue_events=false,consent_gate_reads_telemetry_enabled=false");
        }

        // ---------------- 01: event schema, taxonomy and payload fields ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_004_01_EventSchemaTaxonomyAndPayloadFields(string game)
        {
            var log = new StringBuilder();
            var events = (An.AnalyticsEvent[])Enum.GetValues(typeof(An.AnalyticsEvent));
            Assert.AreEqual(14, events.Length);
            var verdicts = new List<string>();
            int recordable = 0, revenueRefused = 0;
            foreach (var e in events)
            {
                var v = An.EventTaxonomyGate.CanRecordEvent(game, An.EventRecord.Create(game, e, 1), An.EventTaxonomyPolicy.Default);
                verdicts.Add(e + "=" + (v.eligible ? "ok" : v.reason));
                if (v.eligible) recordable++;
                if (v.reason == "RevenueEventsDisabled") revenueRefused++;
                if (game == WonderPop)
                    Assert.AreEqual("WonderPopAnalyticsProhibited", v.reason, e.ToString());
                else
                    Assert.AreEqual(!An.EventTaxonomyGate.IsRevenueEvent(An.EventRecord.Create(game, e, 1)), v.eligible, e + ": " + v.reason);
            }
            Log(log, "taxonomy_v1", verdicts);
            var v2 = An.EventTaxonomyGate.CanRecordEvent(game, An.EventRecord.Create(game, An.AnalyticsEvent.LevelWin, 2), An.EventTaxonomyPolicy.Default);
            var other = ExpectedProfiles.First(p => p != game);
            var foreign = An.EventTaxonomyGate.CanRecordEvent(game, An.EventRecord.Create(other, An.AnalyticsEvent.LevelWin, 1), An.EventTaxonomyPolicy.Default);
            Assert.IsFalse(v2.eligible || foreign.eligible);
            Assert.AreEqual("GameIdMismatch", foreign.reason);
            Assert.AreEqual(game == WonderPop ? "WonderPopAnalyticsProhibited" : "SchemaMismatch", v2.reason);
            var registry = new An.EventRegistry();
            registry.Register(An.EventRecord.Create(game, An.AnalyticsEvent.LevelStart, 1));
            Assert.Throws<ArgumentException>(() => registry.Register(An.EventRecord.Create(game, An.AnalyticsEvent.LevelStart, 1)));
            Log(log, "schema", new[] { "v2=" + v2.reason, "foreign=" + foreign.reason, "registry_duplicate=ArgumentException" });

            // Payload fields: every runtime type that describes an event, a level attempt, a dashboard, a batch or the
            // sink context exposes only taxonomy fields. The only string is the catalog game ID: no device ID, player ID,
            // name, email or free text can be carried by these types.
            var shapes = new[]
            {
                Shape(typeof(An.EventRecord), "Event:AnalyticsEvent,GameId:String,IsRevenueEvent:Boolean,SchemaVersion:Int32"),
                Shape(typeof(An.LevelAttempt), "AttemptNumber:Int32,Cause:FailCause,GameId:String,IsBoosterDependent:Boolean,LevelId:Int32,WasCompleted:Boolean"),
                Shape(typeof(An.DashboardSpec), "GameId:String,IncludeRevenueMetrics:Boolean,IsAggregate:Boolean,IsPerGame:Boolean,Scope:DashboardScope"),
                Shape(typeof(An.PipelineBatch), "Backend:PipelineBackend,BatchSize:Int32,GameId:String,IsRemote:Boolean"),
                Shape(typeof(GameServiceContext), "Privacy:PrivacySnapshot,Profile:GameProfile"),
                Shape(typeof(PrivacySnapshot), "AnalyticsEnabled:Boolean,Consent:AnalyticsConsent,GameId:String,Ledger:IReadOnlyDictionary`2,LocalPlayAllowed:Boolean,SocialEnabled:Boolean"),
            };
            Log(log, "payload_shapes", shapes);

            // Observed (finding, no runtime change): the sink and the queue validate only presence/length of the event
            // code, not its content; taxonomy-only payloads are the integrator's duty (TelemetrySession enforces it here).
            var ctx = Context(game, new PrivacySnapshot(game));
            var freeText = new DisabledCommercialServices().Record(ctx, "email=someone@example.invalid");
            Assert.AreEqual(ServiceResultStatus.Disabled, freeText.Status, "the shipped sink rejects by being disabled, not by content");
            Assert.Throws<ArgumentException>(() => new DisabledCommercialServices().Record(ctx, new string('x', 129)));
            var queue = new An.PipelineQueue();
            queue.Enqueue(game, "free text with spaces");
            Assert.AreEqual(1, queue.Count);
            queue.Clear();
            Log(log, "finding.code_validation", new[] { "sink=length_only", "queue=non_empty_only" });

            Finish("M24_004_01_EventSchemaTaxonomyAndPayloadFields", game, log, Pick(Golden.Taxonomy, game), game == WonderPop
                ? "events=14,recordable=0,refused=WonderPopAnalyticsProhibited,foreign=GameIdMismatch,payload_fields_taxonomy_only=true," +
                  "sink_code_validation=length_only"
                : "events=14,recordable=" + recordable + ",revenue_refused=" + revenueRefused + ",schema_v2=SchemaMismatch," +
                  "foreign=GameIdMismatch,payload_fields_taxonomy_only=true,sink_code_validation=length_only");
        }

        // ---------------- 02: level funnel ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_004_02_LevelFunnelDefinitions(string game)
        {
            var log = new StringBuilder();
            string Verdict(An.LevelAttempt a)
            {
                var v = An.LevelFunnelGate.CanTrackAttempt(game, a, An.FunnelPolicy.Default);
                return v.eligible ? "ok" : v.reason;
            }
            var first = Verdict(An.LevelAttempt.CreateFail(game, 1, 1, An.FailCause.OutOfMoves));
            var fiftieth = Verdict(An.LevelAttempt.CreateFail(game, 1, 50, An.FailCause.PlayerQuit));
            var fiftyFirst = Verdict(An.LevelAttempt.CreateFail(game, 1, 51, An.FailCause.OutOfMoves));
            var foreign = Verdict(An.LevelAttempt.CreateComplete(ExpectedProfiles.First(p => p != game), 1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => An.LevelAttempt.CreateFail(game, -1, 1, An.FailCause.OutOfMoves));
            Assert.Throws<ArgumentOutOfRangeException>(() => An.LevelAttempt.CreateFail(game, 1, 0, An.FailCause.OutOfMoves));
            Assert.IsFalse(An.LevelFunnelGate.RequiresBoosterMetrics(An.FunnelPolicy.Default));
            Assert.IsFalse(An.LevelAttempt.CreateComplete(game, 1, 1).IsBoosterDependent);
            Assert.AreEqual("GameIdMismatch", foreign);

            // Funnel metric definition: completion rate per level over the attempts the gate admits.
            var script = new[]
            {
                An.LevelAttempt.CreateFail(game, 1, 1, An.FailCause.OutOfMoves),
                An.LevelAttempt.CreateFail(game, 1, 2, An.FailCause.PlayerQuit),
                An.LevelAttempt.CreateComplete(game, 1, 3),
                An.LevelAttempt.CreateComplete(game, 2, 1),
                An.LevelAttempt.CreateFail(game, 3, 51, An.FailCause.TimeExpired),
            };
            var funnel = new An.FunnelAccumulator();
            var admitted = new List<string>();
            foreach (var a in script)
            {
                var v = Verdict(a);
                admitted.Add("l" + a.LevelId + ".a" + a.AttemptNumber + "=" + v);
                if (v == "ok") funnel.RecordAttempt(a.LevelId, An.LevelFunnelGate.IsCompletionAttempt(a));
            }
            string Rate(int level) => funnel.GetCompletionCount(level) + "_" + funnel.GetAttemptCount(level);
            if (game == WonderPop)
            {
                Assert.IsTrue(new[] { first, fiftieth, fiftyFirst }.All(v => v == "WonderPopFunnelProhibited"));
                Assert.AreEqual(0, funnel.GetAttemptCount(1) + funnel.GetAttemptCount(2) + funnel.GetAttemptCount(3));
            }
            else
            {
                Assert.AreEqual("ok", first);
                Assert.AreEqual("ok", fiftieth);
                Assert.AreEqual("ExceedsTrackingLimit", fiftyFirst);
                Assert.AreEqual(1.0 / 3.0, funnel.GetCompletionRate(1), 1e-12);
                Assert.AreEqual(1.0, funnel.GetCompletionRate(2), 1e-12);
                Assert.AreEqual(0, funnel.GetAttemptCount(3), "an attempt over the tracking limit is not counted");
            }
            Log(log, "limits", new[] { "a1=" + first, "a50=" + fiftieth, "a51=" + fiftyFirst, "foreign=" + foreign });
            Log(log, "admitted", admitted);
            Log(log, "rates", new[] { "l1=" + Rate(1), "l2=" + Rate(2), "l3=" + Rate(3) });
            Finish("M24_004_02_LevelFunnelDefinitions", game, log, Pick(Golden.Funnel, game), game == WonderPop
                ? "funnel=WonderPopFunnelProhibited,foreign=GameIdMismatch,booster_metrics=false,counted_attempts=0"
                : "attempt_1=ok,attempt_50=ok,attempt_51=ExceedsTrackingLimit,foreign=GameIdMismatch,booster_metrics=false," +
                  "completion_l1=1_3,completion_l2=1_1,over_limit_counted=0");
        }

        // ---------------- 03: KPI dashboard metric definitions ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_004_03_KpiDashboardDefinitions(string game)
        {
            var log = new StringBuilder();
            string Verdict(An.DashboardSpec s)
            {
                var v = An.KPIDashboardGate.CanPublishDashboard(game, s, An.DashboardPolicy.Default);
                return v.eligible ? "ok" : v.reason;
            }
            var specs = new[]
            {
                ("per_game", An.DashboardSpec.Create(game, An.DashboardScope.PerGame, false)),
                ("per_game_revenue", An.DashboardSpec.Create(game, An.DashboardScope.PerGame, true)),
                ("aggregate", An.DashboardSpec.Create(game, An.DashboardScope.Aggregate, false)),
                ("both", An.DashboardSpec.Create(game, An.DashboardScope.BothPerGameAndAggregate, false)),
                ("foreign", An.DashboardSpec.Create(ExpectedProfiles.First(p => p != game), An.DashboardScope.PerGame, false)),
            };
            var dashboards = new An.DashboardLog();
            var results = new List<string>();
            foreach (var (name, spec) in specs)
            {
                var v = Verdict(spec);
                results.Add(name + "=" + v);
                if (v == "ok") dashboards.Record(game, spec.Scope);
            }
            var r = results.ToDictionary(x => x.Split('=')[0], x => x.Split('=')[1]);
            Assert.AreEqual("GameIdMismatch", r["foreign"]);
            if (game == WonderPop)
            {
                Assert.IsTrue(new[] { "per_game", "per_game_revenue", "aggregate", "both" }.All(k => r[k] == "WonderPopDashboardProhibited"));
                Assert.AreEqual(0, dashboards.Count);
            }
            else
            {
                Assert.AreEqual("ok", r["per_game"]);
                Assert.AreEqual("RevenueDashboardDisabled", r["per_game_revenue"]);
                Assert.AreEqual("AggregateDashboardDisabled", r["aggregate"]);
                Assert.AreEqual("AggregateDashboardDisabled", r["both"]);
                Assert.AreEqual(1, dashboards.Count);
                Assert.IsTrue(dashboards.HasEntry(game));
                Assert.IsFalse(ExpectedProfiles.Where(p => p != game).Any(dashboards.HasEntry), "a per-game dashboard names only its own game");
            }
            Log(log, "dashboards", results);
            Finish("M24_004_03_KpiDashboardDefinitions", game, log, Pick(Golden.Dashboard, game), game == WonderPop
                ? "dashboard=WonderPopDashboardProhibited,foreign=GameIdMismatch,published=0"
                : "per_game=ok,revenue=RevenueDashboardDisabled,aggregate=AggregateDashboardDisabled,foreign=GameIdMismatch,published=1");
        }

        // ---------------- 04: zero transmission ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_004_04_ZeroTransmissionWithoutConsentOrForRestrictedProfiles(string game)
        {
            var log = new StringBuilder();
            var lines = new List<string>();
            var other = ExpectedProfiles.First(p => p != game);
            var scenarios = new List<(string name, Func<TelemetrySession> make, string expectedEligible)>
            {
                ("shipped_default", () => Session(game, Idn.AgeCategory.Adult, false), "consent:ExplicitConsentRequired"),
                ("consent_denied", () => Session(game, Idn.AgeCategory.Adult, false).With(s => s.Decide(AnalyticsConsent.Denied, "s1")),
                    "consent:ExplicitConsentRequired"),
                ("legitimate_interest", () => Session(game, Idn.AgeCategory.Adult, false)
                    .With(s => s.Decide(AnalyticsConsent.Granted, "s1", An.ConsentBasis.LegitimateInterest)), "consent:ExplicitConsentRequired"),
                ("opt_out", () => Session(game, Idn.AgeCategory.Adult, false).With(s => s.Decide(AnalyticsConsent.Granted, "s1"))
                    .With(s => s.Denial = An.DenialRecord.Create(game, An.DenialReason.UserOptOut, false)), "tracking:UserOptedOut"),
                ("att_denied", () => Session(game, Idn.AgeCategory.Adult, false).With(s => s.Decide(AnalyticsConsent.Granted, "s1"))
                    .With(s => s.Denial = An.DenialRecord.Create(game, An.DenialReason.AttDenied, false)), "tracking:TrackingDeniedByPolicy"),
                ("offline", () => Session(game, Idn.AgeCategory.Adult, false).With(s => s.Decide(AnalyticsConsent.Granted, "s1"))
                    .With(s => s.Denial = An.DenialRecord.Create(game, An.DenialReason.OfflineMode, true)), "tracking:TrackingDeniedByPolicy"),
                ("minor_with_parent", () => Session(game, Idn.AgeCategory.MinorWithParent, false).With(s => s.Decide(AnalyticsConsent.Granted, "s1")),
                    "consent:ChildSafeAnalyticsDisabled"),
                ("minor_unverified", () => Session(game, Idn.AgeCategory.MinorUnverified, false).With(s => s.Decide(AnalyticsConsent.Granted, "s1")),
                    "consent:ChildSafeAnalyticsDisabled"),
                ("adult_local_only", () => Session(game, Idn.AgeCategory.Adult, true).With(s => s.Decide(AnalyticsConsent.Granted, "s1")),
                    "consent:ChildSafeAnalyticsDisabled"),
                ("child_privacy_permissive", () => Session(game, Idn.AgeCategory.MinorWithParent, false, childAnalyticsAllowed: true)
                    .With(s => s.Decide(AnalyticsConsent.Granted, "s1")), "consent:ChildSafeAnalyticsDisabled"),
                ("cross_game_consent", () => Session(game, Idn.AgeCategory.Adult, false).With(s => s.Decide(AnalyticsConsent.Granted, "s1"))
                    .With(s => s.Consent = An.ConsentRecord.Create(other, An.ConsentBasis.ExplicitConsent)), "consent:GameIdMismatch"),
            };
            // QA N1: consent_denied is checked on its own first, so a gate that stops refusing missing/non-explicit consent
            // fails here under its own name, not only via the earlier shipped_default scenario.
            var deniedTransport = new TestOnlyCountingTransport();
            var denied = Session(game, Idn.AgeCategory.Adult, false).With(x => x.Decide(AnalyticsConsent.Denied, "s1")).Attach(deniedTransport);
            denied.EmitStandardScript();
            denied.Flush(An.PipelineBackend.LocalBuffer);
            Assert.AreEqual(0, deniedTransport.Sent.Count, game + " consent_denied: nothing may reach the transport after a denial");
            foreach (var (name, make, expectedEligible) in scenarios)
            {
                var transport = new TestOnlyCountingTransport();
                var s = make().Attach(transport);
                var emitted = s.EmitStandardScript();
                s.Flush(An.PipelineBackend.LocalBuffer);
                // The gates check the record's game before the Wonder_Pop guard, so a foreign record reads GameIdMismatch.
                var expected = game == WonderPop && name != "cross_game_consent" ? "consent:WonderPopAnalyticsProhibited" : expectedEligible;
                Assert.AreEqual(0, transport.Sent.Count, game + " " + name + ": nothing may reach the transport");
                Assert.AreEqual(0, s.Queue.Count, name);
                Assert.IsTrue(s.Refused.Count == emitted && s.Refused.All(x => x == expected), name + ": " + string.Join(";", s.Refused));
                lines.Add(name + "=" + expected + ",snapshot=" + s.Snapshot.Consent + "/" + s.Snapshot.AnalyticsEnabled + ",refused=" + s.Refused.Count +
                          ",sent=" + transport.Sent.Count);
            }

            // QA N3: the Wonder_Pop guards of TrackingDenialGate and EventPipelineGate, exercised directly (the session above
            // stops Wonder_Pop at ConsentAnalyticsGate first, so these guards were not reached there).
            var trackOk = An.TrackingDenialGate.CanTrack(game, An.DenialRecord.Create(game, An.DenialReason.PolicyDefault, false),
                An.DenialPolicy.Default, out var trackWhy);
            var flushGate = An.EventPipelineGate.CanFlushBatch(game, An.PipelineBatch.Create(game, An.PipelineBackend.LocalBuffer, 1),
                An.PipelinePolicy.Default);
            Assert.AreEqual(game != WonderPop, trackOk, trackWhy);
            Assert.AreEqual(game != WonderPop, flushGate.IsEligible, flushGate.Reason);
            if (game == WonderPop)
            {
                Assert.AreEqual("WonderPopTrackingProhibited", trackWhy);
                Assert.AreEqual("WonderPopPipelineProhibited", flushGate.Reason);
            }

            // Remote flush under the shipped pipeline policy: even with adult explicit consent nothing leaves the device.
            var remoteTransport = new TestOnlyCountingTransport();
            var remote = Session(game, Idn.AgeCategory.Adult, false).With(s => s.Decide(AnalyticsConsent.Granted, "s1")).Attach(remoteTransport);
            remote.EmitStandardScript();
            remote.Flush(An.PipelineBackend.Remote);
            Assert.AreEqual(0, remoteTransport.Sent.Count);
            Assert.AreEqual(game == WonderPop ? "empty" : "held:6:RemoteFlushDisabled", remote.Flushes.Single());
            lines.Add("remote_flush=" + remote.Flushes.Single() + ",sent=" + remoteTransport.Sent.Count);

            // The shipped sink: adult explicit consent, every gate permits (four titles), the shipped sink delivers nothing.
            var shippedSink = Session(game, Idn.AgeCategory.Adult, false).With(s => s.Decide(AnalyticsConsent.Granted, "s1"))
                .Attach(new DisabledCommercialServices());
            shippedSink.EmitStandardScript();
            shippedSink.Flush(An.PipelineBackend.LocalBuffer);
            Assert.AreEqual(0, shippedSink.Delivered);
            Assert.AreEqual(game == WonderPop ? "empty" : "sent:6:delivered=0:Disabled/service.disabled", shippedSink.Flushes.Single());
            lines.Add("shipped_sink=" + shippedSink.Flushes.Single());

            // Age-specific gates around the same profiles (observed): the save-level planner keeps child analytics off,
            // the consent state machine needs a parental gate for minors, the age matrix refuses behavioural profiling.
            var minorSave = PrivacyPlanner.ApplyConsent(new PrivacyProfilePolicy(Profile(game), true), new PrivacySnapshot(game), "s1",
                AnalyticsConsent.Granted, false).Result;
            Assert.IsFalse(minorSave.AnalyticsEnabled);
            Pv.ConsentStateMachineGate.CanTransitionState(game, Pv.ConsentRecord.Create(game, Pv.ConsentState.Pending, true, false),
                Pv.ConsentPolicy.Default, Pv.ConsentState.Granted, out var minorTransition);
            Pv.AgePrivacyMatrixGate.CanEnableFeature(game, Pv.TitleAgeRecord.Create(game, Pv.AgeClassification.AllAges),
                Pv.AgePrivacyPolicy.Default, out var profiling);
            var childProfiling = Pv.ChildProfileRestrictionsGate.CanEnableFeature(game,
                Pv.ChildRestrictionRecord.Create(game, Pv.ChildProfileFeature.BehavioralProfiling, false, false), Pv.ChildProfilePolicy.Default,
                out var childProfilingWhy);
            Assert.AreEqual(game == WonderPop ? "WonderPopConsentProhibited" : "MinorRequiresParentalGate", minorTransition);
            Assert.AreEqual(game == WonderPop ? "WonderPopFeatureRestricted" : "BehavioralProfilingDisabled", profiling);
            // Observed (finding, no runtime change): ChildProfileRestrictionsGate does not restrict BehavioralProfiling for
            // the four titles under its Default policy; AgePrivacyMatrixGate and ConsentAnalyticsGate (ChildSafe) do.
            Assert.AreEqual(game != WonderPop, childProfiling, childProfilingWhy);
            // QA N5: the same holds for RandomizedLootPack, SocialRank and ForcedStorePrompt (not owner-locked): permitted for
            // the four titles under the Default policy without parental approval; Wonder_Pop needs parental approval.
            foreach (var feature in new[] { Pv.ChildProfileFeature.RandomizedLootPack, Pv.ChildProfileFeature.SocialRank,
                         Pv.ChildProfileFeature.ForcedStorePrompt })
            {
                var allowed = Pv.ChildProfileRestrictionsGate.CanEnableFeature(game, Pv.ChildRestrictionRecord.Create(game, feature, false, false),
                    Pv.ChildProfilePolicy.Default, out var featureWhy);
                Assert.AreEqual(game != WonderPop, allowed, feature + ": " + featureWhy);
                if (game == WonderPop) Assert.AreEqual("WonderPopParentalApprovalRequired", featureWhy, feature.ToString());
            }
            lines.Add("age=minor_save_analytics:" + minorSave.AnalyticsEnabled + ",minor_transition:" + minorTransition + ",age_matrix_profiling:" +
                      profiling + ",child_restrictions_profiling:" + (childProfiling ? "permitted" : childProfilingWhy));
            Log(log, "zero_transmission", lines);

            Finish("M24_004_04_ZeroTransmissionWithoutConsentOrForRestrictedProfiles", game, log, Pick(Golden.ZeroTransmission, game),
                game == WonderPop
                    ? "scenarios=13,sent=0,refused_by=WonderPopAnalyticsProhibited,cross_game=GameIdMismatch,remote_flush=nothing_queued,shipped_sink=nothing_queued," +
                      "minor_transition=WonderPopConsentProhibited"
                    : "scenarios=13,sent=0,consent_denied=ExplicitConsentRequired,legitimate_interest=ExplicitConsentRequired," +
                      "opt_out=UserOptedOut,att_offline=TrackingDeniedByPolicy,child_local_only=ChildSafeAnalyticsDisabled," +
                      "cross_game=GameIdMismatch,remote_flush=RemoteFlushDisabled,shipped_sink_delivered=0," +
                      "child_restrictions_gate_permits_profiling=true");
        }

        // ---------------- 05: adult explicit consent permits at gate level only ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_004_05_AdultExplicitConsentPermitsAtGateLevelOnly(string game)
        {
            var log = new StringBuilder();
            var transport = new TestOnlyCountingTransport();
            var s = Session(game, Idn.AgeCategory.Adult, false).With(x => x.Decide(AnalyticsConsent.Granted, "s1")).Attach(transport);
            Assert.AreEqual(AnalyticsConsent.Granted, s.Snapshot.Consent);
            // Observed (finding, no runtime change): PrivacyPlanner is title-agnostic, so an adult grant sets the save's
            // AnalyticsEnabled for Wonder_Pop too; every analytics gate still refuses Wonder_Pop.
            Assert.IsTrue(s.Snapshot.AnalyticsEnabled);
            foreach (var e in (An.AnalyticsEvent[])Enum.GetValues(typeof(An.AnalyticsEvent)))
            {
                if (e == An.AnalyticsEvent.LevelStart || e == An.AnalyticsEvent.LevelWin)
                    s.EmitLevel(e, An.LevelAttempt.CreateComplete(game, 7, 2));
                else if (e == An.AnalyticsEvent.LevelFail)
                    s.EmitLevel(e, An.LevelAttempt.CreateFail(game, 7, 1, An.FailCause.OutOfMoves));
                else
                    s.Emit(e);
            }
            s.Emit(An.AnalyticsEvent.SessionEnd, 2);
            s.EmitLevel(An.AnalyticsEvent.LevelFail, An.LevelAttempt.CreateFail(game, 7, 51, An.FailCause.OutOfMoves));
            s.Flush(An.PipelineBackend.LocalBuffer);

            var payload = PayloadGrammar();
            foreach (var sent in transport.Sent)
            {
                var parts = sent.Split('|');
                Assert.AreEqual(3, parts.Length, sent);
                Assert.AreEqual(game, parts[0]);
                Assert.AreEqual(AnalyticsConsent.Granted.ToString(), parts[1], "only sent while consent was granted");
                Assert.IsTrue(payload.IsMatch(parts[2]), "payload is not taxonomy-only: " + parts[2]);
            }
            var refusedByReason = s.Refused.GroupBy(x => x).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + "x" + g.Count()).ToArray();
            var business = GameBusinessProfileCatalog.Require(game);
            if (game == WonderPop)
            {
                Assert.AreEqual(0, transport.Sent.Count);
                CollectionAssert.AreEqual(new[] { "consent:WonderPopAnalyticsProhibitedx16" }, refusedByReason);
                Assert.IsFalse(business.TelemetryEnabled);
            }
            else
            {
                Assert.AreEqual(10, transport.Sent.Count, string.Join(";", transport.Sent));
                CollectionAssert.AreEqual(new[] { "funnel:ExceedsTrackingLimitx1", "taxonomy:RevenueEventsDisabledx4", "taxonomy:SchemaMismatchx1" },
                    refusedByReason);
                Assert.IsTrue(business.TelemetryEnabled, "recorded owner business profile (logged only; the gates do not read it)");
            }
            // Nothing is activated: the shipped sink is still the disabled one and remote flush is still refused.
            var activation = new DisabledCommercialServices().Record(Context(game, s.Snapshot), "SessionStart");
            Assert.AreEqual(ServiceResultStatus.Disabled, activation.Status);
            Assert.IsFalse(An.PipelinePolicy.Default.AllowRemoteFlush);
            var cls = game == WonderPop ? "REFUSED_WONDER_POP" : GatePermits;
            Log(log, "sent", transport.Sent.Select(x => "GAME" + x.Substring(game.Length))); // profile-independent log
            Log(log, "refused", refusedByReason);
            Log(log, "classification", new[] { cls, "business_telemetry=" + business.TelemetryEnabled, "shipped_sink=" + activation.Status,
                "snapshot_analytics=" + s.Snapshot.AnalyticsEnabled });
            Finish("M24_004_05_AdultExplicitConsentPermitsAtGateLevelOnly", game, log, Pick(Golden.AdultConsent, game), game == WonderPop
                ? "consent=explicit,class=REFUSED_WONDER_POP,sent_to_test_transport=0,refused=WonderPopAnalyticsProhibited," +
                  "privacy_planner_sets_analytics_enabled=true,telemetry_activated=false"
                : "consent=explicit,class=" + GatePermits + ",sent_to_test_transport=10,revenue_refused=4,schema_v2_refused=1," +
                  "funnel_over_limit_refused=1,payloads_taxonomy_only=true,shipped_sink=Disabled,remote_flush=false,telemetry_activated=false");
        }

        // ---------------- 06: consent withdrawn mid-session ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_004_06_ConsentWithdrawnMidSessionDropsQueuedEvents(string game)
        {
            var log = new StringBuilder();
            var transport = new TestOnlyCountingTransport();
            var s = Session(game, Idn.AgeCategory.Adult, false).With(x => x.Decide(AnalyticsConsent.Granted, "s1")).Attach(transport);
            s.Emit(An.AnalyticsEvent.SessionStart);
            s.EmitLevel(An.AnalyticsEvent.LevelStart, An.LevelAttempt.CreateComplete(game, 1, 1));
            s.EmitLevel(An.AnalyticsEvent.LevelWin, An.LevelAttempt.CreateComplete(game, 1, 1));
            s.Flush(An.PipelineBackend.LocalBuffer);
            var sentBefore = transport.Sent.Count;

            // Four events are queued, then consent is withdrawn before the next flush.
            s.EmitLevel(An.AnalyticsEvent.LevelStart, An.LevelAttempt.CreateComplete(game, 2, 1));
            s.EmitLevel(An.AnalyticsEvent.LevelFail, An.LevelAttempt.CreateFail(game, 2, 1, An.FailCause.OutOfMoves));
            s.Emit(An.AnalyticsEvent.TutorialStep);
            s.Emit(An.AnalyticsEvent.BoosterUse);
            var queuedAtWithdrawal = s.Queue.Count;
            s.Withdraw("s2");
            Assert.IsFalse(s.Snapshot.AnalyticsEnabled);
            Assert.AreEqual(AnalyticsConsent.Denied, s.Snapshot.Consent);

            // Observed (finding, no runtime change): PipelineQueue itself knows nothing about consent; Flush hands back
            // whatever was queued, so the drop must come from re-checking the gates at flush time.
            var bare = new An.PipelineQueue();
            bare.Enqueue(game, "TutorialStep");
            var bareFlush = bare.Flush().Count;
            Assert.AreEqual(1, bareFlush);

            s.Flush(An.PipelineBackend.LocalBuffer);
            var afterWithdrawFlush = s.Flushes.Last();
            s.Emit(An.AnalyticsEvent.SessionEnd);
            s.EmitLevel(An.AnalyticsEvent.LevelWin, An.LevelAttempt.CreateComplete(game, 2, 2));
            s.Flush(An.PipelineBackend.LocalBuffer);
            var postWithdrawFlush = s.Flushes.Last();
            var sentAfterWithdrawal = transport.Sent.Count - sentBefore;

            // A replayed withdrawal is a no-op; the same decision ID cannot be rebound to a grant.
            var replay = PrivacyPlanner.ApplyConsent(new PrivacyProfilePolicy(Profile(game), false), s.Snapshot, "s2", AnalyticsConsent.Denied, false);
            Assert.IsFalse(replay.Applied);
            Assert.Throws<InvalidOperationException>(() =>
                PrivacyPlanner.ApplyConsent(new PrivacyProfilePolicy(Profile(game), false), s.Snapshot, "s2", AnalyticsConsent.Granted, false));

            // A new explicit grant admits new events only; dropped events are never resent.
            s.Decide(AnalyticsConsent.Granted, "s3");
            s.EmitLevel(An.AnalyticsEvent.LevelStart, An.LevelAttempt.CreateComplete(game, 3, 1));
            s.Flush(An.PipelineBackend.LocalBuffer);
            Assert.IsFalse(transport.Sent.Any(x => x.Contains(".l2.")), "a level-2 event queued or emitted around the withdrawal was sent");
            Assert.AreEqual(3, s.Snapshot.Ledger.Count);
            Assert.IsTrue(An.ConsentRecord.Revoke(An.ConsentRecord.Create(game, An.ConsentBasis.ExplicitConsent)).IsRevoked);

            if (game == WonderPop)
            {
                Assert.AreEqual(0, transport.Sent.Count);
                Assert.AreEqual(0, queuedAtWithdrawal);
                Assert.AreEqual(0, s.Dropped);
                Assert.IsTrue(s.Refused.All(x => x == "consent:WonderPopAnalyticsProhibited"));
            }
            else
            {
                Assert.AreEqual(3, sentBefore);
                Assert.AreEqual(4, queuedAtWithdrawal);
                Assert.AreEqual("dropped:4:consent:ConsentRevoked", afterWithdrawFlush);
                Assert.AreEqual(4, s.Dropped);
                Assert.AreEqual("empty", postWithdrawFlush);
                Assert.AreEqual(0, sentAfterWithdrawal);
                CollectionAssert.AreEqual(new[] { "consent:ConsentRevoked", "consent:ConsentRevoked" }, s.Refused);
                Assert.AreEqual(4, transport.Sent.Count);
            }
            Log(log, "flushes", s.Flushes);
            Log(log, "sent", transport.Sent.Select(x => "GAME" + x.Substring(game.Length))); // profile-independent log
            Log(log, "refused", s.Refused);
            Log(log, "ledger", s.Snapshot.Ledger.Values.OrderBy(r => r.SourceId, StringComparer.Ordinal).Select(r => r.SourceId + "=" + r.Consent));
            Log(log, "finding.queue", new[] { "bare_flush_after_any_consent=" + bareFlush });
            Finish("M24_004_06_ConsentWithdrawnMidSessionDropsQueuedEvents", game, log, Pick(Golden.Withdrawal, game), game == WonderPop
                ? "sent=0,queued_at_withdrawal=0,dropped=0,refused=WonderPopAnalyticsProhibited,replay=noop,rebind=refused"
                : "sent_before=3,queued_at_withdrawal=4,dropped=4,sent_after_withdrawal=0,post_withdrawal_refused=2,regrant_sent=1," +
                  "dropped_resent=0,replay=noop,rebind=refused,queue_checks_consent=false");
        }

        // ---------------- TEST-SIDE composition ----------------

        /// <summary>TEST-ONLY in-memory counting transport. It implements the runtime IAnalyticsSink contract, never opens a
        /// connection, is not shipped and is not a telemetry provider: it only counts what the composed gates hand to a sink.</summary>
        private sealed class TestOnlyCountingTransport : IAnalyticsSink
        {
            public readonly List<string> Sent = new List<string>();

            public ServiceResult<bool> Record(GameServiceContext context, string eventCode)
            {
                Sent.Add(context.Profile.Id + "|" + context.Privacy.Consent + "|" + eventCode);
                return ServiceResult<bool>.Success(true);
            }
        }

        /// <summary>TEST-SIDE composition of the shipped gates (see the header); not engine runtime.</summary>
        private sealed class TelemetrySession
        {
            private readonly GameProfile _profile;
            private readonly PrivacyProfilePolicy _privacy;
            private IAnalyticsSink _sink;

            public string Game { get; }
            public PrivacySnapshot Snapshot { get; private set; }
            public An.ConsentRecord Consent { get; set; }
            public An.DenialRecord Denial { get; set; }
            public An.PipelineQueue Queue { get; } = new An.PipelineQueue();
            public List<string> Refused { get; } = new List<string>();
            public List<string> Flushes { get; } = new List<string>();
            public int Dropped { get; private set; }
            public int Delivered { get; private set; }

            public TelemetrySession(GameProfile profile, bool restricted, bool childAnalyticsAllowed)
            {
                _profile = profile;
                Game = profile.Id;
                _privacy = new PrivacyProfilePolicy(profile, restricted, childAnalyticsAllowed);
                Snapshot = new PrivacySnapshot(Game);
                Consent = An.ConsentRecord.Create(Game, restricted ? An.ConsentBasis.ChildSafe : An.ConsentBasis.NoneRequired);
                Denial = An.DenialRecord.Create(Game, An.DenialReason.PolicyDefault, false);
            }

            public TelemetrySession Attach(IAnalyticsSink sink)
            {
                _sink = sink;
                return this;
            }

            public TelemetrySession With(Action<TelemetrySession> change)
            {
                change(this);
                return this;
            }

            public void Decide(AnalyticsConsent decision, string sourceId, An.ConsentBasis? basis = null)
            {
                Snapshot = PrivacyPlanner.ApplyConsent(_privacy, Snapshot, sourceId, decision, false).Result;
                Consent = An.ConsentRecord.Create(Game, basis ?? (_privacy.IsChildProfile ? An.ConsentBasis.ChildSafe
                    : decision == AnalyticsConsent.Granted ? An.ConsentBasis.ExplicitConsent : An.ConsentBasis.NoneRequired));
            }

            public void Withdraw(string sourceId)
            {
                Snapshot = PrivacyPlanner.ApplyConsent(_privacy, Snapshot, sourceId, AnalyticsConsent.Denied, false).Result;
                Consent = An.ConsentRecord.Revoke(Consent);
            }

            public int EmitStandardScript()
            {
                Emit(An.AnalyticsEvent.SessionStart);
                EmitLevel(An.AnalyticsEvent.LevelStart, An.LevelAttempt.CreateComplete(Game, 1, 1));
                EmitLevel(An.AnalyticsEvent.LevelFail, An.LevelAttempt.CreateFail(Game, 1, 1, An.FailCause.OutOfMoves));
                EmitLevel(An.AnalyticsEvent.LevelWin, An.LevelAttempt.CreateComplete(Game, 1, 2));
                Emit(An.AnalyticsEvent.TutorialStep);
                Emit(An.AnalyticsEvent.SessionEnd);
                return 6;
            }

            public void Emit(An.AnalyticsEvent e, int schema = 1) => Admit(e, schema, null, e.ToString());

            public void EmitLevel(An.AnalyticsEvent e, An.LevelAttempt attempt) =>
                Admit(e, 1, attempt, e + ".l" + attempt.LevelId + ".a" + attempt.AttemptNumber + (attempt.WasCompleted ? string.Empty : "." + attempt.Cause));

            private void Admit(An.AnalyticsEvent e, int schema, An.LevelAttempt? attempt, string payload)
            {
                var why = ConsentAndTracking();
                if (why == null)
                {
                    var t = An.EventTaxonomyGate.CanRecordEvent(Game, An.EventRecord.Create(Game, e, schema), An.EventTaxonomyPolicy.Default);
                    if (!t.eligible) why = "taxonomy:" + t.reason;
                }
                if (why == null && attempt.HasValue)
                {
                    var f = An.LevelFunnelGate.CanTrackAttempt(Game, attempt.Value, An.FunnelPolicy.Default);
                    if (!f.eligible) why = "funnel:" + f.reason;
                }
                if (why != null)
                    Refused.Add(why);
                else
                    Queue.Enqueue(Game, payload);
            }

            private string ConsentAndTracking()
            {
                if (!An.ConsentAnalyticsGate.CanCollectAnalytics(Game, Consent, An.ConsentPolicy.Default, out var c))
                    return "consent:" + c;
                if (!An.TrackingDenialGate.CanTrack(Game, Denial, An.DenialPolicy.Default, out var t))
                    return "tracking:" + t;
                return null;
            }

            public void Flush(An.PipelineBackend backend)
            {
                if (Queue.Count == 0)
                {
                    Flushes.Add("empty");
                    return;
                }
                var why = ConsentAndTracking();
                if (why != null)
                {
                    Dropped += Queue.Count;
                    Flushes.Add("dropped:" + Queue.Count + ":" + why);
                    Queue.Clear();
                    return;
                }
                var gate = An.EventPipelineGate.CanFlushBatch(Game, An.PipelineBatch.Create(Game, backend, Queue.Count), An.PipelinePolicy.Default);
                if (!gate.IsEligible)
                {
                    Flushes.Add("held:" + Queue.Count + ":" + gate.Reason);
                    return;
                }
                var context = new GameServiceContext(_profile, Snapshot);
                var items = Queue.Flush();
                var statuses = new SortedSet<string>(StringComparer.Ordinal);
                var delivered = 0;
                foreach (var item in items)
                {
                    Assert.IsTrue(item.StartsWith(Game + ":", StringComparison.Ordinal), item);
                    var result = _sink.Record(context, item.Substring(Game.Length + 1));
                    if (result.IsSuccess) delivered++;
                    statuses.Add(result.IsSuccess ? "Succeeded" : result.Status + "/" + result.ReasonCode);
                }
                Delivered += delivered;
                Flushes.Add("sent:" + items.Count + ":delivered=" + delivered + ":" + string.Join(",", statuses));
            }
        }

        private static TelemetrySession Session(string game, Idn.AgeCategory age, bool localOnly, bool childAnalyticsAllowed = false)
        {
            // TEST-SIDE mapping: a restricted Identity.ChildProfile (minor, unverified or local-only) is a child privacy profile.
            var restricted = Idn.ChildProfile.Create(game, age, localOnly).IsRestricted;
            return new TelemetrySession(Profile(game), restricted, childAnalyticsAllowed);
        }

        private static GameProfile Profile(string game) => GameProfileCatalog.RequireProfile(GameProfileCatalog.LoadPlaceholders(), game);

        private static GameServiceContext Context(string game, PrivacySnapshot snapshot) => new GameServiceContext(Profile(game), snapshot);

        /// <summary>Taxonomy-only payload grammar: an AnalyticsEvent name, optionally ".l&lt;level&gt;.a&lt;attempt&gt;" and a FailCause.</summary>
        private static Regex PayloadGrammar() =>
            new Regex("^(" + string.Join("|", Enum.GetNames(typeof(An.AnalyticsEvent))) + @")(\.l\d{1,6}\.a\d{1,2}(\.(" +
                      string.Join("|", Enum.GetNames(typeof(An.FailCause))) + "))?)?$", RegexOptions.CultureInvariant);

        private static string Shape(Type type, string expected)
        {
            var actual = string.Join(",", type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => p.Name + ":" + p.PropertyType.Name).OrderBy(x => x, StringComparer.Ordinal));
            Assert.AreEqual(expected, actual, type.Name + ": payload fields changed; re-check them for personal data");
            Assert.IsFalse(type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Any(p => p.PropertyType == typeof(string) && p.Name != "GameId"), type.Name + ": a free-text field was added");
            return type.Name + "=" + actual;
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
}
