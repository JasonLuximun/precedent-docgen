# CLAUDE.md

## Project
P1 Precedent DocGen, live on AWS. Stack: C# / .NET 10, AWS SAM (Lambda, SQS, S3, DynamoDB), Docker.
Plan: docs/ROADMAP.md. Process: docs/PROCESS.md. Decisions: docs/DECISIONS.md. Log: docs/AGENT_LOG.md.
Read those files when a task needs them; they are not loaded automatically.

## How we work (PDCA)
1. PLAN: start each milestone with /start-milestone <ID>. State the goal, the files
   you will touch, at least two options with trade-offs, and your pick. Wait for approval.
2. DO: work on a branch named after the milestone. Small commits citing task IDs
   (e.g. "P1-M4-T2: add SQS dead-letter queue").
3. CHECK: finish with /check-milestone <ID>. Show every command and its output.
   Never say something works without showing the command and its result.
4. ACT: the AGENT_LOG row is drafted by you and scored by the human. If a convention
   changed, propose an edit to this file.

## Rules
- Never weaken, skip or delete a test to make it pass. If a test is wrong,
  stop and explain why, and log it as a decision.
- Never commit secrets. Secrets live in the cloud secret store or a local
  .env that is in .gitignore. Don't print secrets in the session.
- Check current official docs before using a cloud API or library version.
  Pin versions and record why in docs/DECISIONS.md.
- Code examples in docs/ROADMAP.md are drafts: run and prove them, don't copy them blind.
- Prefer the simplest design that passes the acceptance checks. Flag scope creep.
- Every non-obvious choice gets a comment saying WHY, not what.

## Commands
- Build: `dotnet build Precedent.slnx`
- Test: `docker compose up -d dynamodb init` then `dotnet test Precedent.slnx`
- Format: `dotnet format Precedent.slnx`
- Validate template: `sam validate --lint` and `cfn-lint template.yaml`
- Run locally: `docker compose up`
- Deploy: CI only (merge to main). Never deploy from a session.
