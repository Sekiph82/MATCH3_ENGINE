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
using R = Match3.Engine.Runtime.Identity.ProgressMergeReasons;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M24-005 account and cloud consistency matrix (IMPLEMENTED_PARTIAL; acceptance still needs the real Cloudflare
    // backend, real devices, redacted Drive evidence and independent read-only QA).
    //
    // One end-to-end chain runs per real GameProfileCatalog ID, built only from shipped engine runtime types:
    //   guest (GuestIdentity/GuestIdentityStore) -> offline play (UnlockPlanner, CollectionPlanner, RewardLedger,
    //   SaveSnapshotGate/SaveRevisionLog) -> queued save diffs (M17-007 OfflineQueueGate/OfflineQueue) -> reconnect and
    //   idempotent replay (TransactionIdempotencyGate/IdempotencyLedger, then the attempt/earn/ledger-key dedup of the
    //   planners and RewardLedger) -> reinstall and device switch (M17-009 DeviceMigrationGate/MigrationAuditLog,
    //   AccountLinkGate/LinkAuditLog, restore through ProgressSaveState.TryParse + RewardLedger.FromSnapshot) -> sync
    //   conflict (ProgressMergeGate.TryAutoMerge: merged, or ManualRequired with nothing applied) -> export and deletion
    //   (M17-008 DeletionFlowGate/DeletionAuditLog, DataExportRetentionGate/DataRetentionLog).
    // TEST-SIDE stand-ins, not engine runtime: the cloud store (Server), the deletion executor (Delete), the queued diff
    // payloads (OfflineEntry carries no payload), diff application (ApplyDiff), the sync commit and revision bookkeeping
    // (Server.Sync) and the entitlement classification of a diff (SaveDiff.Entitlement). The engine has no runtime deletion
    // executor and no persistence; "no remnants" means this test's own purge, read back through the runtime stores'
    // Count/HasEntry/TryGet/IsRecorded. Those stores only offer all-or-nothing Clear() (case 07). There is no network, no
    // backend and no SDK. The shipped CloudSavePolicy.Default keeps cloud write disabled;
    // the chain uses a test-only provisioned CloudSavePolicy and records the shipped refusal. No runtime policy value is
    // changed. Store restore and the authoritative premium balance are excluded (monetization-adjacent, on hold): premium,
    // iap and ad_ssv grants are only shown to stay ManualRequired (PremiumReconciliationOnHold) and to be refused by the
    // offline queue (EntitlementQueueDisabled). Wonder_Pop is assert-only: every account/cloud path must refuse it and
    // its merge must stay prohibited, so its digests are pinned separately; the four other profiles must produce one
    // identical digest per case. Each passing case ends with Assert.Pass(receipt) (schema M24A1: the M24R4/M17R1 source
    // facts plus inv=); Tools/AssertM24AccountConsistencyTests.py fails closed on the receipts.
    public sealed class AccountCloudConsistencyMatrixTests
    {
        public const string ReceiptSchema = "M24A1";
        private const string WonderPop = "Wonder_Pop";
        private const string Player = "player-m24a";
        private const string Account = "account-m24a";
        private const string GuestKey = "guest-key-device-a";
        private static readonly string[] ExpectedProfiles =
            { "Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop" };

        // [eligible, Wonder_Pop] digests per case.
        private static class Golden
        {
            public const string SharedStores = "fd9da11195874db2917272d0dc051ff9c54860d81e0993f728ff5aac1a7d9b6c";
            public static readonly string[] DeletionGateAgreement =
                { "d9933cce5f800ebddfd84377c7a7d3d0915efd78108eed92b04e198d2f7c5a75", "5be04c38acdd360b9ab10e629607c5cb4806eefcb2b826c30b1f684b622bd312" };
            public const string Coverage = "6cba37447cbe19af1d026ec7bf6583e8bd0bcc9db104436ccae8acfbd5e836d1";
            public static readonly string[] OfflineQueueReplay =
                { "599ce50c1996bb2c1da7730a0bd1d08a66e44c312b65f89650fb5c39966bd497", "471700326bebbcf2a6c164ce8cb86a5ad7d5eaf215580ad6fc4855ea7e199447" };
            public static readonly string[] Reinstall =
                { "89b4e63a16ed5225282256d568c2a66aad04837c0bec48415d2b30b05737968c", "c8b463f53cef7c771564d7b5944ba8e003da6b2776a6ddd4595c316a7314b954" };
            public static readonly string[] DeviceSwitchConflict =
                { "d924af0465f4d7f746b4e1bfefed14d0c1914d7d6cbe4f19c8ef19ff68ae3ba5", "a2bfb06db140395f7641fd3f3e260da5d8df33677fda2b531f8eb1003feca1d4" };
            public static readonly string[] PremiumOnHold =
                { "12ca33484d8eaa90473a3756fdedbc16ebe6e0b621674166d50a49c398d22941", "cd60933dd5ff96d3941ffe36ebaf5308b83e6eab3ef229f8a67bf66c3058dd38" };
            public static readonly string[] ExportDeletion =
                { "8f5acd0fa1482bc453882f19b1e50b633249c1fd1c1eff1d8dc457e491bcdfd8", "b6c8daafaa1c85e5b7899fdf3baacaf8bc4c2afe495e1cac96cba248111d353e" };
            public static readonly string[] EndToEnd =
                { "17380564dbf96a8a928a75115be0f723c7d11b17b89a5d141bf3766a2373712d", "259b9cacd38c4909848ea71493e89d2b5ed3c69d1a35fb63f88f275f5002827d" };
        }

        private static readonly DateTime T0 = new DateTime(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc);
        private static readonly StarThresholds Thresholds = new StarThresholds(100, 200, 300);
        private static readonly CloudSavePolicy TestCloud =
            new CloudSavePolicy(true, true, "M24-005 test-only in-memory cloud; Cloudflare backend NOT_VERIFIED");

        private static IEnumerable<string> Profiles => GameProfileCatalog.Ids;

        // ---------------- 00: coverage and shipped policies ----------------

        [Test]
        public void M24_005_00_MatrixCoversFiveProfilesAndShippedPoliciesAreUnchanged()
        {
            CollectionAssert.AreEquivalent(ExpectedProfiles, GameProfileCatalog.Ids.ToArray());
            var cloud = CloudSavePolicy.Default;
            var queue = OfflineQueuePolicy.Default;
            var migration = MigrationPolicy.Default;
            var deletion = DeletionPolicy.Default;
            var retention = DataRetentionPolicy.Default;
            var link = AccountLinkPolicy.Default;
            var schema = SaveSchemaPolicy.Default;
            Assert.IsFalse(cloud.AllowCloudWrite, "shipped cloud write stays disabled until a backend is provisioned");
            Assert.IsTrue(cloud.RequireTokenValidation);
            Assert.AreEqual(100, queue.MaxQueueDepth);
            Assert.IsFalse(queue.AllowEntitlementQueue, "entitlements are never queued offline");
            Assert.IsTrue(migration.RequireCloudVerification);
            Assert.IsFalse(migration.AllowLocalFallback);
            Assert.IsTrue(deletion.RequireExplicitConfirmation);
            Assert.IsFalse(deletion.AllowSilentDelete);
            Assert.IsTrue(retention.EnforceRetentionSchedule);
            Assert.IsTrue(retention.HonorDeletionRequests);
            Assert.IsTrue(IdempotencyPolicy.Default.RejectDuplicates);
            Assert.IsTrue(link.RequireUserWarning);
            Assert.IsFalse(link.AllowOverwrite);
            Assert.IsTrue(schema.EntitlementsServerOnly);
            Assert.AreEqual(1, ProgressSaveState.SupportedSchemaVersion);
            Assert.AreEqual(TimeSpan.FromMinutes(5), ProgressMergeGate.MaxClockSkew);
            Assert.IsTrue(AnonymousIdentityGate.RequiresGuestMode(IdentityPolicy.Default), "guest-first identity");
            var log = new StringBuilder();
            Log(log, "profiles", ExpectedProfiles);
            Log(log, "cloud", new[] { cloud.AllowCloudWrite + "/" + cloud.RequireTokenValidation });
            Log(log, "queue", new[] { queue.MaxQueueDepth + "/" + queue.AllowEntitlementQueue });
            Log(log, "migration", new[] { migration.RequireCloudVerification + "/" + migration.AllowLocalFallback });
            Log(log, "deletion", new[] { deletion.RequireExplicitConfirmation + "/" + deletion.AllowSilentDelete });
            Log(log, "retention", new[] { retention.EnforceRetentionSchedule + "/" + retention.HonorDeletionRequests });
            Log(log, "link", new[] { link.RequireUserWarning + "/" + link.AllowOverwrite });
            Log(log, "schema", new[] { schema.CurrentSchemaVersion + "/" + schema.EntitlementsServerOnly });
            Log(log, "excluded", new[] { "store_restore=ON_HOLD", "authoritative_premium_balance=ON_HOLD" });
            Finish("M24_005_00_MatrixCoversFiveProfilesAndShippedPoliciesAreUnchanged", "ALL", log, Golden.Coverage,
                "profiles=5,policies=shipped,store_restore=ON_HOLD,premium_balance=ON_HOLD");
        }

        // ---------------- 01: guest offline play, queue, reconnect, idempotent replay ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_005_01_GuestOfflinePlayIsQueuedAndReplayedExactlyOnce(string game)
        {
            var ch = Chain.Execute(game);
            var log = new StringBuilder();
            string inv;
            if (game == WonderPop)
            {
                Assert.AreEqual("WonderPopSaveProhibited", ch.WpSave);
                Assert.AreEqual("WonderPopQueueProhibited", ch.WpQueue);
                Assert.AreEqual("WonderPopQueueProhibited", ch.WpEntitlementQueue);
                Assert.AreEqual("WonderPopCloudWriteProhibited/WonderPopCloudWriteProhibited", ch.WpCloud);
                Assert.AreEqual("WonderPopTransactionProhibited", ch.WpTransaction);
                Assert.AreEqual(0, ch.WpQueueDepth, "nothing is queued for Wonder_Pop");
                Assert.AreEqual(0, ch.WpServerDocs, "nothing reaches the cloud for Wonder_Pop");
                Assert.AreEqual(0, ch.WpLocalRevision, "Wonder_Pop local save is refused; the document is not advanced");
                Log(log, "wp", new[] { ch.WpSave, ch.WpQueue, ch.WpEntitlementQueue, ch.WpCloud, ch.WpTransaction,
                    "depth=" + ch.WpQueueDepth, "docs=" + ch.WpServerDocs, "rev=" + ch.WpLocalRevision });
                Log(log, "play", ch.WpPlay);
                inv = "queued=0,cloud_docs=0,wp=prohibited";
            }
            else
            {
                CollectionAssert.AreEqual(new[] { "win=applied,grant=Applied;queue=queued", "win=applied,grant=Applied;queue=queued",
                    "earn=applied;queue=queued", "sync=queued" }, ch.Play1);
                Assert.AreEqual("EntitlementQueueDisabled", ch.Entitlement1, "entitlement diffs are never queued");
                Assert.AreEqual(4, ch.QueueDepthBeforeReconnect);
                Assert.AreEqual(3, ch.LocalRevisionBeforeReconnect);
                CollectionAssert.AreEqual(new[]
                {
                    "cloud=CloudWriteDisabled/Eligible",
                    "tx-a-1:tx=new;win=applied,grant=Applied",
                    "tx-a-2:tx=new;win=applied,grant=Applied",
                    "tx-a-3:tx=new;earn=applied",
                    "sync=merged"
                }, ch.Reconnect1);
                Assert.AreEqual(0, ch.QueueDepthAfterReconnect, "the queue is drained");
                CollectionAssert.AreEqual(new[] { "tx=Duplicate", "tx=Duplicate", "tx=Duplicate" }, ch.Retry,
                    "a network retry of the drained batch is refused by the transaction ledger");
                CollectionAssert.AreEqual(new[] { "win=seen,grant=Duplicate", "win=seen,grant=Duplicate", "earn=seen" }, ch.Direct,
                    "even past the transaction ledger, attempt/earn/ledger-key dedup applies nothing twice");
                Assert.AreEqual(ch.CloudAfterSync1, ch.CloudAfterRetry, "replays change no byte of the cloud document");
                var s = Parse(ch.CloudAfterSync1);
                var l = LedgerOf(s);
                Assert.AreEqual(70, l.Balance(CurrencyType.Coins), "20 + 50, each first clear once");
                Assert.AreEqual(2, l.Count);
                CollectionAssert.AreEqual(new[] { "a1", "a2" }, s.Unlocks.ProcessedAttemptIds.ToArray());
                CollectionAssert.AreEquivalent(new[] { "L1", "L2", "L3", "L4" }, s.Unlocks.UnlockedLevelIds.ToArray());
                CollectionAssert.AreEqual(new[] { "e1" }, s.Collection.ProcessedEarnIds.ToArray());
                Assert.AreEqual(ch.CloudAfterSync1, ch.LocalAfterSync1, "the device adopts the committed sync point");
                Assert.AreEqual(4, s.Revision);
                Assert.AreEqual(4, s.BaseRevision);
                Log(log, "play", ch.Play1.Concat(new[] { "entitlement=" + ch.Entitlement1 }));
                Log(log, "reconnect", ch.Reconnect1);
                Log(log, "retry", ch.Retry);
                Log(log, "direct", ch.Direct);
                Log(log, "cloud", Summary(s));
                inv = "queued=4,replayed=3,retry_duplicates=3,direct_duplicates=3,coins=70,grants=2,double_grant=0";
            }
            Finish("M24_005_01_GuestOfflinePlayIsQueuedAndReplayedExactlyOnce", game, log, Pick(Golden.OfflineQueueReplay, game), inv);
        }

        // ---------------- 02: reinstall restores exactly the cloud-verified state ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_005_02_ReinstallRestoresTheCloudVerifiedStateOnly(string game)
        {
            var ch = Chain.Execute(game);
            var log = new StringBuilder();
            string inv;
            if (game == WonderPop)
            {
                Assert.AreEqual("WonderPopMigrationProhibited", ch.WpMigration);
                Log(log, "wp", new[] { ch.WpMigration });
                inv = "restore=prohibited,wp=prohibited";
            }
            else
            {
                Assert.AreEqual("migrate=Eligible;cloud_verification=True;local_fallback=False;reinstall=True", ch.ReinstallGate);
                Assert.AreEqual(ch.CloudAfterRetry, ch.RestoredA2, "reinstall restores the cloud document byte for byte");
                Assert.AreEqual(ch.CloudAfterRetry, ch.LocalA2AtRestore);
                Assert.AreEqual(1, ch.UnsyncedQueuedBeforeUninstall, "one diff was queued but never reached the cloud");
                Assert.IsFalse(Parse(ch.RestoredA2).Unlocks.ProcessedAttemptIds.Contains("a3-unsynced"),
                    "the OfflineQueue is device-local and in-memory: a diff not synced before uninstall is not restorable");
                CollectionAssert.AreEqual(new[]
                {
                    "doc-trailing-space=" + R.NonCanonicalState,
                    "doc-unknown-field=" + R.UnknownField,
                    "doc-schema-version-2=" + R.SchemaVersionMismatch,
                    "ledger-amount-tampered=" + RewardLedgerReasons.IntegrityMismatch
                }, ch.RestoreNegatives, "a tampered cloud copy is refused; nothing is restored from it: " + string.Join(";", ch.RestoreNegatives));
                Assert.AreEqual(1, ch.MigrationAuditCount);
                Log(log, "gate", new[] { ch.ReinstallGate });
                Log(log, "restored", Summary(Parse(ch.RestoredA2)));
                Log(log, "unsynced", new[] { "queued=" + ch.UnsyncedQueuedBeforeUninstall, "restored=false" });
                Log(log, "negatives", ch.RestoreNegatives);
                inv = "restore=cloud_exact,lost_synced=0,unsynced_before_uninstall=device_local_not_restorable,tamper_refused=4";
            }
            Finish("M24_005_02_ReinstallRestoresTheCloudVerifiedStateOnly", game, log, Pick(Golden.Reinstall, game), inv);
        }

        // ---------------- 03: device switch, divergence and sync conflict ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_005_03_DeviceSwitchConflictsMergeOrStayManualWithoutLossOrDoubleGrant(string game)
        {
            var ch = Chain.Execute(game);
            var log = new StringBuilder();
            string inv;
            if (game == WonderPop)
            {
                Assert.AreEqual("WonderPopLinkProhibited", ch.WpLink);
                Assert.AreEqual(MergeStrategy.ManualRequired, ch.WpMerge.Strategy);
                Assert.AreEqual("WonderPopMergeProhibited", ch.WpMerge.Reason);
                Assert.IsFalse(ch.WpMerge.Merged);
                Assert.IsNull(ch.WpMerge.Result);
                Log(log, "wp", new[] { ch.WpLink, ch.WpMerge.Strategy + ":" + ch.WpMerge.Reason });
                inv = "merge=WonderPopMergeProhibited,wp=prohibited";
            }
            else
            {
                Assert.AreEqual("link=Eligible;warn=True", ch.LinkGate);
                Assert.AreEqual(1, ch.LinkAuditCount);
                // (i) queue replay + document merge from two devices agree.
                CollectionAssert.AreEqual(new[] { "cloud=CloudWriteDisabled/Eligible", "tx-a2-1:tx=new;win=applied,grant=Applied", "sync=merged" },
                    ch.ReconnectA2);
                CollectionAssert.AreEqual(new[]
                {
                    "cloud=CloudWriteDisabled/Eligible",
                    "tx-b-1:tx=new;win=applied,grant=Applied",
                    "tx-b-2:tx=new;win=applied",
                    "tx-b-3:tx=new;earn=applied",
                    "sync=merged"
                }, ch.ReconnectB);
                var main = Parse(ch.CloudFinal);
                AssertFinal(main);
                Assert.AreEqual(Content(ch.MergeBResult), Content(Parse(ch.CloudBeforeBSync)),
                    "the document merge adds nothing the action replay had not already applied");
                // (ii) the queue was lost (app restart; OfflineQueue is in-memory): the document merge alone brings it in.
                CollectionAssert.AreEqual(new[] { "cloud=CloudWriteDisabled/Eligible", "sync=merged" }, ch.ReconnectB2);
                var docOnly = Parse(ch.CloudDocOnly);
                CollectionAssert.AreEquivalent(new[] { "a1", "a2", "a3r", "b2-a4", "b2-a5" }, docOnly.Unlocks.ProcessedAttemptIds.ToArray());
                Assert.AreEqual(3, docOnly.Unlocks.HighestStars["L2"]);
                Assert.AreEqual(1, docOnly.Unlocks.HighestStars["L4"]);
                CollectionAssert.AreEquivalent(new[] { "e1", "b2-e2" }, docOnly.Collection.ProcessedEarnIds.ToArray());
                Assert.AreEqual(140, LedgerOf(docOnly).Balance(CurrencyType.Coins), "20 + 50 + 40 + 30, each once");
                Assert.AreEqual(4, LedgerOf(docOnly).Count);
                // (iii) the same first clear on two devices at different times: replay grants once, the document merge
                // refuses to pick a grant time (ManualRequired, nothing applied) and keeping the cloud loses nothing.
                CollectionAssert.AreEqual(new[]
                {
                    "cloud=CloudWriteDisabled/Eligible",
                    "tx-b3-1:tx=new;win=applied,grant=Duplicate",
                    "tx-b3-2:tx=new;earn=applied",
                    "sync=ManualRequired:" + R.GrantTimeConflict
                }, ch.ReconnectB3);
                Assert.AreEqual(ch.CloudConflictBeforeSync, ch.CloudConflictAfterSync, "ManualRequired applies nothing");
                var conflict = Parse(ch.CloudConflictAfterSync);
                Assert.AreEqual(110, LedgerOf(conflict).Balance(CurrencyType.Coins), "20 + 50 + 40: the L3 first clear once");
                Assert.AreEqual(3, LedgerOf(conflict).Count);
                CollectionAssert.AreEquivalent(new[] { "a1", "a2", "a3r", "b3-a3" }, conflict.Unlocks.ProcessedAttemptIds.ToArray());
                CollectionAssert.AreEquivalent(new[] { "e1", "b3-e2" }, conflict.Collection.ProcessedEarnIds.ToArray());
                Assert.AreEqual(ch.CloudConflictAfterSync, ch.LocalB3AfterResolve, "keep-cloud resolution restores the cloud copy");
                // (iv) a device with fewer edits than the cloud advanced since its base: RevisionRegression, fail-closed;
                // its diff already reached the cloud through the replay, so nothing is lost and nothing is granted twice.
                CollectionAssert.AreEqual(new[]
                {
                    "cloud=CloudWriteDisabled/Eligible",
                    "tx-b4-1:tx=new;win=applied,grant=Applied",
                    "sync=ManualRequired:" + R.RevisionRegression
                }, ch.ReconnectB4);
                Assert.AreEqual(ch.CloudRegressionBeforeSync, ch.CloudRegressionAfterSync, "ManualRequired applies nothing");
                var regression = Parse(ch.CloudRegressionAfterSync);
                Assert.IsTrue(regression.Unlocks.ProcessedAttemptIds.Contains("b4-a4"));
                Assert.AreEqual(140, LedgerOf(regression).Balance(CurrencyType.Coins), "20 + 50 + 40 + 30, each once");
                Log(log, "link", new[] { ch.LinkGate });
                Log(log, "a2", ch.ReconnectA2);
                Log(log, "b", ch.ReconnectB);
                Log(log, "final", Summary(main));
                Log(log, "b2", ch.ReconnectB2.Concat(Summary(docOnly)));
                Log(log, "b3", ch.ReconnectB3.Concat(Summary(conflict)));
                Log(log, "b4", ch.ReconnectB4.Concat(Summary(regression)));
                inv = "replay_merge=merged,doc_only_merge=merged,grant_time_conflict=ManualRequired,revision_regression=ManualRequired," +
                      "coins_final=140,coins_conflict=110,lost=0,double_grant=0";
            }
            Finish("M24_005_03_DeviceSwitchConflictsMergeOrStayManualWithoutLossOrDoubleGrant", game, log,
                Pick(Golden.DeviceSwitchConflict, game), inv);
        }

        // ---------------- 04: premium, iap and ad_ssv stay ManualRequired ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_005_04_PremiumIapAndAdGrantsStayManualRequired(string game)
        {
            var ch = Chain.Execute(game);
            var log = new StringBuilder();
            string inv;
            if (game == WonderPop)
            {
                CollectionAssert.AreEqual(new[]
                {
                    "iap=" + RewardLedgerReasons.PaidGrantNotAllowed,
                    "gems=" + RewardLedgerReasons.PaidGrantNotAllowed,
                    "ad_ssv=" + RewardLedgerReasons.AdRewardNotAllowed
                }, ch.WpPremium);
                Assert.AreEqual("WonderPopQueueProhibited", ch.WpEntitlementQueue);
                Log(log, "wp", ch.WpPremium.Concat(new[] { ch.WpEntitlementQueue }));
                inv = "premium=refused_by_ledger,wp=prohibited";
            }
            else
            {
                CollectionAssert.AreEqual(new[]
                {
                    "iap-local:grant=Applied;queue=EntitlementQueueDisabled|cloud=CloudWriteDisabled/Eligible|sync=ManualRequired:" + R.PremiumReconciliationOnHold,
                    "ad_ssv-local:grant=Applied;queue=EntitlementQueueDisabled|cloud=CloudWriteDisabled/Eligible|sync=ManualRequired:" + R.PremiumReconciliationOnHold,
                    "gems-local:grant=Applied;queue=EntitlementQueueDisabled|cloud=CloudWriteDisabled/Eligible|sync=ManualRequired:" + R.PremiumReconciliationOnHold,
                    "iap-remote:win=applied;queue=queued|cloud=CloudWriteDisabled/Eligible|tx-q-1:tx=new;win=applied|sync=ManualRequired:" + R.PremiumReconciliationOnHold
                }, ch.Premium);
                CollectionAssert.AreEqual(new[] { true, true, true, true }, ch.PremiumCloudUnchanged,
                    "a ManualRequired premium sync writes nothing to the cloud document");
                Assert.AreEqual(0, LedgerOf(Parse(ch.CloudFinal)).Balance(CurrencyType.PremiumGems));
                Log(log, "premium", ch.Premium);
                Log(log, "excluded", new[] { "store_restore=ON_HOLD", "authoritative_premium_balance=ON_HOLD" });
                inv = "premium_sync=ManualRequired,entitlement_queue=refused,cloud_premium_gems=0,store_restore=ON_HOLD";
            }
            Finish("M24_005_04_PremiumIapAndAdGrantsStayManualRequired", game, log, Pick(Golden.PremiumOnHold, game), inv);
        }

        // ---------------- 05: export, then confirmed deletion with no remnants ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_005_05_ExportThenConfirmedDeletionLeavesNoRemnants(string game)
        {
            var ch = Chain.Execute(game);
            var log = new StringBuilder();
            string inv;
            if (game == WonderPop)
            {
                Assert.AreEqual("WonderPopDeletionProhibited", ch.WpDeletion);
                Assert.AreEqual("export=True:", ch.WpExport);
                Assert.AreEqual("WonderPopNonUserAuditProhibited", ch.WpNonUserAudit);
                Assert.AreEqual(0, ch.WpServerDocs, "no Wonder_Pop account/cloud data exists to delete");
                Log(log, "wp", new[] { ch.WpDeletion, ch.WpExport, ch.WpNonUserAudit, "docs=" + ch.WpServerDocs });
                inv = "deletion=WonderPopDeletionProhibited,cloud_docs=0,wp=prohibited";
            }
            else
            {
                Assert.AreEqual("export=True:", ch.ExportGate);
                Assert.AreEqual(ch.CloudFinal, ch.ExportDocument, "the export is the full committed document");
                Assert.AreEqual(Parse(ch.CloudFinal).RewardLedgerSnapshot, ch.ExportLedger);
                AssertFinal(Parse(ch.ExportDocument));
                Assert.AreEqual("win=applied;queue=queued", ch.PendingAtDeletion, "one diff is still queued on a device");
                // QA N3: every store count before deletion, explicitly (queued=4: device a's unsynced diff and device a2's
                // pending diff, entry + payload each).
                Assert.AreEqual("docs=8,ledgers=8,tx=51,tokens=10,local=11,queued=4,guests=11,revisions=11,migrations=5,links=1",
                    ch.StoresBeforeDeletion, "store counts before deletion");
                Assert.AreEqual("docs=0,ledgers=0,tx=0,tokens=0,local=0,queued=0,guests=0,revisions=0,migrations=0,links=0",
                    ch.StoresAfterDeletion, "store counts after deletion");
                Assert.AreEqual("devices=11,cloud_branches=8", ch.PurgeScope, "every device object and cloud branch is in scope");
                Assert.AreEqual("delete=True:;confirm=True", ch.DeletionGate);
                Assert.AreEqual("unconfirmed=kept:" + ch.StoresBeforeDeletion, ch.Unconfirmed, "no confirmation, nothing removed");
                Assert.AreEqual("purge_not_scheduled=PurgeNotScheduled;kept:" + ch.StoresBeforeDeletion, ch.Unscheduled);
                Assert.AreEqual("deletion=True;backup=True;sdk=True", ch.PurgeGates);
                CollectionAssert.AreEqual(new string[0], ch.Remnants, "no document, ledger, queue, identity or token remains");
                Assert.AreEqual(2, ch.DeletionAuditCount, "unconfirmed and confirmed requests are both audited");
                Assert.AreEqual(4, ch.RetentionLogCount);
                Assert.IsTrue(ch.AuditsArePlayerFree, "audit entries carry the game and an opaque requestor only");
                Log(log, "export", new[] { ch.ExportGate });
                Log(log, "deletion", new[] { ch.DeletionGate, ch.Unconfirmed, ch.Unscheduled, ch.PurgeGates, ch.PurgeScope });
                Log(log, "stores", new[] { ch.StoresBeforeDeletion, ch.StoresAfterDeletion });
                Log(log, "audit", new[] { "deletion=" + ch.DeletionAuditCount, "retention=" + ch.RetentionLogCount });
                inv = "export=full,unconfirmed_deleted=0,remnants=0,audit_player_free=true";
            }
            Finish("M24_005_05_ExportThenConfirmedDeletionLeavesNoRemnants", game, log, Pick(Golden.ExportDeletion, game), inv);
        }

        // ---------------- 06: whole chain invariants ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_005_06_EndToEndChainLosesNothingGrantsOnceAndDeletesEverything(string game)
        {
            var ch = Chain.Execute(game);
            var log = new StringBuilder();
            string inv;
            if (game == WonderPop)
            {
                var refusals = new[] { ch.WpSave, ch.WpQueue, ch.WpCloud, ch.WpTransaction, ch.WpMigration, ch.WpLink,
                    ch.WpMerge.Reason, ch.WpDeletion };
                Assert.IsTrue(refusals.All(r => r.StartsWith("WonderPop", StringComparison.Ordinal)), string.Join(";", refusals));
                Assert.AreEqual(0, ch.WpServerDocs);
                Assert.AreEqual(0, ch.WpQueueDepth);
                Log(log, "wp", refusals);
                inv = "steps_refused=8,cloud_docs=0,merge=WonderPopMergeProhibited,wp=prohibited";
            }
            else
            {
                // Lost progress: every attempt, earn and grant key that reached a synced device is in the final cloud copy.
                var final = Parse(ch.CloudFinal);
                var missing = ch.SyncedAttempts.Where(a => !final.Unlocks.ProcessedAttemptIds.Contains(a))
                    .Concat(ch.SyncedEarns.Where(e => !final.Collection.ProcessedEarnIds.Contains(e)))
                    .Concat(ch.SyncedGrantLevels.Where(k => !LedgerOf(final).InstanceIds(RewardSources.FirstClear).Contains(k)))
                    .ToList();
                CollectionAssert.IsEmpty(missing, "lost progress");
                // Double grant: the balance equals the sum of distinct grant keys and no key appears twice.
                var ledger = LedgerOf(final);
                var keys = ledger.InstanceIds(RewardSources.FirstClear);
                Assert.AreEqual(keys.Count, keys.Distinct().Count());
                Assert.AreEqual(ch.SyncedGrantAmounts.Sum(), ledger.Balance(CurrencyType.Coins));
                Assert.AreEqual(ch.SyncedGrantAmounts.Count, ledger.Count);
                CollectionAssert.IsEmpty(ch.Remnants);
                Assert.IsTrue(ch.Premium.All(p => p.EndsWith("ManualRequired:" + R.PremiumReconciliationOnHold, StringComparison.Ordinal)));
                Log(log, "synced", ch.SyncedAttempts.Concat(ch.SyncedEarns).Concat(ch.SyncedGrantLevels));
                Log(log, "final", Summary(final));
                Log(log, "stores", new[] { ch.StoresBeforeDeletion, ch.StoresAfterDeletion });
                inv = "lost=0,double_grant=0,coins=" + ledger.Balance(CurrencyType.Coins) + ",grants=" + ledger.Count +
                      ",remnants=0,premium=ManualRequired";
            }
            Finish("M24_005_06_EndToEndChainLosesNothingGrantsOnceAndDeletesEverything", game, log, Pick(Golden.EndToEnd, game), inv);
        }

        // ---------------- 07: control - shared runtime stores have no per-player purge ----------------

        [Test]
        public void M24_005_07_SharedRuntimeStoresHaveNoPerPlayerPurge()
        {
            // Control for case 05: the deletion there empties these stores with Clear(), the only purge API they have.
            // Here a SECOND player's entries share each store; Clear() removes them too (hazard, documented as observed),
            // and the per-game-keyed stores hold one entry per game, so a second player overwrites the first.
            var log = new StringBuilder();
            var apis = new List<string>();
            foreach (var type in new[] { typeof(IdempotencyLedger), typeof(CloudSaveLog), typeof(LinkAuditLog), typeof(MigrationAuditLog),
                         typeof(GuestIdentityStore), typeof(SaveRevisionLog) })
            {
                // QA N1: every public method, instance AND static, every overload (full signature, not just the name).
                var all = type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                                          System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)
                    .Where(m => !m.IsSpecialName).ToList();
                var methods = all.Select(m => (m.IsStatic ? "static " : "") + m.Name + "(" +
                                              string.Join(",", m.GetParameters().Select(x => x.ParameterType.Name)) + ")")
                    .OrderBy(n => n, StringComparer.Ordinal).ToList();
                var purgePrefixes = new[] { "Remove", "Delete", "Purge", "Forget", "Erase", "Wipe", "Reset", "Evict", "Drop", "Prune", "Revoke" };
                var perEntry = all.Where(m => purgePrefixes.Any(x => m.Name.StartsWith(x, StringComparison.Ordinal)) ||
                                              (m.Name.StartsWith("Clear", StringComparison.Ordinal) && m.GetParameters().Length != 0))
                    .Select(m => m.Name).ToList();
                CollectionAssert.IsEmpty(perEntry, type.Name + " has a per-entry or per-player purge API now; update this control: " +
                                                   string.Join(",", methods));
                Assert.AreEqual(1, all.Count(m => m.Name == "Clear" && !m.IsStatic && m.GetParameters().Length == 0),
                    type.Name + ": the only purge is the parameterless instance Clear()");
                apis.Add(type.Name + "=" + string.Join(",", methods));
            }
            var outcomes = new List<string>();
            foreach (var game in ExpectedProfiles)
            {
                var tx = new IdempotencyLedger();
                Assert.IsTrue(tx.TryRecord(TransactionId.FromExisting("p1-tx", game, "offline_queue")));
                Assert.IsTrue(tx.TryRecord(TransactionId.FromExisting("p2-tx", game, "offline_queue")));
                Assert.AreEqual(2, tx.Count, "both players' transactions are recorded before the purge");
                tx.Clear(); // deleting player 1
                Assert.IsFalse(tx.IsRecorded("p1-tx"));
                Assert.IsFalse(tx.IsRecorded("p2-tx"), "player 2's transaction record is wiped as well");

                var tokens = new CloudSaveLog();
                tokens.Record(CloudSaveToken.Create(game, CloudSaveSlot.CloudPrimary, "p1-token-hash"), true, "Eligible");
                tokens.Record(CloudSaveToken.Create(game, CloudSaveSlot.CloudPrimary, "p2-token-hash"), true, "Eligible");
                Assert.AreEqual(2, tokens.Count, "both players' token records exist before the purge");
                tokens.Clear();
                Assert.AreEqual(0, tokens.Count, "player 2's token record is wiped as well");
                Assert.IsFalse(tokens.HasEntry(game));

                var links = new LinkAuditLog();
                links.Record(LinkRequest.Create(game, "guest-p1", "account-p1"), true, "UserConfirmedLink");
                links.Record(LinkRequest.Create(game, "guest-p2", "account-p2"), true, "UserConfirmedLink");
                Assert.AreEqual(2, links.Count, "both players' link audit entries exist before the purge");
                links.Clear();
                Assert.AreEqual(0, links.Count, "player 2's link audit entry is wiped as well");
                Assert.IsFalse(links.HasEntry(game));

                var migrations = new MigrationAuditLog();
                migrations.Record(MigrationContext.Create(game, MigrationTrigger.NewDevice, "device-p1"), true, "RestoredFromCloud");
                migrations.Record(MigrationContext.Create(game, MigrationTrigger.NewDevice, "device-p2"), true, "RestoredFromCloud");
                Assert.AreEqual(2, migrations.Count, "both players' migration audit entries exist before the purge");
                migrations.Clear();
                Assert.AreEqual(0, migrations.Count, "player 2's migration audit entry is wiped as well");
                Assert.IsFalse(migrations.HasEntry(game));

                var guests = new GuestIdentityStore();
                guests.Store(new GuestIdentity(game, "guest-p1", false));
                guests.Store(new GuestIdentity(game, "guest-p2", false));
                Assert.AreEqual(1, guests.Count, "one identity per game: player 2 overwrote player 1");
                Assert.IsTrue(guests.TryGet(game, out var kept));
                Assert.AreEqual("guest-p2", kept.LocalKey);

                var revisions = new SaveRevisionLog();
                revisions.Record(SaveSnapshot.Create(game, 1, 3));
                revisions.Record(SaveSnapshot.Create(game, 1, 7));
                Assert.AreEqual(1, revisions.Count, "one revision per game, not per player");
                Assert.IsTrue(revisions.TryGet(game, out var latest));
                Assert.AreEqual(7, latest.Revision);
                outcomes.Add(game + ":tx_p2=" + tx.IsRecorded("p2-tx") + ",tokens=" + tokens.Count + ",links=" + links.Count +
                             ",migrations=" + migrations.Count + ",guest=" + kept.LocalKey + ",revision=" + latest.Revision);
            }
            Log(log, "apis", apis);
            Log(log, "second_player", outcomes);
            Finish("M24_005_07_SharedRuntimeStoresHaveNoPerPlayerPurge", "ALL", log, Golden.SharedStores,
                "per_player_purge_api=none,clear_wipes_other_player=4,keyed_by_game_overwrite=2");
        }

        // ---------------- 08: deletion gates agree, except Wonder_Pop (observed contradiction, owner flag) ----------------

        [TestCaseSource(nameof(Profiles))]
        public void M24_005_08_DeletionGatesAgreeExceptTheObservedWonderPopContradiction(string game)
        {
            // Observed behaviour only, not a decision: no runtime code is changed. For Wonder_Pop the retention gate permits
            // a user-initiated deletion with a scheduled purge while DeletionFlowGate refuses deletion and SaveSnapshotGate
            // refuses local save. Recorded as an open owner/privacy flag.
            var log = new StringBuilder();
            var flow = DeletionFlowGate.CanInitiateDeletion(game, DeletionPolicy.Default);
            var save = SaveSnapshotGate.CanSaveLocally(game, SaveField.Progression, SaveSchemaPolicy.Default);
            var retention = new List<string>();
            foreach (var (action, user, pending) in new[]
                     {
                         (DataRetentionAction.DeletionRequest, true, true), (DataRetentionAction.BackupPurge, true, true),
                         (DataRetentionAction.SdkDataPurge, true, true), (DataRetentionAction.DeletionRequest, false, true),
                         (DataRetentionAction.DeletionRequest, true, false)
                     })
            {
                var ok = DataExportRetentionGate.CanProcessDataAction(game, DataRetentionRecord.Create(game, action, user, pending),
                    DataRetentionPolicy.Default, out var why);
                retention.Add(action + (user ? ":user" : ":system") + (pending ? ":scheduled" : ":unscheduled") + "=" + ok +
                              (why.Length > 0 ? ":" + why : ""));
            }
            var expectedRetention = new[]
            {
                "DeletionRequest:user:scheduled=True", "BackupPurge:user:scheduled=True", "SdkDataPurge:user:scheduled=True",
                "DeletionRequest:system:scheduled=True", "DeletionRequest:user:unscheduled=False:PurgeNotScheduled"
            };
            CollectionAssert.AreEqual(expectedRetention, retention, "the retention gate treats every profile alike");
            string inv;
            if (game == WonderPop)
            {
                Assert.IsFalse(flow.eligible);
                Assert.AreEqual("WonderPopDeletionProhibited", flow.reason);
                Assert.AreEqual("WonderPopSaveProhibited", save.Reason);
                inv = "deletion_flow=WonderPopDeletionProhibited,retention_deletion=permits,local_save=WonderPopSaveProhibited," +
                      "gates_agree=false,owner_privacy_flag=OPEN_NO_DECISION";
            }
            else
            {
                Assert.IsTrue(flow.eligible, flow.reason);
                Assert.IsTrue(save.IsEligible);
                inv = "deletion_flow=permits,retention_deletion=permits,local_save=permits,gates_agree=true";
            }
            Log(log, "flow", new[] { flow.eligible + ":" + flow.reason, "save=" + save.Reason });
            Log(log, "retention", retention);
            Finish("M24_005_08_DeletionGatesAgreeExceptTheObservedWonderPopContradiction", game, log,
                Pick(Golden.DeletionGateAgreement, game), inv);
        }

        // ---------------- chain ----------------

        private static void AssertFinal(ProgressSaveState s)
        {
            CollectionAssert.AreEquivalent(new[] { "L1", "L2", "L3", "L4", "L5" }, s.Unlocks.UnlockedLevelIds.ToArray());
            Assert.AreEqual(1, s.Unlocks.HighestStars["L1"]);
            Assert.AreEqual(3, s.Unlocks.HighestStars["L2"], "per-level maximum stars across devices");
            Assert.AreEqual(3, s.Unlocks.HighestStars["L3"]);
            Assert.AreEqual(1, s.Unlocks.HighestStars["L4"]);
            CollectionAssert.AreEquivalent(new[] { "a1", "a2", "a3r", "a4", "a5" }, s.Unlocks.ProcessedAttemptIds.ToArray());
            CollectionAssert.AreEquivalent(new[] { "e1", "e2" }, s.Collection.ProcessedEarnIds.ToArray());
            CollectionAssert.AreEqual(new[] { "S1" }, s.Collection.CompletedSetIds.ToArray());
            var l = LedgerOf(s);
            Assert.AreEqual(140, l.Balance(CurrencyType.Coins), "20 + 50 + 40 + 30, each first clear once");
            Assert.AreEqual(4, l.Count);
        }

        private sealed class Ctx
        {
            public readonly string Game;
            public readonly ProgressionGraph Graph;
            public readonly CollectionCatalog Catalog;

            public Ctx(string game)
            {
                Game = game;
                Graph = new ProgressionGraph(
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
                Catalog = new CollectionCatalog(game,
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
            }

            public ProgressSaveState Origin() => new ProgressSaveState(Game, Player, 0, 0, T0, T0,
                new UnlockSnapshot(null, new[] { "L1" }), new CollectionSnapshot(Game), new RewardLedger(Game, Player).ToSnapshot());
        }

        /// <summary>One queued, non-sensitive save diff (M17-007 payload): a verified win, a collection earn and/or a grant.</summary>
        private sealed class SaveDiff
        {
            public string Tx, Attempt, Level, Earn, Item, Source, Instance, Asset;
            public int Score;
            public long Amount;
            public DateTime At;

            /// <summary>Premium, purchase and ad grants are entitlements: they are classified EntitlementGrant.</summary>
            public bool Entitlement => Source == RewardSources.Purchase || Source == RewardSources.AdServerSideVerified ||
                                       Asset == RewardLedger.PaidAssetId;
        }

        private static SaveDiff Win(string tx, string attempt, string level, int score, DateTime at, long firstClearCoins = 0) =>
            new SaveDiff
            {
                Tx = tx, Attempt = attempt, Level = level, Score = score, At = at,
                Source = firstClearCoins > 0 ? RewardSources.FirstClear : null, Instance = firstClearCoins > 0 ? level : null,
                Asset = firstClearCoins > 0 ? "Coins" : null, Amount = firstClearCoins
            };

        private static SaveDiff Earn(string tx, string earn, string item, DateTime at) =>
            new SaveDiff { Tx = tx, Earn = earn, Item = item, At = at };

        private static SaveDiff Grant(string tx, string source, string instance, string asset, long amount, DateTime at) =>
            new SaveDiff { Tx = tx, Source = source, Instance = instance, Asset = asset, Amount = amount, At = at };

        /// <summary>Applies one diff through the runtime planners and ledger; a diff already seen changes nothing.</summary>
        private static ProgressSaveState ApplyDiff(Ctx c, ProgressSaveState s, SaveDiff d, DateTime saved, List<string> parts)
        {
            var unlocks = s.Unlocks;
            var collection = s.Collection;
            var ledger = RewardLedger.FromSnapshot(s.RewardLedgerSnapshot).Ledger;
            var changed = false;
            if (d.Attempt != null)
            {
                var plan = UnlockPlanner.ApplyVerifiedWin(c.Graph, unlocks,
                    new LevelResultAttempt(d.Attempt, d.Level, true, d.Score, Thresholds.StarsFor(d.Score)), Thresholds);
                unlocks = plan.Result;
                changed |= plan.Applied;
                parts.Add("win=" + (plan.Applied ? "applied" : "seen"));
            }
            if (d.Earn != null)
            {
                var plan = CollectionPlanner.Earn(c.Catalog, collection, d.Earn, d.Item);
                collection = plan.Result;
                changed |= plan.Applied;
                parts.Add("earn=" + (plan.Applied ? "applied" : "seen"));
            }
            if (d.Source != null)
            {
                var res = ledger.TryGrant(new RewardLedgerRequest(c.Game, Player, d.Source, d.Instance,
                    new Dictionary<string, long> { [d.Asset] = d.Amount }, d.At, null), TrustedUtcAnchor.Server(d.At));
                changed |= res.Outcome == RewardLedgerOutcome.Applied;
                parts.Add("grant=" + res.Outcome + (res.Outcome == RewardLedgerOutcome.Rejected ? ":" + res.Reason : ""));
            }
            return changed
                ? new ProgressSaveState(c.Game, s.PlayerId, s.Revision + 1, s.BaseRevision, saved, s.BaseSavedUtc, unlocks,
                    collection, ledger.ToSnapshot())
                : s;
        }

        private sealed class Device
        {
            public readonly Ctx C;
            public ProgressSaveState Local;
            public ProgressSaveState Origin;
            public OfflineQueue Queue = new OfflineQueue();
            public readonly Dictionary<long, SaveDiff> Payloads = new Dictionary<long, SaveDiff>();
            public readonly GuestIdentityStore Guests = new GuestIdentityStore();
            public readonly SaveRevisionLog Revisions = new SaveRevisionLog();
            private long _seq;

            public Device(Ctx c, ProgressSaveState local)
            {
                C = c;
                Local = local;
                Record();
            }

            private void Record()
            {
                if (Local != null && SaveSnapshotGate.CanSaveLocally(C.Game, SaveField.Progression, SaveSchemaPolicy.Default).IsEligible)
                    Revisions.Record(SaveSnapshot.Create(C.Game, ProgressSaveState.SupportedSchemaVersion, Local.Revision));
            }

            public string Play(SaveDiff d, DateTime at)
            {
                var parts = new List<string>();
                var save = SaveSnapshotGate.CanSaveLocally(C.Game, SaveField.Progression, SaveSchemaPolicy.Default);
                if (save.IsEligible)
                {
                    Local = ApplyDiff(C, Local, d, at, parts);
                    Record();
                }
                else parts.Add("save=" + save.Reason);
                var op = d.Entitlement ? QueuedOperation.EntitlementGrant : QueuedOperation.ProgressUpdate;
                return string.Join(",", parts) + ";queue=" + Enqueue(OfflineEntry.Create(C.Game, op, ++_seq), d);
            }

            public string Enqueue(OfflineEntry entry, SaveDiff d)
            {
                var gate = OfflineQueueGate.CanEnqueue(C.Game, entry, OfflineQueuePolicy.Default);
                if (!gate.IsEligible) return gate.Reason;
                if (OfflineQueueGate.IsAtCapacity(Queue.Count, OfflineQueuePolicy.Default)) return "AtCapacity";
                Queue.Enqueue(entry);
                if (d != null) Payloads[entry.SequenceId] = d;
                return "queued";
            }

            public string TryQueueEntitlement() =>
                Enqueue(OfflineEntry.Create(C.Game, QueuedOperation.EntitlementGrant, ++_seq), null);

            public string RequestSync() => "sync=" + Enqueue(OfflineEntry.Create(C.Game, QueuedOperation.SaveSync, ++_seq), null);

            /// <summary>App restart: the in-memory OfflineQueue and its payloads are gone; the saved document stays.</summary>
            public void Restart()
            {
                Queue = new OfflineQueue();
                Payloads.Clear();
            }

            public void Adopt(ProgressSaveState committed)
            {
                Local = committed;
                Record();
            }
        }

        /// <summary>In-memory stand-in for the cloud: canonical save documents, the grant ledger and the per-player
        /// transaction ledger. Every decision is a runtime call; it never picks a side on its own.</summary>
        private sealed class Server
        {
            public readonly Ctx C;
            public DateTime Clock;
            public readonly Dictionary<string, string> Docs = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Ledgers = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, IdempotencyLedger> Transactions =
                new Dictionary<string, IdempotencyLedger>(StringComparer.Ordinal);
            public readonly Dictionary<string, List<string>> TransactionValues = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            public readonly CloudSaveLog Tokens = new CloudSaveLog();

            public Server(Ctx c) => C = c;

            public string Key => C.Game + "/" + Player;

            public string Text => Docs.TryGetValue(Key, out var t) ? t : null;

            public ProgressSaveState Doc => Text == null ? null : Parse(Text);

            private void Store(ProgressSaveState s)
            {
                Docs[Key] = s.ToCanonical();
                Ledgers[Key] = s.RewardLedgerSnapshot;
            }

            public string Connect(ProgressSaveState origin)
            {
                var shipped = CloudSaveAdapterGate.CanWriteToCloud(C.Game, CloudSavePolicy.Default);
                var gate = CloudSaveAdapterGate.CanWriteToCloud(C.Game, TestCloud);
                Tokens.Record(CloudSaveToken.Create(C.Game, CloudSaveSlot.CloudPrimary, "test-token-hash"), gate.IsEligible, gate.Reason);
                if (gate.IsEligible && !Docs.ContainsKey(Key))
                {
                    Store(origin);
                    Transactions[Key] = new IdempotencyLedger();
                    TransactionValues[Key] = new List<string>();
                }
                return shipped.Reason + "/" + gate.Reason;
            }

            public string Apply(SaveDiff d)
            {
                var tx = TransactionId.FromExisting(d.Tx, C.Game, "offline_queue");
                var gate = TransactionIdempotencyGate.CanProcessTransaction(C.Game, tx, IdempotencyPolicy.Default);
                if (!gate.IsEligible) return "tx=" + gate.Reason;
                if (!Transactions[Key].TryRecord(tx)) return "tx=Duplicate";
                TransactionValues[Key].Add(tx.Value);
                return "tx=new;" + ApplyDirect(d);
            }

            /// <summary>Applies a diff without the transaction ledger (defence in depth, and a backend-recorded grant).</summary>
            public string ApplyDirect(SaveDiff d)
            {
                var parts = new List<string>();
                var before = Doc;
                var after = ApplyDiff(C, before, d, Clock, parts);
                if (!ReferenceEquals(after, before)) Store(after);
                return string.Join(",", parts);
            }

            /// <summary>SaveSync: merge the device copy with the cloud copy; a merged result becomes the new sync point.</summary>
            public (ProgressMergeResult Result, ProgressSaveState Committed) Sync(ProgressSaveState local)
            {
                var cloud = Doc;
                var r = ProgressMergeGate.TryAutoMerge(C.Game, ConflictRecord.Create(C.Game, local.Revision, cloud.Revision),
                    local.ToCanonical(), cloud.ToCanonical(), C.Graph, C.Catalog, TrustedUtcAnchor.Server(Clock));
                if (!r.Merged) return (r, null);
                var m = r.Result;
                var revision = m.Revision + 1;
                var commit = new ProgressSaveState(C.Game, m.PlayerId, revision, revision, Clock, Clock, m.Unlocks, m.Collection,
                    m.RewardLedgerSnapshot);
                Store(commit);
                return (r, commit);
            }

            public Server Clone()
            {
                var s = new Server(C) { Clock = Clock };
                foreach (var kv in Docs) s.Docs[kv.Key] = kv.Value;
                foreach (var kv in Ledgers) s.Ledgers[kv.Key] = kv.Value;
                foreach (var kv in TransactionValues)
                {
                    var ledger = new IdempotencyLedger();
                    foreach (var v in kv.Value) Assert.IsTrue(ledger.TryRecord(TransactionId.FromExisting(v, C.Game, "offline_queue")));
                    s.Transactions[kv.Key] = ledger;
                    s.TransactionValues[kv.Key] = kv.Value.ToList();
                }
                return s;
            }
        }

        private static List<string> Reconnect(Device dev, Server server, DateTime at, List<SaveDiff> sent,
            out ProgressMergeResult merge)
        {
            server.Clock = at;
            merge = null;
            var outs = new List<string> { "cloud=" + server.Connect(dev.Origin) };
            if (server.Text == null) return outs;
            while (dev.Queue.Count > 0)
            {
                var e = dev.Queue.Dequeue();
                if (OfflineQueueGate.RequiresSync(e))
                {
                    var (r, commit) = server.Sync(dev.Local);
                    merge = r;
                    outs.Add("sync=" + (r.Merged ? "merged" : r.Strategy + ":" + r.Reason));
                    if (commit != null) dev.Adopt(commit);
                    continue;
                }
                var d = dev.Payloads[e.SequenceId];
                dev.Payloads.Remove(e.SequenceId);
                sent?.Add(d);
                outs.Add(d.Tx + ":" + server.Apply(d));
            }
            return outs;
        }

        private static Device Restore(Server server, MigrationTrigger trigger, string sourceDevice, MigrationAuditLog audit,
            out string gate)
        {
            var c = server.C;
            var mig = DeviceMigrationGate.CanMigrate(c.Game, MigrationPolicy.Default);
            var context = MigrationContext.Create(c.Game, trigger, sourceDevice);
            gate = "migrate=" + (mig.IsEligible ? "Eligible" : mig.Reason) + ";cloud_verification=" +
                   DeviceMigrationGate.RequiresCloudVerification(MigrationPolicy.Default) + ";local_fallback=" +
                   MigrationPolicy.Default.AllowLocalFallback + ";reinstall=" + DeviceMigrationGate.IsReinstallTrigger(context);
            Assert.IsTrue(mig.IsEligible, gate);
            Assert.IsTrue(ProgressSaveState.TryParse(server.Text, out var state, out var why), why);
            var ledger = RewardLedger.FromSnapshot(state.RewardLedgerSnapshot);
            Assert.IsTrue(ledger.Succeeded, ledger.Reason);
            Assert.AreEqual(server.Ledgers[server.Key], state.RewardLedgerSnapshot, "document and ledger store agree");
            audit?.Record(context, true, "RestoredFromCloud");
            var device = new Device(c, state);
            device.Guests.Store(new GuestIdentity(c.Game, GuestKey, false));
            return device;
        }

        private sealed class Chain
        {
            // eligible profiles
            public List<string> Play1, Reconnect1, Retry, Direct, RestoreNegatives, ReconnectA2, ReconnectB, ReconnectB2, ReconnectB3,
                ReconnectB4, Premium, Remnants;
            public List<bool> PremiumCloudUnchanged;
            public string Entitlement1, CloudAfterSync1, LocalAfterSync1, CloudAfterRetry, ReinstallGate, RestoredA2, LocalA2AtRestore,
                LinkGate, CloudBeforeBSync, CloudFinal, CloudDocOnly, CloudConflictBeforeSync, CloudConflictAfterSync,
                LocalB3AfterResolve, CloudRegressionBeforeSync, CloudRegressionAfterSync, ExportGate, ExportDocument, ExportLedger, DeletionGate, Unconfirmed, Unscheduled, PurgeGates,
                StoresBeforeDeletion, StoresAfterDeletion;
            public ProgressSaveState MergeBResult;
            public int QueueDepthBeforeReconnect, LocalRevisionBeforeReconnect, QueueDepthAfterReconnect, UnsyncedQueuedBeforeUninstall,
                MigrationAuditCount, LinkAuditCount, DeletionAuditCount, RetentionLogCount;
            public bool AuditsArePlayerFree;
            public string PendingAtDeletion, PurgeScope;
            public List<string> SyncedAttempts, SyncedEarns, SyncedGrantLevels;
            public List<long> SyncedGrantAmounts;

            // Wonder_Pop (assert-only)
            public string WpSave, WpQueue, WpEntitlementQueue, WpCloud, WpTransaction, WpMigration, WpLink, WpDeletion, WpExport,
                WpNonUserAudit;
            public List<string> WpPlay, WpPremium;
            public ProgressMergeResult WpMerge;
            public int WpQueueDepth, WpServerDocs, WpLocalRevision;

            public static Chain Execute(string game) => game == WonderPop ? WonderPopChain() : EligibleChain(game);

            private static Chain EligibleChain(string game)
            {
                var c = new Ctx(game);
                var server = new Server(c);
                var ch = new Chain();
                var migrations = new MigrationAuditLog();
                var links = new LinkAuditLog();

                // 1. Guest, offline play, queued diffs.
                var origin = c.Origin();
                var a = new Device(c, origin) { Origin = origin };
                a.Guests.Store(new GuestIdentity(game, GuestKey, false));
                // Deletion scope: every device object (including uninstalled device a with its unsynced queue) and every
                // cloud branch (the clones are alternative timelines of the same cloud) created by this chain.
                var allDevices = new List<Device> { a };
                var allServers = new List<Server> { server };
                var d1 = Win("tx-a-1", "a1", "L1", 120, T0.AddMinutes(10), 20);
                var d2 = Win("tx-a-2", "a2", "L2", 210, T0.AddMinutes(20), 50);
                var d3 = Earn("tx-a-3", "e1", "I1", T0.AddMinutes(25));
                ch.Play1 = new List<string>
                {
                    a.Play(d1, d1.At), a.Play(d2, d2.At), a.Play(d3, d3.At), a.RequestSync()
                };
                ch.Entitlement1 = a.TryQueueEntitlement();
                ch.QueueDepthBeforeReconnect = a.Queue.Count;
                ch.LocalRevisionBeforeReconnect = a.Local.Revision;

                // 2. Reconnect: drain, replay, sync; then a network retry of the same batch.
                var sent = new List<SaveDiff>();
                ch.Reconnect1 = Reconnect(a, server, T0.AddHours(1), sent, out _);
                ch.QueueDepthAfterReconnect = a.Queue.Count;
                ch.CloudAfterSync1 = server.Text;
                ch.LocalAfterSync1 = a.Local.ToCanonical();
                ch.Retry = sent.Select(server.Apply).ToList();
                ch.Direct = sent.Select(server.ApplyDirect).ToList();
                ch.CloudAfterRetry = server.Text;

                // 3. The guest links an account (needed to find the cloud copy again), queues one more diff and the app is
                // uninstalled before it reconnects; reinstall restores through the account.
                var link = AccountLinkGate.CanLink(game, AccountLinkPolicy.Default);
                ch.LinkGate = "link=" + (link.IsEligible ? "Eligible" : link.Reason) + ";warn=" + AccountLinkGate.MustWarnUser(AccountLinkPolicy.Default);
                links.Record(LinkRequest.Create(game, GuestKey, Account), link.IsEligible, "UserConfirmedLink");
                ch.LinkAuditCount = links.Count;
                a.Play(Win("tx-a-4", "a3-unsynced", "L3", 300, T0.AddHours(2), 40), T0.AddHours(2));
                ch.UnsyncedQueuedBeforeUninstall = a.Queue.Count;
                var a2 = Restore(server, MigrationTrigger.Reinstall, "device-a", migrations, out ch.ReinstallGate);
                ch.RestoredA2 = server.Text;
                ch.LocalA2AtRestore = a2.Local.ToCanonical();
                ch.MigrationAuditCount = migrations.Count;
                ch.RestoreNegatives = RestoreNegatives(server.Text);

                // 4. Second device; the devices diverge offline.
                var b = Restore(server, MigrationTrigger.NewDevice, "device-a2", migrations, out _);
                var b2 = Restore(server, MigrationTrigger.NewDevice, "device-a2", migrations, out _);
                var b3 = Restore(server, MigrationTrigger.NewDevice, "device-a2", migrations, out _);
                var b4 = Restore(server, MigrationTrigger.NewDevice, "device-a2", migrations, out _);
                allDevices.AddRange(new[] { a2, b, b2, b3, b4 });

                var d5 = Win("tx-a2-1", "a3r", "L3", 300, T0.AddHours(3), 40);
                a2.Play(d5, d5.At);
                a2.RequestSync();
                var d6 = Win("tx-b-1", "a4", "L4", 110, T0.AddHours(3).AddMinutes(10), 30);
                var d7 = Win("tx-b-2", "a5", "L2", 320, T0.AddHours(3).AddMinutes(15));
                var d8 = Earn("tx-b-3", "e2", "I2", T0.AddHours(3).AddMinutes(20));
                foreach (var d in new[] { d6, d7, d8 }) b.Play(d, d.At);
                b.RequestSync();
                foreach (var d in new[]
                         {
                             Win("tx-b2-1", "b2-a4", "L4", 110, T0.AddHours(3).AddMinutes(10), 30),
                             Win("tx-b2-2", "b2-a5", "L2", 320, T0.AddHours(3).AddMinutes(15)),
                             Earn("tx-b2-3", "b2-e2", "I2", T0.AddHours(3).AddMinutes(20))
                         })
                    b2.Play(d, d.At);
                b2.Restart();
                b2.RequestSync();
                var d9 = Win("tx-b3-1", "b3-a3", "L3", 300, T0.AddHours(3).AddMinutes(30), 40);
                var d10 = Earn("tx-b3-2", "b3-e2", "I2", T0.AddHours(3).AddMinutes(35));
                b3.Play(d9, d9.At);
                b3.Play(d10, d10.At);
                b3.RequestSync();
                var d11 = Win("tx-b4-1", "b4-a4", "L4", 110, T0.AddHours(3).AddMinutes(40), 30);
                b4.Play(d11, d11.At);
                b4.RequestSync();

                ch.ReconnectA2 = Reconnect(a2, server, T0.AddHours(4), null, out _);
                var docOnlyServer = server.Clone();
                var conflictServer = server.Clone();
                var regressionServer = server.Clone();
                allServers.AddRange(new[] { docOnlyServer, conflictServer, regressionServer });

                // (i) main: B replays its diffs, then the document merge.
                ch.ReconnectB = ReconnectCapturing(b, server, T0.AddHours(5), out ch.CloudBeforeBSync, out var mergeB);
                ch.MergeBResult = mergeB.Result;
                ch.CloudFinal = server.Text;
                // (ii) doc-only: B2 lost its queue on restart.
                ch.ReconnectB2 = Reconnect(b2, docOnlyServer, T0.AddHours(5), null, out _);
                ch.CloudDocOnly = docOnlyServer.Text;
                // (iii) conflict: B3 cleared L3 at another time.
                ch.ReconnectB3 = ReconnectCapturing(b3, conflictServer, T0.AddHours(5), out ch.CloudConflictBeforeSync, out _);
                ch.CloudConflictAfterSync = conflictServer.Text;
                var b3Resolved = Restore(conflictServer, MigrationTrigger.NewDevice, "device-b3", null, out _);
                allDevices.Add(b3Resolved);
                ch.LocalB3AfterResolve = b3Resolved.Local.ToCanonical();
                // (iv) one edit since an older sync point: the gate cannot order the revisions and fails closed.
                ch.ReconnectB4 = ReconnectCapturing(b4, regressionServer, T0.AddHours(5), out ch.CloudRegressionBeforeSync, out _);
                ch.CloudRegressionAfterSync = regressionServer.Text;

                ch.SyncedAttempts = new List<string> { "a1", "a2", "a3r", "a4", "a5" };
                ch.SyncedEarns = new List<string> { "e1", "e2" };
                ch.SyncedGrantLevels = new List<string> { "L1", "L2", "L3", "L4" };
                ch.SyncedGrantAmounts = new List<long> { 20, 50, 40, 30 };

                // 5. Premium / purchase / ad grants (store restore and authoritative premium balance are on hold).
                ch.Premium = new List<string>();
                ch.PremiumCloudUnchanged = new List<bool>();
                foreach (var (name, diff) in new[]
                         {
                             ("iap-local", Grant("tx-p-1", RewardSources.Purchase, "txn-1", "Coins", 100, T0.AddHours(6))),
                             ("ad_ssv-local", Grant("tx-p-2", RewardSources.AdServerSideVerified, "ad-1", "Boosters", 1, T0.AddHours(6))),
                             ("gems-local", Grant("tx-p-3", RewardSources.Chest, "gem-chest", "PremiumGems", 5, T0.AddHours(6)))
                         })
                {
                    var premiumServer = server.Clone();
                    var p = Restore(premiumServer, MigrationTrigger.NewDevice, "device-b", null, out _);
                    allServers.Add(premiumServer);
                    allDevices.Add(p);
                    var played = p.Play(diff, diff.At);
                    p.RequestSync();
                    var before = premiumServer.Text;
                    var outs = Reconnect(p, premiumServer, T0.AddHours(7), null, out _);
                    ch.Premium.Add(name + ":" + played + "|" + string.Join("|", outs));
                    ch.PremiumCloudUnchanged.Add(before == premiumServer.Text);
                }
                {
                    var remoteServer = server.Clone();
                    var q = Restore(remoteServer, MigrationTrigger.NewDevice, "device-b", null, out _);
                    allServers.Add(remoteServer);
                    allDevices.Add(q);
                    var played = q.Play(Win("tx-q-1", "q-a6", "L5", 150, T0.AddHours(6)), T0.AddHours(6));
                    q.RequestSync();
                    remoteServer.Clock = T0.AddHours(6).AddMinutes(30);
                    remoteServer.ApplyDirect(Grant("backend-iap-1", RewardSources.Purchase, "txn-remote-1", "Coins", 100, T0.AddHours(6).AddMinutes(30)));
                    var outs = ReconnectCapturing(q, remoteServer, T0.AddHours(7), out var before, out _);
                    ch.Premium.Add("iap-remote:" + played + "|" + string.Join("|", outs));
                    ch.PremiumCloudUnchanged.Add(before == remoteServer.Text);
                }

                // 6. A diff still queued on a device, then export and deletion (unconfirmed, unscheduled, confirmed+scheduled).
                ch.PendingAtDeletion = a2.Play(Win("tx-a2-2", "a2-pending", "L4", 110, T0.AddHours(8)), T0.AddHours(8));
                var retention = new DataRetentionLog();
                var export = DataRetentionRecord.Create(game, DataRetentionAction.ExportRequest, true, false);
                var exportOk = DataExportRetentionGate.CanProcessDataAction(game, export, DataRetentionPolicy.Default, out var exportWhy);
                ch.ExportGate = "export=" + exportOk + ":" + exportWhy;
                if (exportOk)
                {
                    retention.Record(game, nameof(DataRetentionAction.ExportRequest));
                    ch.ExportDocument = server.Text;
                    ch.ExportLedger = server.Ledgers[server.Key];
                }
                var devices = allDevices.ToArray();
                var servers = allServers.ToArray();
                ch.PurgeScope = "devices=" + devices.Length + ",cloud_branches=" + servers.Length;
                var deletions = new DeletionAuditLog();
                var requestor = "requestor-" + Sha(game + "/" + Player).Substring(0, 12);
                var request = DeletionRequest.Create(game, DeletionScope.Full, requestor);
                var del = DeletionFlowGate.CanInitiateDeletion(game, DeletionPolicy.Default);
                ch.DeletionGate = "delete=" + del.eligible + ":" + del.reason + ";confirm=" + DeletionFlowGate.RequiresConfirmation(DeletionPolicy.Default);
                ch.StoresBeforeDeletion = Stores(servers, devices, migrations, links);
                deletions.Record(request, false, "AwaitingExplicitConfirmation");
                ch.Unconfirmed = "unconfirmed=kept:" + Stores(servers, devices, migrations, links);
                var unscheduled = DataRetentionRecord.Create(game, DataRetentionAction.DeletionRequest, true, false);
                DataExportRetentionGate.CanProcessDataAction(game, unscheduled, DataRetentionPolicy.Default, out var unscheduledWhy);
                ch.Unscheduled = "purge_not_scheduled=" + unscheduledWhy + ";kept:" + Stores(servers, devices, migrations, links);
                var gates = new List<string>();
                foreach (var action in new[] { DataRetentionAction.DeletionRequest, DataRetentionAction.BackupPurge, DataRetentionAction.SdkDataPurge })
                {
                    var ok = DataExportRetentionGate.CanProcessDataAction(game, DataRetentionRecord.Create(game, action, true, true),
                        DataRetentionPolicy.Default, out _);
                    gates.Add((action == DataRetentionAction.DeletionRequest ? "deletion" : action == DataRetentionAction.BackupPurge ? "backup" : "sdk") + "=" + ok);
                    if (ok) retention.Record(game, action.ToString());
                }
                ch.PurgeGates = string.Join(";", gates);
                Assert.IsTrue(del.eligible && DeletionFlowGate.IsFullScopeDeletion(request));
                deletions.Record(request, true, "ConfirmedAndPurgeScheduled");
                var removed = servers.Where(x => x.Transactions.ContainsKey(x.Key))
                    .Select(x => (x.Transactions[x.Key], x.TransactionValues[x.Key])).ToList();
                Delete(servers, devices, migrations, links);
                ch.StoresAfterDeletion = Stores(servers, devices, migrations, links);
                ch.Remnants = Remnants(servers, devices, migrations, links, removed);
                ch.DeletionAuditCount = deletions.Count;
                ch.RetentionLogCount = retention.Count;
                ch.AuditsArePlayerFree = deletions.HasEntry(game) && retention.HasEntry(game) && !requestor.Contains(Player) &&
                                         !retention.HasEntry(Player);
                return ch;
            }

            private static Chain WonderPopChain()
            {
                var game = WonderPop;
                var c = new Ctx(game);
                var server = new Server(c);
                var ch = new Chain();
                var origin = c.Origin();
                var a = new Device(c, origin) { Origin = origin };
                a.Guests.Store(new GuestIdentity(game, GuestKey, false));
                var d1 = Win("tx-a-1", "a1", "L1", 120, T0.AddMinutes(10), 20);
                ch.WpPlay = new List<string> { a.Play(d1, d1.At), a.RequestSync() };
                ch.WpSave = SaveSnapshotGate.CanSaveLocally(game, SaveField.Progression, SaveSchemaPolicy.Default).Reason;
                ch.WpQueue = OfflineQueueGate.CanEnqueue(game, OfflineEntry.Create(game, QueuedOperation.ProgressUpdate, 1),
                    OfflineQueuePolicy.Default).Reason;
                ch.WpEntitlementQueue = a.TryQueueEntitlement();
                ch.WpQueueDepth = a.Queue.Count;
                ch.WpLocalRevision = a.Local.Revision;
                Reconnect(a, server, T0.AddHours(1), null, out _);
                ch.WpCloud = server.Connect(origin);
                ch.WpServerDocs = server.Docs.Count + server.Ledgers.Count + server.Transactions.Count;
                ch.WpTransaction = TransactionIdempotencyGate.CanProcessTransaction(game,
                    TransactionId.FromExisting("tx-a-1", game, "offline_queue"), IdempotencyPolicy.Default).Reason;
                var mig = DeviceMigrationGate.CanMigrate(game, MigrationPolicy.Default);
                ch.WpMigration = mig.Reason;
                ch.WpLink = AccountLinkGate.CanLink(game, AccountLinkPolicy.Default).Reason;
                // A pair that would merge for any other profile: two devices diverged from the same sync point.
                var parts = new List<string>();
                var left = ApplyDiff(c, origin, d1, d1.At, parts);
                var right = ApplyDiff(c, origin, Earn("tx-b-1", "e1", "I1", T0.AddMinutes(15)), T0.AddMinutes(15), parts);
                ch.WpMerge = ProgressMergeGate.TryAutoMerge(game, ConflictRecord.Create(game, left.Revision, right.Revision),
                    left.ToCanonical(), right.ToCanonical(), c.Graph, c.Catalog, TrustedUtcAnchor.Server(T0.AddHours(1)));
                var ledger = new RewardLedger(game, Player);
                ch.WpPremium = new List<string>();
                foreach (var (name, source, asset) in new[]
                         {
                             ("iap", RewardSources.Purchase, "Coins"), ("gems", RewardSources.Chest, "PremiumGems"),
                             ("ad_ssv", RewardSources.AdServerSideVerified, "Boosters")
                         })
                {
                    var res = ledger.TryGrant(new RewardLedgerRequest(game, Player, source, name + "-1",
                        new Dictionary<string, long> { [asset] = 5 }, T0), TrustedUtcAnchor.Server(T0));
                    Assert.AreEqual(RewardLedgerOutcome.Rejected, res.Outcome, name);
                    ch.WpPremium.Add(name + "=" + res.Reason);
                }
                ch.WpDeletion = DeletionFlowGate.CanInitiateDeletion(game, DeletionPolicy.Default).reason;
                var exportOk = DataExportRetentionGate.CanProcessDataAction(game,
                    DataRetentionRecord.Create(game, DataRetentionAction.ExportRequest, true, false), DataRetentionPolicy.Default, out var exportWhy);
                ch.WpExport = "export=" + exportOk + ":" + exportWhy;
                DataExportRetentionGate.CanProcessDataAction(game,
                    DataRetentionRecord.Create(game, DataRetentionAction.AuditLog, false, false), DataRetentionPolicy.Default, out var auditWhy);
                ch.WpNonUserAudit = auditWhy;
                return ch;
            }
        }

        private static List<string> ReconnectCapturing(Device dev, Server server, DateTime at, out string cloudBeforeSync,
            out ProgressMergeResult merge)
        {
            // Same as Reconnect, but records the cloud copy right before the SaveSync entry is processed.
            server.Clock = at;
            merge = null;
            cloudBeforeSync = null;
            var outs = new List<string> { "cloud=" + server.Connect(dev.Origin) };
            while (dev.Queue.Count > 0)
            {
                var e = dev.Queue.Dequeue();
                if (OfflineQueueGate.RequiresSync(e))
                {
                    cloudBeforeSync = server.Text;
                    var (r, commit) = server.Sync(dev.Local);
                    merge = r;
                    outs.Add("sync=" + (r.Merged ? "merged" : r.Strategy + ":" + r.Reason));
                    if (commit != null) dev.Adopt(commit);
                    continue;
                }
                var d = dev.Payloads[e.SequenceId];
                dev.Payloads.Remove(e.SequenceId);
                outs.Add(d.Tx + ":" + server.Apply(d));
            }
            return outs;
        }

        private static List<string> RestoreNegatives(string cloudText)
        {
            var outs = new List<string>();
            foreach (var (name, text) in new[]
                     {
                         ("doc-trailing-space", cloudText + " "),
                         ("doc-unknown-field", cloudText.Substring(0, cloudText.Length - 1) + ",\"zz\":1}"),
                         ("doc-schema-version-2", cloudText.Replace("\"schemaVersion\":1", "\"schemaVersion\":2"))
                     })
            {
                Assert.IsFalse(ProgressSaveState.TryParse(text, out var s, out var why), name);
                Assert.IsNull(s, name);
                outs.Add(name + "=" + why);
            }
            Assert.IsTrue(ProgressSaveState.TryParse(cloudText, out var state, out _));
            var tampered = state.RewardLedgerSnapshot.Replace("\"Coins\":20", "\"Coins\":2000");
            Assert.AreNotEqual(state.RewardLedgerSnapshot, tampered, "the tamper must change the ledger");
            var ledger = RewardLedger.FromSnapshot(tampered);
            Assert.IsFalse(ledger.Succeeded);
            outs.Add("ledger-amount-tampered=" + ledger.Reason);
            return outs;
        }

        private static string Stores(Server[] servers, Device[] devices, MigrationAuditLog migrations, LinkAuditLog links) =>
            "docs=" + servers.Sum(x => x.Docs.Count) + ",ledgers=" + servers.Sum(x => x.Ledgers.Count) +
            ",tx=" + servers.Sum(x => x.Transactions.Values.Sum(t => t.Count)) + ",tokens=" + servers.Sum(x => x.Tokens.Count) +
            ",local=" + devices.Count(d => d.Local != null) + ",queued=" + devices.Sum(d => d.Queue.Count + d.Payloads.Count) +
            ",guests=" + devices.Sum(d => d.Guests.Count) + ",revisions=" + devices.Sum(d => d.Revisions.Count) +
            ",migrations=" + migrations.Count + ",links=" + links.Count;

        /// <summary>TEST-SIDE deletion executor (the engine has no runtime deletion executor and no persistence): it removes
        /// the stand-in cloud entries and calls the runtime stores' own Clear(); the remnant check then reads the runtime
        /// stores back through Count/HasEntry/TryGet/IsRecorded. Clear() is all-or-nothing (see case 07).</summary>
        private static void Delete(Server[] servers, Device[] devices, MigrationAuditLog migrations, LinkAuditLog links)
        {
            foreach (var server in servers)
            {
                server.Docs.Remove(server.Key);
                server.Ledgers.Remove(server.Key);
                if (server.Transactions.TryGetValue(server.Key, out var tx)) tx.Clear();
                server.Transactions.Remove(server.Key);
                server.TransactionValues.Remove(server.Key);
                server.Tokens.Clear();
            }
            foreach (var d in devices)
            {
                d.Local = null;
                d.Queue.Clear();
                d.Payloads.Clear();
                d.Guests.Clear();
                d.Revisions.Clear();
            }
            migrations.Clear();
            links.Clear();
        }

        private static List<string> Remnants(Server[] servers, Device[] devices, MigrationAuditLog migrations, LinkAuditLog links,
            List<(IdempotencyLedger Ledger, List<string> Values)> removed)
        {
            var found = new List<string>();
            var game = servers[0].C.Game;
            for (var i = 0; i < servers.Length; i++)
            {
                var server = servers[i];
                if (server.Docs.ContainsKey(server.Key) || server.Docs.Values.Any(t => t.Contains(Player))) found.Add("cloud" + i + "-save-doc");
                if (server.Ledgers.ContainsKey(server.Key) || server.Ledgers.Values.Any(t => t.Contains(Player))) found.Add("cloud" + i + "-ledger");
                if (server.Transactions.ContainsKey(server.Key)) found.Add("cloud" + i + "-transactions");
                if (server.Tokens.Count != 0 || server.Tokens.HasEntry(game)) found.Add("cloud" + i + "-provider-token");
            }
            if (removed.Any(r => r.Ledger.Count != 0 || r.Values.Any(r.Ledger.IsRecorded))) found.Add("transactions");
            for (var i = 0; i < devices.Length; i++)
            {
                var d = devices[i];
                if (d.Local != null) found.Add("device" + i + "-save-doc");
                if (d.Queue.Count != 0 || d.Payloads.Count != 0) found.Add("device" + i + "-queue");
                if (d.Guests.Count != 0 || d.Guests.TryGet(game, out _)) found.Add("device" + i + "-guest");
                if (d.Revisions.Count != 0 || d.Revisions.TryGet(game, out _)) found.Add("device" + i + "-revisions");
            }
            if (migrations.Count != 0 || migrations.HasEntry(game)) found.Add("migration-audit");
            if (links.Count != 0 || links.HasEntry(game)) found.Add("link-audit");
            return found;
        }

        // ---------------- helpers ----------------

        private static ProgressSaveState Parse(string text)
        {
            Assert.IsTrue(ProgressSaveState.TryParse(text, out var s, out var why), why);
            return s;
        }

        private static RewardLedger LedgerOf(ProgressSaveState s)
        {
            var r = RewardLedger.FromSnapshot(s.RewardLedgerSnapshot);
            Assert.IsTrue(r.Succeeded, r.Reason);
            return r.Ledger;
        }

        /// <summary>Document content without revision/time bookkeeping.</summary>
        private static string Content(ProgressSaveState s) => string.Join("|", Summary(s));

        private static IEnumerable<string> Summary(ProgressSaveState s)
        {
            var l = LedgerOf(s);
            return new[]
            {
                "stars=" + string.Join(",", s.Unlocks.HighestStars.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value)),
                "unlocked=" + string.Join(",", s.Unlocks.UnlockedLevelIds.OrderBy(x => x, StringComparer.Ordinal)),
                "attempts=" + string.Join(",", s.Unlocks.ProcessedAttemptIds.OrderBy(x => x, StringComparer.Ordinal)),
                "earns=" + string.Join(",", s.Collection.ProcessedEarnIds.OrderBy(x => x, StringComparer.Ordinal)),
                "sets=" + string.Join(",", s.Collection.CompletedSetIds.OrderBy(x => x, StringComparer.Ordinal)),
                "first_clear=" + string.Join(",", l.InstanceIds(RewardSources.FirstClear)),
                "coins=" + l.Balance(CurrencyType.Coins), "gems=" + l.Balance(CurrencyType.PremiumGems), "keys=" + l.Count
            };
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
