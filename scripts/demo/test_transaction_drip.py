import datetime as dt
import copy
import tempfile
import threading
import unittest
from pathlib import Path
from urllib.parse import urlsplit
from unittest.mock import patch

import portal_history as history
import transaction_drip as drip


class FixtureState:
    def __init__(self):
        self.data = {"complete": True}

    def response(self, tenant, name):
        key = f"{tenant}\n{history.NAMESPACE}:{tenant}:{name}"
        if name == "account":
            return {"id": history.stable(key, versioned=True)}
        if name == "party":
            return {"partyId": history.stable(key)}
        if name == "product":
            return {"productId": history.stable(key)}


class FakeHttp:
    def __init__(self):
        self.calls = []
        self.balance = {"accountId": drip.fixture_accounts(FixtureState())["demobank"], "currency": "USD",
                        "status": "Open", "currentBalance": 575, "availableBalance": 575}
        self.environment = "Development"
        self.post_status = 200

    def request(self, service, tenant, role, method, path, body=None, key=None):
        self.calls.append((service, tenant, role, method, path, body, key))
        if service in ("finance", "accruals"):
            return 200, {"environment": self.environment, "tenantId": tenant, "truncated": False}
        if method == "GET":
            return 200, self.balance
        return self.post_status, {}


class DripTests(unittest.TestCase):
    def setUp(self):
        self.http = FakeHttp()
        self.accounts = drip.fixture_accounts(FixtureState())
        self.today = dt.date(2026, 11, 24)
        amount_patch = patch.object(drip.random, "randint", return_value=500)
        self.random_amount = amount_patch.start()
        self.addCleanup(amount_patch.stop)

    def test_random_amounts_include_cents_and_range_endpoints(self):
        self.random_amount.side_effect = [100, 1234, 5000]
        amounts = [drip.prepare(self.http, "demobank", self.accounts["demobank"], self.today)[2]["amount"]
                   for _ in range(3)]
        self.assertEqual(amounts, [1, 12.34, 50])
        self.assertEqual(self.random_amount.call_count, 3)
        self.random_amount.assert_called_with(100, 5000)

    def test_random_withdrawal_respects_available_funds(self):
        self.random_amount.return_value = 5000
        self.http.balance["availableBalance"] = 49.99
        with self.assertRaises(drip.Refused):
            drip.prepare(self.http, "demobank", self.accounts["demobank"], self.today)
        self.http.balance["availableBalance"] = 50
        intent = drip.prepare(self.http, "demobank", self.accounts["demobank"], self.today)
        self.assertEqual(intent[2]["amount"], 50)

    def test_requires_complete_exact_fixture(self):
        state = FixtureState()
        state.data["complete"] = False
        with self.assertRaises(drip.Refused):
            drip.fixture_accounts(state)
        state.data["complete"] = True
        state.response = lambda tenant, name: {"id": "not-the-seeded-account"}
        with self.assertRaises(drip.Refused):
            drip.fixture_accounts(state)

    def test_preflight_checks_both_services_and_tenants_before_posting(self):
        drip.verify_development(self.http)
        self.assertEqual({(c[0], c[1]) for c in self.http.calls},
                         {(s, t) for s in ("finance", "accruals") for t in history.BANKS})
        self.http.environment = "Production"
        with self.assertRaises(drip.Refused):
            drip.verify_development(self.http)
        self.assertFalse(any(c[3] == "POST" for c in self.http.calls))

    def test_direction_bounds_and_tenant_currency(self):
        intent = drip.prepare(self.http, "demobank", self.accounts["demobank"], self.today)
        self.assertTrue(intent[1].endswith("/withdrawals"))
        self.assertEqual(intent[2], {"amount": 5, "currency": "USD", "businessDate": "2026-11-24"})
        self.http.balance.update(accountId=self.accounts["harborcu"], currency="CAD",
                                 currentBalance=100, availableBalance=0)
        intent = drip.prepare(self.http, "harborcu", self.accounts["harborcu"], self.today)
        self.assertTrue(intent[1].endswith("/deposits"))
        self.assertEqual(intent[2]["currency"], "CAD")
        for balance in (99, 1001):
            self.http.balance["currentBalance"] = balance
            with self.assertRaises(drip.Refused):
                drip.prepare(self.http, "harborcu", self.accounts["harborcu"], self.today)
        self.http.balance.update(currentBalance=575, availableBalance=4)
        with self.assertRaises(drip.Refused):
            drip.prepare(self.http, "harborcu", self.accounts["harborcu"], self.today)

    def test_failed_post_reuses_identical_intent_and_shutdown_stops_loop(self):
        class Stop:
            count = 0

            def wait(self, interval):
                self.count += 1
                return self.count > 2

        calls = []

        def fake_post(http, intent):
            calls.append(intent)
            if len(calls) == 1:
                raise drip.Unresolved("unknown outcome")

        self.random_amount.return_value = 1234
        activity = FakeActivity()
        accounts = [("demobank", self.accounts["demobank"], "party", "product")]
        with patch.object(drip.ActivityRunner, "seed", return_value=accounts), \
                patch.object(drip, "verify_owner"), \
                patch.object(drip, "prepare", wraps=drip.prepare) as prepare, \
                patch.object(drip, "post", side_effect=fake_post):
            drip.run(self.http, FixtureState(), activity, Stop(), 60)
        prepare.assert_called_once()
        self.random_amount.assert_called_once_with(100, 5000)
        self.assertEqual(len(calls), 2)
        self.assertEqual(calls[0], calls[1])
        self.assertEqual(calls[0][2]["amount"], 12.34)

    def test_posts_through_tenant_teller_with_idempotency_key(self):
        intent = drip.prepare(self.http, "demobank", self.accounts["demobank"], self.today)
        drip.post(self.http, intent)
        service, tenant, role, method, path, body, key = self.http.calls[-1]
        self.assertEqual((service, tenant, role, method), ("accounts", "demobank", "teller", "POST"))
        self.assertEqual((path, body, key), (intent[1], intent[2], intent[3]))
        self.http.post_status = 503
        with self.assertRaises(drip.Unresolved):
            drip.post(self.http, intent)
        self.assertEqual(self.http.calls[-1][4:], (path, body, key))

    def test_refuses_historical_business_date_and_closed_account(self):
        with self.assertRaises(drip.Refused):
            drip.prepare(self.http, "demobank", self.accounts["demobank"], dt.date(2026, 10, 31))
        self.http.balance["status"] = "Closed"
        with self.assertRaises(drip.Refused):
            drip.prepare(self.http, "demobank", self.accounts["demobank"], self.today)


class FakeActivity:
    def __init__(self):
        self.data = {"index": 0}

    def save(self):
        pass


class SeedHttp(FakeHttp):
    def __init__(self):
        super().__init__()
        self.parties = {}
        self.accounts = {}
        self.receipts = {}
        self.fail_key = None
        self.fail_transaction = False
        self.delay_eligibility = False

    def request(self, service, tenant, role, method, path, body=None, key=None):
        self.calls.append((service, tenant, role, method, path, copy.deepcopy(body), key))
        if service in ("finance", "accruals"):
            return 200, {"environment": self.environment, "tenantId": tenant, "truncated": False}
        if service == "products":
            return 200, {"name": history.DEFINITION["productName"], "productType": "Checking",
                         "friendlyCode": history.DEFINITION["friendlyCode"], "retired": False,
                         "versions": [{"version": 1, "published": True,
                                       "terms": history.Runner.terms(history.BANKS[tenant])}]}
        if method == "POST" and (path.endswith("/deposits") or path.endswith("/withdrawals")):
            if (tenant, key) not in self.receipts:
                self.receipts[tenant, key] = (copy.deepcopy(body), {"transactionId": key})
                if self.fail_transaction:
                    self.fail_transaction = False
                    raise drip.Unresolved("lost accepted transaction response")
            return 200, self.receipts[tenant, key][1]
        if method == "POST":
            if service == "accounts" and self.delay_eligibility:
                self.delay_eligibility = False
                return 400, {"error": "An eligible onboarded party is required to open an account."}
            if (tenant, key) in self.receipts:
                old_body, response = self.receipts[tenant, key]
                assert old_body == body
                return 200, copy.deepcopy(response)
            if service == "party":
                party = history.stable(f"{tenant}\n{key}")
                self.parties[tenant, party] = body
                response = {"partyId": party}
            else:
                account = history.stable(f"{tenant}\n{key}", versioned=True)
                self.accounts[tenant, body["partyId"]] = {
                    "accountId": account, "partyId": body["partyId"], "currency": body["currency"],
                    "status": "Open", "productId": body["productId"], "productVersion": 1,
                    "product": {"labelStatus": "Available"}}
                response = {"id": account, "accountReference": "••0001"}
            self.receipts[tenant, key] = (copy.deepcopy(body), response)
            if key == self.fail_key:
                self.fail_key = None
                raise drip.Unresolved("lost accepted response")
            return 201, copy.deepcopy(response)
        parts = urlsplit(path).path.split("/")
        if parts[-1] == "balance":
            return 200, {"accountId": parts[-2], "currency": history.BANKS[tenant], "status": "Open",
                         "currentBalance": 575, "availableBalance": 575}
        if path.endswith("/summary"):
            party = self.parties.get((tenant, parts[-2]))
            if not party:
                return 404, {}
            return 200, {"partyId": parts[-2], "displayName": party["syntheticName"],
                         "syntheticDocumentReference": "DEMO-****" + "".join(
                             c for c in party["syntheticDocument"] if c.isalnum())[-4:],
                         "locality": {"city": "Demo City",
                                      "country": history.DEFINITION["countries"][history.BANKS[tenant]]}}
        if path.endswith("/onboarding"):
            return 200, {"partyId": parts[-2], "state": "Eligible"}
        if parts[-1] == "accounts":
            item = self.accounts.get((tenant, parts[-2]))
            return 200, {"totalItems": int(item is not None), "items": [item] if item else [],
                         "hasNextPage": False}
        raise AssertionError((service, method, path))


class ActivitySeedTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.path = Path(self.tmp.name) / "activity.json"
        self.http = SeedHttp()
        self.stop = threading.Event()

    def seed(self):
        state = drip.ActivityState(self.path)
        return drip.ActivityRunner(self.http, state, self.stop, timeout=0).seed(FixtureState())

    def test_seed_and_restart_keep_exact_six_distinct_owned_accounts(self):
        accounts = self.seed()
        self.assertEqual([x[0] for x in accounts], ["demobank", "harborcu"] * 3)
        self.assertEqual(len({x[1] for x in accounts}), 6)
        self.assertEqual(len(self.http.parties), 4)
        self.assertEqual(len(self.http.accounts), 4)
        self.assertEqual(accounts, self.seed())
        self.assertEqual(len(self.http.receipts), 8)
        self.assertEqual({p["syntheticName"] for p in self.http.parties.values()}, set(drip.CUSTOMERS))
        self.assertEqual({item["currency"] for item in self.http.accounts.values()}, {"USD", "CAD"})

    def test_unknown_create_outcomes_resume_same_keys_without_duplicates(self):
        for operation in ("party-1", "account-1"):
            with self.subTest(operation=operation):
                self.tmp.cleanup()
                self.tmp = tempfile.TemporaryDirectory()
                self.addCleanup(self.tmp.cleanup)
                self.path = Path(self.tmp.name) / "activity.json"
                self.http = SeedHttp()
                self.http.fail_key = f"{drip.ACTIVITY}:demobank:{operation}"
                with self.assertRaises(drip.Unresolved):
                    self.seed()
                self.assertEqual(len(self.seed()), 6)
                self.assertEqual(len(self.http.parties), 4)
                self.assertEqual(len(self.http.accounts), 4)
                self.assertEqual(len(self.http.receipts), 8)

    def test_preexisting_identity_without_intent_is_refused(self):
        self.seed()
        self.path.unlink()
        with self.assertRaises(drip.Refused):
            self.seed()

    def test_waits_for_account_eligibility_replication_with_same_intent(self):
        self.http.delay_eligibility = True
        accounts = drip.ActivityRunner(self.http, drip.ActivityState(self.path), self.stop, timeout=1).seed(
            FixtureState())
        calls = [c for c in self.http.calls if c[3] == "POST" and c[4] == "/api/accounts"]
        self.assertEqual(len(accounts), 6)
        self.assertEqual(calls[0], calls[1])
        self.assertEqual(len(self.http.accounts), 4)

    def test_production_preflight_prevents_all_mutations(self):
        self.http.environment = "Production"
        with self.assertRaises(drip.Refused):
            drip.run(self.http, FixtureState(), drip.ActivityState(self.path), self.stop, 60)
        self.assertFalse(any(call[3] == "POST" for call in self.http.calls))

    def test_synthetic_ownership_or_currency_mismatch_refuses(self):
        accounts = self.seed()
        tenant, account, party, product = accounts[2]
        self.http.accounts[tenant, party]["currency"] = "CAD"
        with self.assertRaises(drip.Refused):
            drip.ActivityRunner(self.http, drip.ActivityState(self.path), self.stop).owned_account(
                tenant, party, account, product)
        with self.assertRaises(drip.Refused):
            drip.verify_owner(self.http, tenant, account, party, product)

    def test_rotation_persists_pending_and_index_across_restart(self):
        accounts = self.seed()
        state = drip.ActivityState(self.path)

        class Stop:
            def __init__(self, ticks):
                self.ticks = ticks
            def wait(self, _):
                self.ticks -= 1
                return self.ticks < 0

        calls = []
        def fake_prepare(http, tenant, account, today):
            return [tenant, f"/api/accounts/{account}/deposits", {"currency": history.BANKS[tenant]}, "key"]
        def fake_post(http, intent):
            calls.append(copy.deepcopy(intent))
            if len(calls) == 1:
                raise drip.Unresolved("unknown outcome")

        with patch.object(drip.ActivityRunner, "seed", return_value=accounts), \
                patch.object(drip.ActivityRunner, "owned_account", return_value=True), \
                patch.object(drip, "verify_owner"), patch.object(drip, "prepare", side_effect=fake_prepare), \
                patch.object(drip, "post", side_effect=fake_post):
            drip.run(self.http, FixtureState(), state, Stop(1), 60)
            drip.run(self.http, FixtureState(), drip.ActivityState(self.path), Stop(6), 60)
        self.assertEqual(calls[0], calls[1])
        self.assertEqual([x[1].split("/")[3] for x in calls[1:]], [x[1] for x in accounts])
        self.assertEqual(drip.ActivityState(self.path).data["index"], 0)

    def test_end_to_end_seed_and_post_restart(self):
        for tenant, currency in history.BANKS.items():
            fixture = FixtureState()
            party = fixture.response(tenant, "party")["partyId"]
            account = fixture.response(tenant, "account")["id"]
            self.http.accounts[tenant, party] = {
                "accountId": account, "partyId": party, "currency": currency,
                "status": "Open", "productId": fixture.response(tenant, "product")["productId"],
                "productVersion": 1, "product": {"labelStatus": "Available"}}

        class Stop:
            def __init__(self, ticks):
                self.ticks = ticks
            def is_set(self):
                return False
            def wait(self, _):
                self.ticks -= 1
                return self.ticks < 0

        self.http.fail_transaction = True
        with patch.object(drip.random, "randint", return_value=1234):
            drip.run(self.http, FixtureState(), drip.ActivityState(self.path), Stop(1), 60)
            pending = drip.ActivityState(self.path).data["pending"]
            drip.run(self.http, FixtureState(), drip.ActivityState(self.path), Stop(6), 60)
        transactions = [call for call in self.http.calls if call[3] == "POST" and
                        (call[4].endswith("/deposits") or call[4].endswith("/withdrawals"))]
        self.assertEqual(len(transactions), 7)
        self.assertEqual(transactions[0][4:], transactions[1][4:])
        self.assertEqual(transactions[0][6], pending[3])
        self.assertEqual(len({(call[1], call[4]) for call in transactions[1:]}), 6)
        self.assertEqual(len(self.http.receipts), 14)


if __name__ == "__main__":
    unittest.main()
