---
name: plan-epic
description: Reads a GitHub Epic issue, surfaces clarifying questions if needed, decomposes the work into ordered GitHub Sub-Issues, and honors Gate 2 before execution.
---
Execute the Architect Planning workflow for the provided GitHub Epic URL or number:

1. **Load Context:** Read `CLAUDE.md`, `docs/constitution/*`, `.workflow-gates.json`, and fetch the full Epic via `gh issue view <epic-number> --json number,title,body,labels`.
2. **Update Stage:** Ensure the Epic has label `stage:arch-planning` (`gh issue edit <epic-number> --remove-label "stage:ready-for-arch" --add-label "stage:arch-planning"` if `stage:ready-for-arch` is present).
3. **Clarify Ambiguities:** If any requirement, edge case, or file boundary is genuinely ambiguous (and answers were not already supplied), stop immediately without creating Sub-Issues and return:
   - `Status: NEEDS_CLARIFICATION`
   - `Epic: #<epic-number>`
   - Concise, numbered questions for the user.
4. **Create Ordered GitHub Sub-Issues:** Decompose the Epic into sequential, atomic technical tasks (e.g., Domain contracts -> Core implementation -> CLI/Infrastructure wiring -> Integration tests). For each task, run:
   `gh issue create --title "<Phase/Task Title>" --body "<Detailed spec, target files, assigned subagents, and unit test criteria>" --parent <epic-number>`
5. **Check Gate 2:** Read `gate_after_architect_plan` in `.workflow-gates.json`:
   - If `true`: Stop and return `Status: PLAN_READY`, the branch name, and the ordered list of created Sub-Issue numbers/URLs so the PM can obtain user approval before execution.
   - If `false`: Switch label to `stage:implementing`, execute `/implement` for Sub-Issue #1 through #N sequentially, then run `/complete` on the Epic.