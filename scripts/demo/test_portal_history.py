import copy
import datetime as dt
import json
from pathlib import Path
import shutil
import unittest
from unittest.mock import patch
import urllib.parse
import uuid

import portal_history as seed


class PublicServices:
    """Contract fake, not Finance DB setup: all state transitions go through request()."""
    def __init__(self):
        self.banks = {t: {"transactions": [], "daily": {}, "closes": [], "posts": {},
                          "period": str(uuid.uuid4()), "statement": None, "locks": [], "capitalization": None}
                      for t in seed.BANKS}
        self.calls = []
        self.delay_inputs = False
        self.delay_opening = False
        self.opening_balance_evidence = 500
        self.opening_terms_evidence = None
        self.delay_finance = False
        self.delay_accrual_replication = False
        self.block_date = None
        self.stale_capitalization = False
        self.actual_periods = {}

    def request(self, service, tenant, role, method, path, body=None, key=None):
        self.calls.append((service, tenant, role, method, path, copy.deepcopy(body), key))
        if path == "/health":
            return 200, {"healthy": True}
        b = self.banks[tenant]
        currency = seed.BANKS[tenant]
        if method == "POST":
            if key in b["posts"]:
                old_body, response = b["posts"][key]
                assert old_body == body, "A retry changed its immutable payload."
                return 200, copy.deepcopy(response)
            if path.endswith("/parties"):
                b["party"] = seed.stable(tenant + "\n" + key)
                response = {"partyId": b["party"], "onboardingCaseId": str(uuid.uuid4())}
            elif path.endswith("/products"):
                b["product"] = seed.stable(tenant + "\n" + key)
                b["detail"] = {"name": body["name"], "productType": body["productType"],
                               "friendlyCode": body["friendlyCode"], "retired": False, "versions": []}
                response = {"productId": b["product"]}
            elif path.endswith("/versions"):
                if b["detail"]["versions"]:
                    return 409, {}
                b["detail"]["versions"] = [{"version": 1, "terms": body, "published": False}]
                # Deliberately no retry receipt for the non-idempotent terms route.
                return 201, {"productId": b["product"], "productVersion": 1}
            elif path.endswith("/publish"):
                b["detail"]["versions"][0]["published"] = True
                response = {"productId": b["product"]}
            elif path == "/api/accounts":
                b["account"] = seed.stable(tenant + "\n" + key, versioned=True)
                b["accrual_opening_visible"] = not self.delay_opening
                response = {"id": b["account"], "accountReference": "••0001"}
                self.transaction(b, b["account"], "Opening", 500, seed.START, currency)
            elif path.endswith("/deposits") or path.endswith("/withdrawals"):
                tx = str(uuid.uuid4())
                self.transaction(b, tx, "Deposit" if path.endswith("/deposits") else "Withdrawal",
                                 body["amount"], body["businessDate"], currency)
                response = {"transactionId": tx}
            elif path.endswith("/daily"):
                date = body["businessDate"]
                product_key = body["runKey"] + f":product-{b['product']}:v1:currency-{currency}"
                source = seed.stable(product_key + f":account-{b['account']}:interest", versioned=True)
                b["daily"][date] = {"productId": b["product"], "productVersion": 1, "currency": currency,
                    "calculationVersion": 1, "businessDate": date, "runKey": product_key,
                    "results": [{"accountId": b["account"], "sourceEventId": source,
                                 "basisBalance": 500 if date == seed.START else 600 if date == "2026-10-02" else 575,
                                 "amount": 0.07 if date == seed.START else 0.08}], "posted": True}
                b["locks"].append({"businessDate": date})
                self.transaction(b, source, "InterestAccrued", 0.07 if date == seed.START else 0.08, date, currency)
                response = {"runKey": body["runKey"], "status": "queued"}
            elif path.endswith("/month-end"):
                b["capitalization"] = {"id": b["period"], "businessDate": seed.END,
                    "runKey": f"{tenant}:{seed.END}:MonthEnd:calc-v1",
                    "requests": [{"accountId": b["account"], "amount": 2.47}]}
                b["locks"].append({"businessDate": seed.END})
                run_key = f"{tenant}:{seed.END}:MonthEnd:calc-v1"
                response = {"periodId": b["period"], "businessDate": body["businessDate"],
                            "runKey": run_key, "status": "queued"}
                self.transaction(b, seed.stable(run_key + f":account-{b['account']}:capitalize", versioned=True),
                                 "InterestCapitalized", 2.47, seed.END, currency)
                self.actual_periods[tenant] = response["periodId"]
            elif path.endswith("/close"):
                assert body["periodId"] == self.actual_periods[tenant]
                b["closes"].append(body)
                response = {"periodId": body["periodId"]}
            elif path.endswith("/statements"):
                sid = body["statementId"]
                b["statement"] = {**body, "currency": currency, "currentRevision": 1,
                    "isFresh": True, "balances": {"openingBalance": 0, "closingBalance": 577.47},
                    "revisions": [{"revision": 1, "lines": [
                        {"sourceEventId": t["sourceEventId"],
                         "amount": -t["amount"] if t["transactionType"] == "Withdrawal" else t["amount"]}
                        for t in b["transactions"] if t["transactionType"] != "InterestCapitalized"]}]}
                response = {"statementId": sid}
            else:
                raise AssertionError((service, method, path))
            b["posts"][key] = (copy.deepcopy(body), copy.deepcopy(response))
            return 202, response
        if path.endswith("/preflight"):
            common = {"tenantId": tenant, "environment": "Development", "truncated": False}
            if service == "finance":
                return 200, {**common, "closes": b["closes"]}
            opening_visible = "account" in b and b.get("accrual_opening_visible", True)
            return 200, {**common, "periodId": b["period"], "locks": b["locks"],
                         "batches": list(b["daily"].values()), "capitalization": b["capitalization"],
                         "accounts": ([{"id": b["account"], "openingBusinessDate": seed.START,
                                        "openingBalance": 500, "status": "Open", "currency": currency,
                                        "terms": seed.Runner.terms_snapshot(currency, b["product"])}]
                                      if opening_visible else [])}
        if "/onboarding" in path:
            return 200, {"state": "Eligible"}
        if path.endswith("/summary"):
            return (200, {"displayName": seed.DEFINITION["name"],
                          "syntheticDocumentReference": "DEMO-****RYV1",
                          "locality": {"city": seed.DEFINITION["city"],
                                       "country": seed.DEFINITION["countries"][currency]}}) if "party" in b else (404, {})
        if path.endswith("?asOf=" + seed.START):
            return 200, [{"productId": b["product"], "productVersion": 1, "published": True, "retired": False}]
        if service == "products":
            return (200, copy.deepcopy(b["detail"])) if "detail" in b else (404, {})
        if path.endswith("/accounts"):
            return 200, {"items": [{"accountId": b["account"], "product": {
                "labelStatus": "Available", "name": seed.DEFINITION["productName"],
                "productType": "Checking", "friendlyCode": seed.DEFINITION["friendlyCode"]}}]}
        if path.endswith("/transactions"):
            return 200, {"transactions": copy.deepcopy(b["transactions"])}
        if "/journals/" in path:
            return 200, {"accountId": b["account"], "currency": currency, "lines": [
                {"amount": 1}, {"amount": -1}]}
        if path.endswith("/trial-balance"):
            return 200, {"tenantId": tenant, "isCurrent": True, "lines": [
                {"currency": currency, "balance": 1}, {"currency": currency, "balance": -1}]}
        if "/input-status?" in path:
            query = urllib.parse.parse_qs(urllib.parse.urlsplit(path).query)
            sources = query["sourceEventIds"][0].split(",")
            if self.delay_opening:
                b["accrual_opening_visible"] = True
            missing = sources if (self.delay_inputs or self.delay_accrual_replication and len(sources) > 3 or
                                  self.block_date == query["businessDate"][0]) else []
            return 200, {"accountId": b["account"], "openingObserved": True,
                "openingBusinessDate": seed.START, "productId": b["product"], "productVersion": 1,
                "currency": currency, "openingBalance": self.opening_balance_evidence,
                "terms": self.opening_terms_evidence or seed.Runner.terms_snapshot(currency, b["product"]),
                "missingSourceEventIds": missing,
                "observedSourceEventIds": [] if missing else sources}
        if "/readiness?" in path:
            return 200, {"journalsInFlight": False, "missingDailyCompletions": [
                {"businessDate": f"2026-10-{day:02d}"} for day in range(1, 32)
                if f"2026-10-{day:02d}" not in b["daily"] or self.delay_finance],
                "missingCapitalizationCurrencies": [] if b["capitalization"] else [currency],
                "trialBalanceFresh": not self.stale_capitalization, "trialBalanceBalanced": True}
        if "/periods/" in path:
            return (200, {**b["closes"][0], "closedAt": "2026-11-06T00:00:00Z"}) if b["closes"] else (404, {})
        if "/statements/" in path:
            return (200, copy.deepcopy(b["statement"])) if b["statement"] else (404, {})
        if path.endswith("/statements"):
            return 200, {"freshness": {"isFresh": True}, "totalItems": 1 if b["statement"] else 0,
                         "items": [{"statementId": b["statement"]["statementId"], "revision": 1}]
                         if b["statement"] else []}
        raise AssertionError((service, method, path))

    @staticmethod
    def transaction(bank, source, kind, amount, date, currency):
        bank["transactions"].append({"transactionId": source, "sourceEventId": source,
            "transactionType": kind, "amount": amount, "businessDate": date, "currency": currency})


class HistoricalSeedTests(unittest.TestCase):
    def setUp(self):
        self.directory = Path("artifacts/portal-history-tests") / uuid.uuid4().hex
        self.directory.mkdir(parents=True)
        self.state_path = self.directory / "state.json"
        self.http = PublicServices()
        self.sync = patch("portal_history.os.fsync")
        self.sync.start()

    def tearDown(self):
        self.sync.stop()
        shutil.rmtree(self.directory)

    def runner(self, checkpoint=None, **kwargs):
        return seed.Runner(self.http, seed.State(self.state_path), "Development", timeout=0,
                           today=dt.date(2026, 11, 6), checkpoint=checkpoint, **kwargs)

    def assert_complete(self):
        self.assertTrue(seed.State(self.state_path).data["complete"])
        for tenant, currency in seed.BANKS.items():
            bank = self.http.banks[tenant]
            self.assertEqual(len(bank["daily"]), 31)
            self.assertEqual(len(bank["transactions"]), 35)
            self.assertEqual(len(bank["closes"]), 1)
            self.assertEqual(bank["statement"]["currentRevision"], 1)
            self.assertEqual(bank["statement"]["periodStart"], seed.START)
            self.assertEqual(bank["statement"]["periodEnd"], seed.END)
            self.assertEqual(bank["statement"]["currency"], currency)

    def test_fresh_both_banks_and_exact_rerun(self):
        self.runner().run()
        before = copy.deepcopy(self.http.banks)
        self.runner().run()
        self.assertEqual(before, self.http.banks)
        self.assert_complete()

    def test_crash_resume_at_every_intent_accept_save_and_observation(self):
        snapshots = []

        def capture(stage):
            snapshots.append((stage, copy.deepcopy(self.http.banks),
                              copy.deepcopy(self.http.actual_periods), self.state_path.read_bytes()))

        self.runner(capture).run()
        # Restore the durable bytes and independently committed remote facts at every
        # interruption point. No live Runner objects or unsaved dictionaries survive.
        for stage, banks, periods, durable in snapshots:
            with self.subTest(stage=stage):
                self.state_path.write_bytes(durable)
                self.http = PublicServices()
                self.http.banks = banks
                self.http.actual_periods = periods
                self.runner().run()
                self.assert_complete()
        self.assertGreater(len(snapshots), 400)

    def test_delayed_input_blocks_first_daily_dispatch(self):
        self.http.delay_inputs = True
        with self.assertRaises(seed.Unresolved):
            self.runner().run()
        self.assertFalse(any(c[4].endswith("/daily") for c in self.http.calls))
        self.http.delay_inputs = False
        self.runner().run()
        self.assert_complete()

    def test_delayed_correct_opening_evidence_allows_daily_dispatch(self):
        self.http.delay_opening = True
        self.runner().run()
        self.assert_complete()

    def test_delayed_wrong_opening_balance_refuses_before_daily_mutation(self):
        self.http.delay_opening = True
        self.http.opening_balance_evidence = 501
        with self.assertRaises(seed.Refused):
            self.runner().run()
        self.assertFalse(any(c[4].endswith("/daily") for c in self.http.calls))
        self.assertFalse(any(bank["daily"] or bank["locks"] for bank in self.http.banks.values()))

    def test_delayed_wrong_opening_terms_refuses_before_daily_mutation(self):
        self.http.delay_opening = True
        product_id = seed.stable(f"demobank\n{seed.NAMESPACE}:demobank:product")
        self.http.opening_terms_evidence = {
            **seed.Runner.terms_snapshot("USD", product_id), "annualInterestRate": 0.06}
        with self.assertRaises(seed.Refused):
            self.runner().run()
        self.assertFalse(any(c[4].endswith("/daily") for c in self.http.calls))
        self.assertFalse(any(bank["daily"] or bank["locks"] for bank in self.http.banks.values()))

    def test_delayed_wrong_opening_terms_product_identity_refuses_before_daily_mutation(self):
        self.http.delay_opening = True
        product_id = seed.stable(f"demobank\n{seed.NAMESPACE}:demobank:product")
        self.http.opening_terms_evidence = seed.Runner.terms_snapshot("USD", str(uuid.uuid4()))
        with self.assertRaises(seed.Refused):
            self.runner().run()
        self.assertNotEqual(product_id, self.http.opening_terms_evidence["productId"])
        self.assertFalse(any(c[4].endswith("/daily") for c in self.http.calls))
        self.assertFalse(any(bank["daily"] or bank["locks"] for bank in self.http.banks.values()))

    def test_delayed_wrong_opening_terms_version_refuses_before_daily_mutation(self):
        self.http.delay_opening = True
        product_id = seed.stable(f"demobank\n{seed.NAMESPACE}:demobank:product")
        self.http.opening_terms_evidence = {
            **seed.Runner.terms_snapshot("USD", product_id), "productVersion": 2}
        with self.assertRaises(seed.Refused):
            self.runner().run()
        self.assertFalse(any(c[4].endswith("/daily") for c in self.http.calls))
        self.assertFalse(any(bank["daily"] or bank["locks"] for bank in self.http.banks.values()))

    def test_delayed_finance_receipts_block_next_daily_dispatch(self):
        self.http.delay_finance = True
        with self.assertRaises(seed.Unresolved):
            self.runner().run()
        self.assertEqual(len(self.http.banks["demobank"]["daily"]), 1)
        self.assertFalse(any(c[4].endswith("/month-end") for c in self.http.calls))

    def test_posted_accrual_replication_blocks_capitalization(self):
        self.http.delay_accrual_replication = True
        with self.assertRaises(seed.Unresolved):
            self.runner().run()
        self.assertEqual(len(self.http.banks["demobank"]["daily"]), 31)
        self.assertFalse(any(c[4].endswith("/month-end") for c in self.http.calls))

    def test_october_two_deposit_must_replicate_before_second_daily(self):
        self.http.block_date = "2026-10-02"
        with self.assertRaises(seed.Unresolved):
            self.runner().run()
        self.assertEqual(list(self.http.banks["demobank"]["daily"]), [seed.START])

    def test_every_daily_date_refuses_dispatch_until_its_inputs_arrive(self):
        for day in range(1, 32):
            date = f"2026-10-{day:02d}"
            with self.subTest(date=date):
                self.state_path = self.directory / f"day-{day}.json"
                self.http = PublicServices()
                self.http.block_date = date
                with self.assertRaises(seed.Unresolved):
                    self.runner().run()
                self.assertEqual(len(self.http.banks["demobank"]["daily"]), day - 1)
                self.assertNotIn(date, self.http.banks["demobank"]["daily"])

    def test_ambiguous_post_keeps_exact_intent_and_key(self):
        original = self.http.request
        interrupted = False

        def lose_response(*args, **kwargs):
            nonlocal interrupted
            result = original(*args, **kwargs)
            if args[3] == "POST" and args[4].endswith("/deposits") and not interrupted:
                interrupted = True
                raise seed.Unresolved("Simulated connection loss after commit.")
            return result

        self.http.request = lose_response
        with self.assertRaises(seed.Unresolved):
            self.runner().run()
        intent = seed.State(self.state_path).command("demobank", "deposit")
        self.assertNotIn("response", intent)
        expected = copy.deepcopy(self.http.banks["demobank"]["posts"][intent["key"]])
        self.http.request = original
        self.runner().run()
        self.assertEqual(self.http.banks["demobank"]["posts"][intent["key"]], expected)
        self.assert_complete()

    def test_finite_source_sets_are_chunked_at_one_hundred(self):
        bank = self.http.banks["demobank"]
        bank["account"], bank["product"] = str(uuid.uuid4()), str(uuid.uuid4())
        sources = [str(uuid.uuid4()) for _ in range(101)]
        self.runner().input_barrier("demobank", bank["account"], bank["product"], "USD", seed.END, sources)
        reads = [c[4] for c in self.http.calls if "/input-status?" in c[4]]
        sizes = [len(urllib.parse.parse_qs(urllib.parse.urlsplit(path).query)["sourceEventIds"][0].split(","))
                 for path in reads]
        self.assertEqual(sizes, [100, 1])

    def test_stale_finance_after_capitalization_blocks_close(self):
        self.http.stale_capitalization = True
        with self.assertRaises(seed.Unresolved):
            self.runner().run()
        self.assertTrue(self.http.banks["demobank"]["capitalization"])
        self.assertFalse(self.http.banks["demobank"]["closes"])

    def test_wrong_locked_input_basis_refused_before_any_mutation(self):
        self.runner().run()
        self.http.calls.clear()
        self.http.banks["demobank"]["daily"]["2026-10-02"]["results"][0]["basisBalance"] = 500
        with self.assertRaises(seed.Refused):
            self.runner().run()
        self.assertFalse(any(c[3] == "POST" for c in self.http.calls))

    def test_changed_statement_revision_refused_before_any_mutation(self):
        self.runner().run()
        self.http.calls.clear()
        self.http.banks["harborcu"]["statement"]["currentRevision"] = 2
        with self.assertRaises(seed.Refused):
            self.runner().run()
        self.assertFalse(any(c[3] == "POST" for c in self.http.calls))

    def test_other_bank_conflict_refuses_before_any_mutation(self):
        self.http.banks["harborcu"]["locks"] = [{"businessDate": seed.START}]
        with self.assertRaises(seed.Refused):
            self.runner().run()
        self.assertFalse(any(c[3] == "POST" for c in self.http.calls))

    def test_overlapping_close_refuses_before_any_mutation(self):
        self.http.banks["harborcu"]["closes"] = [{"periodId": str(uuid.uuid4()),
                                               "periodStart": seed.START, "periodEnd": seed.END}]
        with self.assertRaises(seed.Refused):
            self.runner().run()
        self.assertFalse(any(c[3] == "POST" for c in self.http.calls))

    def test_changed_definition_refused(self):
        state = seed.State(self.state_path)
        state.data["definition"] = "changed"
        state.save()
        with self.assertRaises(seed.Refused):
            seed.State(self.state_path)

    def test_future_and_non_development_refused_without_http(self):
        for date, environment in ((dt.date(2026, 10, 31), "Development"),
                                  (dt.date(2026, 11, 6), "Production"),
                                  (dt.date(2026, 11, 6), "Staging")):
            with self.subTest(date=date, environment=environment), self.assertRaises(seed.Refused):
                seed.Runner(self.http, seed.State(self.state_path), environment, today=date)
        self.assertEqual(self.http.calls, [])

    def test_missing_service_development_guard_refused(self):
        original = self.http.request

        def guarded(*args, **kwargs):
            if args[4].endswith("/preflight"):
                return 404, {}
            return original(*args, **kwargs)

        self.http.request = guarded
        with self.assertRaises(seed.Refused):
            self.runner().run()

    def test_state_contains_no_authentication(self):
        self.runner().run()
        raw = self.state_path.read_text()
        for forbidden in ("access_token", "password", "Authorization", "Bearer"):
            self.assertNotIn(forbidden, raw)
        self.assertEqual(self.state_path.stat().st_mode & 0o777, 0o600)

    def test_changed_exact_command_is_refused(self):
        self.runner().run()
        with self.assertRaises(seed.Refused):
            self.runner().post("accounts", "demobank", "teller", "deposit", "/changed", {})


if __name__ == "__main__":
    unittest.main()
