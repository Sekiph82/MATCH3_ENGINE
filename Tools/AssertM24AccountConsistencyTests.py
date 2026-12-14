#!/usr/bin/env python3
"""ENG-M24-005 fail-closed check of the account and cloud consistency matrix in Unity NUnit XML.

usage: AssertM24AccountConsistencyTests.py --expected-sha <40-hex sha> --repo <git checkout> [--expected-engine-api 1.0.0]
       <nunit-xml> [<nunit-xml> ...]

Exits non-zero unless every named case of Match3.Engine.Tests.Editor.AccountCloudConsistencyMatrixTests ran and passed
exactly once for every real game profile and every case carries exactly one well-formed M24A1 receipt naming the
expected 40-hex source SHA and the pinned engine API, a clean working tree (tree=clean, why=none, gen= only the
allowed Unity-generated file), compile-settings (defs=) and source (src=) hashes equal to the hashes recomputed from
the expected commit in --repo, the pinned invariant string (inv=) for its case and profile class, and the pinned golden
digest: one digest per case shared by the four account/cloud-eligible profiles, and a separately pinned Wonder_Pop
digest (Wonder_Pop is assert-only: every account/cloud path refuses it and its merge stays prohibited). Skipped,
Inconclusive, missing, duplicated, unexpected or failed cases are all failures. The tree, defs= and src= rules are
imported from AssertM24CoreRegressionTests.py.

RUN PRECONDITION: restore the files Unity rewrites during a batch run before EVERY Unity run, e.g.
  git checkout -- Assets/AddressableAssetsData ProjectSettings
or the next run's receipts report tree=dirty (why=status) and this check fails closed.

A PASS here is a builder-run check only. ENG-M24-005 acceptance still needs the real Cloudflare backend, real devices,
redacted Drive evidence and independent read-only QA; store restore and the authoritative premium balance are excluded
(monetization-adjacent, on hold).
"""
import argparse
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

sys.dont_write_bytecode = True  # never leave Tools/__pycache__ in the checked tree
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import AssertM24CoreRegressionTests as core  # noqa: E402  (shared tree/defs/src rules)

FIXTURE = "Match3.Engine.Tests.Editor.AccountCloudConsistencyMatrixTests"
PROFILES = core.PROFILES
SINGLE = ("M24_005_00_MatrixCoversFiveProfilesAndShippedPoliciesAreUnchanged",
          "M24_005_07_SharedRuntimeStoresHaveNoPerPlayerPurge")
PER_PROFILE = (
    "M24_005_01_GuestOfflinePlayIsQueuedAndReplayedExactlyOnce",
    "M24_005_02_ReinstallRestoresTheCloudVerifiedStateOnly",
    "M24_005_03_DeviceSwitchConflictsMergeOrStayManualWithoutLossOrDoubleGrant",
    "M24_005_04_PremiumIapAndAdGrantsStayManualRequired",
    "M24_005_05_ExportThenConfirmedDeletionLeavesNoRemnants",
    "M24_005_06_EndToEndChainLosesNothingGrantsOnceAndDeletesEverything",
    "M24_005_08_DeletionGatesAgreeExceptTheObservedWonderPopContradiction",
)
NAME = re.compile(r"^" + re.escape(FIXTURE) + r'\.(M24_005_\d\d_\w+)(?:\("([^"]*)"\))?$')
ASSERT_ONLY_PROFILE = "Wonder_Pop"
# single ("ALL") case -> (digest, invariants)
SINGLE_PINS = {
    "M24_005_00_MatrixCoversFiveProfilesAndShippedPoliciesAreUnchanged":
        ("6cba37447cbe19af1d026ec7bf6583e8bd0bcc9db104436ccae8acfbd5e836d1",
         "profiles=5,policies=shipped,store_restore=ON_HOLD,premium_balance=ON_HOLD"),
    # control: Clear() is the only purge API and wipes a second player too (documented hazard, not a fix)
    "M24_005_07_SharedRuntimeStoresHaveNoPerPlayerPurge":
        ("0c563a198a7d024dd22ea9341df875865b77738138af0701a3a2ec91cc2a70ad",
         "per_player_purge_api=none,clear_wipes_other_player=4,keyed_by_game_overwrite=2"),
}
# case -> (eligible digest, Wonder_Pop digest); also pinned inside the fixture.
DIGESTS = {
    "M24_005_01_GuestOfflinePlayIsQueuedAndReplayedExactlyOnce":
        ("599ce50c1996bb2c1da7730a0bd1d08a66e44c312b65f89650fb5c39966bd497",
         "471700326bebbcf2a6c164ce8cb86a5ad7d5eaf215580ad6fc4855ea7e199447"),
    "M24_005_02_ReinstallRestoresTheCloudVerifiedStateOnly":
        ("89b4e63a16ed5225282256d568c2a66aad04837c0bec48415d2b30b05737968c",
         "c8b463f53cef7c771564d7b5944ba8e003da6b2776a6ddd4595c316a7314b954"),
    "M24_005_03_DeviceSwitchConflictsMergeOrStayManualWithoutLossOrDoubleGrant":
        ("d924af0465f4d7f746b4e1bfefed14d0c1914d7d6cbe4f19c8ef19ff68ae3ba5",
         "a2bfb06db140395f7641fd3f3e260da5d8df33677fda2b531f8eb1003feca1d4"),
    "M24_005_04_PremiumIapAndAdGrantsStayManualRequired":
        ("12ca33484d8eaa90473a3756fdedbc16ebe6e0b621674166d50a49c398d22941",
         "cd60933dd5ff96d3941ffe36ebaf5308b83e6eab3ef229f8a67bf66c3058dd38"),
    "M24_005_05_ExportThenConfirmedDeletionLeavesNoRemnants":
        ("8f5acd0fa1482bc453882f19b1e50b633249c1fd1c1eff1d8dc457e491bcdfd8",
         "b6c8daafaa1c85e5b7899fdf3baacaf8bc4c2afe495e1cac96cba248111d353e"),
    "M24_005_06_EndToEndChainLosesNothingGrantsOnceAndDeletesEverything":
        ("17380564dbf96a8a928a75115be0f723c7d11b17b89a5d141bf3766a2373712d",
         "259b9cacd38c4909848ea71493e89d2b5ed3c69d1a35fb63f88f275f5002827d"),
    "M24_005_08_DeletionGatesAgreeExceptTheObservedWonderPopContradiction":
        ("d9933cce5f800ebddfd84377c7a7d3d0915efd78108eed92b04e198d2f7c5a75",
         "5be04c38acdd360b9ab10e629607c5cb4806eefcb2b826c30b1f684b622bd312"),
}
# case -> (eligible invariants, Wonder_Pop invariants): the fixture's own assertions in one auditable line.
INVARIANTS = {
    "M24_005_01_GuestOfflinePlayIsQueuedAndReplayedExactlyOnce":
        ("queued=4,replayed=3,retry_duplicates=3,direct_duplicates=3,coins=70,grants=2,double_grant=0",
         "queued=0,cloud_docs=0,wp=prohibited"),
    "M24_005_02_ReinstallRestoresTheCloudVerifiedStateOnly":
        ("restore=cloud_exact,lost_synced=0,unsynced_before_uninstall=device_local_not_restorable,tamper_refused=4",
         "restore=prohibited,wp=prohibited"),
    "M24_005_03_DeviceSwitchConflictsMergeOrStayManualWithoutLossOrDoubleGrant":
        ("replay_merge=merged,doc_only_merge=merged,grant_time_conflict=ManualRequired,revision_regression=ManualRequired,"
         "coins_final=140,coins_conflict=110,lost=0,double_grant=0",
         "merge=WonderPopMergeProhibited,wp=prohibited"),
    "M24_005_04_PremiumIapAndAdGrantsStayManualRequired":
        ("premium_sync=ManualRequired,entitlement_queue=refused,cloud_premium_gems=0,store_restore=ON_HOLD",
         "premium=refused_by_ledger,wp=prohibited"),
    "M24_005_05_ExportThenConfirmedDeletionLeavesNoRemnants":
        ("export=full,unconfirmed_deleted=0,remnants=0,audit_player_free=true",
         "deletion=WonderPopDeletionProhibited,cloud_docs=0,wp=prohibited"),
    "M24_005_06_EndToEndChainLosesNothingGrantsOnceAndDeletesEverything":
        ("lost=0,double_grant=0,coins=140,grants=4,remnants=0,premium=ManualRequired",
         "steps_refused=8,cloud_docs=0,merge=WonderPopMergeProhibited,wp=prohibited"),
    # observed Wonder_Pop gate contradiction: an open owner/privacy flag, not a decision
    "M24_005_08_DeletionGatesAgreeExceptTheObservedWonderPopContradiction":
        ("deletion_flow=permits,retention_deletion=permits,local_save=permits,gates_agree=true",
         "deletion_flow=WonderPopDeletionProhibited,retention_deletion=permits,local_save=WonderPopSaveProhibited,"
         "gates_agree=false,owner_privacy_flag=OPEN_NO_DECISION"),
}
RECEIPT = re.compile(
    r"M24A1\|case=(?P<case>[\w]+)\|profile=(?P<profile>[\w]+)\|engineApi=(?P<api>\d+\.\d+\.\d+)"
    r"\|sha=(?P<sha>[0-9a-f]{40}|UNKNOWN)\|tree=(?P<tree>clean|dirty|UNKNOWN)"
    r"\|why=(?P<why>none|UNKNOWN|(?:status|ignored|flags)(?:,(?:status|ignored|flags))*)"
    r"\|gen=(?P<gen>none|UNKNOWN|[\w./\-]+(?:,[\w./\-]+)*)\|defs=(?P<defs>[0-9a-f]{64}|UNKNOWN)"
    r"\|src=(?P<src>[0-9a-f]{64}|UNKNOWN)\|inv=(?P<inv>[\w=,]+)\|digest=(?P<digest>[0-9a-f]{64})")


def fail(errors):
    for e in errors:
        print("FAIL: " + e)
    print("UNITY_M24_005_ACCOUNT_CONSISTENCY=FAIL")
    sys.exit(1)


def receipts_of(case):
    texts = []
    for path in ("reason/message", "output"):
        node = case.find(path)
        if node is not None and node.text:
            texts.append(node.text)
    return sorted({m.group(0) for t in texts for m in RECEIPT.finditer(t)})


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--expected-sha", required=True)
    ap.add_argument("--repo", required=True, help="git checkout containing the expected commit")
    ap.add_argument("--expected-engine-api", default=core.ENGINE_API)
    ap.add_argument("xml", nargs="+")
    args = ap.parse_args()
    expected_sha = args.expected_sha.strip()
    if not re.fullmatch(r"[0-9a-f]{40}", expected_sha):
        fail(["--expected-sha must be the full 40-character lowercase hex commit SHA"])
    if args.expected_engine_api != core.ENGINE_API:
        fail(["--expected-engine-api %s is not the pinned %s" % (args.expected_engine_api, core.ENGINE_API)])
    try:
        resolved = subprocess.run(["git", "-C", args.repo, "rev-parse", "--verify", expected_sha + "^{commit}"],
                                  check=True, capture_output=True).stdout.decode().strip()
        expected_src, expected_defs = core.source_hash_at(args.repo, expected_sha)
    except (subprocess.CalledProcessError, OSError) as e:
        fail(["cannot read expected commit %s from %s: %s" % (expected_sha, args.repo, e)])
    if resolved != expected_sha:
        fail(["expected SHA does not resolve to itself in --repo"])

    errors = []
    seen = {}
    for path in args.xml:
        root = ET.parse(path).getroot()
        for case in root.iter("test-case"):
            fullname = case.get("fullname", "")
            if not fullname.startswith(FIXTURE + "."):
                continue
            m = NAME.match(fullname)
            if not m:
                errors.append("unparseable case name " + fullname)
                continue
            key = (m.group(1), m.group(2) or "ALL")
            if key in seen:
                errors.append("duplicated case %s(%s)" % key)
                continue
            seen[key] = case

    expected = {(c, "ALL") for c in SINGLE} | {(c, p) for c in PER_PROFILE for p in PROFILES}
    for key in sorted(expected - set(seen)):
        errors.append("missing (NOT_RUN) case %s(%s)" % key)
    for key in sorted(set(seen) - expected):
        errors.append("unexpected case %s(%s)" % key)

    digests = {}
    gens = set()
    invs = set()
    for key in sorted(set(seen) & expected):
        case = seen[key]
        result = case.get("result")
        if result != "Passed":
            errors.append("case %s(%s) result=%s label=%s" % (key[0], key[1], result, case.get("label")))
            continue
        found = receipts_of(case)
        if len(found) != 1:
            errors.append("case %s(%s) has %d distinct receipts" % (key[0], key[1], len(found)))
            continue
        r = RECEIPT.match(found[0])
        if r.group("case") != key[0] or r.group("profile") != key[1]:
            errors.append("receipt/case mismatch for %s(%s): %s" % (key[0], key[1], found[0]))
        if r.group("sha") != expected_sha:
            errors.append("source SHA %s in %s(%s) does not match expected %s" % (r.group("sha"), key[0], key[1], expected_sha))
        if r.group("api") != core.ENGINE_API:
            errors.append("engine API %s in %s(%s) is not the pinned %s" % (r.group("api"), key[0], key[1], core.ENGINE_API))
        if r.group("tree") != "clean" or r.group("why") != "none":
            errors.append("working tree was %s (why=%s) when %s(%s) ran" % (r.group("tree"), r.group("why"), key[0], key[1]))
        if r.group("src") != expected_src:
            errors.append("source hash %s in %s(%s) differs from expected commit's %s"
                          % (r.group("src"), key[0], key[1], expected_src))
        if r.group("defs") != expected_defs:
            errors.append("compile settings hash (defs=: " + ",".join(core.COMPILE_SETTINGS_KEYS) + ") %s in %s(%s) differs "
                          "from expected commit's %s" % (r.group("defs"), key[0], key[1], expected_defs))
        gen = r.group("gen")
        if gen == "UNKNOWN":
            errors.append("Unity-generated edit list unknown in %s(%s)" % key)
        elif gen != "none":
            names = gen.split(",")
            outside = sorted(set(names) - core.UNITY_GENERATED_FILES)
            if outside:
                errors.append("modified files outside the allowed Unity-generated set in %s(%s): %s"
                              % (key[0], key[1], ",".join(outside)))
            if len(names) != len(set(names)) or names != sorted(names):
                errors.append("malformed Unity-generated edit list in %s(%s): %s" % (key[0], key[1], gen))
        gens.add(gen)
        if key[1] == "ALL":
            want_digest, want_inv = SINGLE_PINS[key[0]]
        else:
            column = 1 if key[1] == ASSERT_ONLY_PROFILE else 0
            want_digest, want_inv = DIGESTS[key[0]][column], INVARIANTS[key[0]][column]
            digests.setdefault((key[0], column), set()).add(r.group("digest"))
        if r.group("digest") != want_digest:
            errors.append("digest %s for %s(%s) is not the pinned %s" % (r.group("digest"), key[0], key[1], want_digest))
        if r.group("inv") != want_inv:
            errors.append("invariants %s for %s(%s) are not the pinned %s" % (r.group("inv"), key[0], key[1], want_inv))
        invs.add(r.group("inv"))

    for (case_name, column), values in sorted(digests.items()):
        if column == 0 and len(values) > 1:
            errors.append("eligible-profile-dependent digest for " + case_name + ": " + repr(sorted(values)))

    if errors:
        fail(errors)
    print("UNITY_M24_005_ACCOUNT_CONSISTENCY=PASS CASES=%d PROFILES=%d SKIPPED=0 INCONCLUSIVE=0 SHA=%s ENGINE_API=%s "
          "TREE=clean DEFS=%s SRC=%s UNITY_GENERATED_EDITS=%s INVARIANT_LINES=%d"
          % (len(expected), len(PROFILES), expected_sha, core.ENGINE_API, expected_defs, expected_src,
             ";".join(sorted(gens)), len(invs)))
    print("EXCLUDED_ON_HOLD=store_restore,authoritative_premium_balance")
    print("OWNER_PRIVACY_FLAG=Wonder_Pop deletion gates disagree (DataExportRetentionGate permits, DeletionFlowGate refuses); "
          "OPEN_NO_DECISION")
    print("ENG_M24_005_ACCEPTANCE=NOT_VERIFIED (needs the real Cloudflare backend, real devices, redacted Drive evidence "
          "and independent read-only QA)")

if __name__ == "__main__":
    main()
