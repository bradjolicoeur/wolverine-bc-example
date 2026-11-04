import { useEffect, useState } from "react";

type Session = {
  user: string;
  bank: string;
  tenantId: string;
  role: string;
  roles: string[];
  csrfToken: string;
};

type PartyStatus = {
  partyId: string;
  onboardingCaseId: string;
  state: string;
  reasonCode?: string;
  lastUpdatedVersion: number;
  lastUpdatedPosition: number;
};

type ProductCommand = { productId: string; productVersion: number };
type ProductSummary = { productId: string; productVersion: number; name: string; terms: unknown };
type ProductDetail = {
  id: string;
  versions: { version: number; published: boolean; terms: { effectiveFrom: string; currency: string; annualInterestRate: number } }[];
};
type ProductCatalogItem = { productId: string; productVersion: number; name: string; published: boolean };
type OpenAccountRequest = {
  openingAmount: number;
  currency: string;
  partyId: string;
  productId: string;
  productVersion?: number;
  asOf: string;
};
type AccountDetail = { id: string; openingAmount: number; currency: string; status: string; businessDate?: string };
type AccountBalance = {
  accountId: string;
  currency: string;
  status: string;
  currentBalance: number;
  heldAmount: number;
  availableBalance: number;
  streamVersion: number;
  projectionPosition: number;
};
type AccountTransactions = { transactions: { transactionId: string }[]; streamVersion: number; projectionPosition: number };
type TrialBalance = {
  isCurrent: boolean;
  projectionPosition: number;
  projectionTargetPosition: number;
  lines: { currency: string; account: string; balance: number }[];
};
type Statement = {
  statementId: string;
  currentRevision: number;
  isFresh: boolean;
  statementProjectionPosition: number;
  projectionTargetPosition: number;
  revisions: unknown[];
};
type PendingParty = {
  body: { syntheticName: string; syntheticDocument: string };
  key: string;
  outcomeUnknown?: boolean;
};
type PendingProduct = { body: { name: string }; key: string; outcomeUnknown?: boolean };
type PendingAccount = { body: OpenAccountRequest; key: string; outcomeUnknown?: boolean };
type PendingDeposit = { body: { amount: number; currency: string; businessDate: string }; key: string; outcomeUnknown?: boolean };

const partyIdKey = "core-banking-portal.partyId";
const caseIdKey = "core-banking-portal.onboardingCaseId";
const productIdKey = "core-banking-portal.productId";
const productVersionKey = "core-banking-portal.productVersion";
const productTermsUnknownKey = "core-banking-portal.productTermsUnknown";
const accountIdKey = "core-banking-portal.accountId";

class ApiResponseError extends Error {
  constructor(readonly status: number, message: string) {
    super(message);
  }
}

async function readJson<T>(response: Response): Promise<T> {
  const text = await response.text();
  return text ? (JSON.parse(text) as T) : ({} as T);
}

function messageFor(response: Response, body: unknown): string {
  if (response.status === 401) return "Your bank session expired. Sign in again before continuing.";
  if (response.status === 403) return "This action is not permitted for your signed-in role or bank.";
  if (response.status === 404) return "The requested resource is not visible yet or was not found. Confirm the ID and refresh.";
  if (response.status === 409) return "The API rejected this conflict. Keep the original request and key unchanged while reconciling.";
  if (response.status === 202) return "Accepted/queued by the API; this does not confirm workflow completion.";
  if (typeof body === "object" && body !== null && "detail" in body && typeof body.detail === "string")
    return body.detail;
  if (typeof body === "object" && body !== null && "error" in body && typeof body.error === "string")
    return body.error;
  if (typeof body === "object" && body !== null && "errors" in body && typeof body.errors === "object" && body.errors !== null)
    return Object.entries(body.errors).map(([field, errors]) =>
      `${field}: ${Array.isArray(errors) ? errors.join(" ") : String(errors)}`).join(" ");
  if (typeof body === "object" && body !== null && "title" in body && typeof body.title === "string")
    return body.title;
  return `Request returned HTTP ${response.status}.`;
}

function rejectedBeforeExecution(error: unknown, pending: { outcomeUnknown?: boolean }): boolean {
  // These write routes use 400 for validation/preconditions, not execution failures.
  // A later rejection cannot settle an earlier lost response.
  return error instanceof ApiResponseError && error.status === 400 && !pending.outcomeUnknown;
}

function submissionMessage(error: unknown, rejected: boolean): string {
  return `${error instanceof Error ? error.message : "The outcome is unknown."} ${rejected
    ? "Request rejected before execution. Correct the inputs and submit a new request."
    : "Outcome unresolved. Retry only the unchanged request with the same idempotency key."}`;
}

function identifier(): string {
  return crypto.randomUUID();
}

function decimalToMinorUnits(value: string): bigint | null {
  const parts = value.match(/^(\d+)(?:\.(\d{1,2}))?$/);
  if (!parts) return null;
  return BigInt(parts[1]) * 100n + BigInt((parts[2] ?? "").padEnd(2, "0") || "0");
}

export function App() {
  const [session, setSession] = useState<Session | null>(null);
  const [authState, setAuthState] = useState<"loading" | "anonymous" | "staff" | "blocked">("loading");
  const [csrfToken, setCsrfToken] = useState("");
  const [notice, setNotice] = useState("");
  const [partyName, setPartyName] = useState("");
  const [partyDocument, setPartyDocument] = useState("");
  const [partyPending, setPartyPending] = useState<PendingParty | null>(null);
  const [partyStatus, setPartyStatus] = useState<PartyStatus | null>(null);
  const [partyMessage, setPartyMessage] = useState("");
  const [accountPartyId, setAccountPartyId] = useState(sessionStorage.getItem(partyIdKey) ?? "");
  const [accountProductId, setAccountProductId] = useState(sessionStorage.getItem(productIdKey) ?? "");
  const [accountProductVersion, setAccountProductVersion] = useState(sessionStorage.getItem(productVersionKey) ?? "");
  const [accountAsOf, setAccountAsOf] = useState("");
  const [openingAmount, setOpeningAmount] = useState("0.00");
  const [accountCurrency, setAccountCurrency] = useState("USD");
  const [accountId, setAccountId] = useState(sessionStorage.getItem(accountIdKey) ?? "");
  const [accountPending, setAccountPending] = useState<PendingAccount | null>(null);
  const [accountPrerequisitesConfirmed, setAccountPrerequisitesConfirmed] = useState(false);
  const [accountMessage, setAccountMessage] = useState("");
  const [accountDetail, setAccountDetail] = useState<AccountDetail | null>(null);
  const [accountBalance, setAccountBalance] = useState<AccountBalance | null>(null);
  const [accountTransactions, setAccountTransactions] = useState<AccountTransactions | null>(null);
  const [depositAmount, setDepositAmount] = useState("");
  const [depositDate, setDepositDate] = useState("");
  const [depositPending, setDepositPending] = useState<PendingDeposit | null>(null);
  const [depositTarget, setDepositTarget] = useState<{ accountId: string; transactionId: string } | null>(null);
  const [financeAccountId, setFinanceAccountId] = useState(sessionStorage.getItem(accountIdKey) ?? "");
  const [statementId, setStatementId] = useState("");
  const [trialBalance, setTrialBalance] = useState<TrialBalance | null>(null);
  const [statement, setStatement] = useState<Statement | null>(null);
  const [financeMessage, setFinanceMessage] = useState("");
  const [productName, setProductName] = useState("");
  const [effectiveFrom, setEffectiveFrom] = useState("");
  const [currency, setCurrency] = useState("USD");
  const [rate, setRate] = useState("0.02");
  const [productPending, setProductPending] = useState<PendingProduct | null>(null);
  const [product, setProduct] = useState<ProductCommand | null>(null);
  const [termsOutcomeUnknown, setTermsOutcomeUnknown] = useState(
    sessionStorage.getItem(productTermsUnknownKey) === "true",
  );
  const [productMessage, setProductMessage] = useState("");
  const [catalogEvidence, setCatalogEvidence] = useState<ProductSummary | null>(null);
  const [busy, setBusy] = useState(false);

  const roleSet = new Set(session?.roles ?? []);
  const canOnboard = roleSet.has("teller") || roleSet.has("customer-service");
  const canManageProducts = roleSet.has("ops");
  const canOpenAccounts = roleSet.has("teller");
  const canReviewFinance = roleSet.has("auditor");
  const partyId = sessionStorage.getItem(partyIdKey);
  const onboardingCaseId = sessionStorage.getItem(caseIdKey);
  const knownProductId = sessionStorage.getItem(productIdKey);

  useEffect(() => {
    let active = true;
    fetch("/bff/session", { credentials: "same-origin", cache: "no-store" })
      .then(async (response) => {
        if (response.status === 401) {
          if (active) setAuthState("anonymous");
          return;
        }
        if (response.status === 403) {
          if (active) setAuthState("blocked");
          return;
        }
        if (!response.ok) throw new Error(`Session check returned HTTP ${response.status}.`);
        const signedIn = await readJson<Session>(response);
        if (!active) return;
        const previousTenant = sessionStorage.getItem("core-banking-portal.tenantId");
        if (previousTenant !== signedIn.tenantId) {
          for (let index = sessionStorage.length - 1; index >= 0; index -= 1) {
            const key = sessionStorage.key(index);
            if (key?.startsWith("core-banking-portal.")) sessionStorage.removeItem(key);
          }
          sessionStorage.setItem("core-banking-portal.tenantId", signedIn.tenantId);
          setAccountPartyId("");
          setAccountProductId("");
          setAccountProductVersion("");
          setAccountId("");
          setFinanceAccountId("");
          setProduct(null);
          setPartyStatus(null);
          setAccountDetail(null);
          setAccountBalance(null);
          setAccountTransactions(null);
        }
        setSession(signedIn);
        setCsrfToken(signedIn.csrfToken);
        setAuthState("staff");
        const savedProductId = sessionStorage.getItem(productIdKey);
        const savedProductVersion = Number(sessionStorage.getItem(productVersionKey) ?? 0);
        if (savedProductId) {
          setProduct({
            productId: savedProductId,
            productVersion: Number.isInteger(savedProductVersion) ? savedProductVersion : 0,
          });
        }
      })
      .catch((error: unknown) => {
        if (active) {
          setAuthState("anonymous");
          setNotice(error instanceof Error ? error.message : "The portal session could not be checked.");
        }
      });
    return () => {
      active = false;
    };
  }, []);

  async function send<T>(path: string, method: "GET" | "POST", body?: unknown, key?: string): Promise<T> {
    const response = await fetch(path, {
      method,
      credentials: "same-origin",
      cache: "no-store",
      headers: {
        Accept: "application/json, application/problem+json",
        ...(body === undefined ? {} : { "Content-Type": "application/json" }),
        ...(method === "POST" ? { "X-CSRF-TOKEN": csrfToken } : {}),
        ...(key ? { "Idempotency-Key": key } : {}),
      },
      ...(body === undefined ? {} : { body: JSON.stringify(body) }),
    });
    const result = await readJson<unknown>(response);
    if (response.status === 401) {
      setAuthState("anonymous");
      setSession(null);
    }
    if (!response.ok) {
      throw new ApiResponseError(response.status, messageFor(response, result));
    }
    return result as T;
  }

  async function submitParty(replay = false) {
    if (busy) return;
    const pending = partyPending ?? {
      body: { syntheticName: partyName.trim(), syntheticDocument: partyDocument.trim() },
      key: identifier(),
    };
    if (!pending.body.syntheticName || !pending.body.syntheticDocument) {
      setPartyMessage("Enter a synthetic name and a DEMO- document value.");
      return;
    }
    setPartyPending(pending);
    setBusy(true);
    setPartyMessage(replay ? "Replaying the exact same request and idempotency key…" : "Submitting once…");
    try {
      const created = await send<{ partyId: string; onboardingCaseId: string }>(
        "/bff/party/onboard",
        "POST",
        pending.body,
        pending.key,
      );
      sessionStorage.setItem(partyIdKey, created.partyId);
      sessionStorage.setItem(caseIdKey, created.onboardingCaseId);
      setPartyName("");
      setPartyDocument("");
      setPartyPending(null);
      setAccountPartyId(created.partyId);
      setPartyMessage(`Party registered. Returned Party ID ${created.partyId}; onboarding case ${created.onboardingCaseId}.`);
      await refreshOnboarding(created.partyId, true);
    } catch (error) {
      const rejected = rejectedBeforeExecution(error, pending);
      setPartyPending(rejected ? null : { ...pending, outcomeUnknown: true });
      setPartyMessage(submissionMessage(error, rejected));
    } finally {
      setBusy(false);
    }
  }

  async function refreshOnboarding(id = partyId, poll = false) {
    if (!id) return;
    const started = Date.now();
    let reads = 0;
    setPartyStatus(null);
    setPartyMessage("Reading the Party API onboarding projection…");
    while (reads < 10 && Date.now() - started < 60_000) {
      reads += 1;
      try {
        const status = await send<PartyStatus>(`/bff/party/${encodeURIComponent(id)}/onboarding`, "GET");
        setPartyStatus(status);
        setPartyMessage("Onboarding state and positions below are returned by the Party API.");
        return;
      } catch (error) {
        if (error instanceof Error && error.message.includes("HTTP 404") && poll && reads < 10) {
          await new Promise((resolve) => window.setTimeout(resolve, Math.min(1_000 + reads * 500, 4_000)));
          continue;
        }
        setPartyMessage(
          error instanceof Error && error.message.includes("HTTP 404")
            ? "No onboarding projection was observed yet. This 404 can be temporary; refresh manually."
            : error instanceof Error
              ? error.message
              : "The status outcome is unknown.",
        );
        return;
      }
    }
    setPartyMessage("The bounded refresh budget ended without an observed Party status. Try again later.");
  }

  async function createProduct(replay = false) {
    if (busy) return;
    const pending = productPending ?? { body: { name: productName.trim() }, key: identifier() };
    if (!pending.body.name) {
      setProductMessage("Enter a product name.");
      return;
    }
    setProductPending(pending);
    setBusy(true);
    setProductMessage(replay ? "Replaying the same product draft and key…" : "Creating product draft…");
    try {
      const created = await send<ProductCommand>(
        "/bff/products",
        "POST",
        pending.body,
        pending.key,
      );
      setProduct(created);
      sessionStorage.setItem(productIdKey, created.productId);
      setAccountProductId(created.productId);
      setProductName("");
      setProductPending(null);
      setProductMessage(`Draft returned product ID ${created.productId}. Next define terms and publish the version.`);
    } catch (error) {
      const rejected = rejectedBeforeExecution(error, pending);
      setProductPending(rejected ? null : { ...pending, outcomeUnknown: true });
      setProductMessage(submissionMessage(error, rejected));
    } finally {
      setBusy(false);
    }
  }

  async function defineProductTerms() {
    if (!product || !effectiveFrom || busy || termsOutcomeUnknown) return;
    const parsedRate = Number(rate);
    if (!Number.isFinite(parsedRate) || parsedRate < 0 || parsedRate > 1 || !/^\d+(\.\d{1,8})?$/.test(rate)) {
      setProductMessage("Enter an annual interest rate between 0 and 1.");
      return;
    }
    setBusy(true);
    setProductMessage("Sending the effective-dated product terms…");
    try {
      const result = await send<ProductCommand>(
        `/bff/products/${encodeURIComponent(product.productId)}/versions`,
        "POST",
        {
          effectiveFrom,
          currency,
          annualInterestRate: parsedRate,
          feeRules: [],
          dayCountConvention: "Actual365",
          roundingPolicy: "ToEven",
        },
      );
      setProduct(result);
      sessionStorage.setItem(productVersionKey, String(result.productVersion));
      setAccountProductVersion(String(result.productVersion));
      setProductMessage(`Product API returned version ${result.productVersion}. Publish it when ready.`);
    } catch (error) {
      if (!(error instanceof ApiResponseError) || error.status >= 500) {
        setTermsOutcomeUnknown(true);
        sessionStorage.setItem(productTermsUnknownKey, "true");
      }
      setProductMessage(`${error instanceof Error ? error.message : "The outcome is unknown."} Terms writes have no idempotency contract; do not blindly repeat an uncertain submission.`);
    } finally {
      setBusy(false);
    }
  }

  async function reconcileProductTerms() {
    if (!product || !effectiveFrom || busy) return;
    setBusy(true);
    try {
      const detail = await send<ProductDetail>(
        `/bff/products/${encodeURIComponent(product.productId)}`,
        "GET",
      );
      const matchingVersion = detail.versions.find((version) =>
        version.terms.effectiveFrom === effectiveFrom &&
        version.terms.currency === currency &&
        Number(version.terms.annualInterestRate) === Number(rate),
      );
      if (!matchingVersion) {
        setProductMessage("The Product API read did not observe matching terms. The write remains outcome-unknown; do not submit it again.");
        return;
      }
      const updated = { productId: detail.id, productVersion: matchingVersion.version };
      setProduct(updated);
      sessionStorage.setItem(productVersionKey, String(matchingVersion.version));
      setAccountProductVersion(String(matchingVersion.version));
      setTermsOutcomeUnknown(false);
      sessionStorage.removeItem(productTermsUnknownKey);
      setProductMessage(`Product detail read confirmed version ${matchingVersion.version} and the effective terms.`);
    } catch (error) {
      setProductMessage(error instanceof Error ? error.message : "Product reconciliation could not be completed.");
    } finally {
      setBusy(false);
    }
  }

  async function publishProduct() {
    if (!product || !product.productVersion || busy) return;
    setBusy(true);
    setProductMessage("Publishing the returned product version…");
    try {
      await send(
        `/bff/products/${encodeURIComponent(product.productId)}/versions/${product.productVersion}/publish`,
        "POST",
      );
      setProductMessage("Publish endpoint returned successfully. Confirm catalog availability for the selected business date.");
    } catch (error) {
      setProductMessage(`${error instanceof Error ? error.message : "The outcome is unknown."} Reconcile the version before any repeat operation.`);
    } finally {
      setBusy(false);
    }
  }

  async function checkCatalog() {
    if (!effectiveFrom) {
      setProductMessage("Choose the explicit bank business date for the catalog read.");
      return;
    }
    setBusy(true);
    const started = Date.now();
    const expectedId = product?.productId ?? knownProductId;
    try {
      for (let reads = 0; reads < 10 && Date.now() - started < 60_000; reads += 1) {
        const results = await send<ProductSummary[]>(
          `/bff/products?asOf=${encodeURIComponent(effectiveFrom)}`,
          "GET",
        );
        const found = results.find((item) => item.productId === expectedId);
        setCatalogEvidence(found ?? null);
        if (found) {
          setProductMessage("The published product is visible in the API catalog for this date.");
          return;
        }
        setProductMessage(`The Product API has not shown this published version yet (${reads + 1}/10 reads). Publication/effective-date evidence remains unconfirmed.`);
        if (reads < 9 && Date.now() - started < 60_000)
          await new Promise((resolve) => window.setTimeout(resolve, Math.min(1_000 + reads * 500, 4_000)));
      }
      setProductMessage("The bounded catalog refresh ended without observing this product. Publication/effective-date evidence remains unconfirmed.");
    } catch (error) {
      setProductMessage(error instanceof Error ? error.message : "Catalog outcome is unknown.");
    } finally {
      setBusy(false);
    }
  }

  async function verifyAccountPrerequisites(): Promise<boolean> {
      setAccountPrerequisitesConfirmed(false);
      if (!accountPartyId.trim() || !accountProductId.trim() || !accountAsOf ||
        !/^\d{4}-\d{2}-\d{2}$/.test(accountAsOf)) {
        setAccountMessage("Provide the returned/manual Party ID, published Product ID and an explicit bank business date.");
        return false;
      }
      const started = Date.now();
      let eligible = false;
      try {
        for (let reads = 0; reads < 10 && Date.now() - started < 60_000; reads += 1) {
          try {
            const status = await send<PartyStatus>(
              `/bff/party/${encodeURIComponent(accountPartyId.trim())}/onboarding`, "GET");
            setPartyStatus(status);
            if (status.state === "Eligible") {
              eligible = true;
              break;
            }
            if (status.state === "Ineligible") {
              setAccountMessage("Party API reports Ineligible; account opening is blocked.");
              return false;
            }
            setAccountMessage(`Party API reports ${status.state}; waiting for an eligibility result (${reads + 1}/10 reads).`);
          } catch (error) {
            if (!(error instanceof ApiResponseError) || error.status !== 404 || reads >= 9) throw error;
            setAccountMessage(`Party onboarding is not projected yet (${reads + 1}/10 reads); account opening remains blocked.`);
          }
          if (reads < 9 && Date.now() - started < 60_000)
            await new Promise((resolve) => window.setTimeout(resolve, Math.min(1_000 + reads * 500, 4_000)));
        }
      } catch (error) {
        setAccountMessage(error instanceof Error
          ? `Party eligibility was not confirmed by its read API: ${error.message}`
          : "Party eligibility is unknown; account opening is blocked.");
        return false;
      }
      if (!eligible) {
        setAccountMessage("The bounded Party status refresh ended without an Eligible result; account opening remains blocked.");
        return false;
      }
      try {
        for (let reads = 0; reads < 10 && Date.now() - started < 60_000; reads += 1) {
          const catalog = await send<ProductCatalogItem[]>(
            `/bff/products?asOf=${encodeURIComponent(accountAsOf)}`, "GET");
          const selected = catalog.find((item) =>
            item.productId.toLowerCase() === accountProductId.trim().toLowerCase() &&
            item.published &&
            item.productVersion === Number(accountProductVersion || item.productVersion));
          if (selected) {
            setAccountProductVersion(String(selected.productVersion));
            sessionStorage.setItem(productIdKey, selected.productId);
            sessionStorage.setItem(productVersionKey, String(selected.productVersion));
            setAccountPrerequisitesConfirmed(true);
            setAccountMessage(`Party API reports Eligible; published Product ${selected.productId} version ${selected.productVersion} is available on ${accountAsOf}.`);
            return true;
          }
          setAccountMessage(`The Product API has not confirmed this version as published/effective yet (${reads + 1}/10 reads); account opening remains blocked.`);
          if (reads < 9 && Date.now() - started < 60_000)
            await new Promise((resolve) => window.setTimeout(resolve, Math.min(1_000 + reads * 500, 4_000)));
        }
        setAccountMessage("The bounded Product API catalog refresh ended without confirming a published/effective version; account opening remains blocked.");
        return false;
      } catch (error) {
        setAccountMessage(error instanceof Error
          ? `Published-product availability is unconfirmed: ${error.message}`
          : "Published-product availability is unknown.");
        return false;
      }
    }

  async function openAccount(replay = false) {
      if (busy) return;
      if (!accountPending && !accountPrerequisitesConfirmed && !await verifyAccountPrerequisites()) return;
      const cents = decimalToMinorUnits(openingAmount);
      if (cents === null) {
        setAccountMessage("Opening amount must be a non-negative decimal with at most two fractional digits.");
        return;
      }
      const body: OpenAccountRequest = {
        openingAmount: Number(openingAmount),
        currency: accountCurrency,
        partyId: accountPartyId.trim(),
        productId: accountProductId.trim(),
        ...(accountProductVersion ? { productVersion: Number(accountProductVersion) } : {}),
        asOf: accountAsOf,
      };
      const pending = accountPending ?? { body, key: identifier() };
      if (accountPending && JSON.stringify(accountPending.body) !== JSON.stringify(body)) {
        setAccountMessage("A previous opening outcome is unresolved. Retry its exact request/key or reconcile using the returned account ID; do not change the body.");
        return;
      }
      setAccountPending(pending);
      setBusy(true);
      setAccountMessage(replay ? "Replaying the exact same account opening request and key…" : "Opening account once…");
      try {
        const created = await send<{ id: string }>("/bff/accounts", "POST", pending.body, pending.key);
        setAccountId(created.id);
        setFinanceAccountId(created.id);
        sessionStorage.setItem(accountIdKey, created.id);
        setAccountPending(null);
        setAccountMessage(`Accounts API returned account ID ${created.id}. Opening is confirmed; balance and transaction projections are read separately.`);
        await refreshAccount(created.id);
      } catch (error) {
        const rejected = rejectedBeforeExecution(error, pending);
        setAccountPending(rejected ? null : { ...pending, outcomeUnknown: true });
        if (rejected) setAccountPrerequisitesConfirmed(false);
        setAccountMessage(submissionMessage(error, rejected));
      } finally {
        setBusy(false);
      }
    }

  async function postDeposit(replay = false) {
      if (busy || !accountId) return;
      const cents = decimalToMinorUnits(depositAmount);
      if (cents === null || cents <= 0n || !depositDate) {
        setAccountMessage("Enter a positive amount with at most two decimals and an explicit bank business date.");
        return;
      }
      const body = { amount: Number(depositAmount), currency: accountCurrency, businessDate: depositDate };
      const pending = depositPending ?? { body, key: identifier() };
      if (depositPending && JSON.stringify(depositPending.body) !== JSON.stringify(body)) {
        setAccountMessage("A previous deposit outcome is unresolved. Retry its exact request/key before changing the amount or date.");
        return;
      }
      setDepositPending(pending);
      setBusy(true);
      setAccountMessage(replay ? "Replaying the exact same deposit and key…" : "Posting deposit once…");
      try {
        const result = await send<{ transactionId: string }>(
          `/bff/accounts/${encodeURIComponent(accountId)}/deposits`, "POST", pending.body, pending.key);
        setDepositPending(null);
        const target = { accountId, transactionId: result.transactionId };
        setDepositTarget(target);
        await refreshAccount(accountId, target);
      } catch (error) {
        const rejected = rejectedBeforeExecution(error, pending);
        setDepositPending(rejected ? null : { ...pending, outcomeUnknown: true });
        setAccountMessage(submissionMessage(error, rejected));
      } finally {
        setBusy(false);
      }
    }

  async function refreshAccount(id = accountId, target = depositTarget) {
      if (!id) return;
      setBusy(true);
      setAccountDetail(null);
      setAccountBalance(null);
      setAccountTransactions(null);
      setAccountMessage("Reading account detail and projected balance/transactions…");
      try {
        const detail = await send<AccountDetail>(`/bff/accounts/${encodeURIComponent(id)}`, "GET");
        setAccountDetail(detail);
        const started = Date.now();
        const transactionId = target?.accountId === id ? target.transactionId : null;
        let observed = false;
        for (let reads = 0; reads < 10 && Date.now() - started < 60_000; reads += 1) {
          try {
            const transactions = await send<AccountTransactions>(
              `/bff/accounts/${encodeURIComponent(id)}/transactions`, "GET");
            setAccountTransactions(transactions);
            observed = transactionId !== null && transactions.transactions.some(
              transaction => transaction.transactionId === transactionId);
            if (!transactionId || observed) break;
          } catch (error) {
            if (!(error instanceof ApiResponseError) || error.status !== 404 || reads >= 9) throw error;
          }
          if (reads < 9) await new Promise((resolve) => window.setTimeout(resolve, Math.min(1_000 + reads * 500, 4_000)));
        }
        try {
          const balance = await send<AccountBalance>(`/bff/accounts/${encodeURIComponent(id)}/balance`, "GET");
          setAccountBalance(balance);
        } catch (error) {
          if (!(error instanceof ApiResponseError) || error.status !== 404) throw error;
          setAccountBalance(null);
        }
        setAccountMessage(transactionId
          ? `Deposit transaction ${transactionId} ${observed
            ? "was observed in the transaction projection."
            : "was not observed within the bounded refresh; deposit projection completion is unconfirmed."} Balance freshness is unknown; displayed watermarks are observations, not a current-state target.`
          : "Account API snapshots read. Freshness is unknown: database projection position and account stream version are different watermarks, not a catch-up target.");
      } catch (error) {
        setAccountMessage(error instanceof Error
          ? `Account read is stale or unknown: ${error.message}`
          : "Account read is stale or unknown.");
      } finally {
        setBusy(false);
      }
    }

  async function readTrialBalance() {
      setBusy(true);
      setFinanceMessage("Reading the Finance trial-balance projection…");
      try {
        const result = await send<TrialBalance>("/bff/finance/trial-balance", "GET");
        setTrialBalance(result);
        setFinanceMessage(result.isCurrent
          ? "Finance API reports the trial-balance projection current."
          : "Finance API reports the trial-balance projection behind its target; it is not shown as current.");
      } catch (error) {
        setFinanceMessage(error instanceof Error ? error.message : "Finance trial-balance read is unknown.");
      } finally {
        setBusy(false);
      }
    }

  async function readStatement() {
      if (!financeAccountId.trim() || !statementId.trim()) {
        setFinanceMessage("Enter the known account and statement IDs; this API has no list/search route.");
        return;
      }
      setBusy(true);
      setFinanceMessage("Reading the known statement ID from Finance…");
      try {
        const result = await send<Statement>(
          `/bff/finance/accounts/${encodeURIComponent(financeAccountId.trim())}/statements/${encodeURIComponent(statementId.trim())}`,
          "GET");
        setStatement(result);
        setFinanceMessage(result.isFresh
          ? "Finance API returned this statement and reports its projection fresh."
          : "Finance API returned this statement, but its projection remains behind the reported target.");
      } catch (error) {
        setStatement(null);
        setFinanceMessage(error instanceof Error
          ? `Statement not observed: ${error.message} Check the known IDs; no statement list/search API is available.`
          : "Statement outcome is unknown; no statement list/search API is available.");
      } finally {
        setBusy(false);
      }
  }

  if (authState === "loading") return <main className="shell"><p role="status">Checking your signed-in bank session…</p></main>;
  if (authState === "anonymous") {
    return (
      <main className="shell">
        <header className="masthead">
          <div className="brand-mark" aria-hidden="true">CB</div>
          <div><p className="eyebrow">Synthetic local demo</p><h1>Core Banking Portal</h1></div>
        </header>
        <Notice />
        <section className="panel sign-in" aria-labelledby="sign-in-title">
          <h2 id="sign-in-title">Choose your bank sign-in</h2>
          <p>These buttons select a local sign-in issuer only. Your validated Keycloak identity determines your bank and role.</p>
          <div className="button-row">
            <a className="button primary" href="/auth/login/demobank">Sign in to Demo Bank</a>
            <a className="button secondary" href="/auth/login/harborcu">Sign in to Harbor Credit Union</a>
          </div>
          <p className="muted">Staff only. Customer identities are not permitted to use this portal.</p>
        </section>
        {notice && <p className="alert" role="alert">{notice}</p>}
      </main>
    );
  }
  if (authState === "blocked") {
    return <main className="shell"><Notice /><section className="panel"><h1>Staff access required</h1><p>This portal is for authorized teller, customer-service, operations and auditor roles. Customer self-service is not part of this release.</p><a href="/auth/login/demobank">Sign in with a staff identity</a></section></main>;
  }

  return (
    <main className="shell">
      <header className="masthead">
        <div className="brand-mark" aria-hidden="true">CB</div>
        <div className="heading"><p className="eyebrow">Local synthetic banking example</p><h1>Demo tasks</h1></div>
        <div className="session-card">
          <span>{session?.bank}</span>
          <strong>{session?.role}</strong>
          <span>{session?.user}</span>
          <form method="post" action="/auth/logout">
            <input type="hidden" name="__RequestVerificationToken" value={csrfToken} />
            <button className="link-button" type="submit" disabled={busy || !csrfToken}>Sign out</button>
          </form>
        </div>
      </header>
      <Notice />
      <p className="intro">Complete each task under the role permitted by the existing API. Cross-role steps require a new sign-in; this portal never changes your role or bank.</p>
      {canOnboard && (
        <section className="task-card" aria-labelledby="onboard-title">
          <div className="task-heading"><span className="step-number">01</span><div><p className="eyebrow">Teller or customer-service</p><h2 id="onboard-title">Onboard a synthetic customer</h2></div></div>
          <p>Register a synthetic Party, then inspect the Party API's onboarding state. A new status projection may return 404 briefly.</p>
          <form onSubmit={(event) => { event.preventDefault(); void submitParty(); }}>
            <div className="form-grid">
              <label>Synthetic name<input value={partyName} onChange={(event) => setPartyName(event.target.value)} placeholder="SYNTHETIC Ada Example" required disabled={busy || partyPending !== null} /></label>
              <label>Synthetic document<input value={partyDocument} onChange={(event) => setPartyDocument(event.target.value)} placeholder="DEMO-12345" required disabled={busy || partyPending !== null} /></label>
            </div>
            <div className="button-row">
              <button className="primary" type="submit" disabled={busy || !canOnboard}>{partyPending ? "Retry unchanged request" : "Register synthetic Party"}</button>
              {partyId && <button className="secondary" type="button" onClick={() => void refreshOnboarding()} disabled={busy}>Refresh onboarding status</button>}
            </div>
          </form>
          <p className="feedback" aria-live="polite">{partyMessage}</p>
          {partyId && <dl className="evidence">
            <div><dt>Party ID (returned)</dt><dd>{partyId}</dd></div>
            {onboardingCaseId && <div><dt>Onboarding case ID (returned)</dt><dd>{onboardingCaseId}</dd></div>}
            {partyStatus && <>
              <div><dt>API onboarding state</dt><dd>{partyStatus.state}</dd></div>
              {partyStatus.reasonCode && <div><dt>API reason code</dt><dd>{partyStatus.reasonCode}</dd></div>}
              <div><dt>Last updated version / position</dt><dd>{partyStatus.lastUpdatedVersion} / {partyStatus.lastUpdatedPosition}</dd></div>
            </>}
          </dl>}
          <details><summary>Behind the scenes</summary><p>Party owns registration and the asynchronous onboarding projection. This task calls the existing POST <code>/api/tenants/{'{tenantId}'}/parties</code> and GET onboarding route using your signed-in bearer token.</p></details>
          <div className="handoff"><strong>Next role handoff</strong><p>Give the returned Party ID to a teller. An ops user must separately prepare and publish a product; the teller then verifies both API prerequisites before opening.</p></div>
        </section>
      )}
      {canManageProducts && (
        <section className="task-card" aria-labelledby="product-title">
          <div className="task-heading"><span className="step-number">02</span><div><p className="eyebrow">Operations</p><h2 id="product-title">Prepare a deposit product</h2></div></div>
          <p>Create a draft, define effective terms and publish. Verify availability through the existing catalog for an explicit bank business date.</p>
          <form onSubmit={(event) => { event.preventDefault(); void createProduct(); }}>
            <label>Product name<input value={productName} onChange={(event) => setProductName(event.target.value)} placeholder="Synthetic savings" required disabled={busy || productPending !== null} /></label>
            <div className="form-grid">
              <label>Effective from (bank business date)<input type="date" value={effectiveFrom} onChange={(event) => setEffectiveFrom(event.target.value)} required /></label>
              <label>Currency<select value={currency} onChange={(event) => setCurrency(event.target.value)}><option>USD</option><option>CAD</option><option>EUR</option></select></label>
              <label>Annual interest rate (0–1)<input inputMode="decimal" value={rate} onChange={(event) => setRate(event.target.value)} required /></label>
            </div>
            <div className="button-row">
              <button className="primary" type="submit" disabled={busy}>{productPending ? "Retry unchanged draft" : "Create product draft"}</button>
              {product && <button className="secondary" type="button" onClick={() => void defineProductTerms()} disabled={busy || !effectiveFrom || termsOutcomeUnknown}>Define version terms</button>}
              {product && termsOutcomeUnknown && <button className="secondary" type="button" onClick={() => void reconcileProductTerms()} disabled={busy || !effectiveFrom}>Reconcile product detail</button>}
              {product && product.productVersion > 0 && <button className="secondary" type="button" onClick={() => void publishProduct()} disabled={busy}>Publish version {product.productVersion}</button>}
              {product && <button className="secondary" type="button" onClick={() => void checkCatalog()} disabled={busy || !effectiveFrom}>Check published catalog</button>}
            </div>
          </form>
          <p className="feedback" aria-live="polite">{productMessage}</p>
          {(product || knownProductId) && <dl className="evidence">
            <div><dt>Product ID (returned)</dt><dd>{product?.productId ?? knownProductId}</dd></div>
            {product?.productVersion ? <div><dt>Product version (returned)</dt><dd>{product.productVersion}</dd></div> : null}
            {catalogEvidence && <div><dt>Catalog evidence</dt><dd>{catalogEvidence.name} version {catalogEvidence.productVersion}</dd></div>}
          </dl>}
          <details><summary>Behind the scenes</summary><p>Products owns effective terms and publication. The task calls existing draft, version, publish and catalog HTTP routes; the API validates business rules and returns the product ID/version.</p></details>
          <div className="handoff"><strong>Next role handoff</strong><p>Share the returned Product ID/version and effective date with a teller. The teller must independently verify Party eligibility and catalog availability before opening an account.</p></div>
        </section>
      )}
      {canOpenAccounts && (
        <section className="task-card" aria-labelledby="account-title">
          <div className="task-heading"><span className="step-number">03</span><div><p className="eyebrow">Teller only</p><h2 id="account-title">Open and fund an account</h2></div></div>
          <p>Continue from an eligible Party and a published product effective on the selected date. IDs may be pasted from a role handoff; this portal does not search for resources.</p>
          <form onSubmit={(event) => { event.preventDefault(); void openAccount(Boolean(accountPending)); }}>
            <div className="form-grid">
              <label>Party ID<input value={accountPartyId} onChange={(event) => { setAccountPartyId(event.target.value); setAccountPrerequisitesConfirmed(false); }} required disabled={busy || accountPending !== null} /></label>
              <label>Published Product ID<input value={accountProductId} onChange={(event) => { setAccountProductId(event.target.value); setAccountPrerequisitesConfirmed(false); }} required disabled={busy || accountPending !== null} /></label>
              <label>Product version (optional)<input inputMode="numeric" value={accountProductVersion} onChange={(event) => { setAccountProductVersion(event.target.value); setAccountPrerequisitesConfirmed(false); }} disabled={busy || accountPending !== null} /></label>
              <label>As-of bank business date<input type="date" value={accountAsOf} onChange={(event) => { setAccountAsOf(event.target.value); setAccountPrerequisitesConfirmed(false); }} required disabled={busy || accountPending !== null} /></label>
              <label>Opening amount<input inputMode="decimal" value={openingAmount} onChange={(event) => setOpeningAmount(event.target.value)} required disabled={busy || accountPending !== null} /></label>
              <label>Account currency<select value={accountCurrency} onChange={(event) => { setAccountCurrency(event.target.value); setAccountPrerequisitesConfirmed(false); }} disabled={busy || accountPending !== null || depositPending !== null}><option>USD</option><option>CAD</option><option>EUR</option></select></label>
            </div>
            <div className="button-row">
              <button className="secondary" type="button" onClick={() => void verifyAccountPrerequisites()} disabled={busy || accountPending !== null}>Verify Party and published product</button>
              <button className="primary" type="submit" disabled={busy || !accountPrerequisitesConfirmed && accountPending === null}>{accountPending ? "Retry unchanged opening" : "Open account"}</button>
              {accountId && <button className="secondary" type="button" onClick={() => void refreshAccount()} disabled={busy}>Refresh account evidence</button>}
            </div>
          </form>
          <p className="feedback" aria-live="polite">{accountMessage}</p>
          {accountId && <dl className="evidence">
            <div><dt>Account ID (returned/manual)</dt><dd>{accountId}</dd></div>
            {accountDetail && <><div><dt>Account status (API)</dt><dd>{accountDetail.status}</dd></div><div><dt>Opening amount / currency</dt><dd>{String(accountDetail.openingAmount)} {accountDetail.currency}</dd></div></>}
            {accountBalance && <>
              <div><dt>Current / held / available</dt><dd>{String(accountBalance.currentBalance)} / {String(accountBalance.heldAmount)} / {String(accountBalance.availableBalance)} {accountBalance.currency}</dd></div>
              <div><dt>Balance projection position / stream version</dt><dd>{accountBalance.projectionPosition} / {accountBalance.streamVersion} — observed watermarks; freshness unknown</dd></div>
            </>}
            {accountTransactions && <div><dt>Projected transaction count / position</dt><dd>{accountTransactions.transactions.length} / {accountTransactions.projectionPosition}</dd></div>}
          </dl>}
          {accountId && <form onSubmit={(event) => { event.preventDefault(); void postDeposit(Boolean(depositPending)); }}>
            <h3>Post an additional deposit</h3>
            <p>Deposit writes require a stable key. An uncertain result can only be replayed with the same amount, currency, date and key.</p>
            <div className="form-grid">
              <label>Deposit amount<input inputMode="decimal" value={depositAmount} onChange={(event) => setDepositAmount(event.target.value)} required disabled={busy || depositPending !== null} /></label>
              <label>Bank business date<input type="date" value={depositDate} onChange={(event) => setDepositDate(event.target.value)} required disabled={busy || depositPending !== null} /></label>
            </div>
            <button className="secondary" type="submit" disabled={busy}>{depositPending ? "Retry unchanged deposit" : "Post deposit"}</button>
          </form>}
          <details><summary>Behind the scenes</summary><p>Accounts owns opening, deposit events and asynchronous balance/transaction read models. This task uses only POST <code>/api/accounts</code>, GET account/balance/transactions, and POST deposits; the API validates identity, Party eligibility, product terms, currency, amount and idempotency.</p></details>
          <div className="handoff"><strong>Next role handoff</strong><p>Share the returned Account ID with an auditor. Finance statement review needs a known Statement ID from an existing Finance issuance; no statement list/search or statement-issuance workflow is provided here.</p></div>
        </section>
      )}
      {canReviewFinance && (
        <section className="task-card" aria-labelledby="finance-title">
          <div className="task-heading"><span className="step-number">04</span><div><p className="eyebrow">Auditor only</p><h2 id="finance-title">Review the statement and Finance evidence</h2></div></div>
          <p>Read the Finance trial balance and, when a known Statement ID is available, review its immutable revision and API-reported freshness. There is no statement list/search route.</p>
          <div className="button-row"><button className="secondary" type="button" onClick={() => void readTrialBalance()} disabled={busy}>Read trial balance</button></div>
          {trialBalance && <>
            <p className="feedback" role="status">Trial balance is {trialBalance.isCurrent ? "current" : "behind"} per Finance API · projection {trialBalance.projectionPosition}, target {trialBalance.projectionTargetPosition}.</p>
            <ul>{trialBalance.lines.map((line) => <li key={`${line.currency}-${line.account}`}>{line.account}: {String(line.balance)} {line.currency}</li>)}</ul>
          </>}
          <form onSubmit={(event) => { event.preventDefault(); void readStatement(); }}>
            <div className="form-grid">
              <label>Known Account ID<input value={financeAccountId} onChange={(event) => setFinanceAccountId(event.target.value)} required /></label>
              <label>Known Statement ID<input value={statementId} onChange={(event) => setStatementId(event.target.value)} required /></label>
            </div>
            <button className="primary" type="submit" disabled={busy}>Read statement</button>
          </form>
          <p className="feedback" aria-live="polite">{financeMessage}</p>
          {statement && <dl className="evidence">
            <div><dt>Current statement revision</dt><dd>{statement.currentRevision}</dd></div>
            <div><dt>Statement projection</dt><dd>{statement.statementProjectionPosition} / {statement.projectionTargetPosition}{statement.isFresh ? " — fresh" : " — behind"}</dd></div>
          </dl>}
          {statement && <details><summary>Returned immutable revisions</summary><pre>{JSON.stringify(statement.revisions, null, 2)}</pre></details>}
          <details><summary>Behind the scenes</summary><p>Finance owns trial-balance and statement read models. Reads use GET <code>/api/finance/trial-balance</code> and GET statement-by-account-and-ID. HTTP 404 means the known resource was not observed; this task does not invent a completion state.</p></details>
        </section>
      )}
      {!canOnboard && !canManageProducts && (
        !canOpenAccounts && !canReviewFinance && <section className="panel"><h2>No task is available for this role in this release</h2><p>Your validated identity is {session?.role}. Customer self-service is not supported.</p></section>
      )}
      {session && <p className="session-note">Bank: {session.bank} · Tenant from validated identity: {session.tenantId} · role claim: {session.roles.join(", ")}</p>}
    </main>
  );
}

function Notice() {
  return <aside className="synthetic-notice"><strong>Local synthetic sample only</strong><span>Use invented names/documents and amounts. This is not a bank, KYC/AML service, payment system or production customer portal.</span></aside>;
}
