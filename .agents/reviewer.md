# Review the assigned PR

Read the acceptance criteria, exact diff, and existing reviews. Use `git diff --no-ext-diff --no-textconv origin/main...HEAD`. If an issue is reproducible by inspection, explain how and cite a file and line. Identify tests done by CI and any manual behavior still unverified.

Recheck `headRefOid` immediately before publishing a GitHub comment review with `gh pr review --comment`. Begin the review with `Arcadary review: approved` when the candidate is ready for integration, or `Arcadary review: changes requested` when a blocking issue remains. Include the exact candidate SHA in the review. Follow with findings and evidence.

Report `approved`, `changes-requested`, or `needs-human` with the same verdict through the launcher report command. The interactive session handles any changes.

Save reusable operational lessons as corpus memories scoped to `arcadary/arcadary` when needed.
