#!/usr/bin/env python3
"""ENG-M24-011 fail-closed check of the five-game feature matrix (no-gap acceptance) in Unity NUnit XML.

usage: AssertM24FeatureMatrixTests.py --expected-sha <40-hex sha> --repo <git checkout> [--expected-engine-api 1.0.0]
       <nunit-xml> [<nunit-xml> ...]

Exits non-zero unless every named case of Match3.Engine.Tests.Editor.FeatureMatrixNoGapTests ran and passed exactly
once for every real game profile and every case carries exactly one well-formed M24F1 receipt naming the expected
40-hex source SHA and the pinned engine API, a clean working tree (tree=clean, why=none, gen= only the allowed
Unity-generated file) and compile-settings (defs=) and source (src=) hashes equal to the hashes recomputed from the
expected commit in --repo (rules imported from AssertM24CoreRegressionTests.py).

Matrix rules (matrix= field of the receipts):
  * the rows of each profile, unioned over its cases, must equal REQUIRED_ROWS exactly, each row produced by the case
    that owns it (CASE_ROWS) and exactly once; a missing row is NOT_TESTED and fails;
  * rows read id/CLASS/SCOPE/SDK[/gate=.../activation=...]; every row class must be one of
    IMPLEMENTED_AND_ENABLED_BY_POLICY, IMPLEMENTED_BUT_DISABLED_BY_POLICY,
    GATE_PERMITS_ADULT_CONSENT_ACTIVATION_NOT_VERIFIED (ad-eligibility / analytics-consent gates only: the gate permits
    adult+consent under the recorded 2026-10-23 business-profile decision; no ad/analytics SDK or serving exists;
    activation owner-reserved, NOT_VERIFIED) or GATE_ONLY_FEATURE_NOT_IMPLEMENTED (friends/invites only: refusal gates
    exist, the feature runtime does not); FAIL, NOT_TESTED or anything else fails, and each row must carry exactly its
    pinned class for an eligible title / Wonder_Pop;
  * the scope and SDK columns and, for gate rows, the gate=/activation= fields must equal the pinned values; every
    DISABLED_PATH_ONLY row must be SDK_NOT_VERIFIED; non-gate rows must not carry gate fields;
  * Wonder_Pop (general/family-friendly) must have the ad-eligibility and analytics-consent gates, rewarded recovery
    ads, IAP, public rankings and tournaments IMPLEMENTED_BUT_DISABLED_BY_POLICY and friends/invites GATE_ONLY.
The GATE_* classes are honest records, not go-live passes: they are listed as GO_LIVE_BLOCKERS in the output.
Each case's digest must be identical across the four eligible profiles; Wonder_Pop digests and the coverage digest are
pinned here as well as inside the fixture. Skipped, Inconclusive, missing, duplicated, unexpected or failed cases are
all failures.

RUN PRECONDITION: restore the files Unity rewrites during a batch run before EVERY Unity run, e.g.
  git checkout -- Assets/AddressableAssetsData ProjectSettings
or the next run's receipts report tree=dirty (why=status) and this check fails closed.

A PASS here is a builder-run check only. ENG-M24-011 acceptance still needs real ad/IAP/analytics/Game Center/Play
Games/friends SDKs or backends (all SDK_NOT_VERIFIED), devices and independent QA.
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

FIXTURE = "Match3.Engine.Tests.Editor.FeatureMatrixNoGapTests"
PROFILES = core.PROFILES
WONDER_POP = "Wonder_Pop"
ON = "IMPLEMENTED_AND_ENABLED_BY_POLICY"
OFF = "IMPLEMENTED_BUT_DISABLED_BY_POLICY"
GATE_PERMITS = "GATE_PERMITS_ADULT_CONSENT_ACTIVATION_NOT_VERIFIED"
GATE_ONLY = "GATE_ONLY_FEATURE_NOT_IMPLEMENTED"
ALLOWED_CLASSES = (ON, OFF, GATE_PERMITS, GATE_ONLY)
OWNER_GATE = "gate=PERMITS_ADULT_CONSENT_PER_OWNER_BUSINESS_PROFILE(TASKS:44 2026-10-23)"
REFUSES_GATE = "gate=REFUSES"
ACTIVATION = "activation=NOT_VERIFIED_OWNER_RESERVED"
FULL, DPO = "FULL", "DISABLED_PATH_ONLY"
NO_SDK, SDK_NV = "NO_SDK", "SDK_NOT_VERIFIED"

SINGLE = ("M24_011_00_MatrixCoversFiveProfilesAndEveryRequiredFeature",)
CASE_ROWS = {
    "M24_011_01_CoreGameplayFeaturesClassifiedByRuntimePolicy":
        ("special_match", "special_2x2", "transport_conveyor", "transport_portal", "obstacle_countdown_bomb", "hint", "ftue"),
    "M24_011_02_MetaFeaturesClassifiedByRuntimePolicy":
        ("win_streak", "star_chest", "seasonal_collections", "events", "fail_recovery", "achievements",
         "achievements_game_center", "achievements_play_games"),
    "M24_011_03_OptionalModesAreImplementedAndDisabledByShippedPolicy":
        ("endless", "time_attack", "weekly_personal_best", "catch_up", "tournament"),
    "M24_011_04_MonetizationTelemetryAndSocialDisabledPathsVerified":
        ("ads_eligibility_gate", "recovery_rewarded_ad", "iap", "analytics_consent_gate", "friends_invites", "public_rankings"),
    "M24_011_05_ChildProfilesSuppressSocialRankingsTournamentsAndComebackWithFlagsForcedOn": (),
    "M24_011_06_NoDeadButtonAndVerifiedContentRollback": ("no_dead_button", "content_rollback"),
}
PER_PROFILE = tuple(CASE_ROWS)
# row -> (eligible class, Wonder_Pop class, scope, sdk); gate rows also pin their gate fields in GATE_FIELDS.
EXPECTED_ROWS = {
    "special_match": (ON, ON, FULL, NO_SDK),
    "special_2x2": (OFF, OFF, FULL, NO_SDK),
    "transport_conveyor": (OFF, OFF, FULL, NO_SDK),
    "transport_portal": (OFF, OFF, FULL, NO_SDK),
    "obstacle_countdown_bomb": (OFF, OFF, FULL, NO_SDK),
    "hint": (ON, ON, FULL, NO_SDK),
    "ftue": (ON, ON, FULL, NO_SDK),
    "win_streak": (ON, ON, FULL, NO_SDK),
    "star_chest": (ON, ON, FULL, NO_SDK),
    "seasonal_collections": (OFF, OFF, FULL, NO_SDK),
    "events": (ON, ON, FULL, NO_SDK),
    "fail_recovery": (ON, ON, FULL, NO_SDK),
    "achievements": (OFF, OFF, FULL, NO_SDK),
    "achievements_game_center": (OFF, OFF, DPO, SDK_NV),
    "achievements_play_games": (OFF, OFF, DPO, SDK_NV),
    "endless": (OFF, OFF, FULL, NO_SDK),
    "time_attack": (OFF, OFF, FULL, NO_SDK),
    "weekly_personal_best": (OFF, OFF, FULL, NO_SDK),
    "catch_up": (OFF, OFF, FULL, NO_SDK),
    "tournament": (OFF, OFF, FULL, NO_SDK),
    "ads_eligibility_gate": (GATE_PERMITS, OFF, DPO, SDK_NV),
    "recovery_rewarded_ad": (OFF, OFF, DPO, SDK_NV),
    "iap": (OFF, OFF, DPO, SDK_NV),
    "analytics_consent_gate": (GATE_PERMITS, OFF, DPO, SDK_NV),
    "friends_invites": (GATE_ONLY, GATE_ONLY, DPO, SDK_NV),
    "public_rankings": (OFF, OFF, FULL, SDK_NV),
    "no_dead_button": (ON, ON, FULL, NO_SDK),
    "content_rollback": (ON, ON, FULL, NO_SDK),
}
REQUIRED_ROWS = frozenset(EXPECTED_ROWS)
# row -> ([eligible gate fields], [Wonder_Pop gate fields])
GATE_FIELDS = {
    "ads_eligibility_gate": ([OWNER_GATE, ACTIVATION], [REFUSES_GATE, ACTIVATION]),
    "analytics_consent_gate": ([OWNER_GATE, ACTIVATION], [REFUSES_GATE, ACTIVATION]),
}
WONDER_POP_MUST_BE_OFF = ("ads_eligibility_gate", "recovery_rewarded_ad", "iap", "analytics_consent_gate",
                          "public_rankings", "tournament")
COVERAGE_DIGEST = "97a6c47966abe905f256736ae9d64e28b0f7ee2e45801ef89e3d9fd321dcc9a9"
WONDER_POP_DIGESTS = {
    "M24_011_01_CoreGameplayFeaturesClassifiedByRuntimePolicy":
        "bdf629d202dad3c62dd05d7a8aab008ddfd8eaa4bcd2d48ef975d434eb28eb98",
    "M24_011_02_MetaFeaturesClassifiedByRuntimePolicy": "0cbe8d938f680229e1e4d2a7c97579b6e7c49329a5e56cdf004f1e7c5c0ca332",
    "M24_011_03_OptionalModesAreImplementedAndDisabledByShippedPolicy":
        "f8d7e55da9db4d8dceed8ba8ca35c1a8b2a93076b65f501884e65cb0443cc477",
    "M24_011_04_MonetizationTelemetryAndSocialDisabledPathsVerified":
        "34b76be8c91e579a4da6726a9c188d2524aca353eeb2f8bc8590d714b1be6dcd",
    "M24_011_05_ChildProfilesSuppressSocialRankingsTournamentsAndComebackWithFlagsForcedOn":
        "74e03adb82c5e6da1795e22e36d3bbd997f9bf98cd6e8ba2d013b1abf8bd33ee",
    "M24_011_06_NoDeadButtonAndVerifiedContentRollback": "2073d20d8e82e1ad1212ebb69e4f1ceda6da8c639fc545b838012758280cf72d",
}
NAME = re.compile(r"^" + re.escape(FIXTURE) + r'\.(M24_011_\d\d_\w+)(?:\("([^"]*)"\))?$')
RECEIPT = re.compile(
    r"M24F1\|case=(?P<case>[\w]+)\|profile=(?P<profile>[\w]+)\|engineApi=(?P<api>\d+\.\d+\.\d+)"
    r"\|sha=(?P<sha>[0-9a-f]{40}|UNKNOWN)\|tree=(?P<tree>clean|dirty|UNKNOWN)"
    r"\|why=(?P<why>none|UNKNOWN|(?:status|ignored|flags)(?:,(?:status|ignored|flags))*)"
    r"\|gen=(?P<gen>none|UNKNOWN|[\w./\-]+(?:,[\w./\-]+)*)\|defs=(?P<defs>[0-9a-f]{64}|UNKNOWN)"
    r"\|src=(?P<src>[0-9a-f]{64}|UNKNOWN)\|matrix=(?P<matrix>-|[^|<\]]+)\|digest=(?P<digest>[0-9a-f]{64})")
ROW = re.compile(r"^(?P<id>[a-z0-9_]+)/(?P<cls>[A-Z_]+)/(?P<scope>[A-Z_]+)/(?P<sdk>[A-Z_]+)(?P<gate>(?:/[^/,]+)*)$")


def fail(errors):
    for e in errors:
        print("FAIL: " + e)
    print("UNITY_M24_011_FEATURE_MATRIX=FAIL")
    sys.exit(1)


def receipts_of(case):
    texts = []
    for path in ("reason/message", "output"):
        node = case.find(path)
        if node is not None and node.text:
            texts.append(node.text)
    return sorted({m.group(0) for t in texts for m in RECEIPT.finditer(t)})


def check_matrix(key, matrix, rows_by_profile, errors):
    case_name, profile = key
    owned = CASE_ROWS.get(case_name, ())
    if matrix == "-":
        if owned:
            errors.append("NOT_TESTED: %s(%s) emitted no matrix rows (expected %s)" % (case_name, profile, ",".join(owned)))
        return
    if not owned:
        errors.append("%s(%s) must not emit matrix rows: %s" % (case_name, profile, matrix))
        return
    seen_here = []
    for item in matrix.split(","):
        m = ROW.match(item)
        if not m:
            errors.append("malformed matrix row %r in %s(%s)" % (item, case_name, profile))
            continue
        rid, cls, scope, sdk = m.group("id"), m.group("cls"), m.group("scope"), m.group("sdk")
        gate = [g for g in m.group("gate").split("/") if g]
        seen_here.append(rid)
        if rid not in EXPECTED_ROWS:
            errors.append("unknown matrix row %s in %s(%s)" % (rid, case_name, profile))
            continue
        if rid not in owned:
            errors.append("row %s emitted by %s(%s), which does not own it" % (rid, case_name, profile))
        if rid in rows_by_profile.setdefault(profile, {}):
            errors.append("row %s for %s produced twice" % (rid, profile))
        rows_by_profile[profile][rid] = cls
        if cls not in ALLOWED_CLASSES:
            errors.append("row %s for %s has class %s (only %s are acceptable; NOT_TESTED/FAIL never pass)"
                          % (rid, profile, cls, "/".join(ALLOWED_CLASSES)))
        exp_eligible, exp_wp, exp_scope, exp_sdk = EXPECTED_ROWS[rid]
        exp_cls = exp_wp if profile == WONDER_POP else exp_eligible
        if cls != exp_cls:
            errors.append("row %s for %s is %s, expected %s" % (rid, profile, cls, exp_cls))
        if scope != exp_scope or sdk != exp_sdk:
            errors.append("row %s for %s has scope/sdk %s/%s, expected %s/%s" % (rid, profile, scope, sdk, exp_scope, exp_sdk))
        expected_gate = GATE_FIELDS.get(rid, ([], []))[1 if profile == WONDER_POP else 0]
        if gate != expected_gate:
            errors.append("row %s for %s has gate fields %s, expected %s" % (rid, profile, gate, expected_gate))
        if cls == GATE_PERMITS and rid not in GATE_FIELDS:
            errors.append("row %s for %s uses %s but is not an ad-eligibility/analytics-consent gate" % (rid, profile, cls))
        if scope == DPO and sdk != SDK_NV:
            errors.append("disabled-path-only row %s for %s must be SDK_NOT_VERIFIED" % (rid, profile))
        if profile == WONDER_POP and rid in WONDER_POP_MUST_BE_OFF and cls != OFF:
            errors.append("Wonder_Pop row %s must be %s, is %s" % (rid, OFF, cls))
        if rid == "friends_invites" and cls != GATE_ONLY:
            errors.append("friends_invites for %s must be %s (no friends/invite runtime exists), is %s" % (profile, GATE_ONLY, cls))
    missing = sorted(set(owned) - set(seen_here))
    if missing:
        errors.append("NOT_TESTED rows in %s(%s): %s" % (case_name, profile, ",".join(missing)))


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
    rows_by_profile = {}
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
            if r.group("matrix") != "-":
                errors.append("coverage case must not emit matrix rows")
            if r.group("digest") != COVERAGE_DIGEST:
                errors.append("coverage digest %s is not the pinned %s" % (r.group("digest"), COVERAGE_DIGEST))
            continue
        check_matrix(key, r.group("matrix"), rows_by_profile, errors)
        if key[1] != WONDER_POP:
            digests.setdefault(key[0], set()).add(r.group("digest"))
        elif r.group("digest") != WONDER_POP_DIGESTS.get(key[0]):
            errors.append("Wonder_Pop digest %s for %s is not the pinned %s"
                          % (r.group("digest"), key[0], WONDER_POP_DIGESTS.get(key[0])))

    for case_name in PER_PROFILE:
        if len(digests.get(case_name, ())) > 1:
            errors.append("eligible-profile-dependent digest for " + case_name + ": " + repr(sorted(digests[case_name])))
    for profile in PROFILES:
        got = set(rows_by_profile.get(profile, {}))
        missing = sorted(REQUIRED_ROWS - got)
        if missing:
            errors.append("NOT_TESTED features for %s: %s" % (profile, ",".join(missing)))

    if errors:
        fail(errors)
    counts = {c: sum(1 for p in PROFILES for v in rows_by_profile[p].values() if v == c) for c in ALLOWED_CLASSES}
    print("UNITY_M24_011_FEATURE_MATRIX=PASS CASES=%d PROFILES=%d ROWS=%d ENABLED=%d DISABLED=%d GATE_PERMITS=%d GATE_ONLY=%d "
          "FAIL=0 NOT_TESTED=0 SKIPPED=0 INCONCLUSIVE=0 SHA=%s ENGINE_API=%s TREE=clean DEFS=%s SRC=%s UNITY_GENERATED_EDITS=%s"
          % (len(expected), len(PROFILES), len(REQUIRED_ROWS) * len(PROFILES), counts[ON], counts[OFF], counts[GATE_PERMITS],
             counts[GATE_ONLY], expected_sha, core.ENGINE_API, expected_defs, expected_src, ";".join(sorted(gens))))
    print("GO_LIVE_BLOCKERS=" + ",".join(sorted(k for k, v in EXPECTED_ROWS.items() if GATE_PERMITS in v[:2] or GATE_ONLY in v[:2])))
    print("SDK_NOT_VERIFIED_ROWS=" + ",".join(sorted(k for k, v in EXPECTED_ROWS.items() if v[3] == SDK_NV)))
    print("ENG_M24_011_ACCEPTANCE=NOT_VERIFIED (ad/IAP/analytics/Game Center/Play Games/friends SDKs or backends, "
          "devices and independent QA)")


if __name__ == "__main__":
    main()
