"""PreToolUse hook: lets a chat merge a PR only when the agreed conditions hold.

Blocks (exit 2) any merge unless it is exactly `gh pr merge <n> --squash` for a PR of this repo, and:
- the PR targets `dev` and is open,
- it has no `needs-SR` or `sr-playtest` label,
- no commit has a Co-Authored-By trailer and the body has no AI attribution line,
- every CI check finished successfully and the `no-attribution` check is among them,
- the newest pr-reviewer comment is an APPROVE for the current head commit.

Merges through `gh api`, GraphQL or a raw REST call are always blocked, and so is any merge-like command that
isn't exactly that form, and any error inside the hook. Indirect calls it can't see (a script file, `python -c`,
an MCP merge tool) are out of its reach; settings.json denies the MCP merge tool. Releases into `main` are always SR's. See CLAUDE.md, "Merging".
"""

import json
import os
import re
import shlex
import shutil
import subprocess
import sys

BLOCKING_LABELS = {"needs-SR", "sr-playtest"}
OK_CONCLUSIONS = {"SUCCESS", "SKIPPED", "NEUTRAL"}
REQUIRED_CHECKS = {"build-test", "no-attribution"}
# GitHub copies Co-Authored-By trailers from a PR's commits into the squash commit.
CO_AUTHOR_RE = re.compile(r"^\s*co-authored-by\s*:", re.IGNORECASE | re.MULTILINE)
BODY_ATTRIBUTION_RE = re.compile(r"generated with \[?claude|co-authored-by\s*:", re.IGNORECASE)

# Loose detection on purpose: anything that looks like a merge gets checked, and only the exact form passes.
LOOKS_LIKE_MERGE_RE = re.compile(r"""(?:\bgh(?:\.exe)?|\$\{?\w+\}?)["']?\s+["']?pr["']?\s+["']?merge\b""", re.IGNORECASE)
ALIAS_MERGE_RE = re.compile(r"\bgh(\.exe)?\b.*\balias\b.*merge", re.IGNORECASE | re.DOTALL)
API_MERGE_RE = re.compile(r"mergepullrequest|enablepullrequestautomerge|/pulls/\d+/merge|/merge\b", re.IGNORECASE)
API_TOOL_RE = re.compile(r"\bgh(\.exe)?\b.*\bapi\b|invoke-restmethod|invoke-webrequest|\bcurl\b|\bwget\b", re.IGNORECASE | re.DOTALL)
# A merge must run in this repo's folder against this repo: no repo switches anywhere in the command.
REPO_SWITCH_RE = re.compile(r"\bGH_REPO\b|\bcd\b|\bset-location\b|\bpushd\b|\bsl\b|\bgit\s+-C\b|(?<![\w-])(-R|--repo)\b|https?://|/pull/",
                            re.IGNORECASE)
EXACT_MERGE_RE = re.compile(r"""^\s*(?:&\s*)?(?:"[^"]*[\\/])?gh(?:\.exe)?"?\s+pr\s+merge\s+(?P<args>[^;&|\n`$()]*)$""", re.IGNORECASE)
ALLOWED_FLAGS = {"--squash", "-s", "--delete-branch", "-d"}


def block(msg: str) -> None:
    print(f"Merge blocked by .claude/hooks/guard-merge.py: {msg}", file=sys.stderr)
    sys.exit(2)


def gh_path() -> str:
    found = shutil.which("gh")
    if found:
        return found
    fallback = r"C:\Program Files\GitHub CLI\gh.exe"
    if os.path.exists(fallback):
        return fallback
    block("gh CLI not found, so the merge conditions can't be checked.")
    return ""


def parse_merge(command: str) -> str:
    """Returns the PR number if the command is exactly `gh pr merge <n> --squash [-d]`, else blocks."""
    if REPO_SWITCH_RE.search(command):
        block("merge by PR number from this repo's folder only: `gh pr merge <n> --squash` "
              "(no URL, -R/--repo, GH_REPO, cd or git -C).")
    match = EXACT_MERGE_RE.match(command)
    if not match:
        block("run the merge on its own, exactly as `gh pr merge <n> --squash`.")
    try:
        args = shlex.split(match.group("args"))
    except ValueError:
        block("couldn't parse the merge arguments.")
    if not args or not args[0].lstrip("#").isdigit():
        block("the PR number must come right after `merge`: `gh pr merge <n> --squash`.")
    number, flags = args[0].lstrip("#"), args[1:]
    unknown = [f for f in flags if f not in ALLOWED_FLAGS]
    if unknown:
        block(f"only `--squash` (and `--delete-branch`) are allowed; got {' '.join(unknown)}.")
    if not {"--squash", "-s"} & set(flags):
        block("task PRs are squash-merged: add `--squash`.")
    return number


def attribution_problem(info: dict) -> str | None:
    for commit in info.get("commits") or []:
        message = f"{commit.get('messageHeadline') or ''}\n{commit.get('messageBody') or ''}"
        if CO_AUTHOR_RE.search(message):
            sha = (commit.get("oid") or "")[:7]
            return f"commit {sha} has a Co-Authored-By trailer; GitHub would copy it into `dev`. Rewrite the branch's commits without it."
    if BODY_ATTRIBUTION_RE.search(info.get("body") or ""):
        return "the PR body has an AI attribution line; remove it with `gh pr edit`."
    return None


def check_pr(pr: str) -> None:
    result = subprocess.run(
        [gh_path(), "pr", "view", pr, "--json",
         "state,baseRefName,labels,headRefOid,statusCheckRollup,comments,commits,body"],
        capture_output=True, text=True, encoding="utf-8",
    )
    if result.returncode != 0:
        block(f"couldn't read PR #{pr}: {result.stderr.strip()[:300]}")
    info = json.loads(result.stdout)

    if info["state"] != "OPEN":
        block(f"PR #{pr} is {info['state'].lower()}.")
    if info["baseRefName"] != "dev":
        block(f"PR #{pr} targets `{info['baseRefName']}`. Only PRs into `dev` may be merged by a chat; releases and hotfixes are SR's.")

    held = {label["name"] for label in info.get("labels", [])} & BLOCKING_LABELS
    if held:
        block(f"PR #{pr} has label(s) {', '.join(sorted(held))}: SR merges it, or removes the label first.")

    problem = attribution_problem(info)
    if problem:
        block(f"PR #{pr}: {problem}")

    checks = info.get("statusCheckRollup") or []
    if not checks:
        block(f"PR #{pr} has no CI checks on its head commit. Start CI: `gh pr ready {pr} --undo && gh pr ready {pr}`.")
    names = set()
    for check in checks:
        name = check.get("name") or check.get("context") or ""
        names.add(name)
        state = check.get("conclusion") or check.get("state") or check.get("status")
        if (state or "").upper() not in OK_CONCLUSIONS:
            block(f"CI check `{name}` is {state}.")
    missing = REQUIRED_CHECKS - names
    if missing:
        block(f"PR #{pr} is missing required check(s) on its head commit: {', '.join(sorted(missing))}. Start CI: `gh pr ready {pr} --undo && gh pr ready {pr}`.")

    head = info["headRefOid"]
    verdicts = [c for c in info.get("comments", []) if c.get("body", "").lstrip().startswith("## pr-reviewer:")]
    if not verdicts:
        block(f"PR #{pr} has no pr-reviewer verdict. Run the pr-reviewer agent.")
    last = verdicts[-1]["body"]
    if not last.lstrip().startswith("## pr-reviewer: APPROVE"):
        block(f"the latest pr-reviewer verdict on PR #{pr} is not APPROVE.")
    reviewed = re.search(r"Reviewed head:\s*`?([0-9a-f]{7,40})", last)
    if not reviewed or not head.startswith(reviewed.group(1)):
        block(f"the APPROVE on PR #{pr} is for an older commit than the head ({head[:7]}). Re-run pr-reviewer.")


def main() -> None:
    try:
        data = json.load(sys.stdin)
    except Exception:
        sys.exit(0)
    command = (data.get("tool_input") or {}).get("command") or ""

    if API_TOOL_RE.search(command) and API_MERGE_RE.search(command):
        block("merging through the API (REST, GraphQL or auto-merge) is not allowed; use `gh pr merge <n> --squash`.")
    if ALIAS_MERGE_RE.search(command):
        block("gh aliases for merging are not allowed; use `gh pr merge <n> --squash`.")
    if not LOOKS_LIKE_MERGE_RE.search(command):
        sys.exit(0)
    if BODY_ATTRIBUTION_RE.search(command):
        block("the merge command itself carries a Co-Authored-By or attribution line; drop it.")
    check_pr(parse_merge(command))
    sys.exit(0)


if __name__ == "__main__":
    try:
        main()
    except SystemExit:
        raise
    except Exception as error:  # A crash must block the merge, not let it through.
        block(f"the hook failed ({type(error).__name__}: {error}).")
