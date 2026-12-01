---
description: 'Task worktree creation, SwarmBus ownership and fast-forward integration.'
applyTo: '**'
---

# Git worktree isolation

- Use the worktree assigned for the slice. To create one from an up-to-date configured remote, run
  `git worktree add -b feat/<slug> artifacts/worktrees/<slug> <remote>/main` from the primary checkout.
- Check the branch and existing edits, then claim repo-relative paths via `bus_start_work` or `bus_locks`
  with explicit `workspace_id`. Keep one writer, renew leases while active and stop edits if ownership lapses.
- Merge current `<remote>/main` into the task branch before handoff and rerun affected checks. Preserve shared history.
- The COO integrates the verified head with `git merge --ff-only <task-branch>` on current `main` after gates pass.
  If fast-forward fails, sync and revalidate the task branch before retrying.
- Verify `main` contains the landed head. Release owned locks, check the task worktree is clean, use
  `git worktree remove`, delete the verified merged branch with `git branch -d`, and run `git fetch --prune`.
