#!/usr/bin/env python3
"""Opt-in activity for the completed local historical fixture."""
import argparse
import datetime as dt
from decimal import Decimal
import random
import signal
import sys
import threading
import urllib.parse
import uuid
from zoneinfo import ZoneInfo

from portal_history import BANKS, END, LocalHttp, NAMESPACE, Refused, State, Unresolved, stable

MIN_BALANCE = Decimal("100")
MAX_BALANCE = Decimal("1000")
MID_BALANCE = Decimal("575")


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


def run(http, state, stop, interval):
    accounts = fixture_accounts(state)
    pending = None
    index = 0
    while not stop.wait(interval):
        try:
            verify_development(http)
            if pending is None:
                tenant = list(BANKS)[index % len(BANKS)]
                index += 1
                today = dt.datetime.now(ZoneInfo("America/New_York")).date()
                pending = prepare(http, tenant, accounts[tenant], today)
            post(http, pending)
            pending = None
        except (Refused, Unresolved, KeyError, ValueError, ArithmeticError) as error:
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
        verify_development(LocalHttp())
        print(f"Demo activity enabled: one transaction every {args.interval_seconds} seconds.", flush=True)
        run(LocalHttp(), state, stop, args.interval_seconds)
    except (Refused, Unresolved, OSError, ValueError) as error:
        print(f"Demo activity stopped: {error}", file=sys.stderr, flush=True)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
