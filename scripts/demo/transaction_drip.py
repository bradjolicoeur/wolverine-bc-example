#!/usr/bin/env python3
"""Opt-in activity for the completed local historical fixture."""
import argparse
import datetime as dt
import fcntl
import hashlib
import json
from decimal import Decimal
from pathlib import Path
import random
import signal
import sys
import threading
import time
import urllib.parse
import uuid
from zoneinfo import ZoneInfo

from portal_history import (BANKS, DEFINITION, END, LocalHttp, NAMESPACE, ROOT, Refused,
                            Runner, State, Unresolved, canonical, stable)

MIN_BALANCE = Decimal("100")
MAX_BALANCE = Decimal("1000")
MID_BALANCE = Decimal("575")
ACTIVITY = "demo-activity-v1"
CUSTOMERS = ("SYNTHETIC Alex Rivera", "SYNTHETIC Taylor Morgan")


class ActivityState(State):
    def __init__(self, path):
        self.path = Path(path)
        definition = hashlib.sha256(canonical({"namespace": ACTIVITY, "banks": BANKS,
                                               "customers": CUSTOMERS}).encode()).hexdigest()
        self.data = json.loads(self.path.read_text()) if self.path.exists() else {
            "namespace": ACTIVITY, "definition": definition, "commands": {}, "observations": {},
            "index": 0}
        if self.data.get("namespace") != ACTIVITY or self.data.get("definition") != definition:
            raise Refused("Activity state/definition mismatch; preserve the original activity state.")

    def command(self, tenant, name):
        return self.data["commands"].get(f"{ACTIVITY}:{tenant}:{name}")


class ActivityRunner(Runner):
    def __init__(self, http, state, stop, timeout=120):
        super().__init__(http, state, "Development", timeout)
        self.stop = stop

    def observe(self, tenant, name, read, condition):
        deadline = time.monotonic() + self.timeout
        while not self.stop.is_set():
            result = read()
            if condition(result):
                return result
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise Unresolved(f"{tenant}/{name}: readiness timed out; preserve activity state and restart.")
            self.stop.wait(min(0.25, remaining))
        raise Unresolved("Activity stopped during preparation; preserve activity state and restart.")

    def post_seed(self, service, tenant, name, path, body, eligibility=False):
        key = f"{ACTIVITY}:{tenant}:{name}"
        proposed = {"service": service, "role": "teller", "path": path, "body": body, "key": key}
        prior = self.state.command(tenant, name)
        if prior and any(prior.get(k) != v for k, v in proposed.items()):
            raise Refused(f"{tenant}/{name}: activity intent changed; preserve state and reconcile.")
        if prior and "response" in prior:
            return prior["response"]
        if not prior:
            self.state.data["commands"][key] = proposed
            self.state.save()

        def attempt():
            status, response = self.http.request(service, tenant, "teller", "POST", path, body, key)
            if status in (200, 201):
                return response
            if eligibility and status == 400 and response.get("error") in (
                "An eligible onboarded party is required to open an account.",
                "An eligible published product version matching the requested currency and business date is required."):
                return None
            raise Unresolved(f"{tenant}/{name}: POST returned {status}; preserve state and reconcile before retry.")

        response = self.observe(tenant, name, attempt, lambda x: x is not None)
        self.state.data["commands"][key]["response"] = response
        self.state.save()
        return response

    def owned_account(self, tenant, party_id, account_id, product_id):
        path = f"/api/tenants/{tenant}/parties/{party_id}/accounts"
        page = self.get("accounts", tenant, path, "teller")
        if page is None:
            return False
        if page["totalItems"] == 0:
            return False
        if page["totalItems"] != 1 or len(page["items"]) != 1 or page["hasNextPage"]:
            raise Refused(f"{tenant}: synthetic Party has unexpected accounts; reconcile ownership.")
        item = page["items"][0]
        if (item["accountId"] != account_id or item["partyId"] != party_id or
                item["currency"] != BANKS[tenant] or item["productId"] != product_id or
                item["productVersion"] != 1 or item["status"] != "Open"):
            raise Refused(f"{tenant}: synthetic account ownership, terms or status mismatch.")
        return item

    def party_summary(self, tenant, party_id, name, document, currency):
        summary = self.get("party", tenant,
                           f"/api/tenants/{tenant}/parties/{party_id}/summary", "teller")
        if summary and (summary["partyId"] != party_id or summary["displayName"] != name or
                summary["syntheticDocumentReference"] != "DEMO-****" +
                "".join(c for c in document if c.isalnum())[-4:] or
                summary["locality"] != {"city": DEFINITION["city"],
                                        "country": DEFINITION["countries"][currency]}):
            raise Refused(f"{tenant}: synthetic Party identity differs.")
        return summary

    def party_eligibility(self, tenant, party_id):
        status = self.get("party", tenant,
                          f"/api/tenants/{tenant}/parties/{party_id}/onboarding", "teller")
        if status and status["partyId"] != party_id:
            raise Refused(f"{tenant}: onboarding Party identity mismatch.")
        if status and status["state"] == "Ineligible":
            raise Refused(f"{tenant}: synthetic Party was rejected; inspect onboarding before restarting.")
        return status

    def seed(self, history):
        result = []
        for tenant, currency in BANKS.items():
            historical_party = (history.response(tenant, "party") or {}).get("partyId")
            historical_product = (history.response(tenant, "product") or {}).get("productId")
            expected_party = stable(f"{tenant}\n{NAMESPACE}:{tenant}:party")
            expected_product = stable(f"{tenant}\n{NAMESPACE}:{tenant}:product")
            if historical_party != expected_party or historical_product != expected_product:
                raise Refused(f"{tenant}: historical party/product identity mismatch.")
            base = f"/api/tenants/{tenant}"
            product = self.get("products", tenant, base + f"/products/{historical_product}")
            if (not product or product["retired"] or product["name"] != DEFINITION["productName"] or
                    product["productType"] != "Checking" or product["friendlyCode"] != DEFINITION["friendlyCode"] or
                    len(product["versions"]) != 1 or product["versions"][0]["version"] != 1 or
                    not product["versions"][0]["published"] or
                    product["versions"][0]["terms"] != self.terms(currency)):
                raise Refused(f"{tenant}: historical product unavailable or changed; reconcile before activity.")
            result.append((tenant, fixture_accounts(history)[tenant], historical_party, historical_product))
            for index, name in enumerate(CUSTOMERS, 1):
                party_key = f"{ACTIVITY}:{tenant}:party-{index}"
                account_key = f"{ACTIVITY}:{tenant}:account-{index}"
                party_id = stable(f"{tenant}\n{party_key}")
                account_id = stable(f"{tenant}\n{account_key}", versioned=True)
                document = f"DEMO-APPROVE-ACTIVITY-{index}"
                summary = self.party_summary(tenant, party_id, name, document, currency)
                if summary and not self.state.command(tenant, f"party-{index}"):
                    raise Refused(f"{tenant}: synthetic Party already exists without activity intent; preserve state.")
                party = self.post_seed("party", tenant, f"party-{index}", base + "/parties", {
                    "syntheticName": name, "syntheticDocument": document,
                    "profile": {"kind": "person", "legalName": name,
                                "addresses": [{"type": "residential", "line1": "1 Synthetic Lane",
                                               "city": DEFINITION["city"],
                                               "country": DEFINITION["countries"][currency]}]}})
                if party.get("partyId") != party_id:
                    raise Refused(f"{tenant}: synthetic Party response identity mismatch.")
                self.observe(tenant, f"party-{index}-summary",
                    lambda: self.party_summary(tenant, party_id, name, document, currency), bool)
                self.observe(tenant, f"party-{index}-eligible",
                    lambda: self.party_eligibility(tenant, party_id),
                    lambda x: x is not None and x.get("state") == "Eligible")
                prior = self.state.command(tenant, f"account-{index}")
                as_of = prior["body"]["asOf"] if prior else dt.datetime.now(ZoneInfo("America/New_York")).date().isoformat()
                if dt.date.fromisoformat(as_of) <= dt.date.fromisoformat(END):
                    raise Refused("Activity accounts require a business date after the historical fixture.")
                if not prior and self.owned_account(tenant, party_id, account_id, historical_product):
                    raise Refused(f"{tenant}: synthetic account exists without activity intent.")
                account = self.post_seed("accounts", tenant, f"account-{index}", "/api/accounts", {
                    "openingAmount": 500, "currency": currency, "partyId": party_id,
                    "productId": historical_product, "productVersion": 1, "asOf": as_of}, eligibility=True)
                if account.get("id") != account_id or not account.get("accountReference"):
                    raise Refused(f"{tenant}: synthetic account response identity/reference mismatch.")
                self.observe(tenant, f"account-{index}-directory",
                    lambda: self.owned_account(tenant, party_id, account_id, historical_product),
                    lambda item: bool(item) and item["product"]["labelStatus"] == "Available")
                result.append((tenant, account_id, party_id, historical_product))
        return [result[i] for i in (0, 3, 1, 4, 2, 5)]


def fixture_accounts(state):
    if not state.data.get("complete"):
        raise Refused("Historical fixture is not complete; no activity permitted.")
    accounts = {}
    for tenant in BANKS:
        response = state.response(tenant, "account") or {}
        expected = stable(f"{tenant}\n{NAMESPACE}:{tenant}:account", versioned=True)
        if response.get("id") != expected:
            raise Refused(f"{tenant}: historical account identity is missing or inconsistent.")
        accounts[tenant] = expected
    return accounts


def verify_development(http):
    for tenant in BANKS:
        path = f"/api/dev/tenants/{tenant}/portal-history/preflight"
        for service in ("accruals", "finance"):
            status, result = http.request(service, tenant, "ops", "GET", path)
            if (status != 200 or result.get("environment") != "Development" or
                    result.get("tenantId") != tenant or result.get("truncated")):
                raise Refused(f"{tenant}/{service}: Development preflight failed; no activity permitted.")


def prepare(http, tenant, account, today):
    if today <= dt.date.fromisoformat(END):
        raise Refused("Activity requires a business date after the historical fixture.")
    timestamp = dt.datetime.now(dt.timezone.utc).isoformat(timespec="microseconds")
    path = f"/api/accounts/{account}/balance?" + urllib.parse.urlencode({"asOfTimestamp": timestamp})
    status, balance = http.request("accounts", tenant, "teller", "GET", path)
    if status != 200:
        raise Unresolved(f"{tenant}: balance read returned {status}.")
    if balance.get("accountId") != account or balance.get("currency") != BANKS[tenant]:
        raise Refused(f"{tenant}: account balance identity or currency mismatch.")
    if balance.get("status") != "Open":
        raise Refused(f"{tenant}: seeded account is not open.")
    current = Decimal(str(balance["currentBalance"]))
    available = Decimal(str(balance["availableBalance"]))
    if not current.is_finite() or not available.is_finite():
        raise Refused(f"{tenant}: invalid balance.")
    if current < MIN_BALANCE or current > MAX_BALANCE:
        raise Refused(f"{tenant}: balance outside demo activity limits.")
    amount = Decimal(random.randint(100, 5000)) / 100
    operation = "deposits" if current < MID_BALANCE else "withdrawals"
    if operation == "withdrawals" and (available < amount or current - amount < MIN_BALANCE):
        raise Refused(f"{tenant}: insufficient available demo funds.")
    if operation == "deposits" and current + amount > MAX_BALANCE:
        raise Refused(f"{tenant}: deposit exceeds demo balance limit.")
    return (tenant, f"/api/accounts/{account}/{operation}",
            {"amount": float(amount), "currency": BANKS[tenant], "businessDate": today.isoformat()},
            f"demo-activity:{uuid.uuid4()}")


def post(http, intent):
    tenant, path, body, key = intent
    status, _ = http.request("accounts", tenant, "teller", "POST", path, body, key)
    if status != 200:
        raise Unresolved(f"{tenant}: transaction returned {status}; retrying the same intent.")
    print(f"{tenant}: synthetic {path.rsplit('/', 1)[-1]} posted.", flush=True)


def verify_owner(http, tenant, account, party, product):
    status, page = http.request("accounts", tenant, "teller", "GET",
        f"/api/tenants/{tenant}/parties/{party}/accounts?pageSize=100")
    if status != 200:
        raise Unresolved(f"{tenant}: account ownership read returned {status}.")
    matches = [item for item in page["items"] if item["accountId"] == account]
    if not matches and page["hasNextPage"]:
        raise Refused(f"{tenant}: account ownership evidence exceeds the supported page; reconcile.")
    if len(matches) != 1 or any(matches[0].get(k) != v for k, v in {
            "partyId": party, "currency": BANKS[tenant], "productId": product,
            "productVersion": 1, "status": "Open"}.items()):
        raise Refused(f"{tenant}: account ownership, currency, product or status mismatch.")


def run(http, state, activity, stop, interval):
    verify_development(http)
    runner = ActivityRunner(http, activity, stop)
    accounts = runner.seed(state)
    while not stop.wait(interval):
        try:
            verify_development(http)
            index = activity.data["index"] % len(accounts)
            tenant, account, party, product = accounts[index]
            if index < len(BANKS):
                verify_owner(http, tenant, account, party, product)
            elif not runner.owned_account(tenant, party, account, product):
                raise Unresolved(f"{tenant}: synthetic account ownership is not yet visible.")
            pending = activity.data.get("pending")
            if pending is None:
                today = dt.datetime.now(ZoneInfo("America/New_York")).date()
                pending = prepare(http, tenant, account, today)
                activity.data["pending"] = pending
                activity.save()
            elif (pending[0] != tenant or
                  pending[1] not in (f"/api/accounts/{account}/deposits",
                                     f"/api/accounts/{account}/withdrawals") or
                  pending[2].get("currency") != BANKS[tenant]):
                raise Refused(f"{tenant}: pending activity intent does not match the owned account.")
            post(http, pending)
            activity.data.pop("pending")
            activity.data["index"] = (index + 1) % len(accounts)
            activity.save()
        except Unresolved as error:
            print(f"Demo activity: {error}", file=sys.stderr, flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--state", required=True)
    parser.add_argument("--interval-seconds", type=int, default=60)
    args = parser.parse_args()
    if not 10 <= args.interval_seconds <= 3600:
        parser.error("interval must be between 10 and 3600 seconds")
    stop = threading.Event()
    signal.signal(signal.SIGTERM, lambda *_: stop.set())
    signal.signal(signal.SIGINT, lambda *_: stop.set())
    try:
        state = State(args.state)
        fixture_accounts(state)
        http = LocalHttp()
        verify_development(http)
        path = Path(args.state).with_suffix(".activity.json")
        lock_path = ROOT / "artifacts" / "demo-activity-v1.lock"
        lock_path.parent.mkdir(parents=True, exist_ok=True)
        with lock_path.open("w") as lock:
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                raise Refused("Another activity runner owns this state.") from None
            activity = ActivityState(path)
            print(f"Demo activity enabled: one transaction every {args.interval_seconds} seconds.", flush=True)
            run(http, state, activity, stop, args.interval_seconds)
    except (Refused, Unresolved, OSError, ValueError, KeyError, TypeError, ArithmeticError) as error:
        print(f"Demo activity stopped: {error}", file=sys.stderr, flush=True)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
