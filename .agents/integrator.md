# Verify and integrate the assigned PR

Read the PR and its reviews with `gh pr view`. Find the latest Arcadary decision from the authenticated launcher account, identified by `gh api user --jq .login`. Require `Arcadary review: approved` as its first line and the exact candidate SHA in both the review body and GitHub's review commit. A review label alone is insufficient. Recheck the head, base and stop labels before reporting.

Confirm GitHub CI has reported the `check` job for this candidate with `gh pr checks`. Report `maintainer-merge` for a missing approval, a failed or missing CI job, a PR that changes this loop's permissions or merge policy, or a PR blocked by the shared policy. Name the handoff needed. Leave base updates and code changes to the interactive session.

When the policy permits integration, report `merged` via the launcher report command. The launcher waits for checks to finish, verifies mergeability and the exact head, and performs the squash merge.
