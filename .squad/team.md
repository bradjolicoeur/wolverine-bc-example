# Squad Team

> wolverine-bc-example

## Coordinator

| Name | Role | Notes |
|------|------|-------|
| Squad | Coordinator | Routes work, enforces handoffs and reviewer gates. |

## Members

| Name | Role | Charter | Status |
|------|------|---------|--------|
| Architect | Lead / Solution Architect | .squad/agents/architect/charter.md | 🏗️ Lead |
| Backend | Wolverine/Marten Developer | .squad/agents/backend/charter.md | 🔧 Backend |
| Platform | Aspire/Infra Engineer | .squad/agents/platform/charter.md | ⚙️ Platform |
| Tester | QA Engineer | .squad/agents/tester/charter.md | 🧪 Tester |
| Docs | Technical Writer | .squad/agents/docs/charter.md | 📝 Docs |
| Scribe | Session Logger | .squad/agents/scribe/charter.md | 📋 Scribe |
| Ralph | Work Monitor | .squad/agents/ralph/charter.md | 🔄 Monitor |
| Rai | RAI Reviewer | .squad/agents/Rai/charter.md | 🛡️ RAI |
| Fact Checker | Fact Checker | .squad/agents/fact-checker/charter.md | 🔍 Verifier |

## Project Context

- **Project:** wolverine-bc-example
- **Requested by:** Brad Jolicoeur
- **Created:** 2026-10-19
- **What:** Reference example of Wolverine (JasperFx "Critter Stack") in a .NET solution split into bounded contexts with SOA-style architecture.
- **Stack:** .NET, Wolverine (HTTP + messaging), RabbitMQ transport, Marten on PostgreSQL (document store + event sourcing), CritterWatch monitoring, .NET Aspire AppHost for one-command local run.
- **Must demonstrate:** HTTP endpoints, async messaging between contexts, multi-tenancy, event sourcing.
- **First deliverable:** three markdown proposals for candidate example domains.
