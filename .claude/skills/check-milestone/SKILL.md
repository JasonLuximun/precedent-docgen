---
name: check-milestone
description: Check a finished roadmap milestone. Runs its done-when checks and the quality check, gets an independent review and drafts the AGENT_LOG row.
argument-hint: <milestone ID, e.g. P1-M4>
disable-model-invocation: true
---
Check milestone $ARGUMENTS.

1. Read its "Done when" checks in docs/ROADMAP.md.
2. Run every check you can. For each, show the exact command and its output, and mark it PASS or FAIL. Never report a check as passing without its output.
3. Run the quality check: follow .claude/skills/quality-check/SKILL.md with base branch main. It runs .claude/skills/quality-check/scripts/run_checks.sh, a mutation spot-check and a review. This step is required: a milestone with any quality-check FAIL is not done.
4. Ask the milestone-reviewer subagent to review the branch.
5. Draft the AGENT_LOG.md row from the template in docs/PROCESS.md: hypothesis, plan summary, done-when checks with results, the quality-check table and verdict, reviewer findings, and the model and Claude Code version. Leave the scores, the solo estimate and the interventions count blank: the human fills those in.
6. Tick tasks in docs/ROADMAP.md only where their checks passed.
7. Summarise: what passed, what failed, the quality-check verdict, and what the reviewer flagged.
