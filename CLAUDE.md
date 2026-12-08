# AI Collaboration Rules

ChatGPT and Claude collaborate on this project.

## Roles

- ChatGPT: architecture, UX/UI design, planning,
  design specifications and code review.
- Claude Code: repository analysis, implementation,
  testing and Git commits.
- Human user: approves decisions and changes.

## Communication protocol

Before starting any task:
1. Read AI_PROJECT_CONTEXT.md.
2. Read AI_HANDOFF.md.
3. Check current Git status and branch.

After completing any task:
1. Update AI_HANDOFF.md.
2. Document changed files and implementation details.
3. Record design and architectural decisions.
4. List unresolved questions for ChatGPT.
5. Report build and test results.
6. Include the commit hash if a commit was created.

## Git rules

- Claude Code is the only agent authorized to commit.
- Never commit without explicit user authorization.
- Never overwrite unrelated user changes.
- Use separate branches for substantial tasks.

## Important

Do not assume ChatGPT knows about changes
that have not been documented in AI_HANDOFF.md.

Keep AI_HANDOFF.md concise and up to date.
