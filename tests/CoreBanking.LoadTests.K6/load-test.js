import http from "k6/http";
import encoding from "k6/encoding";
import { check, sleep } from "k6";
import { Counter, Trend } from "k6/metrics";

const steppedStages = [];
for (let target = 10; target <= 100; target += 10) {
  steppedStages.push({ duration: "30s", target }, { duration: "60s", target });
}

const profile = __ENV.LOADTEST_PROFILE || "smoke";
const workload = __ENV.LOADTEST_WORKLOAD || "deposit";
const tenant = __ENV.LOADTEST_TENANT || "demobank";
const profileDurationSeconds = profile === "stepped" ? 900 : 120;
const maxVus = profile === "stepped" ? 100 : 1;
const requestTimeout = "5s";
const observerTimeoutMs = 30000;
const pollIntervalSeconds = 0.25;
const minimumDepositIntervalMs = 500;
const admissionDelaysMs = [50, 150, 400];
const operations = new Counter("loadtest_operations");
const failures = new Counter("loadtest_business_failures");
const bankingRequests = new Counter("loadtest_banking_requests");
const httpAttempts = new Counter("loadtest_http_attempts");
const observerRequests = new Counter("loadtest_observer_requests");
const observerErrors = new Counter("loadtest_observer_errors");
const authChecks = new Counter("loadtest_auth_checks");
const businessDuration = new Trend("loadtest_business_duration", true);
const workflowNames = ["deposit", "eod"];
const accountUrl = localEndpoint(__ENV.LOADTEST_ACCOUNTS_URL, 18081, "accounts-api");
const financeUrl = localEndpoint(__ENV.LOADTEST_FINANCE_URL, 18082, "finance-service");
const depositAmount = __ENV.LOADTEST_AMOUNT || "1.25";
let lastDepositAdmissionMs = null;

if (profile !== "smoke" && profile !== "stepped") {
  throw new Error("LOADTEST_PROFILE must be smoke or stepped.");
}
if (!workflowNames.includes(workload)) {
  throw new Error("LOADTEST_WORKLOAD must be deposit or eod.");
}
if (tenant !== "demobank" && tenant !== "harborcu") {
  throw new Error("LOADTEST_TENANT must be demobank or harborcu.");
}
if (!/^\d+(?:\.\d{1,2})?$/.test(depositAmount) ||
    Number(depositAmount) < 0.01 || Number(depositAmount) > 1000) {
  throw new Error("LOADTEST_AMOUNT must be 0.01–1,000.00 with at most two decimal places.");
}
const tokenFilePath = localFilePath(__ENV.LOADTEST_TOKEN_FILE,
  "/run/loadtest-private/tokens.json", "token file");
const tokenFileContents = open(tokenFilePath);
const manifestFileContents = workload === "deposit"
  ? open(localFilePath(__ENV.LOADTEST_MANIFEST_PATH, "", "seed manifest"))
  : null;

export const options = {
  scenarios: {
    banking_journey: profile === "stepped"
      ? {
          executor: "ramping-vus",
          startVUs: 0,
          stages: steppedStages,
          gracefulRampDown: "0s",
          gracefulStop: "30s",
        }
      : {
          executor: "per-vu-iterations",
          vus: 1,
          iterations: 1,
          maxDuration: "2m",
          gracefulStop: "30s",
        },
  },
  thresholds: {
    checks: ["rate==1"],
    dropped_iterations: ["count==0"],
    http_req_failed: ["rate<0.05"],
    loadtest_business_failures: ["count==0"],
    loadtest_operations: ["count>0"],
  },
  systemTags: [
    "check",
    "error",
    "error_code",
    "expected_response",
    "group",
    "method",
    "name",
    "proto",
    "scenario",
    "service",
    "status",
    "subproto",
    "tls_version",
  ],
};

function localEndpoint(value, expectedPort, resourceName) {
  const allowed = new RegExp(
    `^http://(localhost|127\\.0\\.0\\.1|\\[::1\\]|aspire\\.dev\\.internal|host\\.docker\\.internal|host\\.containers\\.internal|${resourceName}):${expectedPort}/?$`,
  );
  if (typeof value !== "string" || !allowed.test(value)) {
    throw new Error(`Load-test ${resourceName} endpoint must be the allowlisted local endpoint on port ${expectedPort}.`);
  }
  return value.replace(/\/$/, "");
}

export function accountForVu(vu, accounts) {
  if (!Number.isInteger(vu) || vu < 1 || vu > accounts.length) {
    throw new Error("The seeded account pool is smaller than the active deposit VU pool.");
  }
  return accounts[vu - 1];
}

function parseJson(response) {
  try {
    return JSON.parse(response.body);
  } catch (_) {
    return null;
  }
}

function localFilePath(value, fallback, description) {
  const path = value || fallback;
  if (typeof path !== "string" || !path.startsWith("/") || path.includes("\\") ||
      path.split("/").includes("..")) {
    throw new Error(`The local load-test ${description} path must be absolute and remain local.`);
  }
  return path;
}

function validateToken(token, role, nowSeconds, requiredLifetimeSeconds) {
  if (typeof token !== "string") throw new Error("A local load-test token is missing.");
  const parts = token.split(".");
  if (parts.length !== 3 || !parts[1]) throw new Error("The local load-test token is invalid.");
  let claims;
  try {
    const bytes = new Uint8Array(encoding.b64decode(parts[1], "rawurl"));
    claims = JSON.parse(String.fromCharCode(...bytes));
  } catch (_) {
    throw new Error("The local load-test token is invalid.");
  }
  const audience = Array.isArray(claims.aud) ? claims.aud : [claims.aud];
  if (claims.iss !== `http://localhost:18080/realms/${tenant}` ||
      claims.tenant_id !== tenant ||
      !audience.includes("core-banking-api") ||
      !Array.isArray(claims.roles) ||
      !claims.roles.includes(role) ||
      claims.roles.includes("customer") ||
      typeof claims.sub !== "string" || !claims.sub ||
      (claims.nbf !== undefined && (!Number.isInteger(claims.nbf) || claims.nbf > nowSeconds)) ||
      !Number.isInteger(claims.exp) ||
      claims.exp < nowSeconds + requiredLifetimeSeconds) {
    throw new Error(`The local ${role} token does not cover this ${profile} run for ${tenant}. Refresh tokens after seeding.`);
  }
  return claims.exp;
}

function readSeedAccounts() {
  let manifest;
  try {
    manifest = JSON.parse(manifestFileContents);
  } catch (_) {
    throw new Error("The local load-test seed manifest is invalid or not ready.");
  }
  const config = manifest.config || {};
  const ready = manifest.ready || {};
  const accounts = typeof ready.accountIds === "string" ? ready.accountIds.split(",") : [];
  if (!["loadtest-seed-v1", "dframe-seed-v1"].includes(config.version) ||
      config.tenantId !== tenant ||
      config.seedSet !== __ENV.LOADTEST_SEED_SET ||
      ready.tenantId !== tenant ||
      ready.businessDate !== config.businessDate ||
      accounts.length !== config.accounts ||
      accounts.length < 1 ||
      accounts.length > 100 ||
      new Set(accounts).size !== accounts.length ||
      accounts.some((id) => !/^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(id))) {
    throw new Error("The local load-test seed manifest does not match the selected tenant and seed set.");
  }
  if (workload === "deposit" && accounts.length < maxVus) {
    throw new Error(`Deposit ${profile} needs at least ${maxVus} distinct seeded accounts; found ${accounts.length}. Increase LoadTesting:SeedAccounts and rerun preparation.`);
  }
  return { accounts, businessDate: ready.businessDate };
}

export function setup() {
  let tokens;
  try {
    tokens = JSON.parse(tokenFileContents);
  } catch (_) {
    throw new Error("The private local load-test token file is invalid.");
  }
  const requiredLifetimeSeconds = profileDurationSeconds + 60;
  const nowSeconds = Math.floor(Date.now() / 1000);
  validateToken(tokens.Teller, "teller", nowSeconds, requiredLifetimeSeconds);
  validateToken(tokens.Operations, "ops", nowSeconds, requiredLifetimeSeconds);
  authChecks.add(2, { tenant, workflow: workload, traffic_role: "preflight" });

  const seed = workload === "deposit" ? readSeedAccounts() : { accounts: [], businessDate: null };
  return {
    tenant,
    workload,
    tellerToken: tokens.Teller,
    operationsToken: tokens.Operations,
    accounts: seed.accounts,
    businessDate: seed.businessDate,
  };
}

function requestParams(job, token, name, trafficRole) {
  return {
    headers: {
      Authorization: `Bearer ${token}`,
      "Content-Type": "application/json",
      "Idempotency-Key": job.idempotencyKey,
    },
    tags: { name, workflow: job.workload, tenant: job.tenant, traffic_role: trafficRole },
    responseCallback: http.expectedStatuses(200, 202, 404, 409),
    redirects: 0,
    timeout: requestTimeout,
  };
}

function operationFailure(job, stages, detailCode) {
  failures.add(1, { workflow: job.workload, tenant: job.tenant, outcome: detailCode });
  return {
    workload: job.workload,
    tenant: job.tenant,
    succeeded: false,
    detailCode,
    stages,
  };
}

function admission(job, url, body, expectedStatus, token, name, validReceipt) {
  const params = requestParams(job, token, name, "banking");
  const encoded = JSON.stringify(body);
  for (let attempt = 0; attempt < 4; attempt++) {
    if (job.workload === "deposit") bankingRequests.add(1, { workflow: job.workload, tenant: job.tenant });
    const response = http.post(url, encoded, params);
    httpAttempts.add(1, {
      workflow: job.workload,
      tenant: job.tenant,
      outcome: response.status === expectedStatus ? "success" :
        response.status === 409 ? "conflict" :
        response.status === 0 || response.status >= 500 ? "uncertain" : "rejected",
    });
    if (response.status === expectedStatus) {
      const receipt = parseJson(response);
      if (receipt && validReceipt(receipt)) return { receipt, failure: null };
      return { receipt: null, failure: "invalid_receipt" };
    }

    const retryable = response.status === 0 || response.status === 409 || response.status >= 500;
    if (!retryable) return { receipt: null, failure: `http_${response.status}_rejected` };
    if (attempt === 3 && response.status === 409) {
      return { receipt: null, failure: "http_409_conflict" };
    }
    if (attempt === 3) return { receipt: null, failure: `http_${response.status}_uncertain` };
    const baseDelay = admissionDelaysMs[attempt];
    sleep((baseDelay * (0.75 + Math.random() * 0.5)) / 1000);
  }
  return { receipt: null, failure: "admission_missing" };
}

function getObserver(url, token, name, job) {
  const response = http.get(url, {
    headers: { Authorization: `Bearer ${token}`, Accept: "application/json" },
    tags: { name, workflow: job.workload, tenant: job.tenant, traffic_role: "observer" },
    responseCallback: http.expectedStatuses(200, 404),
    redirects: 0,
    timeout: requestTimeout,
  });
  observerRequests.add(1, { workflow: job.workload, tenant: job.tenant });
  if (response.status !== 200 && response.status !== 404) {
    observerErrors.add(1, { workflow: job.workload, tenant: job.tenant });
  }
  return response;
}

function waitForDepositAdmission() {
  const now = Date.now();
  if (lastDepositAdmissionMs !== null) {
    const waitMs = Math.max(0, lastDepositAdmissionMs + minimumDepositIntervalMs - now);
    if (waitMs > 0) sleep(waitMs / 1000);
  }
}

function observeDeposit(job, transactionId, stages, startedAt) {
  const amountCents = Math.round(Number(job.amount) * 100);
  const deadline = Date.now() + observerTimeoutMs;
  let committed = false;
  while (Date.now() < deadline) {
    const journalResponse = getObserver(
      `${financeUrl}/diagnostics/tenants/${job.tenant}/journals/${transactionId}`,
      job.operationsToken,
      "finance_journal_observer",
      job,
    );
    const accountResponse = getObserver(
      `${accountUrl}/api/accounts/${job.accountId}/transactions`,
      job.tellerToken,
      "account_transaction_observer",
      job,
    );
    let journal = null;
    let account = null;
    if (journalResponse.status === 200) {
      journal = parseJson(journalResponse);
      if (!journal) return "journal_observer_error";
    } else if (journalResponse.status !== 404) return "journal_observer_error";
    if (accountResponse.status === 200) {
      account = parseJson(accountResponse);
      if (!account) return "account_observer_error";
    } else if (accountResponse.status !== 404) return "account_observer_error";

    if (journal !== null) {
      if (!Array.isArray(journal.lines)) return "journal_mismatch";
      const lines = journal.lines;
      const cash = lines.filter((line) => line.account === "synthetic-cash" &&
        Math.round(Number(line.amount) * 100) === amountCents);
      const liability = lines.filter((line) => line.account === "deposit-liability" &&
        Math.round(Number(line.amount) * 100) === -amountCents);
      const totalCents = lines.reduce((sum, line) => sum + Math.round(Number(line.amount) * 100), 0);
      if (journal.id !== transactionId || journal.accountId !== job.accountId ||
          cash.length !== 1 || liability.length !== 1 || totalCents !== 0) {
        return "journal_mismatch";
      }
      if (!committed) {
        committed = true;
        stages.push({ name: "business_committed", entityId: transactionId, accountId: job.accountId });
      }
    }

    if (account !== null) {
      if (account.accountId !== job.accountId || !Array.isArray(account.transactions)) return "account_projection_mismatch";
      const visible = account.transactions.filter((item) => item.transactionId === transactionId);
      if (visible.length > 1) return "duplicate_transaction";
      if (journal !== null && visible.length === 1) {
        stages.push({ name: "read_visible", entityId: transactionId, accountId: job.accountId });
        businessDuration.add(Date.now() - startedAt, { workflow: job.workload, tenant: job.tenant, stage: "read_visible" });
        return null;
      }
    }
    sleep(pollIntervalSeconds);
  }
  return "observer_deadline";
}

function runDeposit(data) {
  const accountId = accountForVu(__VU, data.accounts);
  const job = {
    workload: "deposit",
    tenant: data.tenant,
    accountId,
    amount: depositAmount,
    businessDate: data.businessDate,
    tellerToken: data.tellerToken,
    operationsToken: data.operationsToken,
    idempotencyKey: `loadtest-v2:${uuid()}`,
  };
  waitForDepositAdmission();
  const startedAt = Date.now();
  const stages = [{ name: "submitted", accountId }];
  const result = admission(
    job,
    `${accountUrl}/api/accounts/${job.accountId}/deposits`,
    { amount: Number(job.amount), currency: "USD", businessDate: job.businessDate },
    200,
    job.tellerToken,
    "account_deposit",
    (value) => typeof value.transactionId === "string" && value.transactionId.length > 0,
  );
  lastDepositAdmissionMs = Date.now();
  if (!result.receipt) {
    const failure = result.failure;
    stages.push({ name: failure === "http_409_conflict" ? "rejected" : "missing", detailCode: failure });
    return operationFailure(job, stages, failure);
  }

  const transactionId = result.receipt.transactionId;
  stages.push({ name: "accepted", entityId: transactionId, accountId });
  const failure = observeDeposit(job, transactionId, stages, startedAt);
  if (failure) {
    stages.push({ name: "missing", entityId: transactionId, accountId, detailCode: failure });
    return operationFailure(job, stages, failure);
  }
  operations.add(1, { workflow: job.workload, tenant: job.tenant, outcome: "success" });
  return { workload: job.workload, tenant: job.tenant, succeeded: true, stages };
}

function runEod(data) {
  const job = {
    workload: "eod",
    tenant: data.tenant,
    operationsToken: data.operationsToken,
    idempotencyKey: `loadtest-v2:${uuid()}`,
  };
  const startedAt = Date.now();
  const stages = [{ name: "submitted" }];
  const correlationId = uuid();
  const result = admission(
    job,
    `${financeUrl}/api/ops/eod`,
    { tenantId: job.tenant, correlationId },
    202,
    job.operationsToken,
    "finance_eod_admission",
    (value) => value.accepted === true && value.tenantId === job.tenant &&
      typeof value.jobId === "string" && value.jobId.length > 0,
  );
  if (!result.receipt) {
    const failure = result.failure;
    stages.push({ name: failure === "http_409_conflict" ? "rejected" : "missing", detailCode: failure });
    return operationFailure(job, stages, failure);
  }

  const jobId = result.receipt.jobId;
  stages.push({ name: "accepted", entityId: jobId });
  const deadline = Date.now() + observerTimeoutMs;
  while (Date.now() < deadline) {
    const response = getObserver(`${financeUrl}/api/ops/eod/${jobId}`,
      job.operationsToken, "finance_eod_observer", job);
    if (response.status === 200) {
      const record = parseJson(response);
      if (!record || record.jobId !== jobId || record.tenantId !== job.tenant) {
        stages.push({ name: "missing", entityId: jobId, detailCode: "eod_record_mismatch" });
        return operationFailure(job, stages, "eod_record_mismatch");
      }
      stages.push({ name: "audit_persisted", entityId: jobId });
      businessDuration.add(Date.now() - startedAt, { workflow: job.workload, tenant: job.tenant, stage: "audit_persisted" });
      operations.add(1, { workflow: job.workload, tenant: job.tenant, outcome: "success" });
      return { workload: job.workload, tenant: job.tenant, succeeded: true, stages };
    }
    if (response.status !== 404) {
      const detailCode = `eod_observer_http_${response.status}`;
      stages.push({ name: "missing", entityId: jobId, detailCode });
      return operationFailure(job, stages, detailCode);
    }
    sleep(pollIntervalSeconds);
  }
  stages.push({ name: "missing", entityId: jobId, detailCode: "observer_deadline" });
  return operationFailure(job, stages, "observer_deadline");
}

function uuid() {
  return "xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx".replace(/[xy]/g, (character) => {
    const random = Math.floor(Math.random() * 16);
    return (character === "x" ? random : (random & 3) | 8).toString(16);
  });
}

export default function (data) {
  const result = workload === "deposit" ? runDeposit(data) : runEod(data);
  check(result, { "banking journey reached its business completion evidence": (value) => value.succeeded });
}
