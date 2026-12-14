#!/usr/bin/env python3
"""ENG-M24-001 fail-closed check of the core mechanics regression matrix in Unity NUnit XML.

usage: AssertM24CoreRegressionTests.py --expected-sha <40-hex sha> --repo <git checkout> [--expected-engine-api 1.0.0]
       <nunit-xml> [<nunit-xml> ...]

Exits non-zero unless every named case ran and passed exactly once for every real game profile, every case
carries a well-formed M24R4 receipt naming exactly the expected 40-hex source SHA, the pinned engine API version and
the pinned SDK, a clean working tree (tree=clean, why=none), a compile-settings hash (defs=) and a source hash (src=)
equal to the hashes recomputed from the expected commit in --repo, and each mechanic's golden digest is identical across
all five profiles. Skipped, Inconclusive, missing, duplicated, unexpected or failed cases are all failures.

tree=clean means: `git status --porcelain` lists nothing but untracked ServerData/ (repo root) and an unstaged
modification of ProjectSettings/ProjectAuditorSettings.asset (the only file Unity rewrites before the tests run; listed
in gen=); no git-ignored file exists under Assets/ and no git-ignored code file or
precompiled .dll under Packages/; and no index entry is
marked skip-worktree or assume-unchanged. why= names the checks that fired (status, ignored, flags).
defs= hashes the compile-affecting ProjectSettings.asset sections (COMPILE_SETTINGS_KEYS); src= hashes every
.cs/.asmdef/.asmref/.rsp under Assets/ and Packages/ (tracked, untracked or ignored), Packages/manifest.json and those
sections. All are CRLF normalized.

RUN PRECONDITION: Unity rewrites the Assets/AddressableAssetsData/* files and ProjectSettings/ProjectSettings.asset
later in a batch run. Restore them before EVERY Unity run, e.g.
  git checkout -- Assets/AddressableAssetsData ProjectSettings
or the next run's receipts report tree=dirty (why=status) and this check fails closed.

A PASS here is a builder-run check only; ENG-M24-001 acceptance still needs a release-candidate rerun and independent QA.
"""
import argparse
import hashlib
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

FIXTURE = "Match3.Engine.Demo.Tests.CoreMechanicsRegressionMatrixEditModeTests"
PROFILES = ("Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop")
SINGLE = ("M24_001_00_MatrixCoversExactlyTheFiveCatalogProfilesAndThePinnedSdk",)
PER_PROFILE = (
    "M24_001_01_SdkRunsClassifyThreeFourFiveLAndT",
    "M24_001_02_SdkCandidateSolveMatchesFullBoardSolveOnSpawnedBoards",
    "M24_001_03_SpecialEffectsAndPairsResolveCanonically",
    "M24_001_04_ObstacleDamageBeamsSpreadAndCountdown",
    "M24_001_05_GravityAndSeededRefillAfterSdkClear",
    "M24_001_06_BoostersShareCanonicalSpecialPathAndSdkValidatedTransforms",
    "M24_001_07_SdkCascadeRunReplaysDeterministicallyAndIsProfileBound",
    "M24_001_08_InvalidInputsFailClosed",
)
SDK_PIN = "libra-match3-sdk@771e62908056c2c5fa69937a52ca52ab589f19ea"
ENGINE_API = "1.0.0"
SOURCE_DIRS = ("Assets", "Packages")
CODE_EXTENSIONS = (".cs", ".asmdef", ".asmref", ".rsp")
SETTINGS_FILE = "ProjectSettings/ProjectSettings.asset"
COMPILE_SETTINGS_KEYS = ("scriptingDefineSymbols", "additionalCompilerArguments", "allowUnsafeCode", "apiCompatibilityLevel",
                         "apiCompatibilityLevelPerPlatform", "editorAssembliesCompatibilityLevel",
                         "useDeterministicCompilation", "suppressCommonWarnings", "scriptingRuntimeVersion",
                         "scriptingBackend", "activeInputHandler")
# Must equal SourceInfo.UnityGeneratedFiles in the fixture: the only tracked file Unity rewrites before the tests run.
UNITY_GENERATED_FILES = frozenset(("ProjectSettings/ProjectAuditorSettings.asset",))
NAME = re.compile(r"^" + re.escape(FIXTURE) + r'\.(M24_001_\d\d_\w+)(?:\("([^"]*)"\))?$')
RECEIPT = re.compile(
    r"M24R4\|case=(?P<case>[\w]+)\|profile=(?P<profile>[\w]+)\|engineApi=(?P<api>\d+\.\d+\.\d+)"
    r"\|sdk=(?P<sdk>[\w@.\-]+)\|sha=(?P<sha>[0-9a-f]{40}|UNKNOWN)\|tree=(?P<tree>clean|dirty|UNKNOWN)"
    r"\|why=(?P<why>none|UNKNOWN|(?:status|ignored|flags)(?:,(?:status|ignored|flags))*)"
    r"\|gen=(?P<gen>none|UNKNOWN|[\w./\-]+(?:,[\w./\-]+)*)\|defs=(?P<defs>[0-9a-f]{64}|UNKNOWN)"
    r"\|src=(?P<src>[0-9a-f]{64}|UNKNOWN)\|seeds=(?P<seeds>[\d,\-]+)"
    r"\|digest=(?P<digest>[0-9a-f]{64})")


def settings_section(text, key):
    """Same as SourceInfo.SettingsSection: the `  key:` line and every following line indented deeper than it."""
    lines = text.split("\n")
    for i, line in enumerate(lines):
        if not line.startswith("  " + key + ":"):
            continue
        section = [line]
        for following in lines[i + 1:]:
            if len(following) - len(following.lstrip(" ")) <= 2:
                break
            section.append(following)
        return "\n".join(section)
    return "MISSING:" + key


def hash_entries(entries):
    lines = "".join(rel + "\0" + hashlib.sha256(data).hexdigest() + "\n" for rel, data in sorted(entries))
    return hashlib.sha256(lines.encode("utf-8")).hexdigest()


def source_hash_at(repo, sha):
    """Same algorithm as SourceInfo.SourceHash in the fixture, computed from the commit instead of the working tree.
    Returns (src, defs)."""
    out = subprocess.run(["git", "-C", repo, "ls-tree", "-r", "-z", "--name-only", sha, "--"] + list(SOURCE_DIRS),
                         check=True, capture_output=True).stdout.decode("utf-8")
    files = [f for f in out.split("\0") if f and f.lower().endswith(CODE_EXTENSIONS)]
    files.append("Packages/manifest.json")
    files.append(SETTINGS_FILE)
    request = "".join(sha + ":" + rel + "\n" for rel in files).encode("utf-8")
    data = subprocess.run(["git", "-C", repo, "cat-file", "--batch"], input=request,
                          check=True, capture_output=True).stdout
    blobs, pos = {}, 0
    for rel in files:
        end = data.index(b"\n", pos)
        header = data[pos:end].split(b" ")
        if len(header) != 3 or header[1] != b"blob":
            raise subprocess.CalledProcessError(1, "git cat-file --batch", output=data[pos:end])
        size = int(header[2])
        blobs[rel] = data[end + 1:end + 1 + size].replace(b"\r\n", b"\n")
        pos = end + 1 + size + 1
    settings_text = blobs.pop(SETTINGS_FILE).decode("utf-8")
    settings = [(SETTINGS_FILE + "#" + key, settings_section(settings_text, key).encode("utf-8"))
                for key in COMPILE_SETTINGS_KEYS]
    return hash_entries(list(blobs.items()) + settings), hash_entries(settings)


def fail(errors):
    for e in errors:
        print("FAIL: " + e)
    print("UNITY_M24_001_CORE_REGRESSION=FAIL")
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
    ap.add_argument("--expected-engine-api", default=ENGINE_API)
    ap.add_argument("xml", nargs="+")
    args = ap.parse_args()
    expected_sha = args.expected_sha.strip()
    if not re.fullmatch(r"[0-9a-f]{40}", expected_sha):
        fail(["--expected-sha must be the full 40-character lowercase hex commit SHA"])
    if args.expected_engine_api != ENGINE_API:
        fail(["--expected-engine-api %s is not the pinned %s" % (args.expected_engine_api, ENGINE_API)])
    try:
        resolved = subprocess.run(["git", "-C", args.repo, "rev-parse", "--verify", expected_sha + "^{commit}"],
                                  check=True, capture_output=True).stdout.decode().strip()
        expected_src, expected_defs = source_hash_at(args.repo, expected_sha)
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
    apis, shas, gens = set(), set(), set()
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
        if r.group("sdk") != SDK_PIN:
            errors.append("unexpected SDK pin in %s(%s): %s" % (key[0], key[1], r.group("sdk")))
        sha = r.group("sha")
        if sha != expected_sha:
            errors.append("source SHA %s in %s(%s) does not match expected %s" % (sha, key[0], key[1], expected_sha))
        if r.group("api") != ENGINE_API:
            errors.append("engine API %s in %s(%s) is not the pinned %s" % (r.group("api"), key[0], key[1], ENGINE_API))
        if r.group("tree") != "clean" or r.group("why") != "none":
            errors.append("working tree was %s (why=%s) when %s(%s) ran" % (r.group("tree"), r.group("why"), key[0], key[1]))
        if r.group("src") != expected_src:
            errors.append("source hash %s in %s(%s) differs from expected commit's %s"
                          % (r.group("src"), key[0], key[1], expected_src))
        if r.group("defs") != expected_defs:
            errors.append("compile settings hash (defs=: " + ",".join(COMPILE_SETTINGS_KEYS) + ") %s in %s(%s) differs "
                          "from expected commit's %s" % (r.group("defs"), key[0], key[1], expected_defs))
        gen = r.group("gen")
        if gen == "UNKNOWN":
            errors.append("Unity-generated edit list unknown in %s(%s)" % key)
        elif gen != "none":
            names = gen.split(",")
            outside = sorted(set(names) - UNITY_GENERATED_FILES)
            if outside:
                errors.append("modified files outside the allowed Unity-generated set in %s(%s): %s"
                              % (key[0], key[1], ",".join(outside)))
            if len(names) != len(set(names)) or names != sorted(names):
                errors.append("malformed Unity-generated edit list in %s(%s): %s" % (key[0], key[1], gen))
        gens.add(gen)
        apis.add(r.group("api"))
        shas.add(sha)
        digests.setdefault(key[0], set()).add(r.group("digest"))

    if len(apis) > 1:
        errors.append("mixed engine API versions " + repr(sorted(apis)))
    if len(shas) > 1:
        errors.append("mixed source SHAs " + repr(sorted(shas)))
    for case_name in PER_PROFILE:
        if len(digests.get(case_name, ())) > 1:
            errors.append("profile-dependent mechanics digest for " + case_name + ": " + repr(sorted(digests[case_name])))

    if errors:
        fail(errors)
    print("UNITY_M24_001_CORE_REGRESSION=PASS CASES=%d PROFILES=%d SKIPPED=0 INCONCLUSIVE=0 SHA=%s ENGINE_API=%s SDK=%s "
          "TREE=clean DEFS=%s SRC=%s UNITY_GENERATED_EDITS=%s"
          % (len(expected), len(PROFILES), shas.pop(), apis.pop(), SDK_PIN, expected_defs, expected_src,
             ";".join(sorted(gens))))
    print("ENG_M24_001_ACCEPTANCE=NOT_VERIFIED (needs release-candidate SHA rerun, PlayMode SDK DemoGame replay "
          "per profile, redacted Drive evidence and independent QA)")


if __name__ == "__main__":
    main()
