#!/usr/bin/env python3
"""ENG-M24-009 fail-closed check of the five-game demo contract in Unity NUnit XML.

usage: AssertM24DemoContractTests.py --expected-sha <40-hex sha> --repo <git checkout> [--expected-engine-api 1.0.0]
       <nunit-xml> [<nunit-xml> ...]

Exits non-zero unless every named case of Match3.Engine.Tests.Editor.FiveGameDemoContractTests ran and passed exactly
once for every real game profile and every case carries exactly one well-formed M24D1 receipt naming the expected
40-hex source SHA and the pinned engine API, a clean working tree (tree=clean, why=none, gen= only the allowed
Unity-generated file), compile-settings (defs=) and source (src=) hashes equal to the hashes recomputed from the
expected commit in --repo, the pinned invariant string (inv=) for its case and profile class, and the pinned golden
digest: one digest per case shared by the four non-Wonder_Pop profiles and a separately pinned Wonder_Pop digest
(Wonder_Pop runs the same neutral flow and is assert-only for ads/IAP). It also reads the five Engine-authored demo
packs from the expected commit and fails unless their SHA-256 (LF form) equal the pinned values and they are
identical except gameId. Skipped, Inconclusive, missing, duplicated, unexpected or failed cases are all failures. The
tree, defs= and src= rules are imported from AssertM24CoreRegressionTests.py.

RUN PRECONDITION: restore the files Unity rewrites during a batch run before EVERY Unity run, e.g.
  git checkout -- Assets/AddressableAssetsData ProjectSettings
or the next run's receipts report tree=dirty (why=status) and this check fails closed.

A PASS here is a builder-run check only. ENG-M24-009 acceptance still needs the game repositories' own
Home/World/Chapter/Level/Results screens, a tested device/editor build, redacted Drive evidence and independent
read-only QA. The packs are Engine-authored fixtures, not Level Factory output.
"""
import argparse
import hashlib
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

sys.dont_write_bytecode = True  # never leave Tools/__pycache__ in the checked tree
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import AssertM24CoreRegressionTests as core  # noqa: E402  (shared tree/defs/src rules)

FIXTURE = "Match3.Engine.Tests.Editor.FiveGameDemoContractTests"
PROFILES = core.PROFILES
SINGLE = ("M24_009_00_FiveNeutralEngineAuthoredPacksAndShippedDefaults",)
PER_PROFILE = (
    "M24_009_01_CanonicalPackIsAcceptedAndTamperingIsRefused",
    "M24_009_02_HomeWorldChapterLevelResultsFlow",
    "M24_009_03_OneToThreeStarsFirstClearAndUnlock",
    "M24_009_04_TasksDailyAndEconomyGrantExactlyOnce",
    "M24_009_05_DemoFlowNeedsNoAdsOrIapAndPacksCarryNoMonetization",
    "M24_009_06_EndToEndDemoIsDeterministic",
)
NAME = re.compile(r"^" + re.escape(FIXTURE) + r'\.(M24_009_\d\d_\w+)(?:\("([^"]*)"\))?$')
ASSERT_ONLY_PROFILE = "Wonder_Pop"
PACK_DIR = "Packages/com.match3.engine/Tests/Editor/Fixtures/DemoPacks/"
# Engine-authored demo packs at the expected commit: SHA-256 of the committed (LF) bytes.
PACK_SHA256 = {
    "Coral_Rescue": "6c433c4ab9d5cd9466ab421cd1fe66381ead30d43cab875846ffaf101c90e3f9",
    "Garage_Legends": "4904f2a2cc8ccb92714c5fb93cb823a5fbf8b0de122418341a806295f067fe3d",
    "Dino_Islands": "8b19abe61bdfe4f078cb0034809fc4f10ba8e6a259f013193be3ff89ff5bd0d3",
    "The_Fractured_Realms": "0efd3ff562165d66dc259a0344c0475abd3d7ee7206c80b14517412b47adeddf",
    "Wonder_Pop": "92b4b6b338da1d85e381562a4f4f1f8755fc0bc46a11967518e78adb68283c76",
}
# single ("ALL") case -> (digest, invariants)
SINGLE_PINS = {
    "M24_009_00_FiveNeutralEngineAuthoredPacksAndShippedDefaults":
        ("83cfc5bf15c613aa1ce235075bd6ea26268d40d15fa5aad17e5219cfc30d1147",
         "profiles=5,packs=5,identical_except_game=true,producer=engine_fixture,factory_produced=false,"
         "daily_weekly_capability=OFF"),
}
# case -> (non-Wonder_Pop digest, Wonder_Pop digest); also pinned inside the fixture.
DIGESTS = {
    "M24_009_01_CanonicalPackIsAcceptedAndTamperingIsRefused":
        ("cd52f8eb735a922a606a0710b98cbed8fa054dc7c7e253e0b0ca71dd9d63ec2c",
         "cd52f8eb735a922a606a0710b98cbed8fa054dc7c7e253e0b0ca71dd9d63ec2c"),
    "M24_009_02_HomeWorldChapterLevelResultsFlow":
        ("af6570d7b7835a4f33619f848b402c1fabcdd0627abeb6118a6c145cc422b57f",
         "af6570d7b7835a4f33619f848b402c1fabcdd0627abeb6118a6c145cc422b57f"),
    "M24_009_03_OneToThreeStarsFirstClearAndUnlock":
        ("4b3320aad84737c65dc91a88270564a0d48340f8feeecfd13922570b686a386f",
         "4b3320aad84737c65dc91a88270564a0d48340f8feeecfd13922570b686a386f"),
    "M24_009_04_TasksDailyAndEconomyGrantExactlyOnce":
        ("79126fab4d9d85a991c731e33f06207a119c26115788885dc9cb673b91a28e94",
         "79126fab4d9d85a991c731e33f06207a119c26115788885dc9cb673b91a28e94"),
    "M24_009_05_DemoFlowNeedsNoAdsOrIapAndPacksCarryNoMonetization":
        ("020fcb0e6cfe72988a7e7434637a7ad9ffbb6180a2a2e9fc57f9bd129629f8d8",
         "380b1308434add491936a16a364096fb40b58673d225f676f58167a5ed77f2d2"),
    "M24_009_06_EndToEndDemoIsDeterministic":
        ("55c81a361d3ea578806e5b614ec604429bd35a9f654c25b698428fc9851d055c",
         "55c81a361d3ea578806e5b614ec604429bd35a9f654c25b698428fc9851d055c"),
}
_FLOW = ("routes=22,levels=6,illegal_refused=6,graph_refused=1,route_replay=noop,route_rebind=refused,"
         "nav_checks_unlock=false")
_PACK = ("accepted=8,digest_verified=8,foreign_game=GameMismatch,tamper=DigestMismatch,applied_on_reject=0,"
         "replay=Unchanged,chapter_field=UnknownPayloadField")
_STARS = ("stars=0_1_1_2_3,first_clear_once=true,record_only_improves=true,star_gate=2,refused=4,"
          "unlock_cascade_when_required_stars_0=true")
_TASKS = "tasks_claimed=3,task_replay=noop,daily_streak=1_2_reset,coins=630,double_grant=0,refused=7"
_E2E = "levels_cleared=6,stars=13,retries=1,coins=630,deterministic=true,ads_iap_steps=0"
# case -> (non-Wonder_Pop invariants, Wonder_Pop invariants): the fixture's own assertions in one auditable line.
INVARIANTS = {
    "M24_009_01_CanonicalPackIsAcceptedAndTamperingIsRefused": (_PACK, _PACK),
    "M24_009_02_HomeWorldChapterLevelResultsFlow": (_FLOW, _FLOW),
    "M24_009_03_OneToThreeStarsFirstClearAndUnlock": (_STARS, _STARS),
    "M24_009_04_TasksDailyAndEconomyGrantExactlyOnce": (_TASKS, _TASKS),
    "M24_009_05_DemoFlowNeedsNoAdsOrIapAndPacksCarryNoMonetization":
        # the gate permits adult + consent (as classified in ENG-M24-011) but nothing is activated
        ("ads_gate=permits_adult_consent,ads_activated=false,ads_gate_called_by_demo=false,iap=IapPurchasesRestricted,"
         "recovery_ad=RecoveryOfferDisabled,ledger=soft_only,demo_complete=true",
         "ads=WonderPopExcluded,iap=WonderPopIapProhibited,recovery_ad=RecoveryOfferDisabled,ledger=soft_only,"
         "demo_complete=true"),
    "M24_009_06_EndToEndDemoIsDeterministic": (_E2E, _E2E),
}
RECEIPT = re.compile(
    r"M24D1\|case=(?P<case>[\w]+)\|profile=(?P<profile>[\w]+)\|engineApi=(?P<api>\d+\.\d+\.\d+)"
    r"\|sha=(?P<sha>[0-9a-f]{40}|UNKNOWN)\|tree=(?P<tree>clean|dirty|UNKNOWN)"
    r"\|why=(?P<why>none|UNKNOWN|(?:status|ignored|flags)(?:,(?:status|ignored|flags))*)"
    r"\|gen=(?P<gen>none|UNKNOWN|[\w./\-]+(?:,[\w./\-]+)*)\|defs=(?P<defs>[0-9a-f]{64}|UNKNOWN)"
    r"\|src=(?P<src>[0-9a-f]{64}|UNKNOWN)\|inv=(?P<inv>[\w=,]+)\|digest=(?P<digest>[0-9a-f]{64})")


def fail(errors):
    for e in errors:
        print("FAIL: " + e)
    print("UNITY_M24_009_DEMO_CONTRACT=FAIL")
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
    pack_errors = []
    neutral = set()
    for game in PROFILES:
        try:
            blob = subprocess.run(["git", "-C", args.repo, "show", expected_sha + ":" + PACK_DIR + "demo_pack_" + game + ".json"],
                                  check=True, capture_output=True).stdout
        except (subprocess.CalledProcessError, OSError):
            pack_errors.append("demo pack for %s missing at the expected commit" % game)
            continue
        if hashlib.sha256(blob).hexdigest() != PACK_SHA256[game]:
            pack_errors.append("demo pack for %s differs from the pinned SHA-256" % game)
        neutral.add(blob.replace(('"gameId": "%s"' % game).encode(), b'"gameId": "GAME"'))
    if len(neutral) > 1:
        pack_errors.append("demo packs differ beyond gameId")
    if pack_errors:
        fail(pack_errors)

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
    print("UNITY_M24_009_DEMO_CONTRACT=PASS CASES=%d PROFILES=%d SKIPPED=0 INCONCLUSIVE=0 SHA=%s ENGINE_API=%s "
          "TREE=clean DEFS=%s SRC=%s UNITY_GENERATED_EDITS=%s INVARIANT_LINES=%d"
          % (len(expected), len(PROFILES), expected_sha, core.ENGINE_API, expected_defs, expected_src,
             ";".join(sorted(gens)), len(invs)))
    print("DEMO_PACKS=5 PRODUCER=engine-fixture/m24-009 FACTORY_PRODUCED=false IDENTICAL_EXCEPT_GAME=true")
    print("OBSERVED=nav_checks_unlock=false;unlock_cascade_when_required_stars_0=true;x-extension_keys_dropped")
    print("ENG_M24_009_ACCEPTANCE=NOT_VERIFIED (needs the game repositories' own screens, a tested device/editor build, "
          "redacted Drive evidence and independent read-only QA)")

if __name__ == "__main__":
    main()
