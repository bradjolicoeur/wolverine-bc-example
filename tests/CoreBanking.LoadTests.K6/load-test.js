import http from "k6/http";
import { check, sleep } from "k6";
import { Counter, Trend } from "k6/metrics";

const maxVus = 32;
const requestTimeout = "5s";
const observerTimeoutMs = 30000;
const pollIntervalSeconds = 0.25;
const admissionDelaysMs = [50, 150, 400];
const operations = new Counter("loadtest_operations");
const failures = new Counter("loadtest_operation_failures");
const httpAttempts = new Counter("loadtest_http_attempts");
const observerRequests = new Counter("loadtest_observer_requests");
const observerErrors = new Counter("loadtest_observer_errors");
const businessDuration = new Trend("loadtest_business_duration", true);
const workflowNames = ["deposit", "eod"];

function localEndpoint(value, expectedPort, resourceName) {
  const allowed = new RegExp(
    `^http://(localhost|127\\.0\\.0\\.1|\\[::1\\]|aspire\\.dev\\.internal|host\\.docker\\.internal|host\\.containers\\.internal|${resourceName}):${expectedPort}/?$`,
  );
  if (typeof value !== "string" || !allowed.test(value)) {
    throw new Error(`Load-test ${resourceName} endpoint must be the allowlisted local endpoint on port ${expectedPort}.`);
  }
  return value.replace(/\/$/, "");
}

const controllerUrl = localEndpoint(__ENV.LOADTEST_CONTROL_URL, 7313, "loadtest-controller");
const accountsUrl = localEndpoint(__ENV.LOADTEST_ACCOUNTS_URL, 18081, "accounts-api");
const financeUrl = localEndpoint(__ENV.LOADTEST_FINANCE_URL, 18082, "finance-service");
const controlKey = __ENV.LOADTEST_CONTROL_KEY;
if (!controlKey || !/^[A-F0-9]{64}$/.test(controlKey)) {
  throw new Error("The local AppHost control credential is missing.");
}

export const options = {
  scenarios: {
    local_loadtest_runner: {
      executor: "constant-vus",
      vus: maxVus,
      duration: "24h",
    },
  },
  thresholds: {
    http_req_failed: ["rate<0.05"],
  },
};

function headers(job, token, name) {
  return {
    headers: {
      Authorization: `Bearer ${token}`,
      "Content-Type": "application/json",
      "Idempotency-Key": job.idempotencyKey,
    },
    tags: { name, workflow: job.workload, tenant: job.tenant },
    redirects: 0,
    timeout: requestTimeout,
  };
}

function parseJson(response) {
  try {
    return JSON.parse(response.body);
  } catch (_) {
    return null;
  }
}

function operationFailure(job, stages, detailCode) {
  failures.add(1, { workflow: job.workload, tenant: job.tenant, outcome: detailCode });
  return {
    executionId: job.executionId,
    operationId: job.operationId,
    workload: job.workload,
    tenant: job.tenant,
    idempotencyKey: job.idempotencyKey,
    entityId: null,
    accountId: job.accountId || null,
    succeeded: false,
    detailCode,
    stages,
  };
}

function admission(job, url, body, expectedStatus, token, name, validReceipt) {
  const requestHeaders = headers(job, token, name);
  const encoded = JSON.stringify(body);
  for (let attempt = 0; attempt < 4; attempt++) {
    const response = http.post(url, encoded, requestHeaders);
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
    headers: {
      Authorization: `Bearer ${token}`,
      Accept: "application/json",
    },
    tags: { name, workflow: job.workload, tenant: job.tenant },
    redirects: 0,
    timeout: requestTimeout,
  });
  observerRequests.add(1, { workflow: job.workload, tenant: job.tenant });
  if (response.status !== 200 && response.status !== 404) {
    observerErrors.add(1, { workflow: job.workload, tenant: job.tenant });
  }
  return response;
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
      `${accountsUrl}/api/accounts/${job.accountId}/transactions`,
      job.tellerToken,
      "account_transaction_observer",
      job,
    );
    let journal = null;
    let account = null;
    if (journalResponse.status === 200) {
      journal = parseJson(journalResponse);
      if (!journal) return "journal_observer_error";
    }
    else if (journalResponse.status !== 404) return "journal_observer_error";
    if (accountResponse.status === 200) {
      account = parseJson(accountResponse);
      if (!account) return "account_observer_error";
    }
    else if (accountResponse.status !== 404) return "account_observer_error";

    if (journal !== null) {
      const lines = journal.lines || [];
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
        stages.push({ name: "business_committed", entityId: transactionId, accountId: job.accountId, detailCode: null });
      }
    }

    if (account !== null) {
      if (account.accountId !== job.accountId) return "account_projection_mismatch";
      const visible = (account.transactions || []).filter((item) => item.transactionId === transactionId);
      if (visible.length > 1) return "duplicate_transaction";
      if (journal !== null && visible.length === 1) {
        stages.push({ name: "read_visible", entityId: transactionId, accountId: job.accountId, detailCode: null });
        businessDuration.add(Date.now() - startedAt, { workflow: job.workload, tenant: job.tenant, stage: "read_visible" });
        return null;
      }
    }
    sleep(pollIntervalSeconds);
  }
  return "observer_deadline";
}

function runDeposit(job) {
  const startedAt = Date.now();
  const stages = [{ name: "submitted", entityId: null, accountId: job.accountId, detailCode: null }];
  const result = admission(
    job,
    `${accountsUrl}/api/accounts/${job.accountId}/deposits`,
    {
      amount: Number(job.amount),
      currency: "USD",
      businessDate: job.businessDate,
    },
    200,
    job.tellerToken,
    "account_deposit",
    (value) => typeof value.transactionId === "string" && value.transactionId.length > 0,
  );
  if (!result.receipt) {
    stages.push({ name: result.failure === "http_409_conflict" ? "rejected" : "missing",
      entityId: null, accountId: job.accountId, detailCode: result.failure });
    return operationFailure(job, stages, result.failure);
  }

  const transactionId = result.receipt.transactionId;
  stages.push({ name: "accepted", entityId: transactionId, accountId: job.accountId, detailCode: null });
  const failure = observeDeposit(job, transactionId, stages, startedAt);
  if (failure) {
    stages.push({ name: "missing", entityId: transactionId, accountId: job.accountId, detailCode: failure });
    return operationFailure(job, stages, failure);
  }
  operations.add(1, { workflow: job.workload, tenant: job.tenant, outcome: "success" });
  return {
    executionId: job.executionId,
    operationId: job.operationId,
    workload: job.workload,
    tenant: job.tenant,
    idempotencyKey: job.idempotencyKey,
    entityId: transactionId,
    accountId: job.accountId,
    succeeded: true,
    detailCode: null,
    stages,
  };
}

function runEod(job) {
  const startedAt = Date.now();
  const stages = [{ name: "submitted", entityId: null, accountId: null, detailCode: null }];
  const correlationId = `${job.operationId.slice(0, 8)}-${job.operationId.slice(8, 12)}-4${job.operationId.slice(13, 16)}-a${job.operationId.slice(17, 20)}-${job.operationId.slice(20, 32)}`;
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
    stages.push({ name: result.failure === "http_409_conflict" ? "rejected" : "missing",
      entityId: null, accountId: null, detailCode: result.failure });
    return operationFailure(job, stages, result.failure);
  }

  const jobId = result.receipt.jobId;
  stages.push({ name: "accepted", entityId: jobId, accountId: null, detailCode: null });
  const deadline = Date.now() + observerTimeoutMs;
  while (Date.now() < deadline) {
    const response = getObserver(`${financeUrl}/api/ops/eod/${jobId}`,
      job.operationsToken, "finance_eod_observer", job);
    if (response.status === 200) {
      const record = parseJson(response);
      if (!record || record.jobId !== jobId || record.tenantId !== job.tenant) {
        const detailCode = "eod_record_mismatch";
        stages.push({ name: "missing", entityId: jobId, accountId: null, detailCode });
        return operationFailure(job, stages, detailCode);
      }
      stages.push({ name: "audit_persisted", entityId: jobId, accountId: null, detailCode: null });
      businessDuration.add(Date.now() - startedAt, { workflow: job.workload, tenant: job.tenant, stage: "audit_persisted" });
      operations.add(1, { workflow: job.workload, tenant: job.tenant, outcome: "success" });
      return {
        executionId: job.executionId,
        operationId: job.operationId,
        workload: job.workload,
        tenant: job.tenant,
        idempotencyKey: job.idempotencyKey,
        entityId: jobId,
        accountId: null,
        succeeded: true,
        detailCode: null,
        stages,
      };
    }
    if (response.status !== 404) {
      const detailCode = `eod_observer_http_${response.status}`;
      stages.push({ name: "missing", entityId: jobId, accountId: null, detailCode });
      return operationFailure(job, stages, detailCode);
    }
    sleep(pollIntervalSeconds);
  }
  const detailCode = "observer_deadline";
  stages.push({ name: "missing", entityId: jobId, accountId: null, detailCode });
  return operationFailure(job, stages, detailCode);
}

function reportCompletion(completion) {
  const response = http.post(`${controllerUrl}/internal/complete`, JSON.stringify(completion), {
    headers: {
      "Content-Type": "application/json",
      "X-K6-Control-Key": controlKey,
    },
    tags: { name: "loadtest_control_complete", traffic_role: "control" },
    redirects: 0,
    timeout: requestTimeout,
  });
  check(response, { "load-test operation reported": (value) => value.status === 202 || value.status === 409 });
}

export default function () {
  const claim = http.post(`${controllerUrl}/internal/claim`, "{}", {
    headers: {
      "Content-Type": "application/json",
      "X-K6-Control-Key": controlKey,
    },
    tags: { name: "loadtest_control_claim", traffic_role: "control" },
    redirects: 0,
    timeout: requestTimeout,
  });
  if (claim.status === 204) {
    sleep(1);
    return;
  }
  if (claim.status !== 200) {
    check(claim, { "load-test runner available": (value) => value.status === 200 || value.status === 204 });
    sleep(2);
    return;
  }

  const job = parseJson(claim);
  if (!job || !workflowNames.includes(job.workload)) {
    sleep(1);
    return;
  }
  const completion = job.workload === "deposit" ? runDeposit(job) : runEod(job);
  reportCompletion(completion);
}
