using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Match3.Engine.Runtime;
using NUnit.Framework;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M11-007 rollback / ENG-M11-006 offline fallback: QA-found defect (LFX-M10-009 Engine drill). A newer signed
    // release that disables (or carries a signed correction for) a level the previous release still serves makes that
    // previous release known-bad. Recovery, offline bootstrap and durable restart must never fall back to it; without a
    // safe fallback the client uses the packaged starter (or fails closed), and the sequence high-water never drops.
    // Real engine types only (RSA-SHA256 manifests via RemoteContentStager / RemoteDownloadCoordinator, the real
    // RemoteDurableActivationHost in a test-owned temp sandbox). Keys are generated per run in memory.
    public sealed class RemoteContentFallbackKnownBadTests
    {
        private static readonly string[] Profiles =
            { "Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop" };

        private const string KeyId = "fallback-key-1";
        private const string OtherKeyId = "fallback-key-2";
        private const long Now = 2000;
        private static readonly EngineVersion Engine = new EngineVersion(1, 0, 0);
        private static readonly RSACryptoServiceProvider Signer = new RSACryptoServiceProvider(2048);
        private static readonly RSACryptoServiceProvider OtherSigner = new RSACryptoServiceProvider(2048);

        private string _sandbox;

        [SetUp]
        public void SetUp()
        {
            _sandbox = Path.Combine(Path.GetTempPath(), "match3-fallback-known-bad-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_sandbox);
        }

        [TearDown]
        public void TearDown()
        {
            if (_sandbox != null && Directory.Exists(_sandbox) &&
                Path.GetFileName(_sandbox).StartsWith("match3-fallback-known-bad-", StringComparison.Ordinal))
                Directory.Delete(_sandbox, recursive: true);
        }

        // ---------------- planner ----------------

        [TestCaseSource(nameof(Profiles))]
        public void Fallback_01_DisablingReleaseNeverRecoversToKnownBadRelease(string game)
        {
            var v1 = Release(game, 1, "v1", "bad-level-7");
            var v2 = Release(game, 2, "v2", "bad-level-7", Disable(game, "incident-7-disable", 7));
            var s = RemoteReleasePlanner.Promote(RemoteReleasePlanner.Promote(Empty(game), v1).Result, v2).Result;
            Assert.AreSame(v2, s.Active);
            Assert.IsNull(s.PreviousValid, "the release a later signed release disabled is not a valid fallback");
            Assert.AreEqual(2, s.HighestSequence);

            var recovered = RemoteReleasePlanner.RecoverFromInvalidActive(s, "v2");
            Assert.IsTrue(recovered.Applied);
            Assert.AreEqual("patch.restored_packaged_starter", recovered.StatusKey);
            Assert.IsNull(recovered.Result.Active, "recovery must not restore the known-bad v1");
            Assert.IsNull(recovered.Result.PreviousValid);
            Assert.AreEqual(2, recovered.Result.HighestSequence, "recovery never lowers the high-water");

            var starter = Release(game, 1, "starter", "starter");
            Assert.AreSame(starter, RemoteReleasePlanner.SelectOffline(recovered.Result, starter));
            Assert.AreSame(v2, RemoteReleasePlanner.SelectOffline(s, starter));
            Assert.Throws<InvalidOperationException>(() => RemoteReleasePlanner.SelectOffline(recovered.Result, null),
                "no starter: fail closed, never the known-bad release");

            Assert.Throws<InvalidOperationException>(() => RemoteReleasePlanner.Promote(recovered.Result, v1), "no downgrade");
            Assert.Throws<InvalidOperationException>(() => RemoteReleasePlanner.Promote(recovered.Result, v2), "no sequence reuse");
            var v3 = Release(game, 3, "v3", "fixed-level-7", Disable(game, "incident-7-disable", 7));
            var fixedPlan = RemoteReleasePlanner.Promote(recovered.Result, v3);
            Assert.IsTrue(fixedPlan.Applied);
            Assert.AreEqual(3, fixedPlan.Result.HighestSequence);
        }

        [TestCaseSource(nameof(Profiles))]
        public void Fallback_02_ReplacementCarryingSignedLevelCorrectionDropsBadFallback(string game)
        {
            var v1 = Release(game, 1, "v1", "bad-level-7");
            var v2 = Release(game, 2, "v2", "fixed-level-7", Correct(game, "incident-7-fix", 7));
            var s = RemoteReleasePlanner.Promote(RemoteReleasePlanner.Promote(Empty(game), v1).Result, v2).Result;
            Assert.IsNull(s.PreviousValid, "a signed level correction marks the uncorrected release as known-bad");
            var recovered = RemoteReleasePlanner.RecoverFromInvalidActive(s, "v2");
            Assert.IsNull(recovered.Result.Active);
            Assert.AreEqual("patch.restored_packaged_starter", recovered.StatusKey);
        }

        [TestCaseSource(nameof(Profiles))]
        public void Fallback_03_SafeFallbacksAreKept(string game)
        {
            var empty = Empty(game);
            // Plain content update: last-known-good retained (unchanged M11-007 behaviour).
            var a1 = Release(game, 1, "a1", "a1");
            var a2 = Release(game, 2, "a2", "a2");
            Assert.AreSame(a1, RemoteReleasePlanner.Promote(RemoteReleasePlanner.Promote(empty, a1).Result, a2).Result.PreviousValid);
            // The disabling release carried forward: the fallback also hides level 7.
            var b2 = Release(game, 2, "b2", "b2", Disable(game, "incident-7-disable", 7));
            var b3 = Release(game, 3, "b3", "b3", Disable(game, "incident-7-disable", 7));
            var sb = RemoteReleasePlanner.Promote(new RemoteReleaseState(game, RemotePlatform.Android,
                RemoteChannel.FamilyTest, b2, null, 2), b3).Result;
            Assert.AreSame(b2, sb.PreviousValid);
            Assert.AreSame(b2, RemoteReleasePlanner.RecoverFromInvalidActive(sb, "b3").Result.Active);
            // Re-enable after a fix: the fallback that still hides level 7 is safe.
            var c3 = Release(game, 3, "c3", "c3", Correct(game, "incident-7-fix", 7));
            Assert.AreSame(b2, RemoteReleasePlanner.Promote(new RemoteReleaseState(game, RemotePlatform.Android,
                RemoteChannel.FamilyTest, b2, null, 2), c3).Result.PreviousValid);
            // The same signed correction already present in the fallback.
            var d2 = Release(game, 2, "d2", "d2", Correct(game, "incident-7-fix", 7));
            var d3 = Release(game, 3, "d3", "d3", Correct(game, "incident-7-fix", 7));
            Assert.AreSame(d2, RemoteReleasePlanner.Promote(new RemoteReleaseState(game, RemotePlatform.Android,
                RemoteChannel.FamilyTest, d2, null, 2), d3).Result.PreviousValid);
            // A newly enabled event is not a correction of the fallback.
            var e2 = Release(game, 2, "e2", "e2", new SignedRemoteMetaCommand(game, "season-1-on", RemoteMetaKind.Event, "season.1", true));
            Assert.AreSame(a1, RemoteReleasePlanner.Promote(RemoteReleasePlanner.Promote(empty, a1).Result, e2).Result.PreviousValid);
        }

        [TestCaseSource(nameof(Profiles))]
        public void Fallback_04_AnySignedDisableOutranksTheFallback(string game)
        {
            var a1 = Release(game, 1, "a1", "a1");
            var offerOff = Release(game, 2, "o2", "o2", new SignedRemoteMetaCommand(game, "offer-1-off", RemoteMetaKind.Offer, "offer.1", false));
            Assert.IsNull(RemoteReleasePlanner.Promote(RemoteReleasePlanner.Promote(Empty(game), a1).Result, offerOff).Result.PreviousValid);
            // A different level disabled earlier does not make the fallback safe for level 7.
            var other = Release(game, 1, "x1", "x1", Disable(game, "incident-8-disable", 8));
            var x2 = Release(game, 2, "x2", "x2", Disable(game, "incident-8-disable", 8), Disable(game, "incident-7-disable", 7));
            Assert.IsNull(RemoteReleasePlanner.Promote(RemoteReleasePlanner.Promote(Empty(game), other).Result, x2).Result.PreviousValid);
        }

        [TestCaseSource(nameof(Profiles))]
        public void Fallback_05_StateFromAnyCallerNeverCarriesKnownBadFallback(string game)
        {
            // Platform hosts (durable restore, demo session host) build RemoteReleaseState directly.
            var v1 = Release(game, 1, "v1", "bad-level-7");
            var v2 = Release(game, 2, "v2", "bad-level-7", Disable(game, "incident-7-disable", 7));
            var direct = new RemoteReleaseState(game, RemotePlatform.Android, RemoteChannel.FamilyTest, v2, v1, 2);
            Assert.IsNull(direct.PreviousValid);
            Assert.AreEqual(2, direct.HighestSequence);
            // Offline bootstrap: the active release no longer verifies (its key left the trust set); the bootstrap
            // must use the packaged starter, not the known-bad v1.
            var v2Other = Release(game, 2, "v2", "bad-level-7", OtherSigner, OtherKeyId, Disable(game, "incident-7-disable", 7));
            var state = new RemoteReleaseState(game, RemotePlatform.Android, RemoteChannel.FamilyTest, v2Other, v1, 2);
            var starterManifest = Manifest(game, 1, "starter", Bytes("starter"), KeyId);
            var starter = new RemotePackagedStarter(starterManifest.CanonicalBytes(), Sign(Signer, starterManifest),
                new Dictionary<string, byte[]> { ["levels/pack.json"] = Bytes("starter") });
            var chosen = RemoteOfflineBootstrap.Select(state, starter, new[] { Trust(Signer, KeyId) }, Engine, Now);
            Assert.AreEqual("starter", chosen.Manifest.ReleaseId);
        }

        // ---------------- durable host ----------------

        [Test]
        public async Task Fallback_06_DurableRestartNeverResurrectsKnownBadRelease()
        {
            const string game = "Coral_Rescue";
            var trust = new[] { Trust(Signer, KeyId) };
            var host = Host(game);
            Assert.IsNull(host.Restore(trust, Engine, Now).Active);
            var p1 = await Package(game, 1, "bad-level-7");
            var first = await RemoteActivationCoordinator.ApplyAsync(Empty(game), p1, host, CancellationToken.None);
            var p2 = await Package(game, 2, "bad-level-7", Disable(game, "incident-7-disable", 7));
            var second = await RemoteActivationCoordinator.ApplyAsync(first.State, p2, host, CancellationToken.None);
            Assert.IsTrue(second.Activated);
            Assert.IsNull(second.State.PreviousValid);
            Assert.AreEqual(p2.Verified.SignedEnvelopeDigest + "|2|\n", ActivePointerText(),
                "the commit itself persists no known-bad fallback (before any restore runs)");
            var restarted = Host(game).Restore(trust, Engine, Now);
            Assert.AreEqual("fb-2", restarted.Active.Manifest.ReleaseId);
            Assert.IsNull(restarted.PreviousValid, "restart must not rebuild the known-bad fallback");
            Assert.That(ActivePointerText(), Does.EndWith("|\n"), "the persisted pointer keeps no known-bad fallback");

            CorruptPayload("release-2-");
            Assert.Throws<InvalidOperationException>(() => Host(game).Restore(trust, Engine, Now),
                "with no safe fallback the durable host fails closed (caller uses the packaged starter)");
            Assert.That(ActivePointerText(), Does.StartWith(p2.Verified.SignedEnvelopeDigest + "|2|"),
                "the high-water and active identity are not rewritten to the known-bad release");
        }

        [Test]
        public async Task Fallback_07_DurableRestoreHealsLegacyPointerToKnownBadRelease()
        {
            const string game = "Coral_Rescue";
            var trust = new[] { Trust(Signer, KeyId) };
            var host = Host(game);
            var p1 = await Package(game, 1, "bad-level-7");
            var first = await RemoteActivationCoordinator.ApplyAsync(Empty(game), p1, host, CancellationToken.None);
            var p2 = await Package(game, 2, "bad-level-7", Disable(game, "incident-7-disable", 7));
            await RemoteActivationCoordinator.ApplyAsync(first.State, p2, host, CancellationToken.None);
            // A pointer written before this fix still names v1 as the fallback (test-owned sandbox file only).
            File.WriteAllText(ActivePointerPath(), p2.Verified.SignedEnvelopeDigest + "|2|" + p1.Verified.SignedEnvelopeDigest + "\n");
            var restored = Host(game).Restore(trust, Engine, Now);
            Assert.AreEqual("fb-2", restored.Active.Manifest.ReleaseId);
            Assert.IsNull(restored.PreviousValid);
            Assert.That(ActivePointerText(), Does.EndWith("|\n"), "restore rewrites the legacy pointer without the known-bad fallback");
            CorruptPayload("release-2-");
            Assert.Throws<InvalidOperationException>(() => Host(game).Restore(trust, Engine, Now));
        }

        [Test]
        public async Task Fallback_08_DurableSafeFallbackStillRecoversCorruption()
        {
            const string game = "Coral_Rescue";
            var trust = new[] { Trust(Signer, KeyId) };
            var host = Host(game);
            var p1 = await Package(game, 1, "good");
            var first = await RemoteActivationCoordinator.ApplyAsync(Empty(game), p1, host, CancellationToken.None);
            var p2 = await Package(game, 2, "good-2");
            await RemoteActivationCoordinator.ApplyAsync(first.State, p2, host, CancellationToken.None);
            CorruptPayload("release-2-");
            var rolledBack = Host(game).Restore(trust, Engine, Now);
            Assert.AreEqual("fb-1", rolledBack.Active.Manifest.ReleaseId);
            Assert.AreEqual(2, rolledBack.HighestSequence);
        }

        // ---------------- helpers ----------------

        private static SignedRemoteMetaCommand Disable(string game, string receipt, int level) =>
            new SignedRemoteMetaCommand(game, receipt, RemoteMetaKind.DisabledLevel, "level." + level, false);

        private static SignedRemoteMetaCommand Correct(string game, string receipt, int level) =>
            new SignedRemoteMetaCommand(game, receipt, RemoteMetaKind.DisabledLevel, "level." + level, true);

        private static RemoteReleaseState Empty(string game) =>
            new RemoteReleaseState(game, RemotePlatform.Android, RemoteChannel.FamilyTest);

        private static byte[] Bytes(string tag) => Encoding.UTF8.GetBytes("{\"level\":7,\"pack\":\"" + tag + "\"}");

        private static RemoteContentManifest Manifest(string game, long sequence, string release, byte[] payload,
            string keyId, params SignedRemoteMetaCommand[] meta) =>
            new RemoteContentManifest(game, RemotePlatform.Android, RemoteChannel.FamilyTest, release, keyId,
                new EngineVersion(1, 0, 0), new EngineVersion(1, 2, 0), 1000, 9000,
                new[] { new RemoteContentEntry("levels/pack.json", RemoteContentKind.Json, payload.Length,
                    RemoteContentSafety.Sha256(payload)) }, sequence: sequence, metaCommands: meta);

        private static RemoteVerifiedRelease Release(string game, long sequence, string release, string tag,
            params SignedRemoteMetaCommand[] meta) => Release(game, sequence, release, tag, Signer, KeyId, meta);

        private static RemoteVerifiedRelease Release(string game, long sequence, string release, string tag,
            RSA signer, string keyId, params SignedRemoteMetaCommand[] meta)
        {
            var payload = Bytes(tag);
            var manifest = Manifest(game, sequence, release, payload, keyId, meta);
            return RemoteContentStager.VerifyComplete(manifest, Sign(signer, manifest), new[] { Trust(signer, keyId) },
                game, RemotePlatform.Android, RemoteChannel.FamilyTest, Engine, Now,
                new Dictionary<string, byte[]> { ["levels/pack.json"] = payload });
        }

        private static RemotePublicSigningKey Trust(RSA signer, string keyId)
        {
            var p = signer.ExportParameters(false);
            return new RemotePublicSigningKey(keyId, p.Modulus, p.Exponent, 0, 100000);
        }

        private static byte[] Sign(RSA signer, RemoteContentManifest manifest) =>
            signer.SignData(manifest.CanonicalBytes(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        private sealed class MemoryRead : IRemoteReadTransport
        {
            private readonly byte[] _bytes;
            public MemoryRead(byte[] bytes) { _bytes = bytes; }
            public Task<RemoteReadResponse> FetchAsync(Uri url, long maximumBytes, CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (_bytes.LongLength > maximumBytes) throw new InvalidOperationException("Too many source bytes.");
                return Task.FromResult(new RemoteReadResponse(200, _bytes));
            }
        }

        private static Task<RemoteFetchedPackage> Package(string game, long sequence, string tag,
            params SignedRemoteMetaCommand[] meta)
        {
            var payload = Bytes(tag);
            var manifest = Manifest(game, sequence, "fb-" + sequence, payload, KeyId, meta);
            return RemoteDownloadCoordinator.FetchStageAsync(manifest, Sign(Signer, manifest), new[] { Trust(Signer, KeyId) },
                new RemoteReadOrigin("https://cdn.example.com/public/"), new MemoryRead(payload), game,
                RemotePlatform.Android, RemoteChannel.FamilyTest, Engine, Now, CancellationToken.None);
        }

        private RemoteDurableActivationHost Host(string game) =>
            new RemoteDurableActivationHost(_sandbox, game, RemotePlatform.Android, RemoteChannel.FamilyTest);

        private string ActivePointerPath() =>
            Directory.GetFiles(_sandbox, "active.pointer", SearchOption.AllDirectories).Single();

        private string ActivePointerText() => File.ReadAllText(ActivePointerPath());

        private void CorruptPayload(string releasePrefix)
        {
            // Corrupts only this test-owned, signed fixture inside the temp sandbox.
            var body = Directory.GetFiles(_sandbox, "pack.json", SearchOption.AllDirectories)
                .Single(x => x.Contains(releasePrefix));
            File.WriteAllBytes(body, Encoding.UTF8.GetBytes("{\"level\":999}"));
        }
    }
}
