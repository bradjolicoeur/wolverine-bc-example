#!/usr/bin/env python3
"""Versioned, HTTP-only historical demo preparation. Never prints HTTP bodies or authentication."""
import argparse
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from decimal import Decimal
from zoneinfo import ZoneInfo

NAMESPACE = "portal-history-v1"
START, END = "2026-10-01", "2026-10-31"
BANKS = {"demobank": "USD", "harborcu": "CAD"}
PORTS = {"party": 18085, "products": 18086, "accounts": 18081,
         "accruals": 18087, "finance": 18082}
ROOT = Path(__file__).resolve().parents[2]
DEFINITION = {
    "namespace": NAMESPACE, "start": START, "end": END, "banks": BANKS,
    "opening": 500, "deposit": 100, "withdrawal": 25, "annualInterestRate": 0.05,
    "dayCountConvention": "Actual365", "roundingPolicy": "ToEven",
    "name": "SYNTHETIC Jamie Doe — prepared historical demo",
    "productName": "SYNTHETIC Historical Checking", "friendlyCode": "HISTORY-V1",
    "profileKind": "person", "addressType": "residential", "addressLine1": "1 Synthetic Lane",
    "city": "Demo City", "countries": {"USD": "US", "CAD": "CA"},
    "document": "DEMO-APPROVE-HISTORY-V1",
    "movements": [["deposit", "2026-10-02", 100, "deposits", "Deposit"],
                  ["withdrawal", "2026-10-03", 25, "withdrawals", "Withdrawal"]],
}


class Unresolved(RuntimeError):
    pass


class Refused(RuntimeError):
    pass


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), ensure_ascii=True)


def stable(value, versioned=False):
    # Match the contracts' Guid(byte[]) identity, including .NET's byte ordering.
    data = bytearray(hashlib.sha256(value.encode()).digest()[:16])
    if versioned:
        data[7] = (data[7] & 0x0f) | 0x50
        data[8] = (data[8] & 0x3f) | 0x80
    return str(uuid.UUID(bytes_le=bytes(data)))


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


class LocalHttp:
    """Provisioned local-demo password-grant client; credentials/tokens remain in memory."""
    def __init__(self):
        self.opener = urllib.request.build_opener(NoRedirect)
        self.tokens = {}

    def token(self, tenant, role):
        key = (tenant, role)
        if key in self.tokens and self.tokens[key][1] > time.monotonic():
            return self.tokens[key][0]
        # Existing disposable realm imports are the local-demo authentication configuration.
        realm = json.loads((ROOT / "realms" / f"{tenant}-realm.json").read_text())
        name = f"{role}{1 if tenant == 'demobank' else 2}"
        user = next(u for u in realm["users"] if u["username"] == name)
        password = next(c["value"] for c in user["credentials"] if c["type"] == "password")
        body = urllib.parse.urlencode({"grant_type": "password", "client_id": "core-banking-api",
                                      "username": name, "password": password}).encode()
        try:
            request = urllib.request.Request(
                f"http://localhost:18080/realms/{tenant}/protocol/openid-connect/token", data=body)
            with self.opener.open(request, timeout=15) as response:
                token = json.load(response)
            self.tokens[key] = (token["access_token"],
                                time.monotonic() + max(1, token["expires_in"] - 30))
            return token["access_token"]
        except (OSError, ValueError, KeyError) as error:
            raise Unresolved(f"{tenant}/{role}: local fixture authentication unavailable; check Keycloak readiness.") from None

    def request(self, service, tenant, role, method, path, body=None, key=None):
        headers = {}
        if role:
            headers["Authorization"] = "Bearer " + self.token(tenant, role)
        if key:
            headers["Idempotency-Key"] = key
        data = None
        if body is not None:
            data = canonical(body).encode()
            headers["Content-Type"] = "application/json"
        request = urllib.request.Request(f"http://localhost:{PORTS[service]}{path}",
                                         data=data, headers=headers, method=method)
        try:
            with self.opener.open(request, timeout=15) as response:
                raw = response.read(2_000_001)
                if len(raw) > 2_000_000:
                    raise Unresolved("HTTP evidence exceeded bounded response size.")
                if path == "/health":
                    return response.status, {"healthy": response.status == 200}
                return response.status, json.loads(raw) if raw else {}
        except urllib.error.HTTPError as error:
            # Never include response bodies, headers, URLs or token exceptions in logs.
            raw = error.read(8192)
            try:
                result = json.loads(raw)
            except ValueError:
                result = {}
            return error.code, result
        except (OSError, ValueError):
            raise Unresolved(f"{tenant}/{service}: HTTP outcome unknown. Resume with the SAME state file; no new key.") from None


class State:
    def __init__(self, path):
        self.path = Path(path)
        fingerprint = hashlib.sha256(canonical(DEFINITION).encode()).hexdigest()
        self.data = json.loads(self.path.read_text()) if self.path.exists() else {
            "namespace": NAMESPACE, "definition": fingerprint, "commands": {}, "observations": {}}
        if self.data.get("namespace") != NAMESPACE or self.data.get("definition") != fingerprint:
            raise Refused("Fixture definition/state mismatch. Use a new fixture version, never edit an old statement.")

    def save(self):
        self.path.parent.mkdir(parents=True, exist_ok=True)
        pending = self.path.with_suffix(".pending")
        with pending.open("w") as stream:
            os.chmod(pending, 0o600)
            stream.write(canonical(self.data))
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(pending, self.path)
        directory = os.open(self.path.parent, os.O_RDONLY)
        try:
            os.fsync(directory)
        finally:
            os.close(directory)

    def command(self, tenant, name):
        return self.data["commands"].get(f"{NAMESPACE}:{tenant}:{name}")

    def response(self, tenant, name):
        return (self.command(tenant, name) or {}).get("response")


class Runner:
    def __init__(self, http, state, environment, timeout=120, today=None, checkpoint=None):
        self.http, self.state, self.timeout = http, state, timeout
        self.checkpoint = checkpoint or (lambda stage: None)
        today = today or dt.datetime.now(ZoneInfo("America/New_York")).date()
        if environment != "Development":
            raise Refused("Historical fixtures are Development-only.")
        if today <= dt.date.fromisoformat(END):
            raise Refused("October 2026 must be completed. Run on/after November 1, 2026; never alter the clock.")

    def observe(self, tenant, name, read, condition):
        deadline = time.monotonic() + self.timeout
        while True:
            result = read()
            if condition(result):
                self.state.data["observations"][f"{NAMESPACE}:{tenant}:{name}"] = True
                self.state.save()
                self.checkpoint(f"{tenant}:{name}:observed")
                return result
            if time.monotonic() >= deadline:
                raise Unresolved(f"{tenant}/{name}: unresolved after bounded polling; preserve state and resume.")
            # Poll cadence only: readiness always requires the explicit predicate above.
            time.sleep(min(0.25, max(0, deadline - time.monotonic())))

    def get(self, service, tenant, path, role="ops"):
        status, result = self.http.request(service, tenant, role, "GET", path)
        if status in (401, 403):
            raise Refused(f"{tenant}/{service}: fixture identity denied ({status}).")
        if status == 404:
            return None
        if status != 200:
            raise Unresolved(f"{tenant}/{service}: evidence read returned {status}.")
        return result

    def post(self, service, tenant, role, name, path, body, eligibility=False):
        key = f"{NAMESPACE}:{tenant}:{name}"
        proposed = {"service": service, "role": role, "path": path, "body": body, "key": key}
        prior = self.state.command(tenant, name)
        if prior and any(prior.get(k) != v for k, v in proposed.items()):
            raise Refused(f"{tenant}/{name}: immutable command changed; use a new fixture version.")
        if prior and "response" in prior:
            return prior["response"]
        self.state.data["commands"][key] = proposed
        self.state.save()  # Write-ahead intent survives a lost accepted response.
        self.checkpoint(f"{tenant}:{name}:intent")
        deadline = time.monotonic() + self.timeout
        while True:
            status, response = self.http.request(service, tenant, role, "POST", path, body, key)
            if status in (200, 201, 202):
                self.checkpoint(f"{tenant}:{name}:accepted")
                proposed["response"] = response
                self.state.save()
                self.checkpoint(f"{tenant}:{name}:saved")
                return response
            known_precondition = eligibility and status == 400 and response.get("error") in (
                "An eligible onboarded party is required to open an account.",
                "An eligible published product version matching the requested currency and business date is required.")
            if not known_precondition:
                raise Unresolved(f"{tenant}/{name}: POST returned {status}. Preserve intent; reconcile before exact same-key resume.")
            if time.monotonic() >= deadline:
                raise Unresolved(f"{tenant}/{name}: eligibility replication unresolved.")
            time.sleep(0.25)

    def preflight(self, tenant):
        path = f"/api/dev/tenants/{tenant}/portal-history/preflight"
        acc = self.get("accruals", tenant, path)
        fin = self.get("finance", tenant, path)
        if not acc or not fin or any(x.get("environment") != "Development" or
                                   x.get("tenantId") != tenant or x.get("truncated") for x in (acc, fin)):
            raise Refused(f"{tenant}: Development preflight unavailable/incomplete; no mutation permitted.")
        account = self.state.response(tenant, "account")
        product = self.state.response(tenant, "product")
        known_account = account and account["id"]
        known_product = product and product["productId"]
        # Lost create response is recoverable through the known immutable intent's exact key.
        if not known_account and self.state.command(tenant, "account"):
            known_account = stable(f"{tenant}\n{NAMESPACE}:{tenant}:account", versioned=True)
        if not known_product and self.state.command(tenant, "product"):
            known_product = stable(f"{tenant}\n{NAMESPACE}:{tenant}:product")
        conflict = any(x["id"] != known_account for x in acc["accounts"])
        for account_snapshot in acc["accounts"]:
            conflict |= (account_snapshot["openingBusinessDate"] != START or
                         account_snapshot["openingBalance"] != 500 or account_snapshot["status"] != "Open" or
                         account_snapshot["currency"] != BANKS[tenant] or account_snapshot["terms"] is None or
                         account_snapshot["terms"] != self.terms_snapshot(BANKS[tenant], known_product))
        for batch in acc["batches"]:
            date = batch["businessDate"]
            basis = 500 if date == START else 600 if date == "2026-10-02" else 575
            expected_key = self.daily_key(tenant, date) + f":product-{known_product}:v1:currency-{BANKS[tenant]}"
            conflict |= (batch["productId"] != known_product or batch["productVersion"] != 1 or
                         batch["currency"] != BANKS[tenant] or batch["calculationVersion"] != 1 or
                         batch["runKey"] != expected_key or
                         len(batch["results"]) != 1 or
                         batch["results"][0]["accountId"] != known_account or
                         batch["results"][0]["basisBalance"] != basis or
                         batch["results"][0]["amount"] != (0.07 if date == START else 0.08) or
                         batch["results"][0]["sourceEventId"] != stable(
                             expected_key + f":account-{known_account}:interest", versioned=True) or
                         not self.state.command(tenant, "daily-" + date))
        conflict |= len(acc["locks"]) != len(acc["batches"]) + (1 if acc["capitalization"] else 0)
        if acc["capitalization"]:
            cap = acc["capitalization"]
            conflict |= (not self.state.command(tenant, "capitalize") or
                         cap["id"] != acc["periodId"] or cap["businessDate"] != END or
                         cap["runKey"] != f"{tenant}:{END}:MonthEnd:calc-v1" or
                         len(cap["requests"]) != 1 or cap["requests"][0]["accountId"] != known_account or
                         cap["requests"][0]["amount"] != 2.47)
        for close in fin["closes"]:
            conflict |= (close["periodId"] != acc["periodId"] or close["periodStart"] != START or
                         close["periodEnd"] != END or not self.state.command(tenant, "close"))
        if conflict:
            raise Refused(f"{tenant}: incompatible October account/date-lock/close/fixture state. "
                          "Use fresh disposable demo databases and seed BEFORE interactive work; "
                          "a changed definition requires a new fixture namespace. Nothing was mutated.")
        party = self.state.response(tenant, "party")
        party_id = party["partyId"] if party else stable(f"{tenant}\n{NAMESPACE}:{tenant}:party")
        existing_party = self.get("party", tenant, f"/api/tenants/{tenant}/parties/{party_id}/summary")
        masked_document = "DEMO-****" + "".join(c for c in DEFINITION["document"] if c.isalnum())[-4:].upper()
        if existing_party and (existing_party["displayName"] != DEFINITION["name"] or
                existing_party["syntheticDocumentReference"] != masked_document or
                existing_party["locality"] != {"city": DEFINITION["city"],
                    "country": DEFINITION["countries"][BANKS[tenant]]}):
            raise Refused(f"{tenant}: incompatible known synthetic Party fixture; use fresh databases/new version.")
        expected_pid = known_product or stable(f"{tenant}\n{NAMESPACE}:{tenant}:product")
        existing_product = self.get("products", tenant, f"/api/tenants/{tenant}/products/{expected_pid}")
        if existing_product:
            versions = existing_product["versions"]
            if (existing_product["retired"] or existing_product["name"] != DEFINITION["productName"] or
                    existing_product["productType"] != "Checking" or
                    existing_product["friendlyCode"] != DEFINITION["friendlyCode"] or
                    len(versions) > 1 or versions and (
                        versions[0]["version"] != 1 or versions[0]["terms"] != self.terms(BANKS[tenant]))):
                raise Refused(f"{tenant}: incompatible known product fixture. Use fresh databases/new fixture version.")
        expected_aid = known_account or stable(f"{tenant}\n{NAMESPACE}:{tenant}:account", versioned=True)
        sid = stable(f"{NAMESPACE}:{tenant}:statement")
        existing_statement = self.get("finance", tenant,
            f"/api/finance/accounts/{expected_aid}/statements/{sid}")
        if existing_statement and (not self.state.command(tenant, "statement") or
                existing_statement["currentRevision"] != 1 or existing_statement["periodStart"] != START or
                existing_statement["periodEnd"] != END or existing_statement["productId"] != expected_pid or
                existing_statement["currency"] != BANKS[tenant] or not existing_statement["balances"]):
            raise Refused(f"{tenant}: incompatible existing historical statement; never overwrite/reissue it.")
        transactions = self.get("accounts", tenant, f"/api/accounts/{expected_aid}/transactions")
        if transactions:
            for batch in acc["batches"]:
                if not batch.get("posted", False) and any(
                        t["businessDate"] > batch["businessDate"] for t in transactions["transactions"]):
                    raise Refused(f"{tenant}: an unfinished daily batch predates already posted monetary activity. "
                                  "Accounts enforces chronological posting; use fresh disposable databases, "
                                  "not a replacement key for the locked batch.")
        return acc

    @staticmethod
    def daily_key(tenant, date):
        return f"{tenant}:{date}:Daily:calc-v1"

    @staticmethod
    def terms(currency):
        return {"effectiveFrom": START, "currency": currency, "annualInterestRate": 0.05,
                "feeRules": [], "dayCountConvention": "Actual365", "roundingPolicy": "ToEven"}

    @staticmethod
    def terms_snapshot(currency, product_id):
        return {"productId": product_id, "productVersion": 1, **Runner.terms(currency)}

    def healthy(self, service):
        try:
            return self.get(service, None, "/health", role=None)
        except Unresolved:
            return None

    def run(self):
        self.state.data["complete"] = False
        self.state.save()
        for service in PORTS:
            self.observe("local", service + "-health",
                         lambda s=service: self.healthy(s),
                         lambda x: x is not None)
        # Both tenants must pass before any command in either bank.
        for tenant in BANKS:
            self.preflight(tenant)
        for tenant, currency in BANKS.items():
            self.bank(tenant, currency)
        self.state.data["complete"] = True
        self.state.save()

    def bank(self, tenant, currency):
        base = f"/api/tenants/{tenant}"
        party = self.post("party", tenant, "teller", "party", base + "/parties", {
            "syntheticName": DEFINITION["name"], "syntheticDocument": DEFINITION["document"],
            "profile": {"kind": DEFINITION["profileKind"], "legalName": DEFINITION["name"],
                        "addresses": [{"type": DEFINITION["addressType"], "line1": DEFINITION["addressLine1"],
                                       "city": DEFINITION["city"], "country": DEFINITION["countries"][currency]}]}})
        self.observe(tenant, "party-eligible",
                     lambda: self.get("party", tenant, base + f"/parties/{party['partyId']}/onboarding", "teller"),
                     lambda x: x is not None and x.get("state") == "Eligible")
        product = self.post("products", tenant, "ops", "product", base + "/products", {
            "name": DEFINITION["productName"], "productType": "Checking", "friendlyCode": DEFINITION["friendlyCode"]})
        pid = product["productId"]
        product_path = base + f"/products/{pid}"
        terms = self.terms(currency)
        detail = self.get("products", tenant, product_path)
        if (not detail or detail["retired"] or detail["name"] != DEFINITION["productName"] or
                detail["productType"] != "Checking" or detail["friendlyCode"] != DEFINITION["friendlyCode"]):
            raise Refused(f"{tenant}: existing fixture product differs.")
        if not detail["versions"]:
            self.post("products", tenant, "ops", "terms", product_path + "/versions", terms)
        detail = self.get("products", tenant, product_path)
        if len(detail["versions"]) != 1 or detail["versions"][0]["version"] != 1 or detail["versions"][0]["terms"] != terms:
            raise Refused(f"{tenant}: existing fixture product terms differ.")
        # This command has no server retry-key support. A committed read is its reconciliation.
        if not detail["versions"][0]["published"]:
            self.post("products", tenant, "ops", "publish", product_path + "/versions/1/publish", {})
        self.observe(tenant, "catalog",
                     lambda: self.get("products", tenant, base + "/products?asOf=" + START),
                     lambda rows: rows is not None and any(x["productId"] == pid and
                         x["productVersion"] == 1 and x["published"] and not x["retired"] for x in rows))
        account = self.post("accounts", tenant, "teller", "account", "/api/accounts", {
            "openingAmount": 500, "currency": currency, "partyId": party["partyId"],
            "productId": pid, "productVersion": 1, "asOf": START}, eligibility=True)
        aid = account["id"]
        if not account.get("accountReference"):
            raise Refused(f"{tenant}: account display reference missing.")
        account_path = f"/api/accounts/{aid}"
        self.observe(tenant, "account-label", lambda: self.get(
            "accounts", tenant, base + f"/parties/{party['partyId']}/accounts"),
            lambda x: x is not None and any(i["accountId"] == aid and
                i["product"]["labelStatus"] == "Available" and
                i["product"]["name"] == DEFINITION["productName"] and
                i["product"]["productType"] == "Checking" and
                i["product"]["friendlyCode"] == DEFINITION["friendlyCode"] for i in x["items"]))
        self.observe(tenant, "opening-transaction",
            lambda: self.get("accounts", tenant, account_path + "/transactions"),
            lambda x: x is not None and any(t["sourceEventId"] == aid and t["transactionType"] == "Opening"
                                           for t in x["transactions"]))
        period_hint = self.preflight(tenant)["periodId"]
        accrued_sources = []
        for day in range(1, 32):
            date = f"2026-10-{day:02d}"
            # Accounts prohibits backdated accruals: post each movement immediately before its dated run.
            for name, movement_date, amount, route, kind in DEFINITION["movements"]:
                if movement_date != date:
                    continue
                posted = self.post("accounts", tenant, "teller", name, account_path + "/" + route,
                                   {"amount": amount, "currency": currency, "businessDate": date})
                self.observe(tenant, name + "-transaction",
                    lambda: self.get("accounts", tenant, account_path + "/transactions"),
                    lambda x: x is not None and any(t["transactionId"] == posted["transactionId"]
                                                   for t in x["transactions"]))
            transactions = self.get("accounts", tenant, account_path + "/transactions")
            inputs = [x for x in transactions["transactions"]
                      if x["transactionType"] in ("Opening", "Deposit", "Withdrawal") and x["businessDate"] <= date]
            expected_inputs = [("Opening", aid, START, 500)]
            for n, d, amount, route, kind in DEFINITION["movements"]:
                if d <= date:
                    expected_inputs.append((kind, self.state.response(tenant, n)["transactionId"], d, amount))
            if len(inputs) != len(expected_inputs) or any(
                    not any(t["transactionType"] == kind and t["transactionId"] == identity and
                            t["businessDate"] == d and t["amount"] == amount and t["currency"] == currency
                            for t in inputs) for kind, identity, d, amount in expected_inputs):
                raise Refused(f"{tenant}: fixture monetary inputs differ.")
            for tx in inputs:
                self.observe(tenant, "finance-input-" + tx["sourceEventId"],
                    lambda t=tx: self.get("finance", tenant, f"/diagnostics/tenants/{tenant}/journals/{t['sourceEventId']}"),
                    lambda x: x is not None and x["accountId"] == aid and x["currency"] == currency and
                        sum(Decimal(str(line["amount"])) for line in x["lines"]) == 0)
            expected = [t["sourceEventId"] for t in inputs if t["businessDate"] <= date]
            self.input_barrier(tenant, aid, pid, currency, date, expected)
            self.post("accruals", tenant, "ops", "daily-" + date, base + "/accruals/daily", {
                "businessDate": date, "timeZoneId": "America/New_York",
                "runKey": self.daily_key(tenant, date), "calculationVersion": 1})
            product_key = self.daily_key(tenant, date) + f":product-{pid}:v1:currency-{currency}"
            source = stable(product_key + f":account-{aid}:interest", versioned=True)
            accrued_sources.append(source)
            self.observe(tenant, "daily-posted-" + date,
                lambda: self.get("accounts", tenant, account_path + "/transactions"),
                lambda x, s=source, d=date: x is not None and any(
                    t["sourceEventId"] == s and t["businessDate"] == d and
                    t["transactionType"] == "InterestAccrued" for t in x["transactions"]))
            self.observe(tenant, "daily-finance-" + date,
                lambda: self.readiness(tenant, period_hint),
                lambda x, d=date: x is not None and not x["journalsInFlight"] and not any(
                    m["businessDate"] == d for m in x["missingDailyCompletions"]))
            self.observe(tenant, "daily-journal-" + date,
                lambda s=source: self.get("finance", tenant, f"/diagnostics/tenants/{tenant}/journals/{s}"),
                lambda x: x is not None and x["accountId"] == aid and x["currency"] == currency and
                    sum(Decimal(str(line["amount"])) for line in x["lines"]) == 0)
        self.input_barrier(tenant, aid, pid, currency, END,
                           [x["sourceEventId"] for x in inputs] + accrued_sources)
        capitalization = self.post("accruals", tenant, "ops", "capitalize",
                                   f"/api/dev/tenants/{tenant}/accruals/month-end", {"businessDate": END})
        period = capitalization["periodId"]  # Close uses the actual accepted capitalization identity.
        if capitalization["businessDate"] != END or period != period_hint:
            raise Refused(f"{tenant}: capitalization identity/date differs.")
        cap_source = stable(capitalization["runKey"] + f":account-{aid}:capitalize", versioned=True)
        self.observe(tenant, "capitalization-posted",
            lambda: self.get("accounts", tenant, account_path + "/transactions"),
            lambda x: x is not None and any(t["sourceEventId"] == cap_source and
                t["transactionType"] == "InterestCapitalized" and t["businessDate"] == END and
                t["currency"] == currency for t in x["transactions"]))
        self.observe(tenant, "capitalization-finance", lambda: self.readiness(tenant, period),
                     lambda x: x is not None and not x["missingDailyCompletions"] and
                     not x["missingCapitalizationCurrencies"] and not x["journalsInFlight"] and
                     x["trialBalanceFresh"] is True and x["trialBalanceBalanced"] is True)
        self.observe(tenant, "trial-balance", lambda: self.get("finance", tenant, "/api/finance/trial-balance"),
                     lambda x: x is not None and x["tenantId"] == tenant and x["isCurrent"] and
                     bool(x["lines"]) and all(sum(Decimal(str(line["balance"])) for line in x["lines"]
                         if line["currency"] == c) == 0 for c in {line["currency"] for line in x["lines"]}))
        self.post("finance", tenant, "ops", "close", "/api/finance/periods/close", {
            "tenantId": tenant, "correlationId": period, "periodId": period,
            "periodStart": START, "periodEnd": END})
        self.observe(tenant, "closed", lambda: self.get("finance", tenant, f"/api/finance/periods/{period}"),
                     lambda x: x is not None and x["periodId"] == period and
                     x["tenantId"] == tenant and x["periodStart"] == START and x["periodEnd"] == END)
        sid = stable(f"{NAMESPACE}:{tenant}:statement")
        self.post("finance", tenant, "ops", "statement", "/api/finance/statements", {
            "tenantId": tenant, "correlationId": stable(f"{NAMESPACE}:{tenant}:statement-correlation"),
            "statementId": sid, "accountId": aid, "productId": pid, "productVersion": 1,
            "periodStart": START, "periodEnd": END})
        artifact = self.observe(tenant, "statement-artifact", lambda: self.get(
            "finance", tenant, f"/api/finance/accounts/{aid}/statements/{sid}"),
            lambda x: x is not None and x["isFresh"])
        if (artifact["tenantId"] != tenant or artifact["accountId"] != aid or
                artifact["productId"] != pid or artifact["productVersion"] != 1 or
                artifact["currency"] != currency or artifact["periodStart"] != START or artifact["periodEnd"] != END or
                artifact["currentRevision"] != 1 or len(artifact["revisions"]) != 1 or not artifact["balances"]):
            raise Refused(f"{tenant}: historical artifact identity/revision/balances differ; never reissue automatically.")
        revision = artifact["revisions"][0]
        balances = artifact["balances"]
        movements = sum((Decimal(str(x["amount"])) for x in revision["lines"]), Decimal(0))
        expected_journals = {t["sourceEventId"] for t in inputs} | set(accrued_sources)
        if (Decimal(str(balances["openingBalance"])) != 0 or
                Decimal(str(balances["closingBalance"])) != movements or movements != Decimal("577.47") or
                len(revision["lines"]) != 34 or
                {line["sourceEventId"] for line in revision["lines"]} != expected_journals):
            raise Refused(f"{tenant}: statement opening/closing arithmetic differs.")
        final_transactions = self.get("accounts", tenant, account_path + "/transactions")["transactions"]
        if (len(final_transactions) != 35 or
                {t["sourceEventId"] for t in final_transactions} != expected_journals | {cap_source}):
            raise Refused(f"{tenant}: unexpected/duplicate historical account transactions.")
        self.observe(tenant, "statement-list", lambda: self.get(
            "finance", tenant, f"/api/finance/accounts/{aid}/statements"),
            lambda x: x is not None and x["freshness"]["isFresh"] and x["totalItems"] == 1 and
                any(i["statementId"] == sid and i["revision"] == 1 for i in x["items"]))

    def readiness(self, tenant, period):
        return self.get("finance", tenant,
                        f"/api/finance/periods/{period}/readiness?periodStart={START}&periodEnd={END}")

    def input_barrier(self, tenant, aid, pid, currency, date, sources):
        if not sources or len(sources) != len(set(sources)):
            raise Refused("Expected source set must be finite, known and unique.")
        for offset in range(0, len(sources), 100):
            expected = sources[offset:offset + 100]
            query = urllib.parse.urlencode({"businessDate": date, "sourceEventIds": ",".join(expected)})
            def read_evidence():
                evidence = self.get("accruals", tenant,
                    f"/api/tenants/{tenant}/accruals/accounts/{aid}/input-status?{query}")
                if evidence is not None and evidence.get("openingObserved") and not self._opening_evidence_matches(
                        evidence, aid, pid, currency):
                    raise Refused(f"{tenant}: Accruals opening evidence differs from immutable fixture input.")
                return evidence

            self.observe(tenant, f"inputs-{date}-{offset}", read_evidence,
                lambda x: x is not None and x["accountId"] == aid and x["openingObserved"] and
                    self._opening_evidence_matches(x, aid, pid, currency) and
                    x["openingBusinessDate"] == START and x["productId"] == pid and x["productVersion"] == 1 and
                    x["currency"] == currency and not x["missingSourceEventIds"] and
                    set(x["observedSourceEventIds"]) == set(expected))

    def _opening_evidence_matches(self, evidence, account_id, product_id, currency):
        return (evidence.get("accountId") == account_id and
                evidence.get("openingBusinessDate") == START and
                evidence.get("openingBalance") == 500 and
                evidence.get("productId") == product_id and evidence.get("productVersion") == 1 and
                evidence.get("currency") == currency and
                evidence.get("terms") == self.terms_snapshot(currency, product_id))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--environment", required=True, choices=["Development"])
    parser.add_argument("--state", default="artifacts/portal-history-v1/state.json")
    parser.add_argument("--timeout-seconds", type=int, default=120)
    args = parser.parse_args()
    path = Path(args.state)
    if Path.cwd().resolve() != ROOT:
        parser.error("run from the repository root")
    if (path.is_absolute() or ".." in path.parts or path.suffix != ".json" or
            not path.resolve().is_relative_to(ROOT)):
        parser.error("--state must be a project-relative .json path (no parent traversal)")
    if not 1 <= args.timeout_seconds <= 600:
        parser.error("--timeout-seconds must be 1–600")
    # Single runner, including across restart; do not interleave with interactive writes.
    import fcntl
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.with_suffix(".lock").open("w") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            Runner(LocalHttp(), State(path), args.environment, args.timeout_seconds).run()
        except (Unresolved, Refused, BlockingIOError) as error:
            print(str(error) if not isinstance(error, BlockingIOError) else "Another fixture runner owns this state.", file=sys.stderr)
            return 1
        except (KeyError, TypeError, ValueError, StopIteration, OSError):
            print("Fixture configuration/public evidence contract unavailable or changed. "
                  "Preserve the original state file; inspect service readiness/configuration without printing credentials.",
                  file=sys.stderr)
            return 1
    print("portal-history-v1: both banks verified; prepared October 2026 historical statements (revision 1).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
