---
name: icarus-commit
description: Reviews, commits, and pushes intended Icarus Save Backup changes to the tracked GitHub branch when the user explicitly invokes /icarus-commit to commit the project to GitHub.
disable-model-invocation: true
---

# Commit Icarus Save Backup

`/icarus-commit` defaults to review, build, commit, and push. Honor narrower instructions: review-only stops before any writes; local-only skips all remote operations and stops after the commit. Never pack, sign, publish, create releases or tags, amend, force-push, or bypass hooks.

1. **Check scope.** From the repository root, inspect `git status -sb --untracked-files=all`. Stop on conflicts or an ongoing Git operation. Exclude secrets, keys, `*.pfx`, machine-specific settings, logs, game saves, backups, and generated outputs such as `bin/`, `obj/`, `artifacts/` and `item-icons.pack`, even if tracked. If already staged, stop and ask without printing sensitive values.
2. **Review changes.** Inspect scoped `git diff`, `git diff --cached` and relevant new files. Match changes to the user's request. Leave unrelated unstaged work alone. Stop and ask about ambiguous or mixed changes or unrelated staged work. Never unstage or discard work. If nothing intended changed, stop without committing or pushing.
3. **Verify the destination before committing for push.** Expect `main` tracking `game-saver/main` (`git branch -vv`). Check `git remote get-url --all game-saver` and `git remote get-url --push --all game-saver`. Require one URL each pointing to `https://github.com/alexanderatlas/game-saver` or its SSH equivalent, with optional `.git`. Stop and ask on missing or mismatched tracking, branch, or destination. Never change remotes or switch branches.
4. **Check outgoing history.** For a push, run `git fetch --no-tags game-saver main` and `git rev-list --left-right --count HEAD...FETCH_HEAD`. If either count is nonzero, stop and ask about prior unpushed commits or incoming changes. Never silently include earlier work, pull, or rebase.
5. **Build and stage.** Run `& "$env:LOCALAPPDATA/Microsoft/dotnet/dotnet.exe" build IcarusSaveBackup.sln -c Release` in PowerShell, falling back to `dotnet` on PATH if the local SDK is absent. Recheck status, then stage only reviewed files with `git add -- <explicit-paths>`. Preserve partial staging. Never bulk-add or force-add. Run `git diff --cached --check`, `git diff --cached --stat`, and `git diff --cached`. Require a nonempty, in-scope diff free of excluded content. Stop on failed checks or unexpected changes.
6. **Commit and verify.** Use `git commit -m "<concise summary of the staged change>"`. Inspect `git show --stat HEAD` and `git status -sb`. Record the SHA. For a push, recheck the destination and confirm the outgoing history contains only the reviewed commit unless the user explicitly approved more.
7. **Push and report.** Run `git push --no-follow-tags game-saver HEAD:refs/heads/main`. Require a successful exit and output confirming the expected branch update. If `gh` is available, check `gh api repos/alexanderatlas/game-saver/commits/main --jq .sha` against `git rev-parse HEAD`. Report build status, commit summary and SHA, push result, and remaining changes. Distinguish unavailable or mismatched GitHub metadata from a failed push. On failure, stop and report what remains local; never retry by rewriting history.
