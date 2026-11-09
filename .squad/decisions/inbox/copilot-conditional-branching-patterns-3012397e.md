---
id: 3012397e-2d82-4ba4-80b2-237741eb6d46
class: DECISION
loadGuidance: [ALWAYS]
title: "Conditional branching patterns"
author: "copilot"
createdAt: 2026-11-06T14:09:27.051Z
metadata: {}
---

User-approved repository guidance (2026-11-06): Choose conditional-branching patterns by responsibility, not chain length alone. Default to switch/pattern matching plus small named methods for a few known alternatives; use guard clauses for rejection and early exits. Use Strategy only for substantial behaviors that evolve independently; keep shared audit, checkpoint, and acknowledgement orchestration outside strategies. For lifecycle branching, prefer explicit transition methods first and consider a state machine when transitions become numerous or repeated. Avoid premature interfaces/registries, custom rules engines, and CanHandle chains that hide ordering or overlapping rules. Preserve branch precedence, side effects, tenant/trust checks, replay/idempotency guarantees, and existing intentional no-op/error cases; do not introduce a blanket throw/default behavior while refactoring. In particular reject conflicting replay inputs before an already-completed early return. Cover behavior and transition boundaries with focused tests. Apply to new or modified code going forward; this is not authorization for a repository-wide refactor. Approval: User input: "can we ad this guidance on both issues to team memory so we start following it going forward?"
