---
name: implement
description: Executes a single GitHub Sub-Issue by delegating implementation and 100% branch-coverage TDD verification to isolated .claude/agents/ specialists, committing passing code, and closing the Sub-Issue.
---
Execute the sequential implementation workflow for the provided GitHub Sub-Issue URL or number:

1. **Read Sub-Issue:** Fetch full details via `gh issue view <sub-issue-number> --json number,title,body,state`.
2. **Delegate Architecture (if needed):** If the Sub-Issue introduces new interfaces or domain boundaries, invoke `back-end-architect` (and `sql-developer` if persistence is involved) first.
3. **Delegate Implementation:** Invoke `senior-net-developer` with the Sub-Issue requirements and architectural blueprint. Never write production code in the root Architect thread.
4. **Delegate TDD & 100% Branch Coverage Verification:** Invoke `tdd-specialist` to write/verify unit tests and confirm `dotnet build` and `dotnet test` pass with 100% branch coverage on the changed scope.
   - If build, tests, or branch coverage fail, bounce the exact failure output back to `senior-net-developer` and re-verify (max 3 rounds). If still failing after 3 rounds, stop and report `Status: BLOCKED` with the exact error.
5. **Commit & Close Sub-Issue:** Commit the verified changes to the current worktree branch referencing `#<sub-issue-number>`, then close the Sub-Issue via `gh issue close <sub-issue-number> --comment "Implemented and verified with passing unit tests and 100% branch coverage."`.