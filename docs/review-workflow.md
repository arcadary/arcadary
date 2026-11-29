# Pull request review

Develop and fix findings in an interactive worktree. Open a ready PR from a branch in this repository to `main`, then apply `needs-review`. Claude Opus 5.5 at xhigh effort reviews the exact candidate. Approval routes it to the integrator, which verifies the review and CI before the launcher squash-merges it.

For `needs-changes` or `needs-human`, address the feedback in the interactive session. Push the new candidate, remove the stop label, and apply `needs-review` again. Review fork PRs interactively.

Use a dedicated clean checkout of `main` for the launcher. Sign in to `gh` and Claude Code as the account that will run the review and integration roles. Run `ub-agents doctor` to check the setup and `ub-agents launch` to watch the queue. `ub-agents status` shows pending work.
