# Precedent DocGen

Legal document automation in C# and .NET 10. An ASP.NET Core API merges Word precedents with matter data, checks the data against real legal rules, and runs longer jobs through an event-driven AWS pipeline (SQS, Lambda, S3).

> **Status:** built and tested locally, with 95 passing xUnit tests. It is not deployed yet. The plan to put it live on AWS is in [docs/ROADMAP.md](docs/ROADMAP.md).

## What it does

- **Generates Word documents on the server** with the Open XML SDK: merge fields that Word has split across runs, conditional clauses, repeating rows such as cost tables, and headers and footers.
- **Checks matter data against real rules** from public sources: the costs disclosure thresholds in the Legal Profession Uniform Law (NSW) ss 170 and 174, and the ABN checksum.
- **Uses real precedents:** the Common Paper Mutual NDA v1.0 (CC BY 4.0) and an original engagement letter. All matter data is synthetic.
- **Exposes a REST API** for synchronous generation, validation, asynchronous jobs (202 Accepted with a Location header) and downloads, with errors returned as ProblemDetails.
- **Processes jobs asynchronously:** the API stores matter data in S3 and queues the job on SQS. A Lambda worker claims each job exactly once with a conditional update, reports partial batch failures, separates retryable from permanent failures, and sends poison messages to a dead-letter queue. Every step is written to an audit trail.
- **Delivers documents** to OneDrive and Outlook drafts (Microsoft Graph) and to Gmail drafts (Gmail API), through an HTTP handler that respects Retry-After.
- **Works with AI assistants** through an MCP server (JSON-RPC 2.0 over stdio, 5 tools) and a Claude skill for authoring precedents.

## Architecture

```mermaid
flowchart LR
    C[Client or AI assistant] --> API[ASP.NET Core API]
    M[MCP server] --> API
    API -->|matter data| S3[(S3)]
    API -->|job ID| Q[SQS queue]
    Q --> W[Lambda worker]
    Q -.->|after max retries| DLQ[Dead-letter queue]
    W --> S3
    W --> DB[(Job store: jobs, audit events, delivery receipts)]
    W --> G[Microsoft Graph: OneDrive, Outlook]
    W --> GM[Gmail API]
```

## Tech stack

C# / .NET 10, ASP.NET Core minimal APIs, Open XML SDK, AWS Lambda, SQS and S3, AWS SAM, MySQL (MySqlConnector), Microsoft Graph, Gmail API, MCP, xUnit, GitHub Actions.

## Getting started

You need the .NET 10 SDK.

```bash
git clone https://github.com/JasonLuximun/precedent-docgen.git
cd precedent-docgen
dotnet test Precedent.slnx
```

The test run should report 95 passed.

Run the API locally (no AWS account needed). It uses the file system, an in-process queue and an in-memory job store by default:

```bash
dotnet run --project src/Precedent.Api        # http://localhost:5080
curl -s localhost:5080/api/v1/templates
```

## Layout

```
src/Precedent.Core            engine, rules, generation service, job processor (only dependency: Open XML SDK)
src/Precedent.Infrastructure  S3, SQS, MySQL job store, Microsoft Graph, Gmail, retry handler
src/Precedent.Api             ASP.NET Core minimal API
src/Precedent.Worker          SQS-triggered Lambda with partial batch failure reporting
src/Precedent.Mcp             MCP server (JSON-RPC over stdio)
tests/Precedent.Tests         xUnit tests
templates/                    .docx precedents and catalog.json
tools/reference_engine.py     independent Python implementation of the engine, used as a test oracle
db/schema.sql                 MySQL schema
infra/template.yaml           AWS SAM stack
skills/precedent-author       Claude skill for turning a firm's precedent into a template
```

Generated documents are drafts for a lawyer to review. This is a software demonstration, not legal advice.

## Testing

- 95 xUnit tests, including API tests through WebApplicationFactory.
- The document engine's logic was cross-checked against a separate Python reference engine.
- GitHub Actions builds the solution and runs the tests.

## What is real and what is not yet

| Part | State |
| --- | --- |
| Document engine, validation rules, API | Built and covered by tests |
| AWS pipeline (SAM template, worker, DLQ) | Written and tested locally, not yet deployed |
| MySQL job store | Written, not yet run against a live database |
| Microsoft Graph and Gmail delivery | Tested against a fake HTTP handler, not live accounts |

## Roadmap

The next milestones, in [docs/ROADMAP.md](docs/ROADMAP.md): Docker for local development, a DynamoDB job store, deployment with AWS SAM behind a throttled public demo route, structured logs, metrics and alarms, continuous deployment from main, then live OAuth for Graph and Gmail. Architecture decisions are recorded in [docs/DECISIONS.md](docs/DECISIONS.md).

## How it was built

Built with AI-assisted development using Claude Code, following the plan-do-check-act process in [docs/PROCESS.md](docs/PROCESS.md). Each milestone's results and review are logged in [docs/AGENT_LOG.md](docs/AGENT_LOG.md).

## Attribution

The Mutual NDA precedent is based on the Common Paper Mutual NDA v1.0, licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

<!-- J: choose a licence for your own code (for example MIT) and add a LICENSE file. -->
