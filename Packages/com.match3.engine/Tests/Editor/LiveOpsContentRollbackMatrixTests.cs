using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Match3.Engine.Runtime;
using Match3.Engine.Runtime.LiveOps;
using NUnit.Framework;
using R = Match3.Engine.Runtime.LiveOps.ConfigReleaseReasons;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M24-006 LiveOps and content rollback matrix (IMPLEMENTED_PARTIAL; final acceptance needs real CDN/backend
    // delivery, device runs, a release-candidate SHA rerun, redacted Drive evidence and independent QA).
    //
    // Every case runs once per real GameProfileCatalog ID through the real engine code only, nothing mocked:
    //   - signed config: ConfigReleasePipeline (Dev -> Staging -> Prod, Prod approvals, signed rollback records) and the
    //     client ConfigBundleVerifier / ConfigClientState (ES256, pinned per-environment keys, last-known-good state);
    //   - signed level/event packs: RemoteContentStager (RSA-SHA256 manifest + per-file digests), RemoteReleasePlanner
    //     (promote, recover-from-invalid rollback, offline selection) and RemoteReleaseState;
    //   - FeatureFlagGate as the owner kill switch fed only from accepted signed bundles, LimitedTimeChallengeGate for
    //     expired events.
    // Not covered here (NOT_VERIFIED): pack/event expiry uses the stager's plain `long now`, not a TrustedUtcAnchor, so
    // the trusted time source for content expiry is unverified; and this fixture itself feeds the accepted bundle's flag
    // into FeatureFlagGate and the staging outcome into LimitedTimeChallengeGate - the production wiring that does so
    // is not exercised.
    // Keys are generated per run in memory (ES256 via the engine's test-only EcdsaP256 tooling, RSA via the platform);
    // only public halves are pinned and no key material is written anywhere. Signatures are random per run, so the
    // pinned digests cover outcomes, reasons, versions and sequences only (never signatures or game-specific hashes) and
    // must be identical for all five profiles.
    //
    // Each passing case ends with Assert.Pass(receipt) (schema E006R1, same source facts as ENG-M24-001's M24R4);
    // Tools/AssertM24LiveOpsRollbackTests.py fails closed on any missing, skipped, inconclusive, duplicated or failed
    // case, a wrong SHA, a dirty tree, compile settings/sources that differ from the expected commit, or a
    // profile-dependent digest.
    public sealed class LiveOpsContentRollbackMatrixTests
    {
        public const string ReceiptSchema = "E006R1";
        private static readonly string[] ExpectedProfiles =
            { "Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop" };

        private static class Golden
        {
            public const string Coverage = "b11dd9d00963652250e3c842e039706cc2e1eb0d1d636a751a38f091a03f31c7";
            public const string Accept = "dedf078857f0f17bbeb6b14f18bb03de6d7db38ec3f53200de97b2ae93c79d30";
            public const string Tamper = "0a513beaf9439d9d363e53cf2a9b5ec199b5236834ac13e71caa12bc618a2357";
            public const string Rollback = "dc5904772323ebdf174119ab361f6faaaf111e581704820461c6dcb63ac51785";
            public const string Offline = "89c45e7bb91cc7f72c3607febbc38c7ac3646e03c7948cf3f167dd514e7f2d91";
            public const string Expiry = "30a7cd527108ee9568c10381af617cd9ddff30427c7ab599828a0a7bfd6ba5b6";
            public const string KillSwitch = "41abbb51ac39903062c469ab37a591551827a2b7aad21fc76479346732e312f6";
            public const string FailClosed = "9df847aa8f142d8935cc175c9ca7d502977bfaf77ceedea98fe36fa70094d5c4";
        }

        private static readonly DateTime T0 = new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
        private static readonly ConfigEnvironment[] Envs = { ConfigEnvironment.Dev, ConfigEnvironment.Staging, ConfigEnvironment.Prod };
        private static readonly string[] Owner = { "owner-1" };
        private const string Author = "liveops-1";
        private static readonly Dictionary<ConfigEnvironment, byte[]> SignKey = new Dictionary<ConfigEnvironment, byte[]>();
        private static readonly Dictionary<ConfigEnvironment, byte[]> PinKey = new Dictionary<ConfigEnvironment, byte[]>();
        private static readonly byte[] RogueKey;
        private static readonly RSACryptoServiceProvider PackSigner = new RSACryptoServiceProvider(2048);
        private static readonly RSACryptoServiceProvider RoguePackSigner = new RSACryptoServiceProvider(2048);
        private const string PackKeyId = "pack-key-1";
        private const long PackFrom = 1000, PackUntil = 9000, PackNow = 2000;
        private static readonly EngineVersion Runtime = new EngineVersion(1, 0, 0);

        static LiveOpsContentRollbackMatrixTests()
        {
            foreach (var e in Envs)
            {
                EcdsaP256.GenerateKey(out var priv, out var pub);
                SignKey[e] = priv;
                PinKey[e] = pub;
            }
            EcdsaP256.GenerateKey(out RogueKey, out _);
        }

        private static IEnumerable<string> Profiles => GameProfileCatalog.Ids;

        // ---------------- 00: coverage ----------------

        [Test]
        public void M24_006_00_MatrixCoversExactlyTheFiveCatalogProfiles()
        {
            CollectionAssert.AreEquivalent(ExpectedProfiles, GameProfileCatalog.Ids.ToArray());
            Assert.AreEqual(5, Profiles.Distinct().Count());
            var log = new StringBuilder();
            Log(log, "profiles", ExpectedProfiles);
            Log(log, "envs", Envs.Select(e => e.ToString()));
            Finish("M24_006_00_MatrixCoversExactlyTheFiveCatalogProfiles", "ALL", log, Golden.Coverage);
        }

        // ---------------- 01: signed config and level pack accept path ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_006_01_SignedConfigAndLevelPackAreAccepted(string game)
        {
            var log = new StringBuilder();
            var p = Pipeline(game);
            var op1 = ToProd(p, Bundle(game, 1, "normal", true), 1);
            Assert.IsTrue(op1.Succeeded, op1.Reason);
            Assert.AreEqual(ConfigReleaseRecord.KindRelease, op1.Record.Kind);
            Assert.AreEqual(ConfigEnvironment.Prod, op1.Record.Environment);
            CollectionAssert.AreEqual(Owner, op1.Record.Approvers.ToArray());
            var r = Accept(op1, Fresh(game), 1.1);
            Assert.IsTrue(r.Accepted, r.Reason);
            Assert.AreEqual(1, r.State.Sequence);
            Assert.AreEqual(1, r.State.BundleVersion);
            Assert.AreEqual(1, r.State.HighestBundleVersion);
            Assert.AreEqual(r.Bundle.Sha256, r.State.BundleSha256);
            Assert.AreEqual("normal", r.Bundle.RemoteConfig(RemoteConfigKey.GameplayDifficulty));
            Assert.IsTrue(Flag(r.Bundle, "SeasonalEvent"));
            Assert.IsTrue(ConfigClientState.TryParse(r.State.ToCanonical(), out var restored));
            Assert.AreEqual(r.State.ToCanonical(), restored.ToCanonical());
            Log(log, "config", new[] { "kind=" + op1.Record.Kind, "env=" + op1.Record.Environment, "seq=" + r.State.Sequence,
                "ver=" + r.State.BundleVersion, "difficulty=" + r.Bundle.RemoteConfig(RemoteConfigKey.GameplayDifficulty),
                "seasonal=" + Flag(r.Bundle, "SeasonalEvent"), "persisted=roundtrip" });

            var v1 = StagePack(game, 1, "v1", PackBytes("v1"));
            var state = EmptyPackState(game);
            var plan = RemoteReleasePlanner.Promote(state, v1);
            Assert.IsTrue(plan.Applied);
            Assert.AreEqual("patch.verified_ready", plan.StatusKey);
            Assert.AreSame(v1, plan.Result.Active);
            Assert.AreEqual(1, plan.Result.HighestSequence);
            var again = RemoteReleasePlanner.Promote(plan.Result, v1);
            Assert.IsFalse(again.Applied);
            Assert.AreEqual("patch.no_update", again.StatusKey);
            var entry = v1.Manifest.Entries.Single();
            Assert.IsTrue(RemoteContentStager.CanSkipDownload(entry, PackBytes("v1")));
            Assert.IsFalse(RemoteContentStager.CanSkipDownload(entry, PackBytes("v2")));
            Log(log, "pack", new[] { plan.StatusKey, "seq=" + plan.Result.HighestSequence, again.StatusKey,
                "files=" + v1.FileDigests.Count, "cache=exact-bytes-only" });
            Finish("M24_006_01_SignedConfigAndLevelPackAreAccepted", game, log, Golden.Accept);
        }

        // ---------------- 02: tampered / untrusted input is rejected, last-known-good stays ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_006_02_TamperedOrUntrustedReleasesAreRejectedAndLastKnownGoodStays(string game)
        {
            var log = new StringBuilder();
            var p = Pipeline(game);
            var op1 = ToProd(p, Bundle(game, 1, "normal", true), 1);
            var s1 = Accept(op1, Fresh(game), 1.1).State;
            var op2 = ToProd(p, Bundle(game, 2, "hard", true), 2);
            Assert.IsTrue(op2.Succeeded, op2.Reason);
            var stagingV2 = p.Promote(Bundle(game, 3, "easy", true), ConfigEnvironment.Dev, Author, null, At(2.5));
            Assert.IsTrue(stagingV2.Succeeded, stagingV2.Reason);
            stagingV2 = p.Promote(Bundle(game, 3, "easy", true), ConfigEnvironment.Staging, Author, null, At(2.5));
            Assert.IsTrue(stagingV2.Succeeded, stagingV2.Reason);
            var other = ExpectedProfiles.First(x => x != game);
            var foreign = ToProd(Pipeline(other), Bundle(other, 2, "hard", true), 2);
            Assert.IsTrue(foreign.Succeeded, foreign.Reason);

            var outcomes = new List<string>();
            void Reject(string name, string bundle, string block, string expected, ConfigTrustedKeys keys = null,
                TrustedUtcAnchor? anchor = null)
            {
                var r = ConfigBundleVerifier.TryAccept(bundle, block, keys ?? Pins(), s1, anchor ?? At(2.1));
                Assert.IsFalse(r.Accepted, name + " must be rejected");
                Assert.AreEqual(expected, r.Reason, name);
                Assert.AreEqual(s1.ToCanonical(), r.State.ToCanonical(), name + " keeps the last-known-good state");
                outcomes.Add(name + "=" + r.Reason);
            }

            Reject("bundle-tampered", op2.BundleText.Replace("\"hard\"", "\"easy\""), op2.SignatureBlock, R.DigestMismatch);
            Reject("signature-flipped", op2.BundleText, Mutate(op2.SignatureBlock, d =>
            {
                var sig = Convert.FromBase64String((string)d["signature"]);
                sig[7] ^= 0x01;
                d["signature"] = Convert.ToBase64String(sig);
            }), R.BadSignature);
            Reject("rogue-signed-under-pinned-id", op2.BundleText, Resign(op2.SignatureBlock, d => { }), R.BadSignature);
            Reject("unknown-key", op2.BundleText, Resign(op2.SignatureBlock, d => d["keyId"] = "ops-unknown-prod"), R.UnknownKey);
            Reject("revoked-key", op2.BundleText, op2.SignatureBlock, R.RevokedKey, Pins(revoked: KeyId(ConfigEnvironment.Prod)));
            Reject("staging-key-claims-prod", stagingV2.BundleText,
                Mutate(stagingV2.SignatureBlock, d => d["environment"] = "prod"), R.KeyEnvironmentMismatch);
            Reject("staging-release-to-prod-client", stagingV2.BundleText, stagingV2.SignatureBlock, R.WrongEnvironment);
            Reject("other-title-release", foreign.BundleText, foreign.SignatureBlock, R.WrongGame);
            Reject("device-clock-anchor", op2.BundleText, op2.SignatureBlock, R.TrustedTimeAnchorRequired,
                anchor: TrustedUtcAnchor.DeviceClock(T0.AddHours(2.1)));
            Reject("replayed-accepted-release", op1.BundleText, op1.SignatureBlock, R.StaleSequence);
            Reject("garbage-signature-block", op2.BundleText, "{\"format\":", R.MalformedSignatureBlock);
            Log(log, "config", outcomes);

            // Client update flow per attempt: stage (verify) then promote. A rejected attempt must leave the client on the
            // previously verified pack; the positive control below proves the same flow does move the state when staging
            // succeeds, so the unchanged-state checks are not vacuous.
            var packOutcomes = new List<string>();
            var v1 = StagePack(game, 1, "v1", PackBytes("v1"));
            var state = RemoteReleasePlanner.Promote(EmptyPackState(game), v1).Result;
            void RejectPack(string name, string expectedReason, Func<RemoteVerifiedRelease> stage)
            {
                var after = ApplyPackUpdate(state, stage, out var reason);
                Assert.AreEqual(expectedReason, reason, name + " rejection reason");
                Assert.AreSame(v1, after.Active, name + " keeps the verified active pack");
                Assert.IsNull(after.PreviousValid, name + " adds no previous-valid entry");
                Assert.AreEqual(1, after.HighestSequence, name + " does not advance the sequence");
                Assert.AreSame(v1, RemoteReleasePlanner.SelectOffline(after, null), name + " offline still serves v1");
                packOutcomes.Add(name + "=" + reason);
            }

            var m2 = PackManifest(game, 2, "v2", PackBytes("v2"));
            RejectPack("corrupted-bytes", "Missing/corrupted staged payload: levels/pack.json",
                () => Stage(game, m2, Sign(PackSigner, m2), Files(PackBytes("v2-corrupt"))));
            RejectPack("rogue-rsa-signature", "Manifest RSA-SHA256 verification failed.",
                () => Stage(game, m2, Sign(RoguePackSigner, m2), Files(PackBytes("v2"))));
            RejectPack("missing-file", "Incomplete/extra or unsafe staged content paths.",
                () => Stage(game, m2, Sign(PackSigner, m2), new Dictionary<string, byte[]>()));
            RejectPack("extra-file", "Incomplete/extra or unsafe staged content paths.",
                () => Stage(game, m2, Sign(PackSigner, m2), new Dictionary<string, byte[]>
                    { ["levels/pack.json"] = PackBytes("v2"), ["levels/evil.dll"] = new byte[] { 0x4d, 0x5a } }));
            RejectPack("revoked-pack-key", "Signing key missing, expired or revoked.",
                () => Stage(game, m2, Sign(PackSigner, m2), Files(PackBytes("v2")), trust: PackTrust(PackSigner, revoked: true)));
            var foreignManifest = PackManifest(other, 2, "v2", PackBytes("v2"));
            RejectPack("other-title-pack", "Manifest game/platform/channel/version/time incompatible.",
                () => Stage(game, foreignManifest, Sign(PackSigner, foreignManifest), Files(PackBytes("v2"))));

            RemoteVerifiedRelease v2 = null;
            var control = ApplyPackUpdate(state, () => v2 = Stage(game, m2, Sign(PackSigner, m2), Files(PackBytes("v2"))),
                out var controlReason);
            Assert.AreEqual("patch.verified_ready", controlReason, "positive control: a valid v2 is applied by the same flow");
            Assert.AreSame(v2, control.Active);
            Assert.AreSame(v1, control.PreviousValid);
            Assert.AreEqual(2, control.HighestSequence);
            packOutcomes.Add("control=" + controlReason + ":active=" + control.Active.Manifest.ReleaseId + ":prev=" +
                             control.PreviousValid.Manifest.ReleaseId);
            Log(log, "pack", packOutcomes);
            Finish("M24_006_02_TamperedOrUntrustedReleasesAreRejectedAndLastKnownGoodStays", game, log, Golden.Tamper);
        }

        // ---------------- 03: bad release -> owner rollback to the prior verified release ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_006_03_BadReleaseRollsBackToPriorVerifiedRelease(string game)
        {
            var log = new StringBuilder();
            var p = Pipeline(game);
            var op1 = ToProd(p, Bundle(game, 1, "normal", true), 1);
            var s1 = Accept(op1, Fresh(game), 1.1).State;
            var op2 = ToProd(p, Bundle(game, 2, "hard", true), 2);
            var r2 = Accept(op2, s1, 2.1, op1.BundleText);
            Assert.IsTrue(r2.Accepted, r2.Reason);

            var noApprover = p.Rollback(ConfigEnvironment.Prod, 1, Author, null, At(3));
            Assert.AreEqual(R.InsufficientApprovals, noApprover.Reason, "rollback in Prod is owner-approved");
            var op3 = p.Rollback(ConfigEnvironment.Prod, 1, Author, Owner, At(3));
            Assert.IsTrue(op3.Succeeded, op3.Reason);
            Assert.AreEqual(ConfigReleaseRecord.KindRollback, op3.Record.Kind);
            Assert.AreEqual(2, op3.Record.RollbackFromVersion);
            Assert.AreEqual(1, op3.Record.BundleVersion);
            var r3 = Accept(op3, r2.State, 3.1, op2.BundleText);
            Assert.IsTrue(r3.Accepted, r3.Reason);
            Assert.AreEqual(1, r3.State.BundleVersion);
            Assert.AreEqual(2, r3.State.HighestBundleVersion);
            Assert.AreEqual(3, r3.State.Sequence);
            Assert.AreEqual(s1.BundleSha256, r3.State.BundleSha256, "rollback restores exactly the prior verified bundle");
            Assert.AreEqual("normal", r3.Bundle.RemoteConfig(RemoteConfigKey.GameplayDifficulty));

            var notSeen = Accept(op3, s1, 3.1);
            Assert.AreEqual(R.RollbackBaseMismatch, notSeen.Reason, "a rollback binds to the version it replaces");
            Assert.AreEqual(R.StaleSequence, Accept(op2, r3.State, 3.2).Reason, "the bad release cannot be replayed");
            var reRelease = ToProd(p, Bundle(game, 2, "hard", true), 4, expectProd: false);
            Assert.AreEqual(R.VersionNotMonotonic, reRelease.Reason);
            Assert.AreEqual(R.UnknownRollbackTarget, p.Rollback(ConfigEnvironment.Prod, 7, Author, Owner, At(4)).Reason);
            var op4 = ToProd(p, Bundle(game, 3, "easy", true), 5);
            Assert.IsTrue(op4.Succeeded, op4.Reason);
            var r4 = Accept(op4, r3.State, 5.1, op3.BundleText);
            Assert.IsTrue(r4.Accepted, r4.Reason);
            Assert.AreEqual(3, r4.State.BundleVersion);
            Assert.AreEqual(R.RollbackNotOlder, p.Rollback(ConfigEnvironment.Prod, 3, Author, Owner, At(6)).Reason);
            Assert.AreEqual(R.StaleSequence, Accept(op3, r4.State, 6.1).Reason, "an old rollback record cannot be replayed");
            Log(log, "config", new[] { "noApprover=" + noApprover.Reason, "rollback=" + op3.Record.Kind + ":" +
                op3.Record.RollbackFromVersion + "->" + op3.Record.BundleVersion, "client=seq" + r3.State.Sequence + ",ver" +
                r3.State.BundleVersion + ",high" + r3.State.HighestBundleVersion, "notSeen=" + notSeen.Reason,
                "reRelease=" + reRelease.Reason, "fixed=ver" + r4.State.BundleVersion });

            var v1 = StagePack(game, 1, "v1", PackBytes("v1"));
            var v2 = StagePack(game, 2, "v2", PackBytes("v2-bad"));
            var s = RemoteReleasePlanner.Promote(RemoteReleasePlanner.Promote(EmptyPackState(game), v1).Result, v2).Result;
            Assert.AreSame(v2, s.Active);
            Assert.AreSame(v1, s.PreviousValid);
            Assert.Throws<InvalidOperationException>(() => RemoteReleasePlanner.RecoverFromInvalidActive(s, "v1"),
                "recovery must name the invalid active release");
            var recovered = RemoteReleasePlanner.RecoverFromInvalidActive(s, "v2");
            Assert.IsTrue(recovered.Applied);
            Assert.AreEqual("patch.restored_last_known_good", recovered.StatusKey);
            Assert.AreSame(v1, recovered.Result.Active);
            Assert.IsNull(recovered.Result.PreviousValid);
            Assert.AreEqual(2, recovered.Result.HighestSequence);
            // No second remote rollback without a prior verified release: the client falls back to the packaged
            // starter and keeps the high-water (changed by the known-bad fallback fix; previously this threw).
            var second = RemoteReleasePlanner.RecoverFromInvalidActive(recovered.Result, "v1");
            Assert.AreEqual("patch.restored_packaged_starter", second.StatusKey);
            Assert.IsNull(second.Result.Active, "no second rollback without a prior verified release");
            Assert.AreEqual(2, second.Result.HighestSequence);
            var restoredAgain = RemoteReleasePlanner.Promote(recovered.Result, v1);
            Assert.IsFalse(restoredAgain.Applied);
            Assert.AreEqual("patch.no_update", restoredAgain.StatusKey);
            var downgrade = Assert.Throws<InvalidOperationException>(() => RemoteReleasePlanner.Promote(recovered.Result, v2),
                "the rolled-back bad release cannot be re-promoted (sequence reuse)");
            var v3 = StagePack(game, 3, "v3", PackBytes("v3"));
            var fixedPlan = RemoteReleasePlanner.Promote(recovered.Result, v3);
            Assert.IsTrue(fixedPlan.Applied);
            Assert.AreSame(v1, fixedPlan.Result.PreviousValid);
            Log(log, "pack", new[] { recovered.StatusKey, "active=" + recovered.Result.Active.Manifest.ReleaseId,
                "high=" + recovered.Result.HighestSequence, "sameAgain=" + restoredAgain.StatusKey, "badAgain=" + downgrade.Message, "fixed=" +
                fixedPlan.Result.Active.Manifest.ReleaseId + "/prev=" + fixedPlan.Result.PreviousValid.Manifest.ReleaseId });
            Finish("M24_006_03_BadReleaseRollsBackToPriorVerifiedRelease", game, log, Golden.Rollback);
        }

        // ---------------- 04: offline fallback ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_006_04_OfflineUsesLastVerifiedReleaseOrVerifiedStarter(string game)
        {
            var log = new StringBuilder();
            var starter = StagePack(game, 1, "starter", PackBytes("starter"));
            var empty = EmptyPackState(game);
            Assert.AreSame(starter, RemoteReleasePlanner.SelectOffline(empty, starter));
            var noStarter = Assert.Throws<InvalidOperationException>(() => RemoteReleasePlanner.SelectOffline(empty, null));
            var other = ExpectedProfiles.First(x => x != game);
            var foreignStarter = StagePack(other, 1, "starter", PackBytes("starter"));
            Assert.Throws<InvalidOperationException>(() => RemoteReleasePlanner.SelectOffline(empty, foreignStarter));
            var v2 = StagePack(game, 2, "v2", PackBytes("v2"));
            var live = RemoteReleasePlanner.Promote(RemoteReleasePlanner.Promote(empty, starter).Result, v2).Result;
            Assert.AreSame(v2, RemoteReleasePlanner.SelectOffline(live, starter), "offline keeps the newest verified active pack");
            var onlyPrevious = new RemoteReleaseState(game, RemotePlatform.Android, RemoteChannel.FamilyTest, null, starter, 2);
            Assert.AreSame(starter, RemoteReleasePlanner.SelectOffline(onlyPrevious, null));
            Log(log, "pack", new[] { "empty+starter=starter", "empty+none=" + noStarter.Message, "foreignStarter=rejected",
                "active=" + RemoteReleasePlanner.SelectOffline(live, starter).Manifest.ReleaseId, "previousOnly=starter" });

            var p = Pipeline(game);
            var op1 = ToProd(p, Bundle(game, 1, "normal", true), 1);
            var r1 = Accept(op1, Fresh(game), 1.1);
            var persisted = r1.State.ToCanonical();
            Assert.IsTrue(ConfigClientState.TryParse(persisted, out var afterRestart));
            Assert.AreEqual(persisted, afterRestart.ToCanonical());
            Assert.IsFalse(ConfigClientState.TryParse(persisted.Replace("\"sequence\":1", "\"sequence\":0"), out _),
                "an edited persisted state is not trusted");
            Assert.IsFalse(ConfigClientState.TryParse("{", out _));
            var offline = ConfigBundleVerifier.TryAccept(null, null, Pins(), afterRestart, At(1.2));
            Assert.IsFalse(offline.Accepted);
            Assert.AreEqual(persisted, offline.State.ToCanonical(), "no download keeps the last-known-good config");
            Log(log, "config", new[] { "restart=roundtrip", "edited=rejected", "noDownload=" + offline.Reason });
            Finish("M24_006_04_OfflineUsesLastVerifiedReleaseOrVerifiedStarter", game, log, Golden.Offline);
        }

        // ---------------- 05: event expiration and issue-time boundaries ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_006_05_EventPacksExpireAtTheirWindowAndFutureReleasesAreRejected(string game)
        {
            var log = new StringBuilder();
            var outcomes = new List<string>();
            var eventManifest = PackManifest(game, 1, "event-w51", PackBytes("event"), "events/w51.json");
            var sig = Sign(PackSigner, eventManifest);
            var files = new Dictionary<string, byte[]> { ["events/w51.json"] = PackBytes("event") };
            foreach (var now in new[] { PackFrom - 1, PackFrom, PackUntil - 1, PackUntil, PackUntil + 1 })
            {
                bool within;
                try
                {
                    Stage(game, eventManifest, sig, files, now);
                    within = true;
                }
                catch (InvalidOperationException e)
                {
                    within = false;
                    Assert.AreEqual("Manifest game/platform/channel/version/time incompatible.",
                        e.Message.Replace("\r", string.Empty).Split('\n')[0].Trim(), "expiry reason at " + now);
                }
                Assert.AreEqual(now >= PackFrom && now < PackUntil, within, "event window at " + now);
                var hasFallback = ChallengeEventRecord.Create(game, ChallengeEventType.SeasonalContent, within, true, false);
                var noFallback = ChallengeEventRecord.Create(game, ChallengeEventType.SeasonalContent, within, false, false);
                var a = LimitedTimeChallengeGate.CanActivateEvent(game, hasFallback, ChallengeEventPolicy.Default, out var whyA);
                var b = LimitedTimeChallengeGate.CanActivateEvent(game, noFallback, ChallengeEventPolicy.Default, out var whyB);
                Assert.AreEqual(within, a);
                Assert.AreEqual(within, b);
                if (!within)
                {
                    Assert.AreEqual(LimitedTimeChallengeGate.UseLastKnownGoodReason, whyA);
                    Assert.AreEqual(LimitedTimeChallengeGate.ExpiredEventRequiresFallbackReason, whyB);
                }
                outcomes.Add((now - PackFrom) + ":" + (within ? "inside" : "outside") + ":" + whyA + ":" + whyB);
            }
            Log(log, "event", outcomes);

            var p = Pipeline(game);
            var op1 = ToProd(p, Bundle(game, 1, "normal", true), 1);
            var issued = op1.Record.IssuedUtc;
            var atSkew = ConfigBundleVerifier.TryAccept(op1.BundleText, op1.SignatureBlock, Pins(), Fresh(game),
                TrustedUtcAnchor.Server(issued - ConfigBundleVerifier.MaxClockSkew));
            Assert.IsTrue(atSkew.Accepted, atSkew.Reason);
            var beyond = ConfigBundleVerifier.TryAccept(op1.BundleText, op1.SignatureBlock, Pins(), Fresh(game),
                TrustedUtcAnchor.Server(issued - ConfigBundleVerifier.MaxClockSkew - TimeSpan.FromTicks(1)));
            Assert.AreEqual(R.IssuedInFuture, beyond.Reason);
            Log(log, "issue", new[] { "atSkew=accepted", "beyondSkew=" + beyond.Reason });
            Finish("M24_006_05_EventPacksExpireAtTheirWindowAndFutureReleasesAreRejected", game, log, Golden.Expiry);
        }

        // ---------------- 06: owner kill switch ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_006_06_OwnerKillSwitchDisablesAFeatureUntilASignedReenable(string game)
        {
            var log = new StringBuilder();
            var p = Pipeline(game);
            var r1 = Accept(ToProd(p, Bundle(game, 1, "normal", true), 1), Fresh(game), 1.1);
            Assert.IsTrue(r1.Accepted, r1.Reason);
            var before = SeasonalAllowed(game, r1.Bundle, out var beforeWhy);
            Assert.IsTrue(before, beforeWhy);

            var unapproved = p.Promote(Bundle(game, 2, "normal", false), ConfigEnvironment.Dev, Author, null, At(2));
            Assert.IsTrue(unapproved.Succeeded, unapproved.Reason);
            Assert.IsTrue(p.Promote(Bundle(game, 2, "normal", false), ConfigEnvironment.Staging, Author, null, At(2)).Succeeded);
            var noOwner = p.Promote(Bundle(game, 2, "normal", false), ConfigEnvironment.Prod, Author, null, At(2));
            Assert.AreEqual(R.InsufficientApprovals, noOwner.Reason, "a Prod kill switch is owner-approved");
            var kill = p.Promote(Bundle(game, 2, "normal", false), ConfigEnvironment.Prod, Author, Owner, At(2));
            Assert.IsTrue(kill.Succeeded, kill.Reason);
            var r2 = Accept(kill, r1.State, 2.1, r1.Bundle.CanonicalText);
            Assert.IsTrue(r2.Accepted, r2.Reason);
            var killed = SeasonalAllowed(game, r2.Bundle, out var killedWhy);
            Assert.IsFalse(killed, "the kill switch must disable the feature");
            Assert.AreEqual("FeatureFlagDisabled", killedWhy);

            var reenable = Bundle(game, 3, "normal", true);
            var forged = Resign(kill.SignatureBlock, d =>
            {
                Assert.IsTrue(ConfigBundle.TryParse(reenable, out var b, out var why), why);
                d["bundleVersion"] = 3L;
                d["bundleSha256"] = b.Sha256;
                d["sequence"] = 99L;
            });
            var forgedResult = ConfigBundleVerifier.TryAccept(reenable, forged, Pins(), r2.State, At(2.2), r2.Bundle.CanonicalText);
            Assert.AreEqual(R.BadSignature, forgedResult.Reason, "an unsigned/forged re-enable never lifts the kill switch");
            Assert.AreEqual(r2.State.ToCanonical(), forgedResult.State.ToCanonical());
            Assert.IsFalse(SeasonalAllowed(game, r2.Bundle, out _), "still killed after the forged re-enable");

            var signedReenable = ToProd(p, reenable, 3);
            Assert.IsTrue(signedReenable.Succeeded, signedReenable.Reason);
            var r3 = Accept(signedReenable, r2.State, 3.1, r2.Bundle.CanonicalText);
            Assert.IsTrue(r3.Accepted, r3.Reason);
            Assert.IsTrue(SeasonalAllowed(game, r3.Bundle, out var afterWhy), afterWhy);
            Log(log, "kill", new[] { "before=" + before, "noOwner=" + noOwner.Reason, "killed=" + killedWhy,
                "forged=" + forgedResult.Reason, "reenabled=" + SeasonalAllowed(game, r3.Bundle, out _) });
            Finish("M24_006_06_OwnerKillSwitchDisablesAFeatureUntilASignedReenable", game, log, Golden.KillSwitch);
        }

        // ---------------- 07: fail-closed negatives ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_006_07_InvalidInputsFailClosed(string game)
        {
            var log = new StringBuilder();
            var p = Pipeline(game);
            var op1 = ToProd(p, Bundle(game, 1, "normal", true), 1);
            var outcomes = new List<string>
            {
                "noKeys=" + ConfigBundleVerifier.TryAccept(op1.BundleText, op1.SignatureBlock,
                    new ConfigTrustedKeys(new ConfigTrustedKey[0]), Fresh(game), At(1.1)).Reason,
                "noState=" + ConfigBundleVerifier.TryAccept(op1.BundleText, op1.SignatureBlock, Pins(), null, At(1.1)).Reason,
                "unknownField=" + ConfigBundleVerifier.TryAccept(WithField(op1.BundleText, "zzz"), op1.SignatureBlock,
                    Pins(), Fresh(game), At(1.1)).Reason,
                "unknownGameBundle=" + p.Promote(Bundle("Unknown_Title", 1, "normal", true), ConfigEnvironment.Dev, Author,
                    null, At(1)).Reason,
                "skipEnvironment=" + Pipeline(game).Promote(Bundle(game, 1, "normal", true), ConfigEnvironment.Prod, Author,
                    Owner, At(1)).Reason,
                "unanchoredPipeline=" + p.Promote(Bundle(game, 2, "normal", true), ConfigEnvironment.Dev, Author, null,
                    TrustedUtcAnchor.DeviceClock(T0)).Reason
            };
            var fails = new List<string>();
            void Expect<T>(TestDelegate action) where T : Exception =>
                fails.Add(typeof(T).Name + ":" + Assert.Throws<T>(action).Message.Replace("\r", string.Empty).Split('\n')[0]
                    .Split(new[] { " (Parameter" }, StringSplitOptions.None)[0].Trim());
            Expect<ArgumentException>(() => new RemoteReleaseState("Unknown_Title", RemotePlatform.Android, RemoteChannel.FamilyTest));
            Expect<ArgumentException>(() => new ConfigClientState(game, ConfigEnvironment.Prod, 1, 0, 0, null));
            Expect<ArgumentException>(() => PackManifest("Unknown_Title", 1, "v1", PackBytes("v1")));
            var other = ExpectedProfiles.First(x => x != game);
            Expect<InvalidOperationException>(() => RemoteReleasePlanner.Promote(EmptyPackState(game),
                StagePack(other, 1, "v1", PackBytes("v1"))));
            Expect<ArgumentNullException>(() => RemoteReleasePlanner.SelectOffline(null, null));
            Expect<InvalidOperationException>(() => Stage(game, PackManifest(game, 1, "v1", PackBytes("v1")), new byte[0],
                Files(PackBytes("v1"))));
            Assert.IsFalse(FeatureFlagGate.CanEnableFlag("Unknown_Title",
                FeatureFlagRecord.Create("Unknown_Title", LiveOpsFeature.SeasonalEvent, 1, true, true), FeatureFlagPolicy.Default,
                out var unknownWhy));
            outcomes.Add("flagUnknownGame=" + unknownWhy);
            CollectionAssert.AllItemsAreUnique(fails);
            Assert.AreEqual(6, fails.Count);
            CollectionAssert.AreEqual(new[]
            {
                "noKeys=" + R.NoTrustedKeys, "noState=" + R.ClientStateRequired, "unknownField=" + R.UnknownBundleField,
                "unknownGameBundle=" + R.UnknownGame, "skipEnvironment=" + R.NotInPreviousEnvironment,
                "unanchoredPipeline=" + R.TrustedTimeAnchorRequired, "flagUnknownGame=UnknownGame"
            }, outcomes);
            Log(log, "reasons", outcomes);
            Log(log, "throws", fails);
            Finish("M24_006_07_InvalidInputsFailClosed", game, log, Golden.FailClosed);
        }

        // ---------------- helpers ----------------

        private static string KeyId(ConfigEnvironment e) => "ops-m24-" + e.ToString().ToLowerInvariant();

        private static ConfigTrustedKeys Pins(string revoked = null) =>
            new ConfigTrustedKeys(Envs.Select(e => new ConfigTrustedKey(KeyId(e), e, PinKey[e])),
                revoked == null ? null : new[] { revoked });

        private static ConfigReleasePipeline Pipeline(string game) =>
            new ConfigReleasePipeline(game, Envs.Select(e => new ConfigReleaseSigner(e, KeyId(e), payload => EcdsaP256.Sign(SignKey[e], payload))),
                Pins());

        private static TrustedUtcAnchor At(double hours) => TrustedUtcAnchor.Server(T0.AddHours(hours));

        private static ConfigClientState Fresh(string game) => new ConfigClientState(game, ConfigEnvironment.Prod);

        private static string Bundle(string game, long version, string difficulty, bool seasonal) =>
            CanonicalJson.Serialize(new Dictionary<string, object>
            {
                ["format"] = ConfigBundle.Format,
                ["gameId"] = game,
                ["version"] = version,
                ["schemaVersion"] = 1L,
                ["remoteConfig"] = new Dictionary<string, object> { ["GameplayDifficulty"] = difficulty },
                ["featureFlags"] = new Dictionary<string, object> { ["SeasonalEvent"] = seasonal }
            });

        /// <summary>Dev -> Staging -> Prod with the owner approval; asserts the lower environments succeed.</summary>
        private static ConfigOperationResult ToProd(ConfigReleasePipeline p, string bundle, double hours, bool expectProd = true)
        {
            var dev = p.Promote(bundle, ConfigEnvironment.Dev, Author, null, At(hours));
            if (!expectProd && !dev.Succeeded) return dev;
            Assert.IsTrue(dev.Succeeded, dev.Reason);
            var staging = p.Promote(bundle, ConfigEnvironment.Staging, Author, null, At(hours));
            if (!expectProd && !staging.Succeeded) return staging;
            Assert.IsTrue(staging.Succeeded, staging.Reason);
            return p.Promote(bundle, ConfigEnvironment.Prod, Author, Owner, At(hours));
        }

        private static ConfigAcceptResult Accept(ConfigOperationResult op, ConfigClientState state, double hours, string current = null) =>
            ConfigBundleVerifier.TryAccept(op.BundleText, op.SignatureBlock, Pins(), state, At(hours), current);

        private static bool Flag(ConfigBundle bundle, string feature) =>
            (bool)((Dictionary<string, object>)((Dictionary<string, object>)CanonicalJson.Parse(bundle.CanonicalText))["featureFlags"])[feature];

        /// <summary>The client derives the flag only from the accepted signed bundle and asks FeatureFlagGate.</summary>
        private static bool SeasonalAllowed(string game, ConfigBundle accepted, out string reason) =>
            FeatureFlagGate.CanEnableFlag(game, FeatureFlagRecord.Create(game, LiveOpsFeature.SeasonalEvent, (int)accepted.Version,
                Flag(accepted, "SeasonalEvent"), true), FeatureFlagPolicy.Default, out reason);

        private static string WithField(string bundle, string field)
        {
            var d = Doc(bundle);
            d[field] = new Dictionary<string, object>();
            return CanonicalJson.Serialize(d);
        }

        private static Dictionary<string, object> Doc(string block) => (Dictionary<string, object>)CanonicalJson.Parse(block);

        private static string Mutate(string block, Action<Dictionary<string, object>> edit)
        {
            var d = Doc(block);
            edit(d);
            return CanonicalJson.Serialize(d);
        }

        /// <summary>Edits the record and signs it with a rogue (unpinned) key, keeping or replacing the key id.</summary>
        private static string Resign(string block, Action<Dictionary<string, object>> edit)
        {
            var d = Doc(block);
            edit(d);
            d.Remove("signature");
            var payload = Encoding.UTF8.GetBytes(CanonicalJson.Serialize(d));
            d["signature"] = Convert.ToBase64String(EcdsaP256.Sign(RogueKey, payload));
            return CanonicalJson.Serialize(d);
        }

        private static byte[] PackBytes(string tag) => Encoding.UTF8.GetBytes("{\"level\":1,\"pack\":\"" + tag + "\"}");

        private static Dictionary<string, byte[]> Files(byte[] bytes) => new Dictionary<string, byte[]> { ["levels/pack.json"] = bytes };

        private static RemoteContentManifest PackManifest(string game, long sequence, string release, byte[] payload,
            string path = "levels/pack.json") =>
            new RemoteContentManifest(game, RemotePlatform.Android, RemoteChannel.FamilyTest, release, PackKeyId,
                new EngineVersion(1, 0, 0), new EngineVersion(1, 2, 0), PackFrom, PackUntil,
                new[] { new RemoteContentEntry(path, RemoteContentKind.Json, payload.Length, RemoteContentSafety.Sha256(payload)) },
                sequence: sequence);

        private static RemotePublicSigningKey PackTrust(RSA signer, bool revoked = false)
        {
            var p = signer.ExportParameters(false);
            return new RemotePublicSigningKey(PackKeyId, p.Modulus, p.Exponent, 0, 100000, revoked);
        }

        private static byte[] Sign(RSA signer, RemoteContentManifest manifest) =>
            signer.SignData(manifest.CanonicalBytes(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        private static RemoteVerifiedRelease Stage(string game, RemoteContentManifest manifest, byte[] signature,
            IReadOnlyDictionary<string, byte[]> bytes, long now = PackNow, RemotePublicSigningKey trust = null) =>
            RemoteContentStager.VerifyComplete(manifest, signature, new[] { trust ?? PackTrust(PackSigner) }, game,
                RemotePlatform.Android, RemoteChannel.FamilyTest, Runtime, now, bytes);

        private static RemoteVerifiedRelease StagePack(string game, long sequence, string release, byte[] payload)
        {
            var manifest = PackManifest(game, sequence, release, payload);
            return Stage(game, manifest, Sign(PackSigner, manifest), Files(payload));
        }

        /// <summary>One client pack update: verify/stage, then promote. A rejection returns the unchanged state and the
        /// stager's or planner's first message line; success returns the promoted state and its status key.</summary>
        private static RemoteReleaseState ApplyPackUpdate(RemoteReleaseState state, Func<RemoteVerifiedRelease> stage,
            out string reason)
        {
            try
            {
                var plan = RemoteReleasePlanner.Promote(state, stage());
                reason = plan.StatusKey;
                return plan.Result;
            }
            catch (InvalidOperationException e)
            {
                reason = e.Message.Replace("\r", string.Empty).Split('\n')[0].Trim();
                return state;
            }
        }

        private static RemoteReleaseState EmptyPackState(string game) =>
            new RemoteReleaseState(game, RemotePlatform.Android, RemoteChannel.FamilyTest);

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
