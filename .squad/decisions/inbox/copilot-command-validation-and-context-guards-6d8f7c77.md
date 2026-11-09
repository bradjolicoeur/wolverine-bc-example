---
id: 6d8f7c77-6c09-4164-a57e-2b344d1bf20f
class: DECISION
loadGuidance: [ALWAYS]
title: "Command validation and context guards"
author: "copilot"
createdAt: 2026-11-06T14:09:21.336Z
metadata: {}
---

User-approved repository guidance (2026-11-06): Prefer FluentValidation validators per command for payload/input rules instead of long compound Boolean validation conditions. Keep execution-context integrity (command/envelope/session tenant consistency), trust-boundary checks, and replay/checkpoint domain invariants as explicit guard clauses with specific diagnostics. Extract repeated context checks into scoped Wolverine middleware when appropriate; do not hide trust checks in payload validators. When adopting FluentValidation, register message-handler and HTTP validation separately where both are used, verify compatibility with pinned packages, and preserve intentional failure handling: account for ValidationException versus InvalidOperationException in retries, error queues, and HTTP responses. Test individual rules and integration behavior. Apply to new or modified code going forward; this is not authorization for a repository-wide refactor. Approval: User input: "can we ad this guidance on both issues to team memory so we start following it going forward?"
