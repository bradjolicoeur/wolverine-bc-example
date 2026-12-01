// @vitest-environment jsdom
import { act, cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { App } from "./App";

const partyId = "11111111-1111-1111-1111-111111111111";
const productId = "22222222-2222-2222-2222-222222222222";
const accountId = "33333333-3333-3333-3333-333333333333";
const transactionId = "44444444-4444-4444-4444-444444444444";
const statementId = "55555555-5555-5555-5555-555555555555";
const eodJobId = "77777777-7777-7777-7777-777777777777";
type Mutation = { path: string; body: string; key: string | undefined; csrf: string | undefined };

let mutations: Mutation[];
let reply: () => Response | Promise<Response>;
let roles: string[];
let sessionResponse: Response | null;
let transactionObserved: boolean;
let accountList: unknown[];
let transactionReadDelay: number;
let transactionReadCount: number;
let failBalanceRead: boolean;
let statementListItems: unknown[];
let statementListFresh: boolean;
let statementArtifactResponse: () => Response | Promise<Response>;
let observedTransactions: { transactionId: string; amount: number }[] | null;
let failTransactionRead: boolean;
let browseResponse: (path: string) => Response | Promise<Response>;

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((yes, no) => { resolve = yes; reject = no; });
  return { promise, resolve, reject };
}

function restoreStatementRequest() {
  const request = {
    operation: "issue-statement", path: "/bff/finance/statements",
    body: { statementId, accountId, periodStart: "2026-10-01", periodEnd: "2026-10-31" },
    key: "statement-A-key", outcomeUnknown: false, acceptedId: statementId,
  };
  sessionStorage.setItem("core-banking-portal.pending.demobank", JSON.stringify(request));
  sessionStorage.setItem("core-banking-portal.operations.demobank", JSON.stringify({
    period: "2026-10", periodId: "period-2026-10", closed: true,
    statementId, accountId, statementAccepted: true, statementRequestKey: request.key,
  }));
  return request;
}

async function submitUnknownDraft(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole("button", { name: "Products" }));
  await user.type(screen.getByLabelText("Product name"), "SYNTHETIC Draft B");
  await user.selectOptions(screen.getByLabelText("Product type"), "Savings");
  await user.type(screen.getByLabelText("Friendly code"), "DRAFT-B");
  await user.click(screen.getByRole("button", { name: "Create product draft" }));
  await screen.findByText("Write outcome unresolved");
  return sessionStorage.getItem("core-banking-portal.pending.demobank");
}

const party = {
  partyId,
  displayName: "SYNTHETIC Ada Example",
  maskedReference: "•••• 1234",
  eligibility: "Eligible",
  locality: { city: "Exampleville", country: "US" },
};

const account = {
  accountId,
  partyId,
  accountReference: "DEMO-000042",
  referenceStatus: "Available",
  status: "Open",
  currency: "USD",
  productId,
  productVersion: 1,
  product: { name: "Everyday Savings", productType: "Savings", friendlyCode: "SAVE", labelStatus: "Resolved" },
};

const product = {
  productId,
  productVersion: 1,
  name: "Everyday Savings",
  productType: "Savings",
  friendlyCode: "SAVE",
  published: true,
  terms: { effectiveFrom: "2026-01-01", currency: "USD", annualInterestRate: 0.02 },
};

const page = <T,>(items: T[]) => ({
  items, page: 1, pageSize: 100, totalItems: items.length, hasNextPage: false,
  freshness: { kind: "transactional", isFresh: true },
});

function defaultStatementArtifact() {
  return {
    tenantId: "demobank", statementId, accountId, productId, productVersion: 1,
    currency: "USD", periodStart: "2026-10-01", periodEnd: "2026-10-31",
    currentRevision: 2, statementProjectionPosition: 20, statementProjectionWatermark: 20,
    eventStorePosition: 21, projectionTargetPosition: 21, isFresh: true,
    balanceStatus: "Available",
    revisions: [
      { revision: 1, currency: "USD", periodStart: "2026-10-01", periodEnd: "2026-10-31", balanceStatus: "Unavailable", balances: null, lines: [] },
      { revision: 2, currency: "USD", periodStart: "2026-10-01", periodEnd: "2026-10-31", balanceStatus: "Available", balances: { openingBalance: 0, closingBalance: 0, calculationVersion: 1 }, lines: [] },
    ],
  };
}

function headers(init?: RequestInit): Record<string, string> {
  return Object.fromEntries(new Headers(init?.headers).entries());
}

beforeEach(() => {
  sessionStorage.clear();
  mutations = [];
  roles = ["teller", "ops"];
  sessionResponse = null;
  transactionObserved = false;
  observedTransactions = null;
  failTransactionRead = false;
  browseResponse = () => json(page([{
    account, party,
    balance: { currentBalance: 500, currency: "USD", status: "Open", streamVersion: 2, projectionPosition: 17 },
  }]));
  accountList = [account];
  transactionReadDelay = 0;
  transactionReadCount = 0;
  failBalanceRead = false;
  statementListItems = [{
    accountId, statementId, periodStart: "2026-10-01", periodEnd: "2026-10-31",
    revision: 2, balanceStatus: "Available", statementProjectionPosition: 20,
  }];
  statementListFresh = true;
  statementArtifactResponse = () => json(defaultStatementArtifact());
  reply = () => json({ error: "The synthetic request was rejected." }, 400);
  vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input);
    if (path === "/bff/session") return sessionResponse ?? json({
      user: "fixture-staff", bank: "Demo Bank", tenantId: "demobank",
      role: roles.includes("ops") ? "ops" : roles[0], roles, csrfToken: "test-csrf",
      capabilities: { monthEnd: false },
    });
    if (init?.method === "POST") {
      mutations.push({
        path,
        body: init.body as string,
        key: headers(init)["idempotency-key"],
        csrf: headers(init)["x-csrf-token"],
      });
      if (path === "/bff/ops/eod") return json({ jobId: eodJobId, accepted: true }, 202);
      if (path === "/bff/products") return json({ productId, productVersion: 0, status: 201 }, 201);
      if (path === `/bff/products/${productId}/versions`) return json({ productId, productVersion: 1, status: 201 }, 201);
      if (path === `/bff/products/${productId}/versions/1/publish`) return json({ productId, productVersion: 1, status: 200 });
      return reply();
    }
    if (path.startsWith("/bff/parties?")) return json(page([party]));
    if (path.startsWith("/bff/accounts?")) return browseResponse(path);
    if (path.startsWith(`/bff/parties/${partyId}/accounts`)) return json(page(accountList));
    if (path.startsWith("/bff/products?")) return json([product]);
    if (path.startsWith("/bff/products/catalog?")) return json(page([{
      productId, name: product.name, productType: product.productType, friendlyCode: product.friendlyCode,
      status: "Published",
      versions: [{ productVersion: 1, published: true, effectiveFrom: "2026-01-01", currency: "USD", annualInterestRate: 0.02 }],
      latestPublishedVersion: 1, hasDraftVersions: false,
    }]));
    if (path === `/bff/ops/eod/${eodJobId}`) return json({ jobId: eodJobId, accepted: true });
    if (path === "/bff/finance/periods/period-2026-10") return json({
      periodId: "period-2026-10", periodStart: "2026-10-01", periodEnd: "2026-10-31", closedAt: "2026-11-06",
    });
    const readAccountId = path.match(/^\/bff\/accounts\/([^/]+)(?:\/(?:balance|transactions))?$/)?.[1];
    if (readAccountId && path === `/bff/accounts/${readAccountId}`) return json({
      id: readAccountId, openingAmount: 500, currency: "USD", status: "Open",
      terms: { annualInterestRate: 0.02 }, businessDate: "2026-10-01",
    });
    if (readAccountId && path === `/bff/accounts/${readAccountId}/balance`) return failBalanceRead
      ? json({ error: "Balance read unavailable." }, 503)
      : json({
        accountId: readAccountId, currency: "USD", status: "Open", currentBalance: 500, heldAmount: 0,
        availableBalance: 500, streamVersion: 2, projectionPosition: 17,
      });
    if (readAccountId && path === `/bff/accounts/${readAccountId}/transactions`) {
      if (failTransactionRead) return json({ error: "Transaction projection unavailable." }, 503);
      const readNumber = transactionReadCount++;
      const observed = transactionObserved && readNumber >= transactionReadDelay;
      return json({
      accountId: readAccountId,
      transactions: observedTransactions ?? (observed ? [{
        transactionId, sourceEventId: "66666666-6666-6666-6666-666666666666",
        transactionType: "Deposit", amount: 25, currency: "USD", businessDate: "2026-11-03",
      }] : []),
      streamVersion: observed ? 2 : 1,
      projectionPosition: 17,
      });
    }
    if (path === `/bff/finance/accounts/${accountId}/statements?page=1&pageSize=100`) return json({
      ...page(statementListItems),
      freshness: { kind: "async", isFresh: statementListFresh, projectionPosition: 20, targetPosition: 20 },
    });
    if (path === `/bff/finance/accounts/${accountId}/statements/${statementId}`) return statementArtifactResponse();
    return json({});
  }));
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

describe("account browser", () => {
  it.each(["teller", "customer-service", "ops", "auditor"])("lets %s browse and drill down without a name search or writes", async (role) => {
    roles = [role];
    observedTransactions = [{ transactionId, amount: 25 }];
    const user = userEvent.setup();
    render(<App />);
    await user.click(await screen.findByRole("button", { name: "Accounts" }));
    const table = await screen.findByRole("table", { name: "Accounts in Demo Bank" });
    expect(within(table).getByText(party.displayName)).toBeTruthy();
    expect(within(table).getByText("$500.00")).toBeTruthy();
    expect(within(table).getByText(account.accountReference)).toBeTruthy();
    await user.click(within(table).getByRole("button", { name: `View account ${account.accountReference}` }));
    await screen.findByRole("heading", { name: "Observed account transactions" });
    expect(screen.getByRole("heading", { name: party.displayName })).toBeTruthy();
    expect(screen.getByRole("table", { name: "Transactions returned by Accounts" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Confirm deposit" })).toBeNull();
    await user.click(screen.getByRole("button", { name: "Back to accounts" }));
    expect(screen.getByRole("table", { name: "Accounts in Demo Bank" })).toBeTruthy();
    expect(vi.mocked(fetch).mock.calls.some(([path]) => String(path).startsWith("/bff/parties?"))).toBe(false);
    expect(mutations).toEqual([]);
  });

  it("pages and refreshes bounded results and reports missing projections without a zero balance", async () => {
    const paths: string[] = [];
    browseResponse = (path) => {
      paths.push(path);
      return json({ ...page(path.includes("page=2") ? [] : [{ account, party, balance: null }]),
        page: path.includes("page=2") ? 2 : 1, totalItems: 21, hasNextPage: !path.includes("page=2") });
    };
    const user = userEvent.setup();
    render(<App />);
    await user.click(await screen.findByRole("button", { name: "Accounts" }));
    await screen.findByText("Balance not observed");
    expect(screen.queryByText("$0.00")).toBeNull();
    await user.click(screen.getByRole("button", { name: "Next accounts" }));
    await screen.findByText(/No accounts are visible on this page/);
    await user.click(screen.getByRole("button", { name: "Previous accounts" }));
    await screen.findByText("Balance not observed");
    await user.click(screen.getByRole("button", { name: "Refresh accounts" }));
    await screen.findByText("Balance not observed");
    expect(paths).toEqual([
      "/bff/accounts?page=1&pageSize=20", "/bff/accounts?page=2&pageSize=20",
      "/bff/accounts?page=1&pageSize=20", "/bff/accounts?page=1&pageSize=20",
    ]);
  });

  it("shows failed reads explicitly and permits refresh instead of fabricating customer names", async () => {
    browseResponse = () => json({ error: "Party summary unavailable." }, 503);
    const user = userEvent.setup();
    render(<App />);
    await user.click(await screen.findByRole("button", { name: "Accounts" }));
    expect((await screen.findByRole("alert")).textContent).toContain("Party summary unavailable");
    expect(screen.queryByRole("table")).toBeNull();
    browseResponse = () => json(page([]));
    await user.click(screen.getByRole("button", { name: "Refresh accounts" }));
    await screen.findByText(/No accounts are visible/);
  });

  it("ignores an older page response after navigation starts another browse", async () => {
    const old = deferred<Response>();
    browseResponse = () => old.promise;
    const user = userEvent.setup();
    render(<App />);
    await user.click(await screen.findByRole("button", { name: "Accounts" }));
    await screen.findByText("Loading this bank's accounts...");
    await user.click(screen.getByRole("button", { name: "Tasks" }));
    browseResponse = () => json(page([]));
    await user.click(screen.getByRole("button", { name: "Accounts" }));
    await screen.findByText(/No accounts are visible/);
    await act(async () => old.resolve(json(page([{ account, party, balance: null }]))));
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("does not restore stale detail evidence after going back and starting a newer detail read", async () => {
    const old = deferred<Response>();
    const original = vi.mocked(fetch).getMockImplementation()!;
    let deferBalance = true;
    vi.mocked(fetch).mockImplementation((input, init) => {
      if (String(input) === `/bff/accounts/${accountId}/balance` && deferBalance) return old.promise;
      return original(input, init);
    });
    const user = userEvent.setup();
    render(<App />);
    await user.click(await screen.findByRole("button", { name: "Accounts" }));
    await user.click(await screen.findByRole("button", { name: `View account ${account.accountReference}` }));
    await screen.findByText("Loading account details and observed transactions...");
    await user.click(screen.getByRole("button", { name: "Back to accounts" }));
    deferBalance = false;
    await user.click(screen.getByRole("button", { name: `View account ${account.accountReference}` }));
    await screen.findByRole("heading", { name: "Observed account transactions" });
    await act(async () => old.resolve(json({
      accountId, currentBalance: 9999, availableBalance: 9999, currency: "USD", status: "Open",
    })));
    expect(screen.queryByText("$9,999.00")).toBeNull();
  });

  it("discards the prior bank's browse data and ignores its pending response after sign-in changes", async () => {
    const old = deferred<Response>();
    browseResponse = () => old.promise;
    const user = userEvent.setup();
    const prior = render(<App />);
    await user.click(await screen.findByRole("button", { name: "Accounts" }));
    await screen.findByText("Loading this bank's accounts...");
    prior.unmount();
    sessionResponse = json({
      user: "fixture-auditor", bank: "Harbor Credit Union", tenantId: "harborcu",
      role: "auditor", roles: ["auditor"], csrfToken: "harbor-csrf",
    });
    browseResponse = () => json(page([]));
    render(<App />);
    await user.click(await screen.findByRole("button", { name: "Accounts" }));
    await screen.findByText(/No accounts are visible/);
    await act(async () => old.resolve(json(page([{ account, party, balance: null }]))));
    expect(screen.queryByText(party.displayName)).toBeNull();
    expect(screen.queryByRole("table", { name: "Accounts in Demo Bank" })).toBeNull();
    expect(mutations).toEqual([]);
  });
});

async function openTask(name: string) {
  const user = userEvent.setup();
  render(<App />);
  await screen.findByText("fixture-staff");
  await user.click(screen.getByRole("button", { name }));
  return user;
}

async function findCustomer(user: ReturnType<typeof userEvent.setup>) {
  await user.type(screen.getByLabelText("Customer name"), "Ada");
  await user.click(screen.getByRole("button", { name: "Search" }));
  await user.click(await screen.findByRole("button", { name: /SYNTHETIC Ada Example/ }));
}

async function reviewMovement(user: ReturnType<typeof userEvent.setup>, amount: string, operation = "deposit") {
  const field = screen.getByLabelText(/Amount \(USD\)/);
  await user.clear(field);
  await user.type(field, amount);
  await user.click(screen.getByRole("button", { name: `Review ${operation}` }));
}

async function openOperationsWithAcceptedStatement() {
  roles = ["ops"];
  sessionStorage.setItem("core-banking-portal.operations.demobank", JSON.stringify({
    period: "2026-10",
    periodId: "period-2026-10",
    closed: true,
    statementId,
    statementAccepted: true,
    statementObserved: true,
    statementRevision: 1,
    accountId,
  }));
  const user = await openTask("Month-end");
  await user.click(screen.getByRole("button", { name: "Reconcile accepted statement ID" }));
  return user;
}

describe("task-based Portal flows", () => {
  it("onboards an ordinary customer name and unbranded reference through review and confirmation", async () => {
    reply = () => json({ partyId, onboardingCaseId: productId }, 201);
    const user = await openTask("Onboard");
    const name = screen.getByLabelText("Customer name") as HTMLInputElement;
    const reference = screen.getByLabelText(/^Document reference/) as HTMLInputElement;
    expect(name.required).toBe(true);
    expect(name.maxLength).toBe(128);
    expect(reference.required).toBe(true);
    expect(reference.maxLength).toBe(128);
    await user.type(name, "Ada O'Connor");
    await user.type(reference, "REF-001");
    expect(name.checkValidity()).toBe(true);
    expect(reference.checkValidity()).toBe(true);
    await user.click(screen.getByRole("button", { name: "Review customer" }));
    expect(mutations).toHaveLength(0);
    await user.click(screen.getByRole("button", { name: "Confirm & onboard" }));
    await waitFor(() => expect(mutations).toHaveLength(1));
    expect(mutations[0].path).toBe("/bff/party/onboard");
    expect(JSON.parse(mutations[0].body)).toEqual({ syntheticName: "Ada O'Connor", syntheticDocument: "REF-001" });
    expect(mutations[0].csrf).toBe("test-csrf");
    expect(mutations[0].key).toBeTruthy();
  });

  it("keeps onboarding names and references required", async () => {
    const user = await openTask("Onboard");
    await user.click(screen.getByRole("button", { name: "Review customer" }));
    expect((screen.getByLabelText("Customer name") as HTMLInputElement).checkValidity()).toBe(false);
    expect((screen.getByLabelText(/^Document reference/) as HTMLInputElement).checkValidity()).toBe(false);
    expect(screen.queryByRole("button", { name: "Confirm & onboard" })).toBeNull();
    expect(mutations).toHaveLength(0);
  });

  it("prepares a product through returned IDs and selects it only after the effective-date read", async () => {
    const user = await openTask("Products");
    await user.type(screen.getByLabelText("Product name"), "SYNTHETIC Study Savings");
    await user.selectOptions(screen.getByLabelText("Product type"), "Savings");
    await user.type(screen.getByLabelText("Friendly code"), "study-save");
    await user.click(screen.getByRole("button", { name: "Create product draft" }));

    await screen.findByText(/Draft accepted for the returned product identity/);
    expect(mutations[0].path).toBe("/bff/products");
    expect(JSON.parse(mutations[0].body)).toEqual({
      name: "SYNTHETIC Study Savings",
      productType: "Savings",
      friendlyCode: "STUDY-SAVE",
    });
    expect(mutations[0].key).toBeTruthy();
    expect(mutations.every((mutation) => mutation.csrf === "test-csrf")).toBe(true);

    await user.clear(screen.getByLabelText("Effective from"));
    await user.type(screen.getByLabelText("Effective from"), "2026-01-01");
    await user.selectOptions(screen.getByLabelText("Currency"), "USD");
    await user.type(screen.getByLabelText("Annual interest rate"), "0.025");
    await user.selectOptions(screen.getByLabelText("Day-count convention"), "Actual365");
    await user.selectOptions(screen.getByLabelText("Rounding policy"), "ToEven");
    await user.click(screen.getByRole("button", { name: "Define terms and create version" }));
    await screen.findByText(/Products API defined version 1/);

    await user.click(screen.getByRole("button", { name: "Publish version 1" }));
    await screen.findByText(/Published version is present in the effective-date list and selected for account opening/, { selector: "p.success" });
    expect(mutations).toHaveLength(3);
    expect(mutations[1].path).toBe(`/bff/products/${productId}/versions`);
    expect(JSON.parse(mutations[1].body)).toMatchObject({
      effectiveFrom: "2026-01-01",
      currency: "USD",
      annualInterestRate: 0.025,
      feeRules: [],
      dayCountConvention: "Actual365",
      roundingPolicy: "ToEven",
    });
    expect(mutations[2].path).toBe(`/bff/products/${productId}/versions/1/publish`);
    expect(mutations.slice(1).every((mutation) => mutation.key === undefined)).toBe(true);

    await user.click(screen.getByRole("button", { name: "Select for account opening" }));
    expect(screen.getByText(/selected for account opening; the Account API will revalidate/)).toBeTruthy();
  });

  it("uses the signed role and fresh CSRF token, and blocks writes for an auditor", async () => {
    roles = ["auditor"];
    const user = await openTask("Tasks");
    expect(screen.getByText("Demo Bank")).toBeTruthy();
    expect(screen.getByText("Signed in as auditor")).toBeTruthy();
    const signOut = screen.getByRole("button", { name: "Sign out" });
    const form = signOut.closest("form")!;
    expect(form.method).toBe("post");
    expect(form.getAttribute("action")).toBe("/auth/logout");
    expect((form.elements.namedItem("__RequestVerificationToken") as HTMLInputElement).value).toBe("test-csrf");
    await user.click(screen.getByRole("button", { name: "Open account" }));
    expect(screen.getByText(/This task is not available to your signed-in role/)).toBeTruthy();
    expect(mutations).toHaveLength(0);
  });

  it("clears stale cross-bank selections and denies Operations navigation to a teller", async () => {
    roles = ["teller"];
    sessionStorage.setItem("core-banking-portal.identity", "harborcu|fixture-staff|teller");
    for (const key of ["partyId", "onboardingCaseId", "productId", "productVersion", "accountId", "financeAccountId"]) {
      sessionStorage.setItem(`core-banking-portal.${key}`, "stale-harbor-reference");
    }

    const user = await openTask("Tasks");
    expect(screen.getByText("Demo Bank")).toBeTruthy();
    expect(screen.getByText("Signed in as teller")).toBeTruthy();
    for (const key of ["partyId", "onboardingCaseId", "productId", "productVersion", "accountId", "financeAccountId"]) {
      expect(sessionStorage.getItem(`core-banking-portal.${key}`)).toBeNull();
    }

    await user.click(screen.getByRole("button", { name: "Month-end" }));
    expect(screen.getByText(/This task is not available to your signed-in role/)).toBeTruthy();
    expect(mutations).toHaveLength(0);
  });

  it("lets customer-service find customers and accounts without teller writes", async () => {
    roles = ["customer-service"];
    const user = await openTask("Tasks");
    const lookupCard = screen.getByRole("heading", { name: "Customer/account lookup" }).closest("section")!;
    expect(within(lookupCard).getByText("Teller or customer-service")).toBeTruthy();
    await user.click(within(lookupCard).getByRole("button", { name: "Open task" }));
    await findCustomer(user);

    expect(await screen.findByRole("combobox", { name: "2 · Choose an account" })).toBeTruthy();
    expect(screen.getByRole("option", { name: /Everyday Savings.*DEMO-000042/ })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Review account opening" })).toBeNull();
    expect(screen.getByRole("button", { name: "Customer lookup" })).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Transactions" }));
    expect(screen.getByText("Teller", { exact: true })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Review deposit" })).toBeNull();
    expect(mutations).toHaveLength(0);
  });

  it("preserves an unresolved write across an expired session without replaying it on sign-in", async () => {
    const pending = {
      operation: "deposit",
      path: `/bff/accounts/${accountId}/deposits`,
      body: { accountId, amount: 25, currency: "USD", businessDate: "2026-11-06" },
      key: "retained-test-idempotency-key",
      outcomeUnknown: true,
    };
    const serializedPending = JSON.stringify(pending);
    sessionStorage.setItem("core-banking-portal.pending.demobank", serializedPending);
    sessionResponse = json({ error: "Session expired." }, 401);

    const expired = render(<App />);
    await screen.findByRole("heading", { name: "Sign in to your bank" });
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(serializedPending);
    expect(mutations).toHaveLength(0);

    expired.unmount();
    sessionResponse = null;
    const user = userEvent.setup();
    render(<App />);
    await screen.findByText("fixture-staff");
    await user.click(screen.getByRole("button", { name: "Transactions" }));
    expect(await screen.findByText("Write outcome unresolved")).toBeTruthy();
    expect(JSON.parse(sessionStorage.getItem("core-banking-portal.pending.demobank")!)).toEqual(pending);
    expect(mutations).toHaveLength(0);
  });

  it("finds customers by name and allows a reviewed zero-funded account opening", async () => {
    accountList = [];
    const user = await openTask("Open account");
    await findCustomer(user);
    expect(await screen.findByText(/No accounts are currently visible/)).toBeTruthy();
    await screen.findByRole("option", { name: /Everyday Savings/ });
    const amount = screen.getByLabelText(/Opening amount/);
    expect((amount as HTMLInputElement).value).toBe("500.00");
    await user.clear(amount);
    await user.type(amount, "0");
    await user.click(screen.getByRole("button", { name: "Review account opening" }));
    expect(screen.getByText("$0.00")).toBeTruthy();
    reply = () => json({ id: accountId, accountReference: "DEMO-000042" }, 201);
    await user.click(screen.getByRole("button", { name: "Confirm & open account" }));
    await screen.findByText("Account opening committed");
    expect(mutations).toHaveLength(1);
    expect(mutations[0].path).toBe("/bff/accounts");
    expect(JSON.parse(mutations[0].body)).toMatchObject({
      openingAmount: 0, partyId, productId, productVersion: 1,
    });
    expect(mutations[0].key).toBeTruthy();
  });

  it("isolates a previous bank's pending body/key and restores it only under that bank without replay", async () => {
      const saved = JSON.stringify({
        operation: "withdrawal", path: `/bff/accounts/${accountId}/withdrawals`,
        body: { amount: 25, currency: "CAD", businessDate: "2026-11-06" },
        key: "harbor-private-pending-key", outcomeUnknown: true,
      });
      sessionStorage.setItem("core-banking-portal.pending.harborcu", saved);
      sessionStorage.setItem("core-banking-portal.identity", "harborcu|fixture-staff|teller");
      const demo = render(<App />);
      await screen.findByText("fixture-staff");
      expect(screen.queryByText("Write outcome unresolved")).toBeNull();
      expect(screen.queryByText(/harbor-private-pending-key/)).toBeNull();
      expect(sessionStorage.getItem("core-banking-portal.pending.harborcu")).toBe(saved);
      demo.unmount();
      sessionResponse = json({
        user: "fixture-staff", bank: "Harbor Credit Union", tenantId: "harborcu",
        role: "teller", roles: ["teller"], csrfToken: "harbor-csrf",
      });
      render(<App />);
      await screen.findByText("Harbor Credit Union");
      await screen.findByText("Write outcome unresolved");
      expect(sessionStorage.getItem("core-banking-portal.pending.harborcu")).toBe(saved);
      expect(mutations).toHaveLength(0);
  });

  it("posts a reviewed movement once and reconciles the exact returned transaction ID", async () => {
    transactionReadDelay = 2;
    failBalanceRead = true;
    const user = await openTask("Transactions");
    await findCustomer(user);
    await user.selectOptions(await screen.findByLabelText("2 · Choose an account"), accountId);
    await screen.findByText(/Available balance/);
    await screen.findByText(/Balance read unresolved:/);
    expect(screen.queryByText(/Account list is stale or unavailable/)).toBeNull();
    await user.type(screen.getByLabelText(/Amount \(USD\)/), "25");
    await user.click(screen.getByRole("button", { name: "Review deposit" }));
    expect(screen.getByText(/Deposit · \$25\.00/)).toBeTruthy();
    reply = () => {
      transactionObserved = true;
      return json({ transactionId }, 201);
    };
    await user.click(screen.getByRole("button", { name: "Confirm deposit" }));
    expect(await screen.findByText(/Transaction is not observed yet/)).toBeTruthy();
    expect(await screen.findByText(new RegExp(`Transaction ${transactionId} was observed`))).toBeTruthy();
    expect(screen.queryByText(/Transaction is not observed yet/)).toBeNull();
    expect(screen.getByText(/Balance read unresolved:/)).toBeTruthy();
    expect(screen.queryByText(/Account list is stale or unavailable/)).toBeNull();
    expect(mutations).toHaveLength(1);
    expect(mutations[0].path).toBe(`/bff/accounts/${accountId}/deposits`);
    expect(JSON.parse(mutations[0].body)).toMatchObject({ amount: 25, currency: "USD" });
    expect(mutations[0].key).toBeTruthy();
    expect(screen.getByText(/Projection position 17; account stream version 2/)).toBeTruthy();
  });

  it("marks the statement observed only after the listed ID and fresh revision artifact match", async () => {
    await openOperationsWithAcceptedStatement();

    expect(await screen.findByText(/Statement list and revision 2 artifact observed/)).toBeTruthy();
    const saved = JSON.parse(sessionStorage.getItem("core-banking-portal.operations.demobank")!);
    expect(saved.statementObserved).toBe(true);
    expect(saved.statementRevision).toBe(2);
    expect(saved.statementListedRevision).toBe(2);
  });

  it.each([
    ["artifact failure", () => { statementArtifactResponse = () => json({ error: "Artifact unavailable." }, 503); }],
    ["stale artifact", () => { statementArtifactResponse = () => json({ ...defaultStatementArtifact(), isFresh: false }); }],
    ["wrong artifact ID", () => { statementArtifactResponse = () => json({ ...defaultStatementArtifact(), statementId: "not-the-requested-id" }); }],
    ["wrong artifact revision", () => { statementArtifactResponse = () => json({ ...defaultStatementArtifact(), currentRevision: 1 }); }],
    ["stale statement list", () => { statementListFresh = false; }],
  ])("keeps statement observation unresolved after %s", async (_label, arrange) => {
    arrange();
    await openOperationsWithAcceptedStatement();

    expect(screen.queryByText(/Statement list and revision 2 artifact observed/)).toBeNull();
    if (statementListFresh) {
      expect(await screen.findByText(/Statement list reports revision 2; artifact observation remains unresolved/)).toBeTruthy();
    } else {
      expect(await screen.findByText(/Statement ID is present in the period list, but that list is stale/)).toBeTruthy();
      expect(await screen.findByText(/Period list reports revision 2 but is stale; artifact observation remains unresolved/)).toBeTruthy();
    }
    expect(mutations).toHaveLength(0);
  });

  it("retains the original body and key after an uncertain network outcome", async () => {
    const user = await openTask("Transactions");
    await findCustomer(user);
    await user.selectOptions(await screen.findByLabelText("2 · Choose an account"), accountId);
    await screen.findByText(/Available balance/);
    await user.type(screen.getByLabelText(/Amount \(USD\)/), "25");
    await user.click(screen.getByRole("button", { name: "Review deposit" }));
    reply = () => Promise.reject(new TypeError("Network unavailable"));
    await user.click(screen.getByRole("button", { name: "Confirm deposit" }));
    await screen.findByText("Write outcome unresolved");
    expect(mutations).toHaveLength(1);
    const first = mutations[0];
    reply = () => json({ transactionId }, 201);
    await user.click(screen.getByRole("button", { name: "Explicitly replay the unchanged request" }));
    await waitFor(() => expect(mutations).toHaveLength(2));
    expect(mutations[1]).toEqual(first);
  });

  it("blocks the exact list → replay → artifact → draft overlap before a second write can start", async () => {
    roles = ["ops", "teller"];
    restoreStatementRequest();
    const list = deferred<Response>();
    const artifact = deferred<Response>();
    const fetchOriginal = fetch;
    vi.stubGlobal("fetch", vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input).endsWith("/statements?page=1&pageSize=100")) return list.promise;
      return fetchOriginal(input, init);
    }));
    statementArtifactResponse = () => artifact.promise;
    const user = await openTask("Month-end");
    await user.click(screen.getByRole("button", { name: "Reconcile accepted statement ID" }));
    const replay = screen.getByRole("button", { name: "Explicitly replay the unchanged request" });
    expect((replay as HTMLButtonElement).disabled).toBe(true);
    await user.click(replay);
    expect(mutations).toHaveLength(0);
    await act(async () => list.resolve(json(page(statementListItems))));
    await screen.findByText(/Reading the selected immutable Finance statement artifact/);
    expect((replay as HTMLButtonElement).disabled).toBe(true);
    await user.click(screen.getByRole("button", { name: "Open account" }));
    await screen.findByText(/1 published product effective on/);
    await user.click(screen.getByRole("button", { name: "Products" }));
    expect((screen.getByRole("button", { name: "Create product draft" }) as HTMLButtonElement).disabled).toBe(true);
    await act(async () => artifact.resolve(json(defaultStatementArtifact())));
    await waitFor(() => expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBeNull());
    const base = fetch;
    vi.stubGlobal("fetch", vi.fn((input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === "/bff/products" && init?.method === "POST"
        ? Promise.reject(new TypeError("Draft B response lost"))
        : base(input, init)));
    const savedB = await submitUnknownDraft(user);
    expect(JSON.parse(savedB!)).toMatchObject({ operation: "product-draft", body: { name: "SYNTHETIC Draft B" }, outcomeUnknown: true });
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(savedB);
  });

  it.each(["success", "failure", "expired session"])(
    "does not replace a newer mounted draft B after an older replay A's late %s",
    async (completion) => {
      roles = ["ops", "teller"];
      restoreStatementRequest();
      const oldReplay = deferred<Response>();
      let replayCount = 0;
      const base = fetch;
      vi.stubGlobal("fetch", vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        if (String(input) === "/bff/finance/statements" && init?.method === "POST" && replayCount++ === 0)
          return oldReplay.promise;
        if (String(input) === "/bff/products" && init?.method === "POST")
          return Promise.reject(new TypeError("Draft B response lost"));
        return base(input, init);
      }));
      const user = await openTask("Month-end");
      await user.click(screen.getByRole("button", { name: "Explicitly replay the unchanged request" }));
      await user.click(screen.getByRole("button", { name: "Open account" }));
      await screen.findByText(/1 published product effective on/);
      await user.click(screen.getByRole("button", { name: "Products" }));
      expect((screen.getByRole("button", { name: "Create product draft" }) as HTMLButtonElement).disabled).toBe(true);
      cleanup();
      render(<App />);
      await screen.findByText("fixture-staff");
      await user.click(screen.getByRole("button", { name: "Month-end" }));
      await user.click(screen.getByRole("button", { name: "Reconcile accepted statement ID" }));
      await screen.findByText(/Statement list and revision 2 artifact observed/);
      const savedB = await submitUnknownDraft(user);
      await act(async () => {
        if (completion === "failure") oldReplay.reject(new TypeError("Old replay response lost"));
        else oldReplay.resolve(completion === "expired session" ? json({}, 401) : json({ statementId }, 202));
      });
      expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(savedB);
      expect(screen.getByText("fixture-staff")).toBeTruthy();
      expect(screen.getByText("Write outcome unresolved")).toBeTruthy();
      expect((screen.getByRole("button", { name: "Create product draft" }) as HTMLButtonElement).disabled).toBe(true);
    },
  );

  it.each(["success", "failure"])("ignores an unmounted initial write A's late %s after B is saved", async (completion) => {
    const oldWrite = deferred<Response>();
    const user = await openTask("Transactions");
    await findCustomer(user);
    await user.selectOptions(await screen.findByLabelText("2 · Choose an account"), accountId);
    await screen.findByText(/Available balance/);
    await reviewMovement(user, "25");
    reply = () => oldWrite.promise;
    await user.click(screen.getByRole("button", { name: "Confirm deposit" }));
    cleanup();
    transactionObserved = true;
    reply = () => json({ transactionId }, 201);
    render(<App />);
    await screen.findByText("fixture-staff");
    await user.click(screen.getByRole("button", { name: "Explicitly replay the unchanged request" }));
    await waitFor(() => expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBeNull());
    const base = fetch;
    vi.stubGlobal("fetch", vi.fn((input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === "/bff/products" && init?.method === "POST"
        ? Promise.reject(new TypeError("Draft B response lost"))
        : base(input, init)));
    const savedB = await submitUnknownDraft(user);
    await act(async () => {
      if (completion === "failure") oldWrite.reject(new TypeError("Old write response lost"));
      else oldWrite.resolve(json({ transactionId }, 201));
    });
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(savedB);
    expect(screen.getByText("Write outcome unresolved")).toBeTruthy();
  });

  it.each(["success", "failure"])("holds replay busy after an unrelated read's %s and retains the accepted ID across nested failed reads", async (readOutcome) => {
    sessionStorage.setItem("core-banking-portal.pending.demobank", JSON.stringify({
      operation: "withdrawal", path: `/bff/accounts/${accountId}/withdrawals`,
      body: { amount: 600, currency: "USD", businessDate: "2026-11-03" },
      key: "unknown-withdrawal", outcomeUnknown: true,
    }));
    const transactionRead = deferred<Response>();
    const base = fetch;
    vi.stubGlobal("fetch", vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === `/bff/accounts/${accountId}/transactions`) return transactionRead.promise;
      if (readOutcome === "failure" && String(input).startsWith("/bff/products?"))
        return Promise.resolve(json({ error: "Product read unavailable" }, 503));
      return base(input, init);
    }));
    reply = () => json({ transactionId }, 201);
    const user = await openTask("Transactions");
    await user.click(screen.getByRole("button", { name: "Explicitly replay the unchanged request" }));
    await user.click(screen.getByRole("button", { name: "Open account" }));
    await screen.findByText(readOutcome === "success" ? /1 published product effective on/ : /Product read unavailable/);
    await user.click(screen.getByRole("button", { name: "Products" }));
    expect((screen.getByRole("button", { name: "Explicitly replay the unchanged request" }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole("button", { name: "Create product draft" }) as HTMLButtonElement).disabled).toBe(true);
    await act(async () => transactionRead.resolve(json({ error: "Transaction unavailable" }, 503)));
    await waitFor(() => expect((screen.getByRole("button", { name: "Explicitly replay the unchanged request" }) as HTMLButtonElement).disabled).toBe(false));
    const saved = sessionStorage.getItem("core-banking-portal.pending.demobank");
    expect(JSON.parse(saved!)).toMatchObject({ acceptedId: transactionId, outcomeUnknown: true, key: "unknown-withdrawal" });
    reply = () => json({ error: "The transaction exceeds available funds." }, 422);
    await user.click(screen.getByRole("button", { name: "Explicitly replay the unchanged request" }));
    await screen.findByText(/Saved body and key are unchanged/);
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(saved);
  });

  it.each(["same account", "different account", "different operation"])(
    "isolates accepted A from unknown B on %s and reconciles only B's captured request",
    async (variant) => {
      const otherAccountId = "88888888-8888-8888-8888-888888888888";
      const secondTransactionId = "99999999-9999-9999-9999-999999999999";
      accountList = [account, { ...account, accountId: otherAccountId, accountReference: "DEMO-000043" }];
      const user = await openTask("Transactions");
      await findCustomer(user);
      await user.selectOptions(await screen.findByLabelText("2 · Choose an account"), accountId);
      await screen.findByText(/Available balance/);
      await reviewMovement(user, "25");
      observedTransactions = [{ transactionId, amount: 25 }];
      reply = () => json({ transactionId }, 201);
      await user.click(screen.getByRole("button", { name: "Confirm deposit" }));
      await screen.findByText(new RegExp(`Transaction ${transactionId} was observed`));
      expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBeNull();
      expect(screen.getByRole("button", { name: "Reconcile transaction read" })).toBeTruthy();

      if (variant === "different account") {
        await user.selectOptions(screen.getByLabelText("2 · Choose an account"), otherAccountId);
        await screen.findByText(/Available balance/);
      }
      const operation = variant === "different operation" ? "withdrawal" : "deposit";
      if (operation === "withdrawal") await user.selectOptions(screen.getByLabelText("Movement"), operation);
      await reviewMovement(user, "50", operation);
      reply = () => Promise.reject(new TypeError("B response lost after possible commit"));
      await user.click(screen.getByRole("button", { name: `Confirm ${operation}` }));
      await screen.findByText("Write outcome unresolved");
      const saved = sessionStorage.getItem("core-banking-portal.pending.demobank");
      const request = JSON.parse(saved!);
      expect(request).toMatchObject({
        operation, path: mutations[1].path, body: { amount: 50 }, key: mutations[1].key, outcomeUnknown: true,
      });
      expect(request.key).not.toBe(mutations[0].key);
      // The old A reconciliation action is gone rather than authorizing a reset of B.
      expect(screen.queryByRole("button", { name: "Reconcile transaction read" })).toBeNull();
      expect((screen.getByRole("button", { name: "Edit" }) as HTMLButtonElement).disabled).toBe(true);
      expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(saved);
      expect(mutations).toHaveLength(2);

      observedTransactions = [{ transactionId: secondTransactionId, amount: 50 }];
      reply = () => json({ transactionId: secondTransactionId }, 201);
      await user.click(screen.getByRole("button", { name: "Explicitly replay the unchanged request" }));
      await screen.findByText(new RegExp(`Transaction ${secondTransactionId} was observed`));
      expect(mutations[2]).toEqual(mutations[1]);
      expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBeNull();
    },
  );

  it("lets a first-attempt Accounts insufficient-funds rejection be corrected and reviewed", async () => {
    const user = await openTask("Transactions");
    await findCustomer(user);
    await user.selectOptions(await screen.findByLabelText("2 · Choose an account"), accountId);
    await screen.findByText(/Available balance/);
    await user.selectOptions(screen.getByLabelText("Movement"), "withdrawal");
    await reviewMovement(user, "600", "withdrawal");
    reply = () => json({ error: "The transaction exceeds available funds." }, 422);
    await user.click(screen.getByRole("button", { name: "Confirm withdrawal" }));
    await screen.findByText(/correct the details and review again/);
    expect(screen.queryByText("Write outcome unresolved")).toBeNull();
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBeNull();
    await user.click(screen.getByRole("button", { name: "Edit" }));
    await reviewMovement(user, "25", "withdrawal");
    expect(screen.getByText(/Withdrawal · \$25\.00/)).toBeTruthy();
    expect(mutations).toHaveLength(1);
  });

  it.each([
    ["known 422 after unknown", 422, "The transaction exceeds available funds.", true],
    ["unrecognized 422", 422, "Another validation or execution failure.", false],
    ["conflict", 409, "The transaction exceeds available funds.", false],
  ])("protects the body/key after %s", async (_label, status, error, previousUnknown) => {
    const user = await openTask("Transactions");
    await findCustomer(user);
    await user.selectOptions(await screen.findByLabelText("2 · Choose an account"), accountId);
    await screen.findByText(/Available balance/);
    await user.selectOptions(screen.getByLabelText("Movement"), "withdrawal");
    await reviewMovement(user, "600", "withdrawal");
    reply = previousUnknown
      ? () => Promise.reject(new TypeError("Response lost"))
      : () => json({ error }, status);
    await user.click(screen.getByRole("button", { name: "Confirm withdrawal" }));
    await screen.findByText("Write outcome unresolved");
    const saved = sessionStorage.getItem("core-banking-portal.pending.demobank");
    if (previousUnknown) {
      reply = () => json({ error }, status);
      await user.click(screen.getByRole("button", { name: "Explicitly replay the unchanged request" }));
      await screen.findByText(/Saved body and key are unchanged/);
      expect(mutations[1]).toEqual(mutations[0]);
    }
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(saved);
    expect((screen.getByRole("button", { name: "Edit" }) as HTMLButtonElement).disabled).toBe(true);
  });

  it.each(["key", "accepted ID", "path", "operation"])("does not let an old EOD read clear a pending request with a different %s", async (difference) => {
    roles = ["ops"];
    sessionStorage.setItem("core-banking-portal.operations.demobank", JSON.stringify({
      period: "2026-10", eodJobId, eodRequestKey: "original-eod-key",
    }));
    const pending = {
      operation: difference === "operation" ? "daily" : "eod",
      path: difference === "path" ? "/bff/another-path" : "/bff/ops/eod",
      body: { correlationId: "new-correlation" },
      key: difference === "key" ? "new-eod-key" : "original-eod-key",
      acceptedId: difference === "accepted ID" ? "new-job-id" : eodJobId,
      outcomeUnknown: true,
    };
    const saved = JSON.stringify(pending);
    sessionStorage.setItem("core-banking-portal.pending.demobank", saved);
    const user = await openTask("Month-end");
    await user.click(screen.getByRole("button", { name: "Refresh start record" }));
    await screen.findByText("EOD start record observed. This is not a day-completed status.");
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(saved);
    expect(mutations).toHaveLength(0);
  });

  it("keeps earlier uncertainty sticky after an accepted replay whose transaction is still unreadable", async () => {
    const user = await openTask("Transactions");
    await findCustomer(user);
    await user.selectOptions(await screen.findByLabelText("2 · Choose an account"), accountId);
    await screen.findByText(/Available balance/);
    await user.selectOptions(screen.getByLabelText("Movement"), "withdrawal");
    await reviewMovement(user, "600", "withdrawal");
    reply = () => Promise.reject(new TypeError("Initial response lost"));
    await user.click(screen.getByRole("button", { name: "Confirm withdrawal" }));
    await screen.findByText("Write outcome unresolved");
    failTransactionRead = true;
    reply = () => json({ transactionId }, 201);
    await user.click(screen.getByRole("button", { name: "Explicitly replay the unchanged request" }));
    await screen.findByText("Transaction read is unresolved. Keep the accepted ID and reconcile later.");
    const saved = sessionStorage.getItem("core-banking-portal.pending.demobank");
    expect(JSON.parse(saved!)).toMatchObject({ acceptedId: transactionId, outcomeUnknown: true, key: mutations[0].key });
    reply = () => json({ error: "The transaction exceeds available funds." }, 422);
    await user.click(screen.getByRole("button", { name: "Explicitly replay the unchanged request" }));
    await screen.findByText(/Saved body and key are unchanged/);
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(saved);
    expect(mutations[1]).toEqual(mutations[0]);
    expect(mutations[2]).toEqual(mutations[0]);
    failTransactionRead = false;
    observedTransactions = [{ transactionId, amount: 600 }];
    await user.click(screen.getByRole("button", { name: "Reconcile transaction read" }));
    await screen.findByText(new RegExp(`Transaction ${transactionId} was observed`));
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBeNull();
    expect(mutations).toHaveLength(3);
  });

  it("clears only the matching accepted EOD receipt", async () => {
    roles = ["ops"];
    sessionStorage.setItem("core-banking-portal.operations.demobank", JSON.stringify({
      period: "2026-10", eodJobId, eodRequestKey: "matching-key",
    }));
    sessionStorage.setItem("core-banking-portal.pending.demobank", JSON.stringify({
      operation: "eod", path: "/bff/ops/eod", body: { correlationId: "original" },
      key: "matching-key", acceptedId: eodJobId, outcomeUnknown: true,
    }));
    const user = await openTask("Month-end");
    await user.click(screen.getByRole("button", { name: "Refresh start record" }));
    await screen.findByText("EOD start record observed. This is not a day-completed status.");
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBeNull();
    expect(mutations).toHaveLength(0);
  });

  it("does not let a previous close observation clear the newer close's key", async () => {
    roles = ["ops"];
    sessionStorage.setItem("core-banking-portal.operations.demobank", JSON.stringify({
      period: "2026-10", periodId: "period-2026-10", closeAccepted: true, closeRequestKey: "old-close-key",
    }));
    const saved = JSON.stringify({
      operation: "close-period", path: "/bff/finance/periods/close",
      body: { periodId: "period-2026-10" }, acceptedId: "period-2026-10",
      key: "new-close-key", outcomeUnknown: true,
    });
    sessionStorage.setItem("core-banking-portal.pending.demobank", saved);
    const user = await openTask("Month-end");
    await user.click(screen.getByRole("button", { name: "Refresh closed-period read" }));
    await screen.findByText(/Finance confirms period period-2026-10 closed/);
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(saved);
    expect(mutations).toHaveLength(0);
  });

  it.each(["different key", "different account", "matching receipt"])("scopes statement reconciliation to the %s", async (variant) => {
    roles = ["ops"];
    sessionStorage.setItem("core-banking-portal.operations.demobank", JSON.stringify({
      period: "2026-10", statementId, accountId, statementAccepted: true, statementRequestKey: "original-key",
    }));
    const saved = JSON.stringify({
      operation: "issue-statement", path: "/bff/finance/statements",
      body: { statementId, accountId: variant === "different account" ? "other-account" : accountId },
      acceptedId: statementId, key: variant === "different key" ? "new-key" : "original-key", outcomeUnknown: true,
    });
    sessionStorage.setItem("core-banking-portal.pending.demobank", saved);
    const user = await openTask("Month-end");
    await user.click(screen.getByRole("button", { name: "Reconcile accepted statement ID" }));
    await screen.findByText(/Statement list and revision 2 artifact observed/);
    expect(sessionStorage.getItem("core-banking-portal.pending.demobank")).toBe(variant === "matching receipt" ? null : saved);
    expect(mutations).toHaveLength(0);
  });

  it("keeps unavailable statement balances distinct from a zero balance", async () => {
    roles = ["auditor"];
    const user = await openTask("Statements");
    await findCustomer(user);
    await user.selectOptions(await screen.findByLabelText("2 · Choose an account"), accountId);
    const statementChoice = await screen.findByLabelText("Issued statement period");
    await user.selectOptions(statementChoice, statementId);
    await screen.findAllByText("$0.00");
    expect(screen.getByText(/Finance deposit-liability ledger balance/)).toBeTruthy();
    const revision = screen.getByLabelText("Statement revision");
    await user.selectOptions(revision, "1");
    expect(await screen.findByText(/^Balances unavailable/)).toBeTruthy();
    expect(screen.queryAllByText("$0.00")).toHaveLength(0);
    expect(mutations).toHaveLength(0);
  });

  it("labels EOD as a start record and keeps the Development month-end capability unavailable", async () => {
    roles = ["ops"];
    const user = await openTask("Month-end");
    await user.click(screen.getByRole("button", { name: "Submit EOD start" }));
    expect(await screen.findByText(/EOD “Start recorded” is observed.*does not report a completed day/)).toBeTruthy();
    expect(screen.getByText(/Start record observed; day completion is not exposed/)).toBeTruthy();
    expect(screen.getByText(/Development-only capability is unavailable/)).toBeTruthy();
    expect((screen.getByRole("button", { name: "Run month-end capitalization" }) as HTMLButtonElement).disabled).toBe(true);
    expect(mutations).toHaveLength(1);
    expect(mutations[0].path).toBe("/bff/ops/eod");
    expect(mutations[0].key).toBeTruthy();
  });
});
