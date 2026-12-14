#!/usr/bin/env python3
"""ENG-M24-006 fail-closed check of the LiveOps and content rollback matrix in Unity NUnit XML.

usage: AssertM24LiveOpsRollbackTests.py --expected-sha <40-hex sha> --repo <git checkout> [--expected-engine-api 1.0.0]
       <nunit-xml> [<nunit-xml> ...]

Exits non-zero unless every named case of Match3.Engine.Tests.Editor.LiveOpsContentRollbackMatrixTests ran and passed
exactly once for every real game profile and every case carries exactly one well-formed E006R1 receipt naming the
expected 40-hex source SHA and the pinned engine API, a clean working tree (tree=clean, why=none, gen= only the
allowed Unity-generated file) and compile-settings (defs=) and source (src=) hashes equal to the hashes recomputed from
the expected commit in --repo, with each case's digest identical across all five profiles. Skipped, Inconclusive,
missing, duplicated, unexpected or failed cases are all failures. The tree, defs= and src= rules (and their
recomputation) are imported from AssertM24CoreRegressionTests.py so both ENG-M24 checks share one definition.

RUN PRECONDITION: restore the files Unity rewrites during a batch run before EVERY Unity run, e.g.
  git checkout -- Assets/AddressableAssetsData ProjectSettings
or the next run's receipts report tree=dirty (why=status) and this check fails closed.

A PASS here is a builder-run check only; ENG-M24-006 acceptance still needs real CDN/backend delivery, device runs, a
release-candidate SHA rerun, redacted Drive evidence and independent QA.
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

FIXTURE = "Match3.Engine.Tests.Editor.LiveOpsContentRollbackMatrixTests"
PROFILES = core.PROFILES
SINGLE = ("M24_006_00_MatrixCoversExactlyTheFiveCatalogProfiles",)
PER_PROFILE = (
    "M24_006_01_SignedConfigAndLevelPackAreAccepted",
    "M24_006_02_TamperedOrUntrustedReleasesAreRejectedAndLastKnownGoodStays",
    "M24_006_03_BadReleaseRollsBackToPriorVerifiedRelease",
    "M24_006_04_OfflineUsesLastVerifiedReleaseOrVerifiedStarter",
    "M24_006_05_EventPacksExpireAtTheirWindowAndFutureReleasesAreRejected",
    "M24_006_06_OwnerKillSwitchDisablesAFeatureUntilASignedReenable",
    "M24_006_07_InvalidInputsFailClosed",
)
NAME = re.compile(r"^" + re.escape(FIXTURE) + r'\.(M24_006_\d\d_\w+)(?:\("([^"]*)"\))?$')
RECEIPT = re.compile(
    r"E006R1\|case=(?P<case>[\w]+)\|profile=(?P<profile>[\w]+)\|engineApi=(?P<api>\d+\.\d+\.\d+)"
    r"\|sha=(?P<sha>[0-9a-f]{40}|UNKNOWN)\|tree=(?P<tree>clean|dirty|UNKNOWN)"
    r"\|why=(?P<why>none|UNKNOWN|(?:status|ignored|flags)(?:,(?:status|ignored|flags))*)"
    r"\|gen=(?P<gen>none|UNKNOWN|[\w./\-]+(?:,[\w./\-]+)*)\|defs=(?P<defs>[0-9a-f]{64}|UNKNOWN)"
    r"\|src=(?P<src>[0-9a-f]{64}|UNKNOWN)\|digest=(?P<digest>[0-9a-f]{64})")


def fail(errors):
    for e in errors:
        print("FAIL: " + e)
    print("UNITY_M24_006_LIVEOPS_ROLLBACK=FAIL")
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
        digests.setdefault(key[0], set()).add(r.group("digest"))

    for case_name in PER_PROFILE:
        if len(digests.get(case_name, ())) > 1:
            errors.append("profile-dependent digest for " + case_name + ": " + repr(sorted(digests[case_name])))

    if errors:
        fail(errors)
    print("UNITY_M24_006_LIVEOPS_ROLLBACK=PASS CASES=%d PROFILES=%d SKIPPED=0 INCONCLUSIVE=0 SHA=%s ENGINE_API=%s "
          "TREE=clean DEFS=%s SRC=%s UNITY_GENERATED_EDITS=%s"
          % (len(expected), len(PROFILES), expected_sha, core.ENGINE_API, expected_defs, expected_src,
             ";".join(sorted(gens))))
    print("ENG_M24_006_ACCEPTANCE=NOT_VERIFIED (needs real CDN/backend delivery, device runs, release-candidate SHA "
          "rerun, redacted Drive evidence and independent QA)")


if __name__ == "__main__":
    main()
