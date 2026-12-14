#!/usr/bin/env python3
"""ENG-M24-004 fail-closed check of the telemetry and consent matrix in Unity NUnit XML.

usage: AssertM24TelemetryConsentTests.py --expected-sha <40-hex sha> --repo <git checkout> [--expected-engine-api 1.0.0]
       <nunit-xml> [<nunit-xml> ...]

Exits non-zero unless every named case of Match3.Engine.Tests.Editor.TelemetryConsentMatrixTests ran and passed exactly
once for every real game profile and every case carries exactly one well-formed M24T1 receipt naming the expected
40-hex source SHA and the pinned engine API, a clean working tree (tree=clean, why=none, gen= only the allowed
Unity-generated file), compile-settings (defs=) and source (src=) hashes equal to the hashes recomputed from the
expected commit in --repo, the pinned invariant string (inv=) for its case and profile class, and the pinned golden
digest: one digest per case shared by the four non-Wonder_Pop profiles and a separately pinned Wonder_Pop digest
(Wonder_Pop is assert-only: every analytics gate refuses it). Skipped, Inconclusive, missing, duplicated, unexpected or
failed cases are all failures. The tree, defs= and src= rules are imported from AssertM24CoreRegressionTests.py.

RUN PRECONDITION: restore the files Unity rewrites during a batch run before EVERY Unity run, e.g.
  git checkout -- Assets/AddressableAssetsData ProjectSettings
or the next run's receipts report tree=dirty (why=status) and this check fails closed.

A PASS here is a builder-run check of the source-only part only. For the four non-Wonder_Pop titles the adult +
explicit-consent path reaches a TEST-ONLY in-memory counting transport at gate level only and is classified
GATE_PERMITS_ADULT_CONSENT_ACTIVATION_NOT_VERIFIED (as in ENG-M24-011): no telemetry is activated. ENG-M24-004
acceptance still needs backend ingestion, a real analytics SDK/provider, device builds, redacted Drive evidence and
independent read-only QA.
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

FIXTURE = "Match3.Engine.Tests.Editor.TelemetryConsentMatrixTests"
PROFILES = core.PROFILES
SINGLE = ("M24_004_00_FiveProfilesShippedDefaultsAndRecordedGap",)
PER_PROFILE = (
    "M24_004_01_EventSchemaTaxonomyAndPayloadFields",
    "M24_004_02_LevelFunnelDefinitions",
    "M24_004_03_KpiDashboardDefinitions",
    "M24_004_04_ZeroTransmissionWithoutConsentOrForRestrictedProfiles",
    "M24_004_05_AdultExplicitConsentPermitsAtGateLevelOnly",
    "M24_004_06_ConsentWithdrawnMidSessionDropsQueuedEvents",
)
NAME = re.compile(r"^" + re.escape(FIXTURE) + r'\.(M24_004_\d\d_\w+)(?:\("([^"]*)"\))?$')
ASSERT_ONLY_PROFILE = "Wonder_Pop"
GATE_PERMITS = "GATE_PERMITS_ADULT_CONSENT_ACTIVATION_NOT_VERIFIED"
# single ("ALL") case -> (digest, invariants)
SINGLE_PINS = {
    "M24_004_00_FiveProfilesShippedDefaultsAndRecordedGap":
        ("06bf641896f8589280b53e776348ce7d4870bd9b3a0be432588df1275ae140b7",
         "profiles=5,shipped_sink=Disabled,shipped_consent=not_configured,fresh_save_analytics=false,remote_flush=false,"
         "revenue_events=false,consent_gate_reads_telemetry_enabled=false"),
}
# case -> (non-Wonder_Pop digest, Wonder_Pop digest); also pinned inside the fixture.
DIGESTS = {
    "M24_004_01_EventSchemaTaxonomyAndPayloadFields":
        ("a01c41a59d839d6a620645fc5993abf5ae8afe38b1ab6b4b81c358240bba3898",
         "427ed1a9c40690cc26865ecbbabfc32b1519e487331e1b3ceaafb16cd0fcc72b"),
    "M24_004_02_LevelFunnelDefinitions":
        ("133cc3867330cc8452e370acd20c7e4d1c6bf8e6c51e49750640e893374f3d86",
         "1bbc0078bc16e8affe6007d5ba142e422eb9a35e03c6aed1091532e83d852781"),
    "M24_004_03_KpiDashboardDefinitions":
        ("21cb732626f35829162bc8e7bae2bae9d3be9f18d3ed9905c1f0f510d26224a3",
         "3238e53aa39c88c93acca33e983a36ae764f4c20139d225e77d4d21132acf69c"),
    "M24_004_04_ZeroTransmissionWithoutConsentOrForRestrictedProfiles":
        ("a6397f08a68cd29d9250ebb50cd00df164d723f7193d77c8ec28ab8158b33449",
         "4d7d002549c2e14fb551d9ddf4a0fb7d99d27d1d7adb467a95f883686fd6704d"),
    "M24_004_05_AdultExplicitConsentPermitsAtGateLevelOnly":
        ("f8681c5c805955fc1dee4422912735dca58b64fcd1e93a8e320021958e7cd823",
         "cefb8ed0bc799368ca0e12a751efd6d6d6e32fe8432763b8aefaba03e2eb68ed"),
    "M24_004_06_ConsentWithdrawnMidSessionDropsQueuedEvents":
        ("38506c6a9a89e1a9e8ef26a2ce5255149889a7beced8463a06cade4597b77890",
         "32fc8e132622fe72b0caaf4d4572f75a8f5365a750944a6f1de43f63ae82d77a"),
}
# case -> (non-Wonder_Pop invariants, Wonder_Pop invariants): the fixture's own assertions in one auditable line.
INVARIANTS = {
    "M24_004_01_EventSchemaTaxonomyAndPayloadFields":
        ("events=14,recordable=10,revenue_refused=4,schema_v2=SchemaMismatch,foreign=GameIdMismatch,"
         "payload_fields_taxonomy_only=true,sink_code_validation=length_only",
         "events=14,recordable=0,refused=WonderPopAnalyticsProhibited,foreign=GameIdMismatch,payload_fields_taxonomy_only=true,"
         "sink_code_validation=length_only"),
    "M24_004_02_LevelFunnelDefinitions":
        ("attempt_1=ok,attempt_50=ok,attempt_51=ExceedsTrackingLimit,foreign=GameIdMismatch,booster_metrics=false,"
         "completion_l1=1_3,completion_l2=1_1,over_limit_counted=0",
         "funnel=WonderPopFunnelProhibited,foreign=GameIdMismatch,booster_metrics=false,counted_attempts=0"),
    "M24_004_03_KpiDashboardDefinitions":
        ("per_game=ok,revenue=RevenueDashboardDisabled,aggregate=AggregateDashboardDisabled,foreign=GameIdMismatch,published=1",
         "dashboard=WonderPopDashboardProhibited,foreign=GameIdMismatch,published=0"),
    "M24_004_04_ZeroTransmissionWithoutConsentOrForRestrictedProfiles":
        ("scenarios=13,sent=0,consent_denied=ExplicitConsentRequired,legitimate_interest=ExplicitConsentRequired,"
         "opt_out=UserOptedOut,att_offline=TrackingDeniedByPolicy,child_local_only=ChildSafeAnalyticsDisabled,"
         "cross_game=GameIdMismatch,remote_flush=RemoteFlushDisabled,shipped_sink_delivered=0,"
         "child_restrictions_gate_permits_profiling=true",
         "scenarios=13,sent=0,refused_by=WonderPopAnalyticsProhibited,cross_game=GameIdMismatch,remote_flush=nothing_queued,"
         "shipped_sink=nothing_queued,minor_transition=WonderPopConsentProhibited"),
    "M24_004_05_AdultExplicitConsentPermitsAtGateLevelOnly":
        # gate-level permit only, classified as in ENG-M24-011; nothing is activated
        ("consent=explicit,class=" + GATE_PERMITS + ",sent_to_test_transport=10,revenue_refused=4,schema_v2_refused=1,"
         "funnel_over_limit_refused=1,payloads_taxonomy_only=true,shipped_sink=Disabled,remote_flush=false,"
         "telemetry_activated=false",
         "consent=explicit,class=REFUSED_WONDER_POP,sent_to_test_transport=0,refused=WonderPopAnalyticsProhibited,"
         "privacy_planner_sets_analytics_enabled=true,telemetry_activated=false"),
    "M24_004_06_ConsentWithdrawnMidSessionDropsQueuedEvents":
        ("sent_before=3,queued_at_withdrawal=4,dropped=4,sent_after_withdrawal=0,post_withdrawal_refused=2,regrant_sent=1,"
         "dropped_resent=0,replay=noop,rebind=refused,queue_checks_consent=false",
         "sent=0,queued_at_withdrawal=0,dropped=0,refused=WonderPopAnalyticsProhibited,replay=noop,rebind=refused"),
}
RECEIPT = re.compile(
    r"M24T1\|case=(?P<case>[\w]+)\|profile=(?P<profile>[\w]+)\|engineApi=(?P<api>\d+\.\d+\.\d+)"
    r"\|sha=(?P<sha>[0-9a-f]{40}|UNKNOWN)\|tree=(?P<tree>clean|dirty|UNKNOWN)"
    r"\|why=(?P<why>none|UNKNOWN|(?:status|ignored|flags)(?:,(?:status|ignored|flags))*)"
    r"\|gen=(?P<gen>none|UNKNOWN|[\w./\-]+(?:,[\w./\-]+)*)\|defs=(?P<defs>[0-9a-f]{64}|UNKNOWN)"
    r"\|src=(?P<src>[0-9a-f]{64}|UNKNOWN)\|inv=(?P<inv>[\w=,]+)\|digest=(?P<digest>[0-9a-f]{64})")


def fail(errors):
    for e in errors:
        print("FAIL: " + e)
    print("UNITY_M24_004_TELEMETRY_CONSENT=FAIL")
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
    print("UNITY_M24_004_TELEMETRY_CONSENT=PASS CASES=%d PROFILES=%d SKIPPED=0 INCONCLUSIVE=0 SHA=%s ENGINE_API=%s "
          "TREE=clean DEFS=%s SRC=%s UNITY_GENERATED_EDITS=%s INVARIANT_LINES=%d"
          % (len(expected), len(PROFILES), expected_sha, core.ENGINE_API, expected_defs, expected_src,
             ";".join(sorted(gens)), len(invs)))
    print("CLASSIFICATION=" + GATE_PERMITS + " (four titles, adult + explicit consent, TEST-ONLY in-memory transport; "
          "Wonder_Pop refused by every gate) TELEMETRY_ACTIVATED=false")
    print("OBSERVED=consent_gate_reads_telemetry_enabled=false;queue_checks_consent=false;sink_code_validation=length_only;"
          "privacy_planner_title_agnostic;child_restrictions_gate_permits_profiling")
    print("ENG_M24_004_ACCEPTANCE=NOT_VERIFIED (needs backend ingestion, a real analytics SDK/provider, device builds, "
          "redacted Drive evidence and independent read-only QA)")

if __name__ == "__main__":
    main()
