const { test } = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");
const path = require("node:path");

function runner(job, respond, overrides = {}) {
  const calls = [];
  const http = {
    post(url, body, params) {
      calls.push({ method: "POST", url, body, params });
      if (url.endsWith("/internal/claim")) return { status: 200, body: JSON.stringify(job) };
      if (url.endsWith("/internal/complete")) return { status: 202 };
      return respond("POST", url, body, params);
    },
    get(url, params) {
      calls.push({ method: "GET", url, params });
      return respond("GET", url, null, params);
    },
  };
  class Metric { add() {} }
  const source = fs.readFileSync(path.join(__dirname, "load-test.js"), "utf8")
    .replace(/^import .*;\n/gm, "")
    .replace("export const options", "const options")
    .replace("export default function ()", "function iteration()");
  const context = {
    http, Counter: Metric, Trend: Metric, check() {}, sleep() {},
    __ENV: {
      LOADTEST_CONTROL_URL: "http://host.docker.internal:7313",
      LOADTEST_ACCOUNTS_URL: "http://host.docker.internal:18081",
      LOADTEST_FINANCE_URL: "http://host.docker.internal:18082",
      LOADTEST_CONTROL_KEY: "A".repeat(64),
      ...overrides,
    },
  };
  vm.createContext(context);
  vm.runInContext(source + "\niteration();", context);
  return calls;
}

const baseJob = {
  executionId: "a".repeat(32), operationId: "b".repeat(32),
  tenant: "demobank", idempotencyKey: "load-v1:k6:test",
  tellerToken: "teller-token", operationsToken: "ops-token",
};

test("Aspire container hostname is accepted and remote hosts are rejected", () => {
  const respond = () => ({ status: 202, body: JSON.stringify({ accepted: true, tenantId: "demobank", jobId: "job" }) });
  assert.doesNotThrow(() => runner({ ...baseJob, workload: "eod" }, respond, {
    LOADTEST_CONTROL_URL: "http://aspire.dev.internal:7313",
    LOADTEST_ACCOUNTS_URL: "http://aspire.dev.internal:18081",
    LOADTEST_FINANCE_URL: "http://aspire.dev.internal:18082",
  }));
  assert.throws(() => runner(baseJob, respond, {
    LOADTEST_ACCOUNTS_URL: "http://example.com:18081",
  }), /allowlisted local endpoint/);
});

test("deposit sends authorization and idempotency headers on retry and observes both projections", () => {
  const job = { ...baseJob, workload: "deposit", accountId: "account", amount: "1.25", businessDate: "2026-01-02" };
  let attempts = 0;
  const calls = runner(job, (method, url) => {
    if (method === "POST") return ++attempts === 1
      ? { status: 409 }
      : { status: 200, body: JSON.stringify({ transactionId: "transaction" }) };
    if (url.includes("/journals/")) return { status: 200, body: JSON.stringify({
      id: "transaction", accountId: "account",
      lines: [{ account: "synthetic-cash", amount: 1.25 }, { account: "deposit-liability", amount: -1.25 }],
    }) };
    return { status: 200, body: JSON.stringify({
      accountId: "account", transactions: [{ transactionId: "transaction" }],
    }) };
  });
  const admissions = calls.filter((call) => call.url.endsWith("/deposits"));
  assert.equal(admissions.length, 2);
  for (const call of admissions) {
    assert.equal(call.params.headers.Authorization, "Bearer teller-token");
    assert.equal(call.params.headers["Idempotency-Key"], job.idempotencyKey);
    assert.equal(call.params.headers["Content-Type"], "application/json");
    assert.equal(call.body, admissions[0].body);
  }
  assert.equal(calls.find((call) => call.url.includes("/journals/")).params.headers.Authorization, "Bearer ops-token");
  assert.equal(calls.find((call) => call.url.endsWith("/transactions")).params.headers.Authorization, "Bearer teller-token");
  assert.equal(JSON.parse(calls.at(-1).body).succeeded, true);
});

test("EOD sends authorization and reports persisted audit", () => {
  const calls = runner({ ...baseJob, workload: "eod" }, (method) => method === "POST"
    ? { status: 202, body: JSON.stringify({ accepted: true, tenantId: "demobank", jobId: "job" }) }
    : { status: 200, body: JSON.stringify({ jobId: "job", tenantId: "demobank" }) });
  const admission = calls.find((call) => call.url.endsWith("/api/ops/eod"));
  assert.equal(admission.params.headers.Authorization, "Bearer ops-token");
  assert.equal(admission.params.headers["Idempotency-Key"], baseJob.idempotencyKey);
  assert.equal(calls.find((call) => call.url.endsWith("/api/ops/eod/job")).params.headers.Authorization, "Bearer ops-token");
  assert.equal(JSON.parse(calls.at(-1).body).succeeded, true);
});
