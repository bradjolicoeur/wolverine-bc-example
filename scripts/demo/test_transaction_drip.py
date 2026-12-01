import datetime as dt
import unittest
from unittest.mock import patch

import portal_history as history
import transaction_drip as drip


class FixtureState:
    def __init__(self):
        self.data = {"complete": True}

    def response(self, tenant, name):
        return {"id": history.stable(f"{tenant}\n{history.NAMESPACE}:{tenant}:account", versioned=True)}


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
        with patch.object(drip, "prepare", wraps=drip.prepare) as prepare, \
                patch.object(drip, "post", side_effect=fake_post):
            drip.run(self.http, FixtureState(), Stop(), 60)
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


if __name__ == "__main__":
    unittest.main()
