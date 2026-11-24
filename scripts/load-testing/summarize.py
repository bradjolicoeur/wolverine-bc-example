#!/usr/bin/env python3
"""Summarize bounded DFrame worker JSONL ledgers without printing operation IDs."""

import argparse
import json
from pathlib import Path
import sys


COMPLETION_STAGE = {"deposit": "read_visible", "eod": "audit_persisted"}
TERMINAL_FAILURES = {"rejected", "timeout", "transport_error", "cancelled", "missing"}


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--execution-id", required=True, help="DFrame execution ID shown in its result page")
    parser.add_argument("--expected-operations", required=True, type=int,
                        help="TotalRequestCount submitted to DFrame for this execution")
    parser.add_argument("ledgers", nargs="+", type=Path)
    args = parser.parse_args()
    if not 1 <= args.expected_operations <= 10_000:
        parser.error("--expected-operations must be between 1 and 10000")

    operations: dict[tuple[str, str], dict[str, object]] = {}
    for path in args.ledgers:
        with path.open(encoding="utf-8") as source:
            for line_number, line in enumerate(source, start=1):
                if not line.strip():
                    continue
                try:
                    record = json.loads(line)
                except json.JSONDecodeError:
                    print(f"Invalid JSON at {path}:{line_number}", file=sys.stderr)
                    return 2
                if not isinstance(record, dict) or any(
                    not isinstance(record.get(field), str)
                    for field in ("executionId", "operationId", "workflow", "stage")
                ):
                    print(f"Invalid ledger record at {path}:{line_number}", file=sys.stderr)
                    return 2
                if record.get("executionId") != args.execution_id:
                    continue
                if record["workflow"] not in COMPLETION_STAGE:
                    print(f"Unknown workflow at {path}:{line_number}", file=sys.stderr)
                    return 2
                key = (args.execution_id, record["operationId"])
                operation = operations.setdefault(key, {
                    "workflow": record["workflow"],
                    "stages": set(),
                })
                operation["stages"].add(record["stage"])

    if not operations:
        print("No ledger entries matched this execution ID.", file=sys.stderr)
        return 2

    results = {}
    invalid = False
    for workflow, completed_stage in COMPLETION_STAGE.items():
        items = [item for item in operations.values() if item["workflow"] == workflow]
        if not items:
            continue
        count = len(items)
        submitted = sum("submitted" in item["stages"] for item in items)
        accepted = sum("accepted" in item["stages"] for item in items)
        committed = sum("business_committed" in item["stages"] for item in items)
        completed = sum(completed_stage in item["stages"] for item in items)
        failures = sum(bool(item["stages"] & TERMINAL_FAILURES) for item in items)
        cancelled = sum("cancelled" in item["stages"] for item in items)
        unresolved = sum(
            completed_stage not in item["stages"] and
            "rejected" not in item["stages"]
            for item in items
        )
        results[workflow] = {
            "logical_operations": count,
            "submitted": submitted,
            "accepted": accepted,
            "business_committed": committed if workflow == "deposit" else None,
            "read_visible_or_audit_persisted": completed,
            "failures": failures,
            "cancelled": cancelled,
            "unresolved": unresolved,
            "valid": submitted == count and completed == count and failures == 0 and unresolved == 0,
        }
        invalid |= not results[workflow]["valid"]

    count_matches = len(operations) == args.expected_operations
    valid = not invalid and count_matches
    print(json.dumps({
        "execution_id": args.execution_id,
        "expected_operations": args.expected_operations,
        "ledger_operations": len(operations),
        "operation_count_matches": count_matches,
        "workflows": results,
        "valid": valid,
    }, indent=2))
    return 0 if valid else 1


if __name__ == "__main__":
    raise SystemExit(main())
