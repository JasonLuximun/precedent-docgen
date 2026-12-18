---
name: start-milestone
description: Start a roadmap milestone. Reads its plan and proposes options before any code is written.
argument-hint: <milestone ID, e.g. P1-M4>
disable-model-invocation: true
---
Start milestone $ARGUMENTS. Do not write or edit code in this step.

1. Read milestone $ARGUMENTS in docs/ROADMAP.md, docs/DECISIONS.md, and the conventions in CLAUDE.md.
2. Check its dependencies: is every earlier task it needs ticked? If not, stop and say which.
3. For each library, cloud service or API it touches, check the current official docs. Note the version you'll pin and why.
4. Reply with:
   - the goal in one sentence, in your own words
   - the files you'll create or change (nothing outside this list without asking)
   - at least two options with trade-offs, and the one you recommend
   - risks and anything you're unsure of
   - the branch name, e.g. p1-m4-sam-deploy
5. Wait for approval before writing any code.
