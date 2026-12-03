const { test } = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");
const path = require("node:path");

const accounts = Array.from({ length: 100 }, (_, index) =>
  `00000000-0000-5000-8000-${String(index + 1).padStart(12, "0")}`);

test("Grafana durability queries use the collector-exported Wolverine gauge names", () => {
  const dashboardPath = path.join(__dirname, "../../infra/load-testing/grafana/dashboards/core-banking-load-tests.json");
  const dashboard = JSON.parse(fs.readFileSync(dashboardPath, "utf8"));
  const panel = dashboard.panels.find((item) => item.title === "Wolverine durable inbox and outbox");
  const expressions = panel.targets.map((target) => target.expr);
  for (const name of ["inbox", "outbox", "scheduled"]) {
    assert.ok(expressions.includes(`wolverine_${name}_count_Messages`));
  }
});

test("Grafana HTTP request panels use native k6 counters for both traffic roles", () => {
  const dashboardPath = path.join(__dirname, "../../infra/load-testing/grafana/dashboards/core-banking-load-tests.json");
  const dashboard = JSON.parse(fs.readFileSync(dashboardPath, "utf8"));
  const count = dashboard.panels.find((panel) => panel.title === "k6 HTTP requests in selected time range");
  const rate = dashboard.panels.find((panel) => panel.title === "k6 HTTP requests per second");
  for (const panel of [count, rate]) {
    assert.match(panel.targets[0].expr, /http_reqs_total/);
    assert.match(panel.targets[0].expr, /tenant=~"\$tenant"/);
    assert.match(panel.targets[0].expr, /workflow=~"\$workflow"/);
    assert.match(panel.targets[0].expr, /traffic_role=~"banking\|observer"/);
  }
  assert.match(count.targets[0].expr, /increase\(.*\[\$__range\]\)/);
  assert.equal(count.targets[0].instant, true);
  assert.match(rate.targets[0].expr, /rate\(.*\[1m\]\)/);
});

test("Grafana separates queue depth gauges from acknowledgement and redelivery rates", () => {
  const dashboardPath = path.join(__dirname, "../../infra/load-testing/grafana/dashboards/core-banking-load-tests.json");
  const dashboard = JSON.parse(fs.readFileSync(dashboardPath, "utf8"));
  const depth = dashboard.panels.find((panel) => panel.title === "RabbitMQ queue depth (messages)");
  const throughput = dashboard.panels.find((panel) => panel.title === "RabbitMQ acknowledgement and redelivery rates");
  assert.equal(depth.targets.length, 2);
  for (const target of depth.targets) {
    assert.match(target.expr, /^rabbitmq_detailed_queue_messages_(ready|unacked)\{/);
    assert.doesNotMatch(target.expr, /rate\(/);
  }
  assert.equal(throughput.targets.length, 2);
  for (const target of throughput.targets) {
    assert.match(target.expr, /^rate\(rabbitmq_detailed_queue_messages_(acked|redelivered)_total\{/);
  }
  assert.equal(depth.fieldConfig.defaults.custom.axisLabel, "Messages");
  assert.equal(throughput.fieldConfig.defaults.custom.axisLabel, "Messages/sec");
});

test("Grafana workflow latency graphs business completion rather than individual HTTP timings", () => {
  const dashboardPath = path.join(__dirname, "../../infra/load-testing/grafana/dashboards/core-banking-load-tests.json");
  const dashboard = JSON.parse(fs.readFileSync(dashboardPath, "utf8"));
  const panel = dashboard.panels.find((item) => item.title === "Workflow completion time (end to end)");
  for (const quantile of ["0.5", "0.95", "0.99"]) {
    assert.ok(panel.targets.some((target) =>
      target.expr.startsWith(`histogram_quantile(${quantile}, sum by (le, workflow, stage)`) &&
      target.expr.includes("rate(loadtest_business_duration_milliseconds_bucket")));
  }
  const average = panel.targets.find((target) => target.legendFormat === "{{workflow}} average");
  assert.match(average.expr, /rate\(loadtest_business_duration_milliseconds_sum/);
  assert.match(average.expr, /\/ sum by \(workflow, stage\) \(rate\(loadtest_business_duration_milliseconds_count/);
  for (const target of panel.targets) {
    assert.match(target.expr, /tenant=~"\$tenant",workflow=~"\$workflow"/);
    assert.doesNotMatch(target.expr, /http_req_duration/);
  }
  assert.equal(panel.fieldConfig.defaults.unit, "ms");
});

test("Grafana database panels deduplicate server gauges and filter event writes by tenant", () => {
  const dashboardPath = path.join(__dirname, "../../infra/load-testing/grafana/dashboards/core-banking-load-tests.json");
  const dashboard = JSON.parse(fs.readFileSync(dashboardPath, "utf8"));
  const connections = dashboard.panels.find((panel) => panel.title === "PostgreSQL server connections");
  assert.deepEqual(connections.targets.map((target) => target.expr), [
    "max by (server) (wolverine_database_connection_count_Connections)",
    "max by (server) (wolverine_database_connection_budget_Connections)",
  ]);
  const events = dashboard.panels.find((panel) => panel.title === "Marten events appended per second");
  assert.equal(events.targets[0].expr, 'sum by (service_name) (rate(marten_event_append_events_total{tenant_id=~"$tenant"}[1m]))');
});

test("Grafana plots each PostgreSQL database size in bytes", () => {
  const dashboardPath = path.join(__dirname, "../../infra/load-testing/grafana/dashboards/core-banking-load-tests.json");
  const dashboard = JSON.parse(fs.readFileSync(dashboardPath, "utf8"));
  const panel = dashboard.panels.find((item) => item.title === "PostgreSQL database size");
  assert.equal(panel.targets[0].expr, "loadtest_postgresql_database_size_bytes");
  assert.equal(panel.targets[0].legendFormat, "{{database_name}}");
  assert.equal(panel.fieldConfig.defaults.unit, "bytes");
});

function token(role, expirySeconds, overrides = {}) {
  const claims = {
    iss: "http://localhost:18080/realms/demobank",
    tenant_id: "demobank",
    aud: ["core-banking-api"],
    roles: [role],
    sub: `synthetic-${role}`,
    exp: expirySeconds,
    ...overrides,
  };
  return `header.${Buffer.from(JSON.stringify(claims)).toString("base64url")}.signature`;
}

function createRunner({
  profile = "smoke",
  workload = "deposit",
  vus = 1,
  tokenLifetimeSeconds = 3600,
  accountCount = 100,
  respond,
  endpoint = "http://localhost:18081",
  tokenClaims = {},
  amount = "1.25",
} = {}) {
  const calls = [];
  const checks = [];
  const metrics = [];
  const clock = { now: 1_800_000_000_000 };
  const manifest = {
    config: {
      version: "loadtest-seed-v1",
      tenantId: "demobank",
      seedSet: "launch-test",
      businessDate: "2026-01-02",
      accounts: accountCount,
    },
    ready: {
      tenantId: "demobank",
      businessDate: "2026-01-02",
      accountIds: accounts.slice(0, accountCount).join(","),
    },
  };
  const tokens = {
    Teller: token("teller", Math.floor(clock.now / 1000) + tokenLifetimeSeconds, tokenClaims),
    Operations: token("ops", Math.floor(clock.now / 1000) + tokenLifetimeSeconds, tokenClaims),
  };
  const http = {
    expectedStatuses: (...statuses) => statuses,
    post(url, body, params) {
      calls.push({ method: "POST", url, body, params, at: clock.now });
      return respond
        ? respond("POST", url, body, params, calls)
        : url.endsWith("/deposits")
          ? { status: 200, body: JSON.stringify({ transactionId: `transaction-${calls.filter((c) => c.url.endsWith("/deposits")).length}` }) }
          : { status: 202, body: JSON.stringify({ accepted: true, tenantId: "demobank", jobId: "job" }) };
    },
    get(url, params) {
      calls.push({ method: "GET", url, params, at: clock.now });
      if (respond) return respond("GET", url, null, params, calls);
      if (url.includes("/journals/")) {
        const transactionId = url.split("/").at(-1);
        return { status: 200, body: JSON.stringify({
          id: transactionId,
          accountId: accounts[vus - 1],
          lines: [{ account: "synthetic-cash", amount: 1.25 }, { account: "deposit-liability", amount: -1.25 }],
        }) };
      }
      if (url.endsWith("/transactions")) {
        const depositCalls = calls.filter((call) => call.url.endsWith("/deposits"));
        const transactionId = `transaction-${depositCalls.length}`;
        return { status: 200, body: JSON.stringify({
          accountId: accounts[vus - 1], transactions: [{ transactionId }],
        }) };
      }
      return { status: 200, body: JSON.stringify({ jobId: "job", tenantId: "demobank" }) };
    },
  };
  class Metric {
    constructor(name) { this.name = name; }
    add(value, tags) { metrics.push({ name: this.name, value, tags, at: clock.now }); }
  }
  const source = fs.readFileSync(path.join(__dirname, "load-test.js"), "utf8")
    .replace(/^import .*;\n/gm, "")
    .replaceAll("export const options", "const options")
    .replaceAll("export function accountForVu", "function accountForVu")
    .replaceAll("export function setup", "function setup")
    .replaceAll("export default function", "function iteration");
  const env = {
    LOADTEST_ACCOUNTS_URL: endpoint,
    LOADTEST_FINANCE_URL: "http://localhost:18082",
    LOADTEST_TOKEN_FILE: "/run/loadtest-private/tokens.json",
    LOADTEST_MANIFEST_PATH: "/run/loadtest-data/seed-demobank-launch-test.json",
    LOADTEST_SEED_SET: "launch-test",
    LOADTEST_TENANT: "demobank",
    LOADTEST_PROFILE: profile,
    LOADTEST_WORKLOAD: workload,
    LOADTEST_AMOUNT: amount,
  };
  const context = {
    http,
    Counter: Metric,
    Trend: Metric,
    check(value, assertions) {
      for (const [name, assertion] of Object.entries(assertions)) {
        checks.push({ name, passed: assertion(value) });
      }
      return true;
    },
    sleep(seconds) { clock.now += seconds * 1000; },
    open(file) {
      if (file === env.LOADTEST_TOKEN_FILE) return JSON.stringify(tokens);
      if (file === env.LOADTEST_MANIFEST_PATH) return JSON.stringify(manifest);
      throw new Error("unexpected file");
    },
    encoding: { b64decode: (value) => Uint8Array.from(Buffer.from(value, "base64url")).buffer },
    Date: { now: () => clock.now },
    Math,
    Set,
    Number,
    JSON,
    __VU: vus,
    __ITER: 0,
    __ENV: env,
  };
  vm.createContext(context);
  vm.runInContext(source + "\nglobalThis.__test = { options, setup, iteration, accountForVu };", context);
  return {
    ...context.__test,
    calls,
    checks,
    metrics,
    clock,
    setVu(vu) { context.__VU = vu; },
    setIteration(iteration) { context.__ITER = iteration; },
    setTokenLifetime(seconds) {
      tokens.Teller = token("teller", Math.floor(clock.now / 1000) + seconds);
      tokens.Operations = token("ops", Math.floor(clock.now / 1000) + seconds);
    },
    setAccountCount(count) {
      manifest.config.accounts = count;
      manifest.ready.accountIds = accounts.slice(0, count).join(",");
    },
  };
}

test("native profile has one smoke iteration and ten exact 30s ramp plus 60s hold steps", () => {
  const smoke = createRunner();
  assert.equal(smoke.options.systemTags.includes("url"), false);
  assert.equal(smoke.options.scenarios.banking_journey.executor, "per-vu-iterations");
  assert.equal(smoke.options.scenarios.banking_journey.vus, 1);
  assert.equal(smoke.options.scenarios.banking_journey.iterations, 1);

  const stepped = createRunner({ profile: "stepped" });
  const scenario = stepped.options.scenarios.banking_journey;
  assert.equal(scenario.executor, "ramping-vus");
  assert.equal(scenario.startVUs, 0);
  assert.equal(scenario.stages.length, 20);
  assert.equal(scenario.stages.reduce((total, stage) => total + Number.parseInt(stage.duration, 10), 0), 900);
  for (let index = 0; index < 10; index++) {
    assert.equal(scenario.stages[index * 2].duration, "30s");
    assert.equal(scenario.stages[index * 2 + 1].duration, "60s");
    assert.equal(scenario.stages[index * 2].target, (index + 1) * 10);
    assert.equal(scenario.stages[index * 2 + 1].target, (index + 1) * 10);
  }
});

test("stepped deposit fails preflight when the seeded pool is smaller than the VU peak", () => {
  const runner = createRunner({ profile: "stepped", accountCount: 99 });
  assert.throws(() => runner.setup(), /needs at least 100 distinct seeded accounts; found 99/);
});

test("account allocation is deterministic and refuses collisions beyond the pool", () => {
  const runner = createRunner();
  assert.equal(runner.accountForVu(1, accounts), accounts[0]);
  assert.equal(runner.accountForVu(100, accounts), accounts[99]);
  assert.throws(() => runner.accountForVu(101, accounts), /smaller than the active deposit VU pool/);
});

test("deposit sends stable retry identity and waits at least 500ms before another transaction per account", () => {
  let admissionAttempts = 0;
  let latestTransactionId = null;
  const runner = createRunner({
    respond(method, url) {
      if (method === "POST") {
        if (url.endsWith("/deposits") && admissionAttempts++ === 0) return { status: 409 };
        latestTransactionId = `transaction-${admissionAttempts}`;
        return { status: 200, body: JSON.stringify({ transactionId: latestTransactionId }) };
      }
      if (url.includes("/journals/")) return { status: 200, body: JSON.stringify({
        id: url.split("/").at(-1), accountId: accounts[0],
        lines: [{ account: "synthetic-cash", amount: 1.25 }, { account: "deposit-liability", amount: -1.25 }],
      }) };
      return { status: 200, body: JSON.stringify({
        accountId: accounts[0], transactions: [{ transactionId: latestTransactionId }],
      }) };
    },
  });
  const data = runner.setup();
  runner.iteration(data);
  runner.setIteration(1);
  runner.iteration(data);
  const deposits = runner.calls.filter((call) => call.url.endsWith("/deposits"));
  assert.equal(deposits.length, 3);
  assert.equal(deposits[0].params.headers["Idempotency-Key"], deposits[1].params.headers["Idempotency-Key"]);
  assert.equal(deposits[0].body, deposits[1].body);
  assert.ok(deposits[2].at - deposits[1].at >= 500);
  assert.ok(deposits.every((call) => call.params.headers.Authorization === "Bearer " + token("teller", 1_800_003_600)));
  assert.ok(runner.checks.every((result) => result.passed));
});

test("EOD remains an accepted-and-persisted audit-job journey with auth and observer traffic separated", () => {
  const runner = createRunner({ workload: "eod" });
  const data = runner.setup();
  runner.iteration(data);
  assert.equal(runner.calls.filter((call) => call.url.endsWith("/api/ops/eod")).length, 1);
  assert.equal(runner.calls.filter((call) => call.url.endsWith("/api/ops/eod/job")).length, 1);
  assert.equal(runner.calls[0].params.headers.Authorization, "Bearer " + data.operationsToken);
  assert.ok(runner.metrics.some((metric) => metric.name === "loadtest_observer_requests"));
  assert.ok(runner.checks.every((result) => result.passed));
});

test("business failure is a failed check covered by native exit thresholds", () => {
  const runner = createRunner({
    respond(method, url) {
      if (method === "POST") return { status: 200, body: JSON.stringify({ transactionId: "transaction" }) };
      if (url.includes("/journals/")) return { status: 200, body: JSON.stringify({
        id: "wrong-transaction", accountId: accounts[0], lines: [],
      }) };
      return { status: 200, body: JSON.stringify({ accountId: accounts[0], transactions: [] }) };
    },
  });
  runner.iteration(runner.setup());
  assert.deepEqual(runner.checks, [{
    name: "banking journey reached its business completion evidence",
    passed: false,
  }]);
  assert.ok(runner.metrics.some((metric) => metric.name === "loadtest_business_failures"));
  assert.deepEqual(Array.from(runner.options.thresholds.loadtest_business_failures), ["count==0"]);
  assert.deepEqual(Array.from(runner.options.thresholds.dropped_iterations), ["count==0"]);
});

test("preflight requires role, audience, tenant and enough lifetime for the full selected profile", () => {
  const runner = createRunner({ profile: "stepped", tokenLifetimeSeconds: 950 });
  assert.throws(() => runner.setup(), /does not cover this stepped run/);
  assert.throws(() => createRunner({ endpoint: "http://example.com:18081" }), /allowlisted local endpoint/);
  for (const tokenClaims of [
    { iss: "http://elsewhere/realms/demobank" }, { tenant_id: "harborcu" },
    { aud: ["other-api"] }, { roles: ["customer"] }, { sub: "" }, { nbf: 1_800_000_001 },
  ]) {
    assert.throws(() => createRunner({ tokenClaims }).setup(), /does not cover this smoke run/);
  }
});

test("fast successful journeys never exceed two distinct deposits per second on their account", () => {
  const runner = createRunner();
  const data = runner.setup();
  for (let iteration = 0; iteration < 6; iteration++) runner.iteration(data);
  const admissions = runner.calls.filter((call) => call.url.endsWith("/deposits"));
  assert.equal(admissions.length, 6);
  assert.equal(new Set(admissions.map((call) => call.params.headers["Idempotency-Key"])).size, 6);
  for (let index = 1; index < admissions.length; index++) {
    assert.ok(admissions[index].at - admissions[index - 1].at >= 500);
  }
});

test("invalid direct CLI amounts are refused before any request", () => {
  for (const amount of ["0", "1001", "1.001", "NaN", "-1"]) {
    assert.throws(() => createRunner({ amount }), /LOADTEST_AMOUNT/);
  }
});
