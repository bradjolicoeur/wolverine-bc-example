import argparse
import contextlib
import io
import json
from pathlib import Path
import unittest
from unittest.mock import mock_open, patch

import summarize


class SummaryTests(unittest.TestCase):
    def invoke(self, stages, expected):
        rows = []
        for operation, workflow, events in stages:
            rows.extend(json.dumps({"executionId": "synthetic-run", "operationId": operation,
                                    "workflow": workflow, "stage": stage}) for stage in events)
        output = io.StringIO()
        with (patch.object(argparse.ArgumentParser, "parse_args", return_value=argparse.Namespace(
                  execution_id="synthetic-run", expected_operations=expected, ledgers=[Path("synthetic.jsonl")])),
              patch.object(Path, "open", mock_open(read_data="\n".join(rows))),
              contextlib.redirect_stdout(output)):
            result = summarize.main()
        return result, json.loads(output.getvalue())

    def test_completed_deposit_and_eod_remain_separate_reconciled_journeys(self):
        result, report = self.invoke([
            ("deposit-id", "deposit", ["submitted", "accepted", "business_committed", "read_visible"]),
            ("eod-id", "eod", ["submitted", "accepted", "audit_persisted"]),
        ], 2)
        self.assertEqual(0, result)
        self.assertTrue(report["valid"])
        self.assertEqual(1, report["workflows"]["deposit"]["business_committed"])
        self.assertIsNone(report["workflows"]["eod"]["business_committed"])

    def test_missing_completion_or_wrong_configured_count_is_not_success(self):
        for stages, expected in ((["submitted", "accepted", "business_committed"], 1),
                                 (["submitted", "accepted", "business_committed", "read_visible"], 2)):
            with self.subTest(stages=stages, expected=expected):
                result, report = self.invoke([("deposit-id", "deposit", stages)], expected)
                self.assertEqual(1, result)
                self.assertFalse(report["valid"])


if __name__ == "__main__":
    unittest.main()
