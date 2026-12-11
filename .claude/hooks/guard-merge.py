"""PreToolUse hook: lets a chat merge a PR only when the agreed conditions hold.

Blocks (exit 2) any `gh pr merge` unless:
- a PR number is given and `--squash` is used,
- the PR targets `dev` and is open,
- it has no `needs-SR` or `sr-playtest` label,
- no commit has a Co-Authored-By trailer and the body has no AI attribution line,
- every CI check finished successfully,
- the newest pr-reviewer comment is an APPROVE for the current head commit.

Releases into `main` are always SR's. See CLAUDE.md, "Merging".
"""

import json
import os
import re
import shutil
import subprocess
import sys

MERGE_RE = re.compile(r"""\bgh(?:\.exe)?["']?\s+pr\s+merge\b(?P<rest>[^;&|\n]*)""")
BLOCKING_LABELS = {"needs-SR", "sr-playtest"}
OK_CONCLUSIONS = {"SUCCESS", "SKIPPED", "NEUTRAL"}
# GitHub copies Co-Authored-By trailers from a PR's commits into the squash commit.
CO_AUTHOR_RE = re.compile(r"^\s*co-authored-by\s*:", re.IGNORECASE | re.MULTILINE)
BODY_ATTRIBUTION_RE = re.compile(r"generated with \[?claude|co-authored-by\s*:", re.IGNORECASE)


def attribution_problem(info: dict) -> str | None:
    for commit in info.get("commits") or []:
        message = f"{commit.get('messageHeadline') or ''}\n{commit.get('messageBody') or ''}"
        if CO_AUTHOR_RE.search(message):
            sha = (commit.get("oid") or "")[:7]
            return f"commit {sha} has a Co-Authored-By trailer; GitHub would copy it into `dev`. Rewrite the branch's commits without it."
    if BODY_ATTRIBUTION_RE.search(info.get("body") or ""):
        return "the PR body has an AI attribution line; remove it with `gh pr edit`."
    return None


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


def main() -> None:
    try:
        data = json.load(sys.stdin)
    except Exception:
        sys.exit(0)
    command = (data.get("tool_input") or {}).get("command") or ""
    if "merge" in command and re.search(r"\bgh(\.exe)?\b.*\bapi\b.*/merge", command):
        block("merging through `gh api` is not allowed; use `gh pr merge <n> --squash`.")
    match = MERGE_RE.search(command)
    if not match:
        sys.exit(0)

    rest = match.group("rest")
    number = re.search(r"(?<![\w-])#?(\d+)\b", rest)
    if not number:
        block("give the PR number explicitly: `gh pr merge <n> --squash`.")
    if "--squash" not in rest and not re.search(r"(?<![\w-])-s\b", rest):
        block("task PRs are squash-merged: add `--squash`.")
    if "--admin" in rest:
        block("`--admin` is not allowed.")
    if BODY_ATTRIBUTION_RE.search(command[match.start():]):
        block("the merge command itself carries a Co-Authored-By or attribution line; drop it.")
    pr = number.group(1)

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

    labels = {label["name"] for label in info.get("labels", [])}
    held = labels & BLOCKING_LABELS
    if held:
        block(f"PR #{pr} has label(s) {', '.join(sorted(held))}: SR merges it, or removes the label first.")

    problem = attribution_problem(info)
    if problem:
        block(f"PR #{pr}: {problem}")

    checks = info.get("statusCheckRollup") or []
    if not checks:
        block(f"PR #{pr} has no CI checks yet.")
    for check in checks:
        state = check.get("conclusion") or check.get("state") or check.get("status")
        if (state or "").upper() not in OK_CONCLUSIONS:
            block(f"CI check `{check.get('name') or check.get('context')}` is {state}.")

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

    sys.exit(0)


if __name__ == "__main__":
    main()
