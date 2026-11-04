# Squad Team

> wolverine-bc-example

## Coordinator

| Name | Role | Notes |
|------|------|-------|
| Squad | Coordinator | Routes work, enforces handoffs and reviewer gates. |

## Members

| Name | Role | Charter | Status |
|------|------|---------|--------|
| Architect | Lead / Solution Architect | `.squad/agents/architect/charter.md` | 🏗️ Active |
| Backend | Wolverine/Marten Developer | `.squad/agents/backend/charter.md` | 🔧 Active |
| Tester | QA Engineer | `.squad/agents/tester/charter.md` | 🧪 Active |
| Platform | Platform / Infra Engineer | `.squad/agents/platform/charter.md` | ⚙️ Active |
| Docs | Technical Writer | `.squad/agents/docs/charter.md` | 📝 Active |
| Designer | UX Designer | `.squad/agents/designer/charter.md` | ⚛️ Active |
| Scribe | Session Logger | `.squad/agents/scribe/charter.md` | 📋 Silent |
| Ralph | Work Monitor | `.squad/agents/ralph/charter.md` | 🔄 Monitor |
| Rai | RAI Reviewer | `.squad/agents/Rai/charter.md` | 🛡️ Background |
| Fact Checker | Fact Checker | `.squad/agents/fact-checker/charter.md` | 🔍 Verifier |


## Coding Agent

<!-- copilot-auto-assign: false -->

| Name | Role | Charter | Status |
|------|------|---------|--------|
| @copilot | Coding Agent | — | 🤖 Coding Agent |

### Capabilities

**🟢 Good fit — auto-route when enabled:**
- Bug fixes with clear reproduction steps
- Test coverage (adding missing tests, fixing flaky tests)
- Lint/format fixes and code style cleanup
- Dependency updates and version bumps
- Small isolated features with clear specs
- Boilerplate/scaffolding generation
- Documentation fixes and README updates

**🟡 Needs review — route to @copilot but flag for squad member PR review:**
- Medium features with clear specs and acceptance criteria
- Refactoring with existing test coverage
- API endpoint additions following established patterns
- Migration scripts with well-defined schemas

**🔴 Not suitable — route to squad member instead:**
- Architecture decisions and system design
- Multi-system integration requiring coordination
- Ambiguous requirements needing clarification
- Security-critical changes (auth, encryption, access control)
- Performance-critical paths requiring benchmarking
- Changes requiring cross-team discussion

## Project Context

- **Owner:** Brad Jolicoeur
- **Stack:** .NET 10, C#, Wolverine, Marten/PostgreSQL, RabbitMQ, .NET Aspire, CritterWatch, Keycloak
- **Description:** Aspire-hosted, synthetic local-only multi-tenant banking sample demonstrating bounded contexts and HTTP, messaging, tenancy, and event sourcing.
- **Created:** 2026-10-19
