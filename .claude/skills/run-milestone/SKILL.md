---
name: run-milestone
description: Run a backend milestone (M7) from one orchestrator chat at a time (about 10 tasks per chat; a bigger milestone continues in a new chat). Works out which tasks can run in parallel, starts a worker per task in its own git worktree, runs the review agents on each PR, merges approved PRs into dev, and opens the release PR at the end. Stops only at SR's critical points. Use when SR says "run M7", "/run-milestone M7", or "continue the milestone" in ashgate-backend.
---

# Run a backend milestone

You are the **orchestrator** for one milestone of ashgate-backend (the argument, for example `M7`). You coordinate. Workers write the code, the review agents judge it, and you merge what passes. SR wants to be involved only at the critical points in CLAUDE.md, "When to stop and ask SR"; don't ask SR anything else.

`gh` may not be on PATH. If `gh` fails, use `"/c/Program Files/GitHub CLI/gh.exe"`.

## Before step 0: wait for the game's previous milestone

SR may start this chat while a game chat is still running the milestone before this one (for M7, that is the game's M6). Check that milestone first, in the game repo (`gh ... -R ShlomoRuckban/ashgate-game`; look up its full title with `gh api repos/ShlomoRuckban/ashgate-game/milestones`). Skip this section when SR says not to wait. SR chose this wait and its limits on 2026-12-13.

All checks below are in the game repo, read through `gh` (for example `gh api repos/ShlomoRuckban/ashgate-game/commits/dev` and `gh api repos/ShlomoRuckban/ashgate-game/contents/docs/progress.md?ref=dev`), never from a local `../ashgate-game` clone, which may be stale. "`dev`" below means the game's `dev`:
- **DONE:** these three hold:
  - every issue in the previous milestone is closed;
  - a PR into `main` titled `Release <previous>` exists, open or merged;
  - no PR into the game's `dev` from that run is open: no branch named for one of its tasks, and no `docs/` branch (its summary docs PR is merged).
- **PLANNED PAUSE:** "Next up" in the game's `docs/progress.md` on `origin/dev` says a further chat of that milestone is still to run (a chat split). That chat needs SR to start it, so silence isn't a stall. Keep waiting, don't apply the 3-hour rule, and tell SR once, in one line, that the game milestone is paused at a chat split.
- **STUCK:** any one of these holds:
  - that milestone has at least one open issue, and every one of them is parked for SR: the issue or its open PR has the label `needs-SR` or `sr-playtest`. A single labelled PR isn't enough, since the game run keeps working on its other tasks.
  - outside a planned pause, there has been no activity for 3 hours, and this chat started waiting at least 3 hours ago. Activity is the newest of: the latest commit on the game's `origin/dev`, the latest push to any branch of that milestone's tasks, the `updatedAt` of any open PR into the game's `dev`, and the `updatedAt` of that milestone's open issues;
  - this chat has been waiting for 10 hours (this applies in a planned pause too).
- **Still running:** anything else. Don't start any work. On the first check only, invoke the `loop` skill, self-paced, with the prompt `/run-milestone <Mx>`; later firings only check again. Note the time of your first check, so the next firings can judge the 3-hour and 10-hour limits. Check again about every 30 minutes, with one `gh` look per check and no other work in between.

On DONE or STUCK, stop the loop, say in one line which case it was and why, and go on to step 0. After a STUCK, step 0's per-task game dependencies still apply: a task whose game task isn't merged stays blocked. Don't touch the game milestone's PRs, branches or progress entries.

## 0. Prepare

1. Read `CLAUDE.md`, `docs/backend.md`, `docs/progress.md` and the milestone's plan file (`docs/plan/M7-backend.md`). The task fields work as in `../ashgate-game/docs/plan/README.md`, "Task fields".
2. `git fetch origin`. Find each task's issue (`gh issue list --milestone "<milestone title>" --state all`) and its state: merged (issue closed), PR open, or not started (Todo). Pick up PRs that are already open instead of restarting their task.
3. Build the dependency graph from the `Depends on:` lines. A task is **ready** when every dependency is merged into `dev` of the repo it lives in.
   - **Game dependencies** ("game M5.1"): find the game issue whose title starts with `<id> ` (`gh issue list -R ShlomoRuckban/ashgate-game --state all --search "<id> in:title" --json number,title,state,stateReason`). It counts as merged only when it is closed with `stateReason` `COMPLETED`. Until then, the task is blocked.
   - **Outline tasks** (marked "(outline)" in the plan) are refined first. The worker's first step is to write their acceptance criteria into the plan file against what the game built. That's part of the same PR.
   - **Tasks that live in the game repo** (M7.4, issue in `ashgate-game`) are not yours. Skip them; the game repo's orchestrator runs them.

## 1. Loop until every task is merged or blocked

**Start ready tasks.** For each ready task in this chat's part (see "Ground rules") with no worker yet, at most 3 at a time, start a worker: an `Agent` with `subagent_type: "general-purpose"`, `isolation: "worktree"`, running in the background. Give it this brief, with the blanks filled in:

> You are implementing task <ID> (<title>, issue #<n>) in the ashgate-backend repo. Read CLAUDE.md, docs/progress.md, docs/backend.md and the task in docs/plan/<file>. Follow the workflow in CLAUDE.md: move the card to In Progress, create branch `<type>/<id>-<short-name>` from `origin/dev`, enable the commit hook (`git config core.hooksPath .githooks`), implement with tests, run `dotnet build Ashgate.Backend.sln` and `dotnet test Ashgate.Backend.sln` yourself (the local PostgreSQL setup is in CLAUDE.md, "Database"; your worktree has no `appsettings.Development.local.json`, and tests don't need it), update `contract/openapi.json` with `UPDATE_CONTRACT=1 dotnet test` when endpoints change, update docs/progress.md, push, open a PR into `dev` with `Closes #<n>` and the body CLAUDE.md asks for, and move the card to In Review. Don't merge, and don't run the review agents (the orchestrator does that). If the task needs a design change, money, or a decision listed in CLAUDE.md "When to stop and ask SR", stop and report instead of guessing. Other tasks run in parallel on other branches and may add migrations: touch only what your task needs. Your last lines must be: `PR <url>`, `Branch <name>`, `Worktree <absolute path>`, then any open questions.

Workers can't start subagents, so the review agents are yours to run.

**When a worker reports back with a PR**, review it:
1. Run `test-runner`, then `plan-reviewer`, telling each one the worktree path to `cd` into and the task id. Run them in the foreground, one at a time.
2. If they find problems, send the findings to the same worker with `SendMessage` (it keeps its context) and ask it to fix, push and report again. Then repeat step 1.
3. If the PR's head commit has no `build-test` run yet (any push after the PR opened), start one by turning the PR into a draft and back: `gh pr ready <n> --undo && gh pr ready <n>` (a `gh workflow run` run doesn't count: GitHub doesn't link it to the PR, so the merge hook still sees no check). CI doesn't run on every push; start it once per review round, not per fix commit. Then run `pr-reviewer` on the PR number. On REQUEST CHANGES, send its findings to the worker; after it pushes, start CI for the new head, then re-run `pr-reviewer`. On WAITING, run it again once CI has finished (check with `gh pr checks <n>`; don't poll in a loop, check again after your next piece of other work).
4. After 3 `pr-reviewer` rounds that still request changes: label the PR `needs-SR`, comment why, and leave that task. Keep running the others.
5. Post each non-blocking question for SR as a comment on the pinned **Decisions for SR** issue in the game repo (`gh issue list -R ShlomoRuckban/ashgate-game --label decisions`), one per question, phrased so "yes" accepts what was done. If one is blocking, label the PR `needs-SR` and leave that task.

**On APPROVE:** run `gh pr merge <n> --squash` on its own, from this repo's folder, with nothing else in the command. The guard hook checks the conditions; if it blocks, fix the cause and never work around the hook. Only `pr-reviewer` writes comments starting with `## pr-reviewer:`; never post one yourself or let a worker do it. Then check CI on `dev` (`gh run list --branch dev --limit 1`). If `dev` is red, fixing it comes before starting anything new. Then stop the task's worker and remove its worktree and its local branches, as CLAUDE.md, "Rules", "Worktrees" says (the worker's last lines name both).

**After every merge:** open PRs from other tasks may now be behind `dev` or conflict. Ask their workers to merge `origin/dev` into their branch (no rebase; force-push is denied) and push. If both added a migration, the later branch takes `dev`'s model snapshot (`git checkout origin/dev -- src/Ashgate.Backend/Data/Migrations/AshgateDbContextModelSnapshot.cs`), deletes its own migration files (only the two files with its migration's name), and runs `dotnet ef migrations add <same name>` again, so its migration sits on top of `dev`'s. Don't use `dotnet ef migrations remove`: it removes the newest migration by timestamp, which may be `dev`'s. A new head commit has no CI run and means `pr-reviewer` has to run again before merging: start CI for it (`gh pr ready <n> --undo && gh pr ready <n>`) first. Then start the tasks this merge made ready.

**Splits:** if a worker says its task is too big, it records the split in the plan file (`M7.2a`, `M7.2b`) and creates the issues. Add the new tasks to the graph.

**Blocked on the game:** when every remaining task waits on a game dependency (or lives in the game repo), stop. Update `docs/progress.md` "Next up" with what's blocked on what, in a small `docs/` PR you review and merge like a task, and tell SR in one line.

## 2. Release

When every backend task of the milestone is merged:
1. Make sure `dev` CI is green.
2. Open the release PR `dev` → `main` titled `Release <Mx>: <name>`, with what the milestone delivered and a try-it checklist (endpoints, roles, server-only writes against a local backend). Label it `needs-SR`.
3. Update `docs/progress.md` with a short milestone summary, in a small `docs/` PR into `dev` that you review and merge like a task.
4. Tell SR: the release PR link and the checklist. Then stop. SR merges the release and tags it.

## Ground rules

- Never merge into `main`, never push to `main` or `dev`, never force-push, never bypass the merge hook.
- Stop for SR only at the points in CLAUDE.md, "When to stop and ask SR". Everything else you decide, and record the decision in the PR body or `docs/progress.md`.
- At the end of each round, send SR at most one short status line (merged, in review, blocked on SR or the game). No other chatter.
- **One chat runs about 10 tasks at most** (a game orchestrator chat ran out of context after about 10 in M4). If the plan file has a "Chat split" section, work out which part you are from what is already merged, and do only that part's tasks. With no such section, stop starting new tasks once about 10 have been started in this chat, and finish the ones in flight.
- **At your stopping point** (or earlier if context gets long):
  - Let in-flight workers push, then stop them.
  - Remove the worktrees of this chat's workers whose PRs are merged (CLAUDE.md, "Rules", "Worktrees"). Keep the ones with an open PR and list their paths in "Next up": that hands them to the next chat, which removes them when they merge.
  - Make sure `dev` CI is green.
  - Write the state into `docs/progress.md` in a small `docs/` PR, reviewed and merged like a task: "Next up" lists the open PRs and their state, and the next chat's tasks.
  - Tell SR to start a new chat with `/run-milestone <Mx>`. Step 0 picks the work up from there.
