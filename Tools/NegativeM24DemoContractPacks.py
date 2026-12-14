"""ENG-M24-009 pack-integrity negatives for Tools/AssertM24DemoContractTests.py (QA nit d).
usage: python Tools/NegativeM24DemoContractPacks.py <good.xml> <repo> <sha> <scratch-clone-dir> <outfile>
Builds commits that differ from <sha> only in the demo packs inside a scratch --shared clone (never in <repo>) and
runs the assert script from <repo> against them. Each scenario must exit non-zero with the named pack error; exits 0 only
when every scenario fails the assert as expected. <scratch-clone-dir> must lie outside <repo>."""
import os, subprocess, sys
good, repo, sha, clone, outfile = sys.argv[1:6]
script = os.path.join(repo, "Tools", "AssertM24DemoContractTests.py")
PACK = "Packages/com.match3.engine/Tests/Editor/Fixtures/DemoPacks/demo_pack_%s.json"
GAMES = ["Coral_Rescue", "Garage_Legends", "Dino_Islands", "The_Fractured_Realms", "Wonder_Pop"]
def git(*a, env=None, inp=None):
    return subprocess.run(["git", "-C", clone] + list(a), check=True, capture_output=True, env=env, input=inp).stdout
if os.path.commonpath([os.path.abspath(repo), os.path.abspath(clone)]) == os.path.abspath(repo):
    sys.exit("scratch clone dir must be outside the repository")
if not os.path.isdir(clone):
    subprocess.run(["git", "clone", "-q", "--shared", "--no-checkout", repo, clone], check=True)
git("fetch", "-q", repo, sha)
def commit_with(changes, label):
    env = dict(os.environ, GIT_INDEX_FILE=os.path.join(clone, "neg-index"),
               GIT_AUTHOR_NAME="neg", GIT_AUTHOR_EMAIL="neg@invalid", GIT_COMMITTER_NAME="neg", GIT_COMMITTER_EMAIL="neg@invalid")
    git("read-tree", sha, env=env)
    for game, fn in changes.items():
        blob = git("show", sha + ":" + PACK % game)
        new = git("hash-object", "-w", "--stdin", inp=fn(blob)).decode().strip()
        git("update-index", "--cacheinfo", "100644,%s,%s" % (new, PACK % game), env=env)
    tree = git("write-tree", env=env).decode().strip()
    return git("commit-tree", tree, "-p", sha, "-m", "negative: " + label, env=env).decode().strip()
bump = lambda b: b.replace(b'"moves": 12,', b'"moves": 13,', 1)
scenarios = [
    ("pack-sha-mismatch-all-five-identical", {g: bump for g in GAMES}, "differs from the pinned SHA-256", "differ beyond gameId"),
    ("packs-differ-beyond-gameId", {"Wonder_Pop": bump}, "demo packs differ beyond gameId", None),
    ("pack-gameId-only-swapped", {"Coral_Rescue": lambda b: b.replace(b'"gameId": "Coral_Rescue"', b'"gameId": "Garage_Legends"')},
     "demo packs differ beyond gameId", None),
]
lines, bad = [], 0
for name, changes, must, must_not in scenarios:
    c = commit_with(changes, name)
    p = subprocess.run([sys.executable, script, "--expected-sha", c, "--repo", clone, good], capture_output=True, text=True)
    out = p.stdout + p.stderr
    ok = p.returncode != 0 and must in out and (must_not is None or must_not not in out)
    bad += not ok
    fails = [l for l in out.splitlines() if l.startswith("FAIL:")]
    lines.append("%-38s exit=%d expect=%r %s | %s" % (name, p.returncode, must, "OK" if ok else "NOT_AS_EXPECTED", " / ".join(fails)[:300]))
lines.append("PACK_NEGATIVES=%d NOT_AS_EXPECTED=%d" % (len(scenarios), bad))
open(outfile, "w", encoding="utf-8").write("\n".join(lines) + "\n")
print("\n".join(lines))
sys.exit(1 if bad else 0)
