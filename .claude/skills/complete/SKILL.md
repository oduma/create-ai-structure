---
name: complete
description: Finalizes a completed Epic by running a security audit, recording an As-Built Implementation Summary on the GitHub Epic, opening a PR, and handing back to the PM for QA dispatch.
---
Execute the Epic completion workflow for the provided GitHub Epic URL or number:

1. **Verify Sub-Issues & Suite:** Run `gh issue view <epic-number> --json subIssues` and confirm every Sub-Issue is `CLOSED` and the full `dotnet test` suite passes on the worktree branch.
2. **Security Audit:** Invoke `security-officer` to review `git diff origin/main...HEAD`. Delegate any required fixes to `senior-net-developer` and re-run `tdd-specialist` before continuing.
3. **Record GitHub Epic As-Built Summary:** Post an `## As-Built Implementation Summary` comment on the Epic via `gh issue comment <epic-number> --body-file <file>` (never overwrite the original PO spec body) detailing:
   - Implemented classes, commands, and file paths.
   - How each Acceptance Criterion (`AC-1`..`AC-N`) was satisfied.
   - Any assumptions or edge-case decisions made during implementation.
4. **Push & Open PR:** Push the worktree branch (`git push -u origin HEAD`) and open a Pull Request:
   `gh pr create --assignee @me --title "<Epic Title>" --body "Closes #<epic-number>\n\n<Concise summary of changes and test/coverage results>"`
5. **Transition Label & Hand Back to PM:** Update Epic labels via `gh issue edit <epic-number> --remove-label "stage:implementing" --add-label "stage:qa"`. Do **not** call `qa-verifier` directly. Return a structured handback to the PM:
   - `Status: READY_FOR_QA`
   - `Epic: #<epic-number>`
   - `PR: <PR URL>`
   - `Branch: <branch-name>`
   - `Tests/Coverage: <summary>`