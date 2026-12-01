import { useEffect, useRef, useState, type FormEvent, type ReactNode } from "react";

type Session = {
  user: string;
  bank: string;
  tenantId: string;
  role: string;
  roles: string[];
  csrfToken: string;
  capabilities?: { monthEnd?: boolean };
};

type Freshness = {
  kind: "async" | "transactional";
  checkedAt?: string;
  projectionPosition?: number;
  targetPosition?: number;
  isFresh?: boolean;
  projectionProgressUpdateAgeSeconds?: number | null;
};

type Page<T> = {
  items: T[];
  page: number;
  pageSize: number;
  totalItems: number;
  hasNextPage: boolean;
  freshness: Freshness;
};

type Party = {
  partyId: string;
  displayName: string;
  syntheticDocumentReference?: string | null;
  locality?: { city: string; country: string } | null;
  maskedReference?: string | null;
  eligibility: string;
  directoryRevision?: number;
  eligibilityDecisionAt?: string | null;
};

type Product = {
  productId: string;
  productVersion: number;
  name: string;
  productType?: string | null;
  friendlyCode?: string | null;
  published: boolean;
  terms?: {
    effectiveFrom: string;
    currency: string;
    annualInterestRate: number;
  };
};

type ProductCatalogItem = {
  productId: string;
  name: string;
  productType?: string | null;
  friendlyCode?: string | null;
  status: string;
  versions: {
    productVersion: number;
    published: boolean;
    effectiveFrom: string;
    currency: string;
    annualInterestRate: number;
  }[];
  latestPublishedVersion?: number | null;
  hasDraftVersions: boolean;
};

type ProductPreparation = {
  productId: string;
  productVersion?: number;
  terms?: {
    effectiveFrom: string;
    currency: string;
    annualInterestRate: number;
    feeRules: [];
    dayCountConvention: string;
    roundingPolicy: string;
  };
  uncertainStep?: "terms" | "publish";
  publicationAccepted?: boolean;
  publishedObserved?: boolean;
};

type ProductDetail = {
  id: string;
  name: string;
  versions: {
    version: number;
    published: boolean;
    terms: {
      effectiveFrom: string;
      currency: string;
      annualInterestRate: number;
      dayCountConvention: string;
      roundingPolicy: string;
    };
  }[];
};

type ProductCommandResult = {
  productId: string;
  productVersion: number;
  status: number;
};

type Account = {
  accountId: string;
  partyId?: string | null;
  accountReference?: string | null;
  referenceStatus: string;
  status: string;
  currency: string;
  productId?: string | null;
  productVersion?: number | null;
  product: {
    name?: string | null;
    productType?: string | null;
    friendlyCode?: string | null;
    metadataRevision?: number | null;
    labelStatus: string;
  };
};

type AccountDetail = {
  id: string;
  openingAmount: number;
  currency: string;
  status: string;
  terms?: unknown;
  businessDate?: string | null;
};

type BrowseAccount = {
  account: Account;
  party?: Party | null;
  balance: Pick<AccountBalance, "currentBalance" | "currency" | "status" | "streamVersion" | "projectionPosition"> | null;
};

type AccountTransaction = {
  transactionId: string;
  sourceEventId: string;
  transactionType: string;
  amount: number;
  currency: string;
  businessDate?: string | null;
};

type AccountTransactions = {
  accountId: string;
  transactions: AccountTransaction[];
  streamVersion: number;
  projectionPosition: number;
};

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

type StatementRow = {
  accountId: string;
  statementId: string;
  periodStart: string;
  periodEnd: string;
  revision: number;
  balanceStatus: "Available" | "Unavailable" | string;
  statementProjectionPosition: number;
  lastStatementProjectedAt?: string | null;
};

type StatementLine = {
  sourceEventId: string;
  transactionId?: string | null;
  businessDate: string;
  currency: string;
  account: string;
  amount: number;
};

type StatementRevision = {
  revision: number;
  issuedAt?: string;
  currency: string;
  periodStart: string;
  periodEnd: string;
  eventWatermark?: number;
  projectionWatermark?: number;
  balanceStatus?: "Available" | "Unavailable" | string;
  balances?: { openingBalance: number; closingBalance: number; calculationVersion: number } | null;
  lines: StatementLine[];
};

type StatementArtifact = {
  tenantId: string;
  statementId: string;
  accountId: string;
  productId: string;
  productVersion: number;
  currency: string;
  periodStart: string;
  periodEnd: string;
  currentRevision: number;
  statementProjectionPosition: number;
  statementProjectionWatermark: number;
  eventStorePosition: number;
  projectionTargetPosition: number;
  isFresh: boolean;
  lastProjectionProgressUpdatedAt?: string | null;
  projectionProgressUpdateAgeSeconds?: number | null;
  lastStatementProjectedAt?: string | null;
  balanceStatus: "Available" | "Unavailable" | string;
  balances?: { openingBalance: number; closingBalance: number; calculationVersion: number } | null;
  revisions: StatementRevision[];
};

type PeriodReadiness = {
  periodId: string;
  periodStart: string;
  periodEnd: string;
  missingDailyCompletions: {
    businessDate: string;
    productId: string;
    productVersion: number;
    currency: string;
  }[];
  missingCapitalizationCurrencies: string[];
  trialBalanceFresh: boolean;
  trialBalanceBalanced: boolean | null;
  journalsInFlight: boolean;
  closed: boolean;
  checkedAt: string;
};

type PendingWrite = {
  operation: string;
  path: string;
  body: unknown;
  key: string;
  outcomeUnknown: boolean;
  acceptedId?: string;
};

type OpsJourney = {
  period: string;
  eodRequestKey?: string;
  closeRequestKey?: string;
  statementRequestKey?: string;
  eodJobId?: string;
  eodRecorded?: boolean;
  dailyRunKey?: string;
  dailyAccepted?: boolean;
  periodId?: string;
  capitalizationAccepted?: boolean;
  closeAccepted?: boolean;
  closed?: boolean;
  statementId?: string;
  statementAccepted?: boolean;
  statementObserved?: boolean;
  statementRevision?: number;
  statementListedRevision?: number;
  statementListFresh?: boolean;
  accountId?: string;
};

class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly detail: string,
    readonly body: unknown,
  ) {
    super(detail);
  }
}

function parseJson<T>(text: string): T {
  return text ? (JSON.parse(text) as T) : ({} as T);
}

function errorText(body: unknown, status: number): string {
  if (typeof body === "object" && body !== null) {
    const data = body as Record<string, unknown>;
    if (typeof data.detail === "string") return data.detail;
    if (typeof data.error === "string") return data.error;
    if (typeof data.title === "string") return data.title;
    if (data.errors && typeof data.errors === "object") {
      return Object.entries(data.errors as Record<string, unknown>)
        .map(([field, messages]) => `${field}: ${Array.isArray(messages) ? messages.join(" ") : String(messages)}`)
        .join(" ");
    }
  }
  return `Request returned HTTP ${status}.`;
}

function idempotencyKey(): string {
  return crypto.randomUUID();
}

function nyDate(date = new Date()): string {
  const parts = new Intl.DateTimeFormat("en-US", {
    timeZone: "America/New_York",
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
  }).formatToParts(date);
  const part = (type: string) => parts.find((value) => value.type === type)?.value ?? "";
  return `${part("year")}-${part("month")}-${part("day")}`;
}

function previousCompletedMonth(date = new Date()): string {
  const [yearText, monthText] = nyDate(date).split("-");
  const end = new Date(Date.UTC(Number(yearText), Number(monthText) - 1, 0));
  return `${end.getUTCFullYear()}-${String(end.getUTCMonth() + 1).padStart(2, "0")}`;
}

function monthRange(month: string): { start: string; end: string } | null {
  if (!/^\d{4}-\d{2}$/.test(month)) return null;
  const [year, value] = month.split("-").map(Number);
  if (value < 1 || value > 12) return null;
  const last = new Date(Date.UTC(year, value, 0)).getUTCDate();
  return { start: `${month}-01`, end: `${month}-${String(last).padStart(2, "0")}` };
}

function completedMonth(month: string): boolean {
  const range = monthRange(month);
  return range !== null && range.end <= nyDate();
}

function money(value: number | null | undefined, currency = "USD"): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return "Unavailable";
  return new Intl.NumberFormat("en-US", { style: "currency", currency }).format(value);
}

function shortDate(value: string): string {
  const date = new Date(`${value}T12:00:00Z`);
  return Number.isNaN(date.valueOf())
    ? value
    : new Intl.DateTimeFormat("en-US", { dateStyle: "medium", timeZone: "UTC" }).format(date);
}

function sameBody(left: unknown, right: unknown): boolean {
  return JSON.stringify(left) === JSON.stringify(right);
}

function definitiveRejection(error: unknown, request: PendingWrite): error is ApiError {
  if (!(error instanceof ApiError) || request.outcomeUnknown || request.acceptedId) return false;
  if (error.status === 400) return true;
  // Accounts evaluates this exact precondition before inserting a receipt or appending events.
  return request.operation === "withdrawal" &&
    /^\/bff\/accounts\/[0-9a-f-]{36}\/withdrawals$/i.test(request.path) &&
    error.status === 422 && typeof error.body === "object" && error.body !== null &&
    (error.body as Record<string, unknown>).error === "The transaction exceeds available funds.";
}

function stableObject(value: unknown): string {
  if (Array.isArray(value)) return `[${value.map(stableObject).join(",")}]`;
  if (value && typeof value === "object") {
    return `{${Object.entries(value as Record<string, unknown>)
      .sort(([left], [right]) => left.localeCompare(right))
      .map(([key, child]) => `${JSON.stringify(key)}:${stableObject(child)}`)
      .join(",")}}`;
  }
  return JSON.stringify(value);
}

function StateLine({ label, children }: { label: string; children: ReactNode }) {
  return <div className="state-line"><strong>{label}</strong><span>{children}</span></div>;
}

export function App() {
  const [auth, setAuth] = useState<"loading" | "anonymous" | "staff" | "blocked">("loading");
  const [session, setSession] = useState<Session | null>(null);
  const [csrfToken, setCsrfToken] = useState("");
  const [sessionMessage, setSessionMessage] = useState("");
  const [view, setView] = useState("home");
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState("");
  const [feedbackKind, setFeedbackKind] = useState<"status" | "error">("status");
  const [pending, setPending] = useState<PendingWrite | null>(null);
  const pendingRef = useRef<PendingWrite | null>(null);
  const activeRef = useRef(true);
  const busyOwners = useRef(new Set<symbol>());
  const writeInFlight = useRef(false);
  const accountReadGeneration = useRef(0);
  const [browsePage, setBrowsePage] = useState<Page<BrowseAccount> | null>(null);
  const [browsePageNumber, setBrowsePageNumber] = useState(1);
  const [browseState, setBrowseState] = useState<"idle" | "loading" | "ready" | "error">("idle");
  const [browseError, setBrowseError] = useState("");
  const [browseSelection, setBrowseSelection] = useState<BrowseAccount | null>(null);

  function beginBusy() {
    const owner = Symbol();
    busyOwners.current.add(owner);
    if (activeRef.current) setBusy(true);
    return () => {
      busyOwners.current.delete(owner);
      if (activeRef.current) setBusy(busyOwners.current.size > 0);
    };
  }

  const [partyQuery, setPartyQuery] = useState("");
  const [partyResults, setPartyResults] = useState<Page<Party> | null>(null);
  const [selectedParty, setSelectedParty] = useState<Party | null>(null);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [selectedAccountId, setSelectedAccountId] = useState("");
  const [accountDetail, setAccountDetail] = useState<AccountDetail | null>(null);
  const [accountBalance, setAccountBalance] = useState<AccountBalance | null>(null);
  const [transactions, setTransactions] = useState<AccountTransactions | null>(null);
  const [accountReadState, setAccountReadState] = useState<"idle" | "loading" | "ready" | "stale" | "empty">("idle");
  const [accountEvidenceState, setAccountEvidenceState] = useState<"idle" | "loading" | "ready" | "stale">("idle");
  const [accountDetailError, setAccountDetailError] = useState("");
  const [transactionReadError, setTransactionReadError] = useState("");
  const [balanceReadError, setBalanceReadError] = useState("");

  const [onboardName, setOnboardName] = useState("");
  const [onboardDocument, setOnboardDocument] = useState("");
  const [onboardReview, setOnboardReview] = useState(false);
  const [onboardResult, setOnboardResult] = useState<{ partyId: string; onboardingCaseId: string } | null>(null);
  const [onboardStatus, setOnboardStatus] = useState<{ state: string; reasonCode?: string; lastUpdatedPosition?: number } | null>(null);

  const [businessDate, setBusinessDate] = useState(nyDate());
  const [products, setProducts] = useState<Product[]>([]);
  const [selectedProductId, setSelectedProductId] = useState("");
  const [openingAmount, setOpeningAmount] = useState("500.00");
  const [openReview, setOpenReview] = useState(false);
  const [openedAccount, setOpenedAccount] = useState<{ id: string; accountReference?: string | null; request?: PendingWrite } | null>(null);

  const [movementType, setMovementType] = useState<"deposit" | "withdrawal">("deposit");
  const [movementAmount, setMovementAmount] = useState("");
  const [movementDate, setMovementDate] = useState(nyDate());
  const [movementReview, setMovementReview] = useState(false);
  const [movementResult, setMovementResult] = useState("");
  const [transactionObservationMessage, setTransactionObservationMessage] = useState("");
  const [transactionTarget, setTransactionTarget] = useState<{ accountId: string; transactionId: string; request: PendingWrite } | null>(null);

  const [catalog, setCatalog] = useState<Page<ProductCatalogItem> | null>(null);
  const [draftProductName, setDraftProductName] = useState("");
  const [draftProductType, setDraftProductType] = useState("");
  const [draftFriendlyCode, setDraftFriendlyCode] = useState("");
  const [productEffectiveFrom, setProductEffectiveFrom] = useState(nyDate());
  const [productCurrency, setProductCurrency] = useState("");
  const [productRate, setProductRate] = useState("");
  const [productDayCount, setProductDayCount] = useState("");
  const [productRounding, setProductRounding] = useState("");
  const [productPreparation, setProductPreparation] = useState<ProductPreparation | null>(null);

  const [statementRows, setStatementRows] = useState<Page<StatementRow> | null>(null);
  const [selectedStatementId, setSelectedStatementId] = useState("");
  const [statementArtifact, setStatementArtifact] = useState<StatementArtifact | null>(null);
  const [selectedRevision, setSelectedRevision] = useState(0);

  const [opsJourney, setOpsJourney] = useState<OpsJourney>(() => ({ period: previousCompletedMonth() }));
  const opsRef = useRef<OpsJourney>(opsJourney);
  const [opsReadiness, setOpsReadiness] = useState<PeriodReadiness | null>(null);
  const [eodObservation, setEodObservation] = useState<Record<string, unknown> | null>(null);
  const [opsAccountId, setOpsAccountId] = useState("");

  const roleSet = new Set(session?.roles ?? []);
  const canTellerRead = roleSet.has("teller") || roleSet.has("customer-service");
  const canOnboard = roleSet.has("teller") || roleSet.has("customer-service");
  const canTellerWrite = roleSet.has("teller");
  const canOps = roleSet.has("ops");
  const canFinanceRead = canOps || roleSet.has("auditor");
  const canMonthEnd = canOps && session?.capabilities?.monthEnd === true;

  function persistPending(next: PendingWrite | null, tenant = session?.tenantId) {
    if (!activeRef.current) return;
    pendingRef.current = next;
    setPending(next);
    if (!tenant) return;
    const key = `core-banking-portal.pending.${tenant}`;
    if (next) sessionStorage.setItem(key, JSON.stringify(next));
    else sessionStorage.removeItem(key);
  }

  function sameRequest(left: PendingWrite, right: PendingWrite) {
    return left.key === right.key && left.operation === right.operation &&
      left.path === right.path && sameBody(left.body, right.body);
  }

  function replacePending(request: PendingWrite, next: Partial<Pick<PendingWrite, "acceptedId" | "outcomeUnknown">>) {
    const current = pendingRef.current;
    if (!activeRef.current || !current || !sameRequest(current, request)) return null;
    const replacement = { ...current, ...next };
    persistPending(replacement);
    return replacement;
  }

  function clearPending(request: PendingWrite | null | undefined) {
    const current = pendingRef.current;
    if (request && current && sameRequest(current, request) &&
      current.acceptedId === request.acceptedId) {
      persistPending(null);
    }
  }

  function acceptedRequest(operation: string, path: string, acceptedId: string, key?: string) {
    const current = pendingRef.current;
    return current?.operation === operation && current.path === path &&
      current.acceptedId === acceptedId && current.key === key ? current : null;
  }

  function saveOps(next: OpsJourney) {
    if (!activeRef.current) return;
    opsRef.current = next;
    setOpsJourney(next);
    if (session?.tenantId)
      sessionStorage.setItem(`core-banking-portal.operations.${session.tenantId}`, JSON.stringify(next));
  }

  async function api<T>(
    path: string,
    method: "GET" | "POST" = "GET",
    body?: unknown,
    key?: string,
  ): Promise<T> {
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
    const text = await response.text();
    let data: unknown;
    try {
      data = parseJson(text);
    } catch {
      data = text;
    }
    if (response.status === 401 && activeRef.current) {
      accountReadGeneration.current++;
      setBrowsePage(null);
      setBrowsePageNumber(1);
      setBrowseSelection(null);
      setBrowseState("idle");
      setAuth("anonymous");
      setSession(null);
      setCsrfToken("");
      setSessionMessage("Your signed-in session or access token expired. Sign in again; pending same-bank requests remain available for reconciliation.");
    }
    if (!response.ok) throw new ApiError(response.status, errorText(data, response.status), data);
    return data as T;
  }

  async function write<T>(operation: string, path: string, body: unknown): Promise<{ result: T; request: PendingWrite } | null> {
    if (!session || !activeRef.current || writeInFlight.current) return null;
    const existing = pendingRef.current;
    let request: PendingWrite;
    if (existing) {
      if (existing.operation !== operation || existing.path !== path || !sameBody(existing.body, body)) {
        setFeedback("A previous write outcome is still unresolved. Reconcile or explicitly replay that exact request before starting another write.");
        setFeedbackKind("error");
        return null;
      }
      request = existing;
    } else {
      request = { operation, path, body, key: idempotencyKey(), outcomeUnknown: false };
      setMovementResult("");
      setTransactionTarget(null);
      setTransactionObservationMessage("");
      setOpenedAccount(null);
    }
    persistPending(request);
    writeInFlight.current = true;
    const finishBusy = beginBusy();
    setFeedback(existing ? "Sending the unchanged request with its original idempotency key…" : "Submitting once. No automatic POST retries are used.");
    setFeedbackKind("status");
    try {
      const result = await api<T>(path, "POST", request.body, request.key);
      const fields: Record<string, string> = {
        onboard: "partyId", "open-account": "id", deposit: "transactionId", withdrawal: "transactionId",
        "product-draft": "productId", eod: "jobId", daily: "runKey", "month-end": "periodId",
        "close-period": "periodId", "issue-statement": "statementId",
      };
      const acceptedId = (result as Record<string, unknown>)[fields[operation]];
      const accepted = replacePending(request, typeof acceptedId === "string" ? { acceptedId } : {});
      if (!accepted) return null;
      return { result, request: accepted };
    } catch (error) {
      if (!activeRef.current || !pendingRef.current || !sameRequest(pendingRef.current, request)) return null;
      if (definitiveRejection(error, request)) {
        clearPending(request);
        setFeedback(`${error.detail} The API rejected this request before execution; correct the details and review again.`);
      } else {
        replacePending(request, { outcomeUnknown: true });
        setFeedback(`${error instanceof Error ? error.message : "The outcome is unknown."} Keep this request and key unchanged; reconcile before an explicit same-key replay.`);
      }
      setFeedbackKind("error");
      return null;
    } finally {
      writeInFlight.current = false;
      finishBusy();
    }
  }

  async function retryPending(): Promise<unknown | null> {
    const current = pendingRef.current;
    if (!current || busy || !activeRef.current || writeInFlight.current) return null;
    writeInFlight.current = true;
    const finishBusy = beginBusy();
    setFeedback("Explicitly replaying the exact saved body with the original idempotency key…");
    setFeedbackKind("status");
    try {
      const result = await api<Record<string, unknown>>(current.path, "POST", current.body, current.key);
      if (!activeRef.current || !pendingRef.current || !sameRequest(pendingRef.current, current)) return null;
      if (current.operation === "product-draft" &&
        typeof result.productId === "string" && result.productVersion === 0) {
        setProductPreparation({ productId: result.productId });
        clearPending(current);
        setFeedback("The original draft request was replayed with its saved idempotency key. Products returned the same product ID.");
        setFeedbackKind("status");
        return result;
      }
      const returnedId = ["transactionId", "jobId", "periodId", "statementId", "runKey", "id"]
        .map((field) => result[field])
        .find((value): value is string => typeof value === "string");
      const accepted = replacePending(current, returnedId ? { acceptedId: returnedId } : {});
      if (!accepted) return null;
      setFeedback(returnedId
        ? `API returned accepted ID ${returnedId}. Reconcile with its read API; this replay did not create a new key.`
        : "API response received. Reconcile through the operation’s read API; the saved body and key remain unchanged.");
      if ((current.operation === "deposit" || current.operation === "withdrawal") &&
        typeof result.transactionId === "string") {
        const accountId = current.path.match(/^\/bff\/accounts\/([0-9a-f-]{36})\/(?:deposits|withdrawals)$/i)?.[1];
        if (accountId) {
          setTransactionTarget({ accountId, transactionId: result.transactionId, request: accepted });
          setMovementResult(`Accounts returned transaction ${result.transactionId} for the unchanged request; waiting for its read model observation.`);
          setSelectedAccountId(accountId);
          await refreshTransactionEvidence(accountId, result.transactionId, accepted);
        }
      } else if (current.operation === "open-account" && typeof result.id === "string") {
        const opened = { id: result.id, accountReference: typeof result.accountReference === "string" ? result.accountReference : null, request: accepted };
        setOpenedAccount(opened);
        const balance = await boundedRead(
          () => api<AccountBalance>(`/bff/accounts/${encodeURIComponent(opened.id)}/balance`),
          (value) => value.accountId === opened.id,
          "Opening balance projection",
        );
        if (balance) {
          setAccountBalance(balance);
          clearPending(accepted);
        }
      } else if (current.operation === "onboard" && typeof result.partyId === "string" &&
        typeof result.onboardingCaseId === "string") {
        setOnboardResult({ partyId: result.partyId, onboardingCaseId: result.onboardingCaseId });
        const status = await boundedRead(
          () => api<{ state: string; reasonCode?: string; lastUpdatedPosition?: number }>(
            `/bff/party/${encodeURIComponent(result.partyId as string)}/onboarding`,
          ),
          () => true,
          "Onboarding status",
        );
        if (status) {
          setOnboardStatus(status);
          clearPending(accepted);
        }
      } else if (current.operation === "eod" && typeof result.jobId === "string") {
        saveOps({ ...opsRef.current, eodJobId: result.jobId, eodRequestKey: current.key });
      } else if (current.operation === "daily" && typeof result.runKey === "string") {
        saveOps({ ...opsRef.current, dailyRunKey: result.runKey, dailyAccepted: true });
        clearPending(accepted);
      } else if (current.operation === "month-end" && typeof result.periodId === "string") {
        saveOps({ ...opsRef.current, periodId: result.periodId, capitalizationAccepted: true });
        clearPending(accepted);
      } else if (current.operation === "close-period" && typeof result.periodId === "string") {
        saveOps({ ...opsRef.current, closeAccepted: true, closeRequestKey: current.key });
      } else if (current.operation === "issue-statement" && typeof result.statementId === "string") {
        saveOps({ ...opsRef.current, statementId: result.statementId, accountId: (current.body as { accountId: string }).accountId, statementAccepted: true, statementRequestKey: current.key });
      }
      return result;
    } catch (error) {
      if (!activeRef.current || !pendingRef.current || !sameRequest(pendingRef.current, current)) return null;
      if (definitiveRejection(error, current)) {
        clearPending(current);
        setFeedback(`${error.detail} The API rejected this request before execution.`);
      } else {
        replacePending(current, { outcomeUnknown: true });
        setFeedback(`${error instanceof Error ? error.message : "The outcome is unknown."} Saved body and key are unchanged.`);
      }
      setFeedbackKind("error");
      return null;
    } finally {
      writeInFlight.current = false;
      finishBusy();
    }
  }

  useEffect(() => {
    activeRef.current = true;
    let active = true;
    void fetch("/bff/session", { credentials: "same-origin", cache: "no-store" })
      .then(async (response) => {
        if (response.status === 401) {
          if (active) setAuth("anonymous");
          return;
        }
        if (response.status === 403) {
          if (active) setAuth("blocked");
          return;
        }
        if (!response.ok) throw new Error(`Session check returned HTTP ${response.status}.`);
        const signedIn = parseJson<Session>(await response.text());
        if (!active) return;

        const identity = `${signedIn.tenantId}|${signedIn.user}|${[...signedIn.roles].sort().join(",")}`;
        const priorIdentity = sessionStorage.getItem("core-banking-portal.identity");
        if (priorIdentity && priorIdentity !== identity) {
          for (const key of ["partyId", "onboardingCaseId", "productId", "productVersion", "accountId", "financeAccountId"]) {
            sessionStorage.removeItem(`core-banking-portal.${key}`);
          }
          setSelectedParty(null);
          accountReadGeneration.current++;
          setBrowsePage(null);
          setBrowsePageNumber(1);
          setBrowseSelection(null);
          setBrowseState("idle");
          setBrowseError("");
          setAccounts([]);
          setSelectedAccountId("");
          setAccountDetail(null);
          setAccountBalance(null);
          setTransactions(null);
          setAccountReadState("idle");
          setAccountEvidenceState("idle");
          setAccountDetailError("");
          setTransactionReadError("");
          setBalanceReadError("");
          setTransactionObservationMessage("");
          setProducts([]);
          setSelectedProductId("");
          setCatalog(null);
          setProductPreparation(null);
          setStatementRows(null);
          setStatementArtifact(null);
          setSelectedStatementId("");
        }
        sessionStorage.setItem("core-banking-portal.identity", identity);
        setSession(signedIn);
        setCsrfToken(signedIn.csrfToken);
        setAuth(signedIn.roles.some((role) => ["teller", "customer-service", "ops", "auditor"].includes(role))
          ? "staff" : "blocked");
        const savedPending = sessionStorage.getItem(`core-banking-portal.pending.${signedIn.tenantId}`);
        if (savedPending) {
          try {
            const parsed = JSON.parse(savedPending) as PendingWrite;
            pendingRef.current = parsed;
            setPending(parsed);
          } catch {
            sessionStorage.removeItem(`core-banking-portal.pending.${signedIn.tenantId}`);
          }
        }
        const savedOps = sessionStorage.getItem(`core-banking-portal.operations.${signedIn.tenantId}`);
        if (savedOps) {
          try {
            const parsed = JSON.parse(savedOps) as OpsJourney;
            opsRef.current = parsed;
            setOpsJourney(parsed);
          } catch {
            sessionStorage.removeItem(`core-banking-portal.operations.${signedIn.tenantId}`);
          }
        }
      })
      .catch((error: unknown) => {
        if (active) {
          setAuth("anonymous");
          setSessionMessage(error instanceof Error ? error.message : "The signed-in session could not be checked.");
        }
      });
    return () => {
      active = false;
      activeRef.current = false;
      accountReadGeneration.current++;
      busyOwners.current.clear();
    };
  }, []);

  useEffect(() => {
    document.getElementById("page-title")?.focus();
  }, [view]);

  useEffect(() => {
    if (browseSelection) document.getElementById("account-detail-heading")?.focus();
  }, [browseSelection]);

  async function searchCustomers(query = partyQuery, eligibility = "eligible") {
    const trimmed = query.trim();
    if (trimmed.length < 2) {
      setPartyResults(null);
      setFeedback("Enter at least two characters to search by customer name.");
      setFeedbackKind("error");
      return;
    }
    const finishBusy = beginBusy();
    setFeedback("Searching the signed-in bank's Party directory…");
    setFeedbackKind("status");
    try {
      const page = await api<Page<Party>>(
        `/bff/parties?query=${encodeURIComponent(trimmed)}&eligibility=${eligibility}&page=1&pageSize=20`,
      );
      setPartyResults(page);
      setFeedback(page.items.length
        ? `${page.totalItems} matching customer${page.totalItems === 1 ? "" : "s"} returned by Party.`
        : "No matching customers are visible. Try another name; an empty page is not proof of account absence.");
      setFeedbackKind("status");
    } catch (error) {
      setPartyResults(null);
      setFeedback(error instanceof Error ? error.message : "Customer search could not be completed.");
      setFeedbackKind("error");
    } finally {
      finishBusy();
    }
  }

  async function chooseParty(party: Party) {
    setSelectedParty(party);
    setAccounts([]);
    setSelectedAccountId("");
    setAccountDetail(null);
    setAccountBalance(null);
    setTransactions(null);
    setAccountEvidenceState("idle");
    setAccountDetailError("");
    setTransactionReadError("");
    setBalanceReadError("");
    setTransactionObservationMessage("");
    setStatementRows(null);
    setStatementArtifact(null);
    setSelectedStatementId("");
    setAccountReadState("loading");
    const finishBusy = beginBusy();
    try {
      const page = await api<Page<Account>>(`/bff/parties/${encodeURIComponent(party.partyId)}/accounts?page=1&pageSize=100`);
      setAccounts(page.items);
      setAccountReadState(page.items.length ? "ready" : "empty");
      setFeedback(page.items.length
        ? `${page.items.length} account${page.items.length === 1 ? "" : "s"} returned for ${party.displayName}.`
        : `No accounts are visible for ${party.displayName}. This empty page does not mean the Party is absent.`);
      setFeedbackKind("status");
    } catch (error) {
      setAccountReadState("stale");
      setFeedback(error instanceof Error ? error.message : "Account lookup is unavailable.");
      setFeedbackKind("error");
    } finally {
      finishBusy();
    }
  }

  async function loadPublishedProducts(date = businessDate) {
    const finishBusy = beginBusy();
    setFeedback(`Checking published products effective on ${date}…`);
    setFeedbackKind("status");
    try {
      const values = await api<Product[]>(`/bff/products?asOf=${encodeURIComponent(date)}`);
      setProducts(values);
      if (values.length && !values.some((product) => product.productId === selectedProductId))
        setSelectedProductId(values[0].productId);
      setFeedback(values.length
        ? `${values.length} published product${values.length === 1 ? "" : "s"} effective on ${date}.`
        : `No published product is available on ${date}.`);
      setFeedbackKind("status");
    } catch (error) {
      setProducts([]);
      setFeedback(error instanceof Error ? error.message : "Product availability is unknown.");
      setFeedbackKind("error");
    } finally {
      finishBusy();
    }
  }

  async function readProductViews(asOf: string, target?: { productId: string; productVersion: number }) {
    const [nextCatalog, nextProducts] = await Promise.all([
      api<Page<ProductCatalogItem>>("/bff/products/catalog?status=all&page=1&pageSize=100"),
      api<Product[]>(`/bff/products?asOf=${encodeURIComponent(asOf)}`),
    ]);
    setCatalog(nextCatalog);
    setProducts(nextProducts);
    const selectable = target && nextProducts.find(product =>
      product.productId === target.productId && product.productVersion === target.productVersion);
    if (selectable) setSelectedProductId(selectable.productId);
    return !!selectable;
  }

  async function refreshProductViews(asOf = businessDate) {
    const finishBusy = beginBusy();
    setFeedback(`Reading the Operations catalog and products effective on ${asOf}…`);
    setFeedbackKind("status");
    try {
      await readProductViews(asOf);
      setFeedback(`Catalog and effective-product reads returned for ${asOf}.`);
    } catch (error) {
      setFeedback(error instanceof Error ? error.message : "Product catalog read unresolved.");
      setFeedbackKind("error");
    } finally {
      finishBusy();
    }
  }

  async function createProductDraft(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const body = {
      name: draftProductName.trim(),
      productType: draftProductType,
      friendlyCode: draftFriendlyCode,
    };
    const outcome = await write<ProductCommandResult>("product-draft", "/bff/products", body);
    if (!outcome) return;
    const { result, request } = outcome;
    if (!result.productId || result.productVersion !== 0) {
      setFeedback("The Products response did not contain a valid draft identity. Keep the saved request and reconcile before continuing.");
      setFeedbackKind("error");
      return;
    }
    clearPending(request);
    setProductPreparation({ productId: result.productId });
    setFeedback("Products API accepted the draft. The returned product ID is retained for terms; no identifier was invented.");
    setFeedbackKind("status");
  }

  async function defineProductTerms(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!productPreparation) return;
    const rate = Number(productRate);
    if (!Number.isFinite(rate) || rate < 0 || rate > 1) {
      setFeedback("Enter an annual interest rate from 0 through 1.");
      setFeedbackKind("error");
      return;
    }
    const terms = {
      effectiveFrom: productEffectiveFrom,
      currency: productCurrency,
      annualInterestRate: rate,
      feeRules: [] as [],
      dayCountConvention: productDayCount,
      roundingPolicy: productRounding,
    };
    const current = { ...productPreparation, terms, uncertainStep: "terms" as const };
    setProductPreparation(current);
    const finishBusy = beginBusy();
    setFeedback("Submitting the selected terms once; this endpoint has no idempotency receipt.");
    setFeedbackKind("status");
    try {
      const result = await api<ProductCommandResult>(
        `/bff/products/${encodeURIComponent(current.productId)}/versions`, "POST", terms);
      if (result.productId !== current.productId || result.productVersion < 1)
        throw new Error("The Products response did not confirm the requested product and version.");
      setProductPreparation({ ...current, productVersion: result.productVersion, uncertainStep: undefined });
      setFeedback(`Products API defined version ${result.productVersion} for the returned product.`);
      setFeedbackKind("status");
    } catch (error) {
      const rejectedBeforeExecution = error instanceof ApiError && error.status === 400;
      if (rejectedBeforeExecution)
        setProductPreparation({ ...current, uncertainStep: undefined });
      setFeedback(rejectedBeforeExecution
        ? `${error.detail} Correct the terms and submit a new review.`
        : `${error instanceof Error ? error.message : "The outcome is unresolved."} Read the product state before deciding what to do next; no automatic retry was made.`);
      setFeedbackKind("error");
    } finally {
      finishBusy();
    }
  }

  async function publishPreparedProduct() {
    if (!productPreparation?.productVersion) return;
    const current = { ...productPreparation, uncertainStep: "publish" as const };
    setProductPreparation(current);
    const finishBusy = beginBusy();
    setFeedback("Submitting publication once; the catalog read will separately confirm availability.");
    setFeedbackKind("status");
    try {
      const result = await api<ProductCommandResult>(
        `/bff/products/${encodeURIComponent(current.productId)}/versions/${current.productVersion}/publish`, "POST");
      if (result.productId !== current.productId || result.productVersion !== current.productVersion)
        throw new Error("The Products response did not confirm the requested publication.");
      setProductPreparation({ ...current, uncertainStep: undefined, publicationAccepted: true });
      const selectable = await readProductViews(businessDate, {
        productId: current.productId,
        productVersion: current.productVersion,
      });
      setProductPreparation({
        ...current,
        uncertainStep: undefined,
        publicationAccepted: true,
        publishedObserved: selectable,
      });
      setFeedback(selectable
        ? "The published product is present in the effective-date list and selected for account opening."
        : "The publish request returned, but the effective-date product read did not include this version. Refresh and reconcile; it is not shown as selectable.");
      setFeedbackKind(selectable ? "status" : "error");
    } catch (error) {
      setFeedback(`${error instanceof Error ? error.message : "The outcome is unresolved."} Read the product state before deciding what to do next; no automatic retry was made.`);
      setFeedbackKind("error");
    } finally {
      finishBusy();
    }
  }

  async function reconcilePreparedProduct() {
    if (!productPreparation) return;
    const finishBusy = beginBusy();
    setFeedback("Reading the Products API's current aggregate state; no write will be repeated.");
    setFeedbackKind("status");
    try {
      const current = productPreparation;
      const detail = await api<ProductDetail>(`/bff/products/${encodeURIComponent(current.productId)}`);
      if (detail.id !== current.productId) throw new Error("The Products read returned a different product.");
      const version = current.productVersion
        ? detail.versions.find(item => item.version === current.productVersion)
        : current.terms && detail.versions.find(item =>
          item.terms.effectiveFrom === current.terms?.effectiveFrom &&
          item.terms.currency === current.terms?.currency &&
          item.terms.annualInterestRate === current.terms?.annualInterestRate &&
          item.terms.dayCountConvention === current.terms?.dayCountConvention &&
          item.terms.roundingPolicy === current.terms?.roundingPolicy);
      if (!version) {
        setFeedback("The exact draft/version is not present in the Products read. The prior write remains unresolved; it was not repeated.");
        setFeedbackKind("error");
        return;
      }
      if (current.uncertainStep === "publish" && !version.published) {
        setFeedback(`Products API shows version ${version.version} is still unpublished. The earlier publish outcome remains unresolved; it was not repeated.`);
        setFeedbackKind("error");
        return;
      }
      const next = {
        ...current,
        productVersion: version.version,
        uncertainStep: undefined,
        publicationAccepted: version.published || current.publicationAccepted,
        publishedObserved: version.published,
      };
      setProductPreparation(next);
      if (version.published) {
        const selectable = await readProductViews(businessDate, {
          productId: current.productId,
          productVersion: version.version,
        });
        setProductPreparation({ ...next, publishedObserved: selectable });
        setFeedback(selectable
          ? "The published version is observed in the effective-date list and selected for account opening."
          : "The product version is published, but not effective in the selected date's product list.");
      } else {
        setFeedback(`Products API confirms version ${version.version} exists and is not published.`);
      }
      setFeedbackKind("status");
    } catch (error) {
      setFeedback(error instanceof Error ? error.message : "Product state read unresolved.");
      setFeedbackKind("error");
    } finally {
      finishBusy();
    }
  }

  async function loadAccountEvidence(accountId = selectedAccountId) {
    if (!accountId) return;
    const generation = ++accountReadGeneration.current;
    setAccountEvidenceState("loading");
    setAccountDetailError("");
    setTransactionReadError("");
    setBalanceReadError("");
    setAccountDetail(null);
    setAccountBalance(null);
    setTransactions(null);
    setTransactionObservationMessage("");
    const finishBusy = beginBusy();
    try {
      const [detailRead, balanceRead, transactionRead] = await Promise.allSettled([
        api<AccountDetail>(`/bff/accounts/${encodeURIComponent(accountId)}`),
        api<AccountBalance>(`/bff/accounts/${encodeURIComponent(accountId)}/balance`),
        api<AccountTransactions>(`/bff/accounts/${encodeURIComponent(accountId)}/transactions`),
      ]);
      if (!activeRef.current || generation !== accountReadGeneration.current) return;
      const detailError = detailRead.status === "rejected"
        ? `Account detail read unresolved: ${detailRead.reason instanceof Error ? detailRead.reason.message : "unknown error"}`
        : detailRead.value.id !== accountId ? "Account detail read returned a different account ID." : "";
      const transactionError = transactionRead.status === "rejected"
        ? `Transaction list read unresolved: ${transactionRead.reason instanceof Error ? transactionRead.reason.message : "unknown error"}`
        : transactionRead.value.accountId !== accountId ? "Transaction list read returned a different account ID." : "";
      if (detailRead.status === "fulfilled" && !detailError) setAccountDetail(detailRead.value);
      if (transactionRead.status === "fulfilled" && !transactionError) setTransactions(transactionRead.value);
      if (balanceRead.status === "fulfilled" && balanceRead.value.accountId === accountId) setAccountBalance(balanceRead.value);
      else if (balanceRead.status === "fulfilled") setBalanceReadError("Balance read returned a different account ID.");
      else setBalanceReadError(`Balance read unresolved: ${balanceRead.reason instanceof Error ? balanceRead.reason.message : "unknown error"}`);
      setAccountDetailError(detailError);
      setTransactionReadError(transactionError);
      setAccountEvidenceState(detailError || transactionError ? "stale" : "ready");
    } finally {
      finishBusy();
    }
  }

  async function boundedRead<T>(
    read: () => Promise<T>,
    matches: (result: T) => boolean,
    label: string,
    reportStatus: (message: string) => void = (message) => {
      setFeedback(message);
      setFeedbackKind("status");
    },
  ): Promise<T | null> {
    const finishBusy = beginBusy();
    const started = Date.now();
    try {
      for (let attempt = 0; activeRef.current && attempt < 6 && Date.now() - started < 30_000; attempt += 1) {
        try {
          const result = await read();
          if (!activeRef.current) return null;
          if (matches(result)) return result;
        } catch (error) {
          if (!activeRef.current) return null;
          if (!(error instanceof ApiError) || error.status !== 404) throw error;
        }
        reportStatus(`${label} is not observed yet (${attempt + 1}/6). Selection and accepted IDs are retained; polling is bounded.`);
        if (attempt < 5) await new Promise((resolve) => window.setTimeout(resolve, Math.min(800 + attempt * 400, 2_400)));
      }
      return null;
    } finally {
      finishBusy();
    }
  }

  function currentProduct(): Product | undefined {
    return products.find((item) => item.productId === selectedProductId);
  }

  async function submitOnboarding() {
    if (!onboardName.trim() || !onboardDocument.trim()) {
      setFeedback("Enter a customer name and document reference.");
      setFeedbackKind("error");
      return;
    }
    const body = { syntheticName: onboardName.trim(), syntheticDocument: onboardDocument.trim() };
    const outcome = await write<{ partyId: string; onboardingCaseId: string }>("onboard", "/bff/party/onboard", body);
    if (!outcome) return;
    const { result, request } = outcome;
    setOnboardResult(result);
    setFeedback("Party registration returned. Checking the Party-owned onboarding read; eligibility is not inferred from the write response.");
    setFeedbackKind("status");
    const status = await boundedRead(
      () => api<{ state: string; reasonCode?: string; lastUpdatedPosition?: number }>(
        `/bff/party/${encodeURIComponent(result.partyId)}/onboarding`,
      ),
      () => true,
      "Onboarding status",
    ).catch((error: unknown) => {
      setFeedback(error instanceof Error ? error.message : "Onboarding status could not be read.");
      setFeedbackKind("error");
      return null;
    });
    if (status) {
      setOnboardStatus(status);
      clearPending(request);
      setFeedback(`Party API reports ${status.state}. This is the observed onboarding state for this bank.`);
      setFeedbackKind("status");
      setOnboardName("");
      setOnboardDocument("");
      setOnboardReview(false);
    }
  }

  async function submitAccountOpen() {
    const product = currentProduct();
    if (!selectedParty || selectedParty.eligibility.toLowerCase() !== "eligible" || !product) {
      setFeedback("Choose an eligible customer and a product confirmed as published for the business date.");
      setFeedbackKind("error");
      return;
    }
    if (!/^\d+(?:\.\d{1,2})?$/.test(openingAmount) || Number(openingAmount) < 0) {
      setFeedback("Opening amount must be zero or a positive amount with at most two decimal places.");
      setFeedbackKind("error");
      return;
    }
    const body = {
      openingAmount: Number(openingAmount),
      currency: product.terms?.currency ?? "USD",
      partyId: selectedParty.partyId,
      productId: product.productId,
      productVersion: product.productVersion,
      asOf: businessDate,
    };
    const outcome = await write<{ id: string; accountReference?: string | null }>("open-account", "/bff/accounts", body);
    if (!outcome) return;
    const { result, request } = outcome;
    setOpenedAccount({ ...result, request });
    const account = await boundedRead(
      () => api<AccountBalance>(`/bff/accounts/${encodeURIComponent(result.id)}/balance`),
      (value) => value.accountId === result.id,
      "Opening balance projection",
    ).catch((error: unknown) => {
      setFeedback(error instanceof Error ? error.message : "Opening balance has not been observed.");
      setFeedbackKind("error");
      return null;
    });
    if (account) {
      await chooseParty(selectedParty);
      setSelectedAccountId(result.id);
      setAccountBalance(account);
      setAccountReadState("ready");
      setFeedback("Account opening is committed. The current balance below is a separate Accounts projection read.");
      clearPending(request);
    } else {
      setFeedback("Account opening returned an account ID, but the balance projection was not observed within the bounded read. The account ID is retained.");
      setFeedbackKind("status");
    }
    setOpenReview(false);
  }

  async function refreshOpenedBalance() {
    if (!openedAccount) return;
    const finishBusy = beginBusy();
    try {
      const result = await boundedRead(
        () => api<AccountBalance>(`/bff/accounts/${encodeURIComponent(openedAccount.id)}/balance`),
        (value) => value.accountId === openedAccount.id,
        "Opening balance projection",
      );
      if (result) {
        setAccountBalance(result);
        setSelectedAccountId(openedAccount.id);
        clearPending(openedAccount.request);
        setFeedback("Opening balance is now observed in the Accounts projection.");
        setFeedbackKind("status");
      } else {
        setFeedback("Opening balance remains unobserved. Keep the account ID and reconcile later.");
        setFeedbackKind("error");
      }
    } catch (error) {
      setFeedback(error instanceof Error ? error.message : "Opening balance read is unresolved.");
      setFeedbackKind("error");
    } finally {
      finishBusy();
    }
  }

  async function refreshTransactionEvidence(
    accountId = transactionTarget?.accountId ?? selectedAccountId,
    transactionId = transactionTarget?.transactionId,
    request = transactionTarget?.request,
  ) {
    if (!accountId) return;
    const finishBusy = beginBusy();
    setTransactionObservationMessage("Checking the transaction projection for the exact returned transaction ID…");
    try {
      const result = await boundedRead(
        () => api<AccountTransactions>(`/bff/accounts/${encodeURIComponent(accountId)}/transactions`),
        (value) => value.accountId === accountId &&
          (!transactionId || value.transactions.some((item) => item.transactionId === transactionId)),
        "Transaction",
        setTransactionObservationMessage,
      );
      if (result) {
        setTransactions(result);
        setTransactionReadError("");
        setAccountEvidenceState(accountDetailError ? "stale" : "ready");
        if (transactionId) {
          setMovementResult(`Transaction ${transactionId} was observed in the Accounts transaction projection. This does not claim concurrent available-funds safety.`);
          if (request && request.acceptedId === transactionId &&
            (request.operation === "deposit" || request.operation === "withdrawal") &&
            request.path === `/bff/accounts/${encodeURIComponent(accountId)}/${request.operation === "deposit" ? "deposits" : "withdrawals"}`) {
            setTransactionTarget({ accountId, transactionId, request });
            clearPending(request);
          }
        } else {
          setTransactionObservationMessage("Account transactions were refreshed from Accounts.");
        }
        if (transactionId) setTransactionObservationMessage("");
        try {
          const balance = await api<AccountBalance>(`/bff/accounts/${encodeURIComponent(accountId)}/balance`);
          if (balance.accountId !== accountId) throw new Error("The returned balance belongs to a different account.");
          setAccountBalance(balance);
          setBalanceReadError("");
        } catch (error) {
          setAccountBalance(null);
          setBalanceReadError(`Balance read unresolved: ${error instanceof Error ? error.message : "unknown error"}`);
        }
      } else {
        setAccountEvidenceState("stale");
        setTransactionReadError("Transaction evidence is unresolved.");
        setTransactionObservationMessage("The transaction ID was not observed within the bounded poll. Keep the same request/key and reconcile later; no success is claimed.");
      }
    } catch (error) {
      setAccountEvidenceState("stale");
      setTransactionReadError(error instanceof Error ? `Transaction read unresolved: ${error.message}` : "Transaction evidence is unresolved.");
      setTransactionObservationMessage("Transaction read is unresolved. Keep the accepted ID and reconcile later.");
    } finally {
      finishBusy();
    }
  }

  async function submitMovement() {
    const selected = accounts.find((item) => item.accountId === selectedAccountId);
    if (!selected || !/^\d+(?:\.\d{1,2})?$/.test(movementAmount) || Number(movementAmount) <= 0 ||
      !/^\d{4}-\d{2}-\d{2}$/.test(movementDate)) {
      setFeedback("Choose an account, enter a positive amount with at most two decimals, and use an explicit business date.");
      setFeedbackKind("error");
      return;
    }
    const body = { amount: Number(movementAmount), currency: selected.currency, businessDate: movementDate };
    const path = `/bff/accounts/${encodeURIComponent(selected.accountId)}/${movementType === "deposit" ? "deposits" : "withdrawals"}`;
    const outcome = await write<{ transactionId: string }>(movementType, path, body);
    if (!outcome) return;
    const { result, request } = outcome;
    const target = { accountId: selected.accountId, transactionId: result.transactionId, request };
    setTransactionTarget(target);
    setMovementResult(`${movementType === "deposit" ? "Deposit" : "Withdrawal"} was accepted by Accounts; waiting for transaction ${result.transactionId} to appear in the read model.`);
    setTransactionObservationMessage("");
    setMovementReview(false);
    await refreshTransactionEvidence(target.accountId, target.transactionId, request);
  }

  async function loadStatements(accountId = selectedAccountId): Promise<Page<StatementRow> | null> {
    if (!accountId) return null;
    const finishBusy = beginBusy();
    try {
      const result = await api<Page<StatementRow>>(
        `/bff/finance/accounts/${encodeURIComponent(accountId)}/statements?page=1&pageSize=100`,
      );
      setStatementRows(result);
      setFeedback(result.freshness?.isFresh === false
        ? "Statement list is stale relative to Finance's statement projection. Keep accepted statement IDs and refresh; do not infer completion."
        : result.items.length
          ? `${result.items.length} statement period${result.items.length === 1 ? "" : "s"} returned for the selected account.`
          : "No statement periods are currently projected for this account. Empty does not prove the account is missing or issuance failed.");
      setFeedbackKind("status");
      return result;
    } catch (error) {
      setStatementRows(null);
      setFeedback(error instanceof Error ? error.message : "Statement list could not be read.");
      setFeedbackKind("error");
      return null;
    } finally {
      finishBusy();
    }
  }

  async function loadStatementArtifact(
    statementId = selectedStatementId,
    accountId = selectedAccountId,
    expectedRevision = statementRows?.items.find((item) => item.statementId === statementId && item.accountId === accountId)?.revision,
    statementListFresh = statementRows?.freshness?.isFresh !== false,
  ): Promise<number | null> {
    if (!statementId || !accountId) return null;
    if (expectedRevision === undefined) {
      setStatementArtifact(null);
      setFeedback("Statement ID is not present in the selected account's current list; artifact observation is unresolved.");
      setFeedbackKind("error");
      return null;
    }
    if (!statementListFresh) {
      setStatementArtifact(null);
      setFeedback("The statement list is stale; the selected artifact remains unresolved until a fresh list and revision are read.");
      setFeedbackKind("error");
      return null;
    }
    const finishBusy = beginBusy();
    setStatementArtifact(null);
    setFeedback("Reading the selected immutable Finance statement artifact…");
    setFeedbackKind("status");
    try {
      const result = await api<StatementArtifact>(
        `/bff/finance/accounts/${encodeURIComponent(accountId)}/statements/${encodeURIComponent(statementId)}`,
      );
      if (result.statementId !== statementId || result.accountId !== accountId) {
        throw new Error("The returned statement artifact ID or account did not match the selected resource.");
      }
      if (result.currentRevision !== expectedRevision ||
        !result.revisions.some((item) => item.revision === expectedRevision)) {
        throw new Error(`The artifact revision did not match the statement list revision ${expectedRevision}.`);
      }
      if (!result.isFresh) {
        setFeedback(`Statement revision ${expectedRevision} is present, but Finance reports stale projection evidence. Keep the selection and refresh later; artifact observation remains unresolved.`);
        setFeedbackKind("error");
        return null;
      }
      setStatementArtifact(result);
      setSelectedRevision(expectedRevision);
      setFeedback(`Statement revision ${expectedRevision} was returned for the selected statement ID; Finance reports the projection fresh for its local event watermark.`);
      setFeedbackKind("status");
      return expectedRevision;
    } catch (error) {
      setStatementArtifact(null);
      setFeedback(error instanceof Error
        ? `Statement not observed: ${error.message}. The selected account, period, and statement ID are retained for reconciliation.`
        : "Statement artifact is unresolved. The selected ID is retained.");
      setFeedbackKind("error");
      return null;
    } finally {
      finishBusy();
    }
  }

  async function selectedAccountForFinance(accountId: string) {
    setSelectedAccountId(accountId);
    setStatementRows(null);
    setStatementArtifact(null);
    setSelectedStatementId("");
    const account = accounts.find((item) => item.accountId === accountId);
    if (account?.status === "Open") await loadStatements(accountId);
  }

  async function readOpsAccountTransactions(account: Account, throughDate: string) {
    const detail = await api<AccountDetail>(`/bff/accounts/${encodeURIComponent(account.accountId)}`);
    const snapshot = await api<AccountTransactions>(`/bff/accounts/${encodeURIComponent(account.accountId)}/transactions`);
    const datedSourceIds = snapshot.transactions
      .filter((item) => item.businessDate && item.businessDate <= throughDate)
      .map((item) => item.sourceEventId);
    const sourceIds = [...new Set([account.accountId, ...datedSourceIds])];
    if (!detail.terms) throw new Error("Accounts did not return immutable opening terms; Accruals input evidence cannot be verified.");
    type InputEvidence = {
      accountId: string;
      openingObserved: boolean;
      openingBusinessDate?: string | null;
      openingBalance?: number | null;
      productId?: string | null;
      productVersion?: number | null;
      currency?: string | null;
      terms?: unknown;
      observedSourceEventIds: string[];
      missingSourceEventIds: string[];
    };
    const chunks: string[][] = [];
    for (let index = 0; index < sourceIds.length; index += 100) chunks.push(sourceIds.slice(index, index + 100));
    const evidenceReads: InputEvidence[] = [];
    for (const chunk of chunks) {
      evidenceReads.push(await api<InputEvidence>(
        `/bff/accruals/accounts/${encodeURIComponent(account.accountId)}/input-status?businessDate=${encodeURIComponent(throughDate)}&sourceEventIds=${encodeURIComponent(chunk.join(","))}`,
      ));
    }
    const evidence = evidenceReads[0];
    const accountProductId = account.productId?.toLowerCase();
    const termsMatch = stableObject(detail.terms) === stableObject(evidence.terms);
    const exactOpeningMatch = evidence.openingObserved &&
      evidence.openingBalance === detail.openingAmount &&
      evidence.currency === detail.currency &&
      evidence.productId?.toLowerCase() === accountProductId &&
      evidence.productVersion === account.productVersion &&
      termsMatch &&
      Boolean(evidence.openingBusinessDate && evidence.openingBusinessDate <= throughDate);
    const missing = evidenceReads.reduce((total, item) => total + item.missingSourceEventIds.length, 0);
    if (!exactOpeningMatch || evidenceReads.some((item) =>
      item.accountId !== account.accountId || !item.openingObserved ||
      item.openingBalance !== evidence.openingBalance ||
      stableObject(item.terms) !== stableObject(evidence.terms)) || missing > 0) {
      throw new Error(`Accruals input evidence is incomplete or does not match the immutable Accounts opening snapshot${missing ? `; ${missing} source event ID(s) are not yet observed` : ""}. No daily/month-end command was sent.`);
    }
    return { snapshot, sourceIds };
  }

  async function readOpsReadiness() {
    const current = opsRef.current;
    const range = monthRange(current.period);
    if (!range || !current.periodId) {
      setFeedback("A capitalization result with its returned period ID is required before Finance readiness can be checked.");
      setFeedbackKind("error");
      return null;
    }
    const finishBusy = beginBusy();
    setFeedback("Reading Finance-owned period readiness…");
    setFeedbackKind("status");
    try {
      const result = await api<PeriodReadiness>(
        `/bff/finance/periods/${encodeURIComponent(current.periodId)}/readiness?periodStart=${range.start}&periodEnd=${range.end}`,
      );
      setOpsReadiness(result);
      setFeedback(result.journalsInFlight
        ? "Finance reports journals in flight. Receipt and position fields are unobserved; retry the read after the transaction settles."
        : result.closed
          ? "Finance reports this period closed."
          : result.trialBalanceFresh && result.trialBalanceBalanced && result.missingDailyCompletions.length === 0 &&
            result.missingCapitalizationCurrencies.length === 0
            ? "Finance readiness evidence is complete at this check. Close still revalidates its own prerequisites."
            : "Finance readiness is incomplete or unresolved. Missing receipts and freshness are evidence, not proof of failure.");
      setFeedbackKind("status");
      return result;
    } catch (error) {
      setFeedback(error instanceof Error ? error.message : "Finance readiness could not be read.");
      setFeedbackKind("error");
      return null;
    } finally {
      finishBusy();
    }
  }

  async function processEod() {
    const body = { correlationId: idempotencyKey() };
    const outcome = await write<{ jobId: string; accepted: boolean }>("eod", "/bff/ops/eod", body);
    if (!outcome) return;
    const { result, request } = outcome;
    const next = { ...opsRef.current, eodJobId: result.jobId, eodRequestKey: request?.key };
    saveOps(next);
    clearPending(request);
    const observed = await boundedRead(
      () => api<Record<string, unknown>>(`/bff/ops/eod/${encodeURIComponent(result.jobId)}`),
      (value) => value.jobId === result.jobId,
      "End-of-day start record",
    ).catch((error: unknown) => {
      setFeedback(error instanceof Error ? error.message : "End-of-day record is unresolved.");
      setFeedbackKind("error");
      return null;
    });
    if (observed) {
      setEodObservation(observed);
      saveOps({ ...opsRef.current, eodRecorded: true });
      setFeedback("EOD “Start recorded” is observed. EOD does not report a completed day or prove accrual/close work.");
      setFeedbackKind("status");
    } else {
      setFeedback("EOD was accepted, but its start record was not observed within the bounded poll. The accepted job ID is retained.");
      setFeedbackKind("error");
    }
  }

  async function refreshEod() {
    const jobId = opsRef.current.eodJobId;
    if (!jobId) return;
    const request = acceptedRequest("eod", "/bff/ops/eod", jobId, opsRef.current.eodRequestKey);
    const finishBusy = beginBusy();
    try {
      const value = await api<Record<string, unknown>>(`/bff/ops/eod/${encodeURIComponent(jobId)}`);
      if (value.jobId !== jobId) throw new Error("The EOD read returned a different job ID.");
      setEodObservation(value);
      saveOps({ ...opsRef.current, eodRecorded: true });
      clearPending(request);
      setFeedback("EOD start record observed. This is not a day-completed status.");
      setFeedbackKind("status");
    } catch (error) {
      setFeedback(error instanceof Error && error instanceof ApiError && error.status === 404
        ? `EOD start record ${jobId} is not visible yet. Keep the job ID and refresh; 404 is not a failure result.`
        : error instanceof Error ? error.message : "EOD read is unresolved.");
      setFeedbackKind("error");
    } finally {
      finishBusy();
    }
  }

  async function runDaily() {
    const current = opsRef.current;
    const range = monthRange(current.period);
    if (!range || !completedMonth(current.period)) {
      setFeedback("Choose a completed calendar month in the New York business calendar.");
      setFeedbackKind("error");
      return;
    }
    const selected = accounts.find((item) => item.accountId === opsAccountId);
    if (!selected) {
      setFeedback("Select the affected customer account first so its Accruals input evidence can be checked.");
      setFeedbackKind("error");
      return;
    }
    const businessDate = range.end;
    if (!current.eodRecorded) {
      setFeedback("Observe the EOD start record first. It is an audit/start fact, not day completion.");
      setFeedbackKind("error");
      return;
    }
    const finishBusy = beginBusy();
    try {
      setFeedback("Checking the exact selected account opening and transaction source IDs with Accruals before dispatch…");
      await readOpsAccountTransactions(selected, businessDate);
    } catch (error) {
      setFeedback(error instanceof Error ? error.message : "Accruals input evidence is unknown. No daily command was sent.");
      setFeedbackKind("error");
      finishBusy();
      return;
    }
    finishBusy();
    const runKey = `${session!.tenantId}:${businessDate}:Daily:calc-v1`;
    const body = {
      businessDate,
      timeZoneId: "America/New_York",
      runKey,
      calculationVersion: 1,
      correlationId: idempotencyKey(),
    };
    const outcome = await write<{ runKey: string; status: string }>("daily", "/bff/accruals/daily", body);
    if (!outcome) return;
    const { result, request } = outcome;
    saveOps({ ...opsRef.current, dailyRunKey: result.runKey, dailyAccepted: true });
    clearPending(request);
    setFeedback(`Daily accrual ${result.status}. Finance readiness, not this 202/queued response, establishes receipt evidence.`);
    setFeedbackKind("status");
  }

  async function runMonthEnd() {
    const range = monthRange(opsRef.current.period);
    if (!canMonthEnd) {
      setFeedback("Month-end accelerator is not exposed by this server environment. A capability is UI guidance, not authorization.");
      setFeedbackKind("error");
      return;
    }
    if (!range || !completedMonth(opsRef.current.period)) {
      setFeedback("Month-end requires the last day of a completed calendar month in the New York business calendar.");
      setFeedbackKind("error");
      return;
    }
    const selected = accounts.find((item) => item.accountId === opsAccountId);
    if (!selected) {
      setFeedback("Select the historical or operational account whose source inputs will be checked before capitalization.");
      setFeedbackKind("error");
      return;
    }
    const finishBusy = beginBusy();
    try {
      setFeedback("Reconciling selected-account opening and transaction source IDs through month-end with Accruals…");
      await readOpsAccountTransactions(selected, range.end);
    } catch (error) {
      setFeedback(error instanceof Error ? error.message : "Accruals source inputs are unresolved. No month-end command was sent.");
      setFeedbackKind("error");
      finishBusy();
      return;
    }
    finishBusy();
    const body = { businessDate: range.end, correlationId: idempotencyKey() };
    const outcome = await write<{ periodId: string; runKey: string; status: string }>(
      "month-end", "/bff/dev/accruals/month-end", body,
    );
    if (!outcome) return;
    const { result, request } = outcome;
    const next = { ...opsRef.current, periodId: result.periodId, capitalizationAccepted: true };
    saveOps(next);
    clearPending(request);
    setFeedback(`Month-end ${result.status}. Finance close will reuse returned period ID ${result.periodId}; this is accepted work, not completion.`);
    setFeedbackKind("status");
    await readOpsReadiness();
  }

  async function closePeriod() {
    const current = opsRef.current;
    const range = monthRange(current.period);
    if (!current.periodId || !range) {
      setFeedback("The capitalization response must provide the period ID used for this close.");
      setFeedbackKind("error");
      return;
    }
    const readiness = opsReadiness ?? await readOpsReadiness();
    if (!readiness || readiness.journalsInFlight || readiness.closed ||
      !readiness.trialBalanceFresh || readiness.trialBalanceBalanced !== true ||
      readiness.missingDailyCompletions.length > 0 || readiness.missingCapitalizationCurrencies.length > 0) {
      setFeedback("Finance readiness is not sufficient to submit close. Review its missing/stale/unobserved evidence; the close handler rechecks independently.");
      setFeedbackKind("error");
      return;
    }
    const body = {
      periodId: current.periodId,
      periodStart: range.start,
      periodEnd: range.end,
      correlationId: idempotencyKey(),
    };
    const outcome = await write<{ periodId: string; status: string }>(
      "close-period", "/bff/finance/periods/close", body,
    );
    if (!outcome) return;
    const { result, request } = outcome;
    saveOps({ ...opsRef.current, closeAccepted: true, closeRequestKey: request?.key });
    clearPending(request);
    setFeedback(`Close ${result.status}. Polling Finance's closed-period read; 202 is not completion.`);
    setFeedbackKind("status");
    await observeClosedPeriod(current.periodId);
  }

  async function observeClosedPeriod(periodId = opsRef.current.periodId) {
    if (!periodId) return;
    const request = acceptedRequest("close-period", "/bff/finance/periods/close", periodId, opsRef.current.closeRequestKey);
    const value = await boundedRead(
      () => api<{ periodId: string; periodStart: string; periodEnd: string; closedAt: string }>(
        `/bff/finance/periods/${encodeURIComponent(periodId)}`,
      ),
      (result) => result.periodId === periodId,
      "Closed-period read",
    ).catch((error: unknown) => {
      setFeedback(error instanceof Error
        ? `Period close is not observed: ${error.message}. Keep the accepted period ID and refresh; 404 is unresolved.`
        : "Period close is unresolved; the accepted period ID is retained.");
      setFeedbackKind("error");
      return null;
    });
    if (value) {
      saveOps({ ...opsRef.current, closed: true });
      clearPending(request);
      setFeedback(`Finance confirms period ${periodId} closed ${value.periodStart} through ${value.periodEnd}.`);
      setFeedbackKind("status");
    }
  }

  async function issueStatement() {
    const current = opsRef.current;
    const range = monthRange(current.period);
    const selected = accounts.find((item) => item.accountId === opsAccountId);
    if (!current.closed || !selected || !range || !selected.productId || !selected.productVersion) {
      setFeedback("Confirm the closed period and select an account with resolved product identity before issuing.");
      setFeedbackKind("error");
      return;
    }
    if (!current.statementId) {
      saveOps({ ...current, statementId: idempotencyKey(), accountId: selected.accountId });
    }
    const statementId = opsRef.current.statementId ?? current.statementId ?? "";
    const body = {
      statementId,
      accountId: selected.accountId,
      productId: selected.productId,
      productVersion: selected.productVersion,
      periodStart: range.start,
      periodEnd: range.end,
      correlationId: idempotencyKey(),
    };
    const outcome = await write<{ statementId: string; status: string }>(
      "issue-statement", "/bff/finance/statements", body,
    );
    if (!outcome) return;
    const { result, request } = outcome;
    saveOps({
      ...opsRef.current,
      statementId: result.statementId,
      statementAccepted: true,
      statementRequestKey: request?.key,
      accountId: selected.accountId,
      statementObserved: false,
      statementRevision: undefined,
      statementListedRevision: undefined,
      statementListFresh: undefined,
    });
    clearPending(request);
    setFeedback(`Statement ${result.status}. Checking Finance's account-period list for ${result.statementId}; acceptance is not projection completion.`);
    setFeedbackKind("status");
    await observeStatement(result.statementId, selected.accountId);
  }

  async function observeStatement(statementId = opsRef.current.statementId, accountId = opsRef.current.accountId) {
    if (!statementId || !accountId) return;
    const candidate = acceptedRequest("issue-statement", "/bff/finance/statements", statementId, opsRef.current.statementRequestKey);
    const request = (candidate?.body as { accountId?: string } | undefined)?.accountId === accountId ? candidate : null;
    saveOps({
      ...opsRef.current,
      statementId,
      accountId,
      statementObserved: false,
      statementRevision: undefined,
      statementListedRevision: undefined,
      statementListFresh: undefined,
    });
    setStatementRows(null);
    setStatementArtifact(null);
    const list = await boundedRead(
      () => api<Page<StatementRow>>(`/bff/finance/accounts/${encodeURIComponent(accountId)}/statements?page=1&pageSize=100`),
      (page) => page.items.some((item) => item.statementId === statementId && item.accountId === accountId),
      "Statement list",
    ).catch((error: unknown) => {
      setFeedback(error instanceof Error ? error.message : "Statement list reconciliation is unknown.");
      setFeedbackKind("error");
      return null;
    });
    if (!list) {
      setFeedback("Statement ID remains accepted but was not observed in the bounded period-list poll. Keep the ID and check again; no new statement ID or POST was created.");
      setFeedbackKind("error");
      return;
    }
    const listedStatement = list.items.find((item) => item.statementId === statementId && item.accountId === accountId);
    if (!listedStatement || list.freshness?.isFresh === false) {
      if (listedStatement) {
        saveOps({ ...opsRef.current, statementObserved: false, statementListedRevision: listedStatement.revision, statementListFresh: false });
      }
      setFeedback(listedStatement
        ? "Statement ID is present in the period list, but that list is stale; artifact observation remains unresolved."
        : "Statement ID was not returned for the selected account; artifact observation remains unresolved.");
      setFeedbackKind("error");
      return;
    }
    setStatementRows(list);
    setSelectedAccountId(accountId);
    setSelectedStatementId(statementId);
    saveOps({ ...opsRef.current, statementObserved: false, statementListedRevision: listedStatement.revision, statementListFresh: true });
    const observedRevision = await loadStatementArtifact(statementId, accountId, listedStatement.revision, true);
    if (observedRevision !== null) {
      saveOps({
        ...opsRef.current,
        statementId,
        accountId,
        statementObserved: true,
        statementRevision: observedRevision,
        statementListedRevision: listedStatement.revision,
        statementListFresh: true,
      });
      clearPending(request);
    } else {
      saveOps({
        ...opsRef.current,
        statementId,
        accountId,
        statementObserved: false,
        statementRevision: undefined,
        statementListedRevision: listedStatement.revision,
        statementListFresh: true,
      });
    }
  }

  function selectTask(next: string) {
    accountReadGeneration.current++;
    setFeedback("");
    setFeedbackKind("status");
    setView(next);
    if (next === "open" && canTellerWrite && products.length === 0) void loadPublishedProducts();
    if (next === "operations") setOpsAccountId("");
    if (next === "accounts") {
      setBrowseSelection(null);
      void loadBrowsePage(browsePageNumber);
    }
  }

  async function loadBrowsePage(page = 1) {
    const generation = ++accountReadGeneration.current;
    setBrowsePageNumber(page);
    setBrowseState("loading");
    setBrowseError("");
    setBrowsePage(null);
    try {
      const result = await api<Page<BrowseAccount>>(`/bff/accounts?page=${page}&pageSize=20`);
      if (!activeRef.current || generation !== accountReadGeneration.current) return;
      setBrowsePage(result);
      setBrowseState("ready");
    } catch (error) {
      if (!activeRef.current || generation !== accountReadGeneration.current) return;
      setBrowseError(error instanceof Error ? error.message : "Account browsing is unavailable.");
      setBrowseState("error");
    }
  }

  function browseAccount(row: BrowseAccount) {
    setBrowseSelection(row);
    setSelectedParty(row.party ?? null);
    setAccounts([row.account]);
    setSelectedAccountId(row.account.accountId);
    void loadAccountEvidence(row.account.accountId);
  }

  const chosenAccount = accounts.find((item) => item.accountId === selectedAccountId);
  const opsAccount = accounts.find((item) => item.accountId === opsAccountId);
  const activeRevision = statementArtifact?.revisions.find((item) => item.revision === selectedRevision);

  if (auth === "loading") return <main className="shell"><p role="status">Checking your signed-in bank session…</p></main>;
  if (auth === "anonymous") return (
    <main className="shell">
      <header className="masthead"><div className="brand-mark" aria-hidden="true">CB</div><div><p className="eyebrow">Synthetic local demo</p><h1>Core Banking Portal</h1></div></header>
      <Notice />
      {sessionMessage && <p className="alert" role="alert">{sessionMessage}</p>}
      <section className="panel" aria-labelledby="sign-in-title">
        <h2 id="sign-in-title">Sign in to your bank</h2>
        <p>Use a separate persistent browser profile for each presenter role. The signed-in identity determines the bank and permissions.</p>
        <div className="button-row"><a className="button primary" href="/auth/login/demobank">Sign in to Demo Bank</a><a className="button secondary" href="/auth/login/harborcu">Sign in to Harbor Credit Union</a></div>
        <p className="muted">Staff only. There is no customer self-service or role impersonation.</p>
      </section>
    </main>
  );
  if (auth === "blocked") return (
    <main className="shell"><Notice /><section className="panel">
      <h1 id="page-title" tabIndex={-1}>Staff access required</h1>
      <p>Your validated identity is <strong>{session?.role ?? "unknown"}</strong>. This portal supports teller, customer-service, operations and auditor roles only.</p>
      <p>Use a separate persistent browser profile to sign in with a staff fixture identity. A link cannot change your role.</p>
      <a href="/auth/login/demobank">Sign in with a staff identity</a>
    </section></main>
  );

  const title = ({
    home: "Your next steps",
    presenter: "Presenter overview",
    onboard: "Welcome a customer",
    open: canTellerWrite ? "Open and fund an account" : canTellerRead ? "Customer and account lookup" : "Open and fund an account",
    transactions: "Post a deposit or withdrawal",
    operations: "Run month-end operations",
    statements: "Review a statement",
    products: "Product catalog",
    accounts: "Browse accounts",
  } as Record<string, string>)[view] ?? "Your next steps";
  const range = monthRange(opsJourney.period);
  const canClose = Boolean(opsReadiness && !opsReadiness.journalsInFlight && !opsReadiness.closed &&
    opsReadiness.trialBalanceFresh && opsReadiness.trialBalanceBalanced === true &&
    opsReadiness.missingDailyCompletions.length === 0 && opsReadiness.missingCapitalizationCurrencies.length === 0);

  return (
    <main className="shell">
      <header className="masthead">
        <div className="brand-mark" aria-hidden="true">CB</div>
        <div className="heading"><p className="eyebrow">Local synthetic banking example</p><h1>Core Banking Portal</h1></div>
        <section className="session-card" aria-label="Signed-in identity">
          <strong>{session?.bank}</strong>
          <span>{session?.user}</span>
          <span className="role-pill">Signed in as {session?.role}</span>
          <span className="muted">Claims: {session?.roles.join(", ")}</span>
          <form method="post" action="/auth/logout">
            <input type="hidden" name="__RequestVerificationToken" value={csrfToken} />
            <button className="link-button" type="submit" disabled={!csrfToken}>Sign out</button>
          </form>
        </section>
      </header>
      <Notice />
      {sessionMessage && <p className="alert" role="alert">{sessionMessage}</p>}
      <nav className="task-nav" aria-label="Portal tasks">
        {[
          ["home", "Tasks"],
          ["accounts", "Accounts"],
          ["onboard", "Onboard"],
          ["open", canTellerRead ? (canTellerWrite ? "Open account" : "Customer lookup") : "Open account"],
          ["transactions", "Transactions"],
          ["operations", "Month-end"],
          ["statements", "Statements"],
          ["products", "Products"],
          ["presenter", "Presenter"],
        ].map(([target, label]) => (
          <button key={target} type="button" className={view === target ? "nav-active" : ""} onClick={() => selectTask(target)}>{label}</button>
        ))}
      </nav>
      <p className="intro">Bank and role come from the signed session. Choose a task; the portal resolves names and references through this bank’s APIs.</p>
      <section className="task-heading page-heading"><div><p className="eyebrow">{session?.bank} · {session?.role}</p><h1 id="page-title" tabIndex={-1}>{title}</h1></div></section>

      {feedback && <p className={feedbackKind === "error" ? "alert" : "feedback"} role={feedbackKind === "error" ? "alert" : "status"} aria-live="polite">{feedback}</p>}
      {pending && <section className="pending-banner" role="status">
        <strong>{pending.outcomeUnknown ? "Write outcome unresolved" : `Write awaiting reconciliation: ${pending.operation}`}</strong>
        <p>The original body and idempotency key are retained for this bank. No automatic POST retry or fresh key is used.</p>
        <details>
          <summary>Pending request details</summary>
          <dl className="evidence">
            <div><dt>Operation</dt><dd>{pending.operation}</dd></div>
            <div><dt>BFF route</dt><dd><code>{pending.path}</code></dd></div>
            <div><dt>Idempotency key</dt><dd><code>{pending.key}</code></dd></div>
            {pending.acceptedId && <div><dt>Accepted ID</dt><dd><code>{pending.acceptedId}</code></dd></div>}
          </dl>
          <pre>{JSON.stringify(pending.body, null, 2)}</pre>
        </details>
        <button type="button" className="secondary" onClick={() => void retryPending()} disabled={busy}>Explicitly replay the unchanged request</button>
      </section>}

      {view === "home" && <div className="cards">
        {[
          { id: "accounts", title: "Browse accounts", desc: "Explore this bank's customers, accounts and observed balances without searching for a name.", roles: "All staff · read only", allowed: true },
          { id: "onboard", title: "Welcome someone new", desc: "Register customer details, then verify the Party-owned onboarding state.", roles: "Teller or customer-service", allowed: canOnboard },
          { id: "open", title: canTellerWrite ? "Open & fund" : canTellerRead ? "Customer/account lookup" : "Open & fund", desc: canTellerWrite ? "Find a customer and published product by name. Open with $0 or a suggested $500." : canTellerRead ? "Read the signed-in bank's customer and account directory; this role cannot open accounts." : "Find a customer and open a published product account.", roles: canTellerRead && !canTellerWrite ? "Teller or customer-service" : "Teller", allowed: canTellerRead },
          { id: "transactions", title: "Move money", desc: "Choose a customer and account, review the exact amount, then reconcile the transaction ID.", roles: "Teller", allowed: canTellerWrite },
          { id: "operations", title: "Run month-end", desc: "Check input evidence, record EOD start, run daily/month-end, close and issue one statement.", roles: "Operations", allowed: canOps },
          { id: "statements", title: "Review statements", desc: "Select a customer, account, period and immutable revision. Current names stay separate from ledger evidence.", roles: "Operations or auditor", allowed: canFinanceRead },
          { id: "products", title: "Browse products", desc: "See published products and all-status catalog evidence. Product preparation is an Operations detour.", roles: "All staff; preparation is Operations", allowed: true },
          { id: "presenter", title: "Presenter overview", desc: "Set up persistent profiles and hand off ordinary task instructions—never a role switch.", roles: "All staff", allowed: true },
        ].map((item) => <section key={item.id} className="card">
          <p className="eyebrow">{item.roles}</p><h2>{item.title}</h2><p>{item.desc}</p>
          <button type="button" className={item.allowed ? "primary" : "secondary"} onClick={() => selectTask(item.id)}>{item.allowed ? "Open task" : "View role guidance"}</button>
          {!item.allowed && <small className="muted">Not available to your actual signed-in role.</small>}
        </section>)}
      </div>}

      {view === "accounts" && <section className="panel" aria-label="Account browser">
        {!browseSelection ? <>
          <p>Accounts owns balances; Party owns current customer names. Balances are asynchronous projection observations, not realtime guarantees.</p>
          <button type="button" className="secondary" disabled={browseState === "loading"} onClick={() => void loadBrowsePage(browsePageNumber)}>Refresh accounts</button>
          {browseState === "loading" && <p role="status">Loading this bank's accounts...</p>}
          {browseError && <p role="alert" className="alert">{browseError}</p>}
          {browsePage && <>
            <p>Page {browsePage.page} · {browsePage.totalItems} accounts</p>
            <p className="muted">Directory checked {browsePage.freshness.checkedAt ? new Date(browsePage.freshness.checkedAt).toLocaleString() : "at an unavailable time"}. Balance positions are separate observations.</p>
            {browsePage.items.length === 0 ? <p className="empty-state">No accounts are visible on this page. Refresh after opening an account.</p> :
              <div className="table-scroll"><table><caption>Accounts in {session?.bank}</caption>
                <thead><tr><th>Customer</th><th>Account</th><th>Product</th><th>Current balance</th><th>Currency</th><th>Status</th><th>Details</th></tr></thead>
                <tbody>{browsePage.items.map((row) => <tr key={row.account.accountId}>
                  <td>{row.party?.displayName ?? "Customer link unavailable"}</td>
                  <td>{row.account.accountReference ?? "Reference pending"}</td>
                  <td>{row.account.product.name ?? "Product label pending"}</td>
                  <td>{row.balance ? money(row.balance.currentBalance, row.balance.currency) : "Balance not observed"}</td>
                  <td>{row.balance?.currency ?? row.account.currency}</td>
                  <td>{row.balance?.status ?? row.account.status}</td>
                  <td><button type="button" className="link-button" aria-label={`View account ${row.account.accountReference ?? row.account.accountId}`} onClick={() => browseAccount(row)}>View details</button></td>
                </tr>)}</tbody>
              </table></div>}
            <div className="button-row">
              <button type="button" className="secondary" disabled={browsePage.page <= 1} onClick={() => void loadBrowsePage(browsePage.page - 1)}>Previous accounts</button>
              <button type="button" className="secondary" disabled={!browsePage.hasNextPage} onClick={() => void loadBrowsePage(browsePage.page + 1)}>Next accounts</button>
            </div>
          </>}
        </> : <>
          <button type="button" className="secondary" onClick={() => {
            accountReadGeneration.current++;
            setBrowseSelection(null);
          }}>Back to accounts</button>
          <h2 id="account-detail-heading" tabIndex={-1}>{browseSelection.party?.displayName ?? "Customer link unavailable"}</h2>
          <StateLine label="Account">{browseSelection.account.accountReference ?? "Reference pending"} · {browseSelection.account.product.name ?? "Product label pending"}</StateLine>
          <button type="button" className="secondary" disabled={accountEvidenceState === "loading"} onClick={() => void loadAccountEvidence(browseSelection.account.accountId)}>Refresh account evidence</button>
          {accountEvidenceState === "loading" && <p role="status">Loading account details and observed transactions...</p>}
          {[accountDetailError, balanceReadError, transactionReadError].filter(Boolean).map((error) => <p role="alert" className="alert" key={error}>{error}</p>)}
          <StateLine label="Current balance">{accountBalance ? money(accountBalance.currentBalance, accountBalance.currency) : "Not observed"}</StateLine>
          <StateLine label="Available balance">{accountBalance ? money(accountBalance.availableBalance, accountBalance.currency) : "Not observed"}</StateLine>
          <StateLine label="Status">{accountBalance?.status ?? accountDetail?.status ?? "Not observed"}</StateLine>
          {accountBalance && <p className="muted">Accounts balance projection position {accountBalance.projectionPosition}; stream version {accountBalance.streamVersion}. Refresh explicitly; this is not a realtime balance guarantee.</p>}
          {accountDetail && <details><summary>Account details</summary><StateLine label="Account ID">{accountDetail.id}</StateLine><StateLine label="Opening amount">{money(accountDetail.openingAmount, accountDetail.currency)}</StateLine><StateLine label="Business date">{accountDetail.businessDate ?? "Unavailable"}</StateLine></details>}
          {transactions && <ObservedTransactions value={transactions} />}
        </>}
      </section>}

      {view === "presenter" && <section className="panel">
        <h2>One persistent browser profile per role</h2>
        <p>Open this same portal origin separately in persistent Teller, Operations (including Finance operations), and Auditor browser profiles. Sign in to each profile with its intended fixture identity.</p>
        <ol>
          <li>Keep this overview open; in each profile, manually open the portal and sign in.</li>
          <li>Use ordinary task navigation below. The destination shows the actual signed-in identity and enforces its role.</li>
          <li>Tabs in one profile share cookies. Signing in as another role can replace the role in every tab. Incognito windows may share a cookie jar too.</li>
          <li>To change banks, sign out through the protected flow and sign in again; an account or Party ID never switches the bank.</li>
        </ol>
        <p className="notice">These task links navigate this portal only. They do not authenticate, launch a named browser profile, select a role, or pass IDs/tokens/CSRF/session data. Access-token expiry may require another sign-in.</p>
        <div className="button-row">
          {[
            ["onboard", "Teller / customer-service onboarding"],
            ["open", "Customer / account lookup"],
            ["operations", "Operations / Finance tasks"],
            ["statements", "Auditor statement review"],
          ].map(([target, label]) => <button key={target} className="secondary" type="button" onClick={() => selectTask(target)}>{label}</button>)}
        </div>
        <details><summary>Safe handoffs</summary><p>Share only synthetic resource references and task instructions outside this profile. Destination searches and resolves those resources under its own signed bank; foreign-bank IDs do not change tenant. Never share bearer, CSRF, cookie or session values.</p></details>
      </section>}

      {view === "onboard" && <section className="panel">
        {!canOnboard ? <RoleNotice required="Teller or customer-service" actual={session?.roles ?? []} /> : <>
          <p>Review the customer details first; the Party API owns the resulting eligibility.</p>
          {!onboardReview ? <form onSubmit={(event) => { event.preventDefault(); setOnboardName(onboardName.trim()); setOnboardDocument(onboardDocument.trim()); setOnboardReview(true); }}>
            <div className="form-grid">
              <label>Customer name<input value={onboardName} onChange={(event) => setOnboardName(event.target.value)} required minLength={1} maxLength={128} placeholder="Ada Example" autoComplete="off" /></label>
              <label>Document reference<input value={onboardDocument} onChange={(event) => setOnboardDocument(event.target.value)} required minLength={1} maxLength={128} aria-describedby="doc-help" placeholder="REF-12345" autoComplete="off" /><small id="doc-help">For simulated approval use DEMO-APPROVE- followed by a reference. Other references receive a simulated rejection.</small></label>
            </div>
            <button type="submit" className="primary" disabled={busy}>Review customer</button>
          </form> : <div className="review-box">
            <h2>Review the customer details</h2>
            <StateLine label="Customer">{onboardName}</StateLine>
            <StateLine label="Document reference">{onboardDocument}</StateLine>
            <StateLine label="Bank">{session?.bank}</StateLine>
            <div className="button-row"><button type="button" className="secondary" onClick={() => setOnboardReview(false)} disabled={busy}>Edit</button><button type="button" className="primary" onClick={() => void submitOnboarding()} disabled={busy}>{pending?.operation === "onboard" ? "Replay unchanged registration" : "Confirm & onboard"}</button></div>
          </div>}
          {onboardResult && <div className="evidence-card" role="status"><h3>Party API response</h3><p>Party registered. Eligibility comes from a separate status read.</p>
            <StateLine label="Onboarding status">{onboardStatus?.state ?? "Not observed yet"}</StateLine>
            {onboardStatus?.reasonCode && <StateLine label="Reason">{onboardStatus.reasonCode}</StateLine>}
            <details><summary>Behind the scenes</summary><dl className="evidence"><div><dt>Party ID</dt><dd><code>{onboardResult.partyId}</code></dd></div><div><dt>Onboarding case ID</dt><dd><code>{onboardResult.onboardingCaseId}</code></dd></div></dl></details>
            <button type="button" className="secondary" onClick={() => void api(`/bff/party/${encodeURIComponent(onboardResult.partyId)}/onboarding`).then((value: unknown) => { setOnboardStatus(value as typeof onboardStatus); setFeedback("Party onboarding status refreshed."); setFeedbackKind("status"); }).catch((error: unknown) => { setFeedback(error instanceof Error ? error.message : "Status read unresolved."); setFeedbackKind("error"); })} disabled={busy}>Refresh onboarding evidence</button>
            <button type="button" className="link-button" onClick={() => { setPartyQuery(onboardName); setView("open"); void searchCustomers(onboardName, canTellerWrite ? "eligible" : "all"); }}>{canTellerWrite ? "Continue to account opening" : "Continue to customer/account lookup"}</button>
          </div>}
        </>}
      </section>}

      {(view === "open" || view === "transactions" || view === "statements" || view === "operations") && <section className="panel">
        {((view === "open" && !canTellerRead) || (view === "transactions" && !canTellerWrite) ||
          (view === "statements" && !canFinanceRead) || (view === "operations" && !canOps))
        ? <RoleNotice required={view === "statements" ? "Operations or auditor" : view === "operations" ? "Operations" : view === "transactions" ? "Teller" : "Teller or customer-service"} actual={session?.roles ?? []} />
          : <>
            <fieldset className="lookup-fieldset" disabled={busy}>
              <legend>1 · Find a customer by name</legend>
            <form className="search-form" onSubmit={(event) => { event.preventDefault(); void searchCustomers(partyQuery, view === "open" && canTellerWrite ? "eligible" : "all"); }}>
                <label htmlFor="party-search">Customer name</label>
                <div className="search-row"><input id="party-search" type="search" minLength={2} maxLength={120} value={partyQuery} onChange={(event) => { setPartyQuery(event.target.value); setPartyResults(null); }} placeholder="Search a name, not a Party ID" autoComplete="off" /><button className="primary" type="submit">Search</button></div>
                <small>Names are primary. A masked synthetic reference and locality help disambiguate results.</small>
              </form>
              {partyResults && <div className="lookup-results" aria-live="polite">
                {partyResults.items.length === 0 ? <p className="empty-state">No matching customers. Try another name. An empty search is not proof the person does not exist.</p> :
                  <ul>{partyResults.items.map((party) => <li className="lookup-result" key={party.partyId}>
                    <button className="lookup-option" type="button" onClick={() => void chooseParty(party)} aria-pressed={selectedParty?.partyId === party.partyId}>
                      <strong>{party.displayName}</strong><span>{[party.maskedReference, party.syntheticDocumentReference, party.locality?.city].filter(Boolean).join(" · ") || "No secondary reference returned"}</span><small>{party.eligibility}</small>
                    </button>
                    <details><summary>Party identifier</summary><code>{party.partyId}</code></details>
                  </li>)}</ul>}
                <FreshnessView value={partyResults.freshness} />
              </div>}
              {selectedParty && <div className="selected-card"><strong>{selectedParty.displayName}</strong><span>{selectedParty.maskedReference ?? "No masked reference"} · {selectedParty.eligibility}</span><button type="button" className="link-button" onClick={() => { setSelectedParty(null); setAccounts([]); setSelectedAccountId(""); setAccountReadState("idle"); setAccountEvidenceState("idle"); setAccountDetailError(""); setTransactionReadError(""); setBalanceReadError(""); setTransactions(null); setAccountBalance(null); setStatementRows(null); setStatementArtifact(null); }}>Change customer</button></div>}
              {selectedParty && <div className="account-select">
                <label htmlFor="account-choice">2 · Choose an account</label>
                {accountReadState === "loading" && <p role="status">Loading accounts for {selectedParty.displayName}…</p>}
                {accountReadState === "stale" && <p className="alert" role="alert">Account list is stale or unavailable. Refresh after the read API is available.</p>}
                {accountReadState === "empty" && <p className="empty-state">No accounts are currently visible for this customer. Open an account first or refresh later.</p>}
                {accounts.length > 0 && <select id="account-choice" value={selectedAccountId} onChange={(event) => {
                  const id = event.target.value;
                  setSelectedAccountId(id);
                  setAccountDetail(null);
                  setAccountBalance(null);
                  setTransactions(null);
                  setAccountEvidenceState("idle");
                  setAccountDetailError("");
                  setTransactionReadError("");
                  setBalanceReadError("");
                  setTransactionObservationMessage("");
                  setStatementRows(null);
                  setStatementArtifact(null);
                  setSelectedStatementId("");
                  if (view === "statements") void selectedAccountForFinance(id);
                  else if (view === "transactions") void loadAccountEvidence(id);
                  else if (view === "operations") setOpsAccountId(id);
                }}>
                  <option value="">Select an account</option>
                  {accounts.map((account) => <option key={account.accountId} value={account.accountId}>
                    {account.product.name ?? "Product label pending"} {account.product.productType ? `· ${account.product.productType}` : ""} · {account.accountReference ?? "Reference pending"} · {account.status}
                  </option>)}
                </select>}
                {chosenAccount && <details><summary>Account identifiers and metadata</summary><dl className="evidence"><div><dt>Account ID</dt><dd><code>{chosenAccount.accountId}</code></dd></div><div><dt>Product ID / version</dt><dd><code>{chosenAccount.productId ?? "Unavailable"} / {chosenAccount.productVersion ?? "Unavailable"}</code></dd></div><div><dt>Reference status</dt><dd>{chosenAccount.referenceStatus}</dd></div><div><dt>Product metadata</dt><dd>{chosenAccount.product.labelStatus}{chosenAccount.product.metadataRevision ? ` · revision ${chosenAccount.product.metadataRevision}` : ""}</dd></div></dl></details>}
              </div>}
            </fieldset>

            {view === "open" && canTellerWrite && <section className="flow-panel">
              <h2>3 · Choose a published product</h2>
              {selectedParty?.eligibility.toLowerCase() !== "eligible" && <p className="notice">Select an Eligible Party before opening. Eligibility is not inferred from registration or another context’s state.</p>}
              <div className="form-grid">
                <label>Account business date<input type="date" value={businessDate} onChange={(event) => { setBusinessDate(event.target.value); setProducts([]); }} /></label>
                <button type="button" className="secondary align-end" onClick={() => void loadPublishedProducts()} disabled={busy}>Check products effective on this date</button>
              </div>
              <label htmlFor="product-choice">Published product</label>
              <select id="product-choice" value={selectedProductId} onChange={(event) => setSelectedProductId(event.target.value)} disabled={!products.length || busy}>
                <option value="">Choose a published product</option>
                {products.map((product) => <option key={`${product.productId}-${product.productVersion}`} value={product.productId}>
                  {product.name} · {product.productType ?? "Type not assigned"} · v{product.productVersion} · {product.terms?.currency ?? "Currency unavailable"}
                </option>)}
              </select>
              {currentProduct() && <p className="muted">{currentProduct()?.name} · {currentProduct()?.productType ?? "Type not assigned"} · {currentProduct()?.friendlyCode ?? "No friendly code"} · effective {currentProduct()?.terms?.effectiveFrom ?? "date unavailable"}</p>}
              {!openReview ? <form className="flow-panel" onSubmit={(event) => { event.preventDefault(); setOpenReview(true); }}>
                <h2>4 · Initial funding</h2>
                <label>Opening amount ({currentProduct()?.terms?.currency ?? "USD"})<input inputMode="decimal" value={openingAmount} onChange={(event) => setOpeningAmount(event.target.value)} required aria-describedby="opening-help" /></label>
                <small id="opening-help">Suggested: $500.00. $0.00 is valid; opening funding is one operation, not a separate deposit.</small>
                <p className="muted">The API validates opening eligibility and product terms again when the account is submitted.</p>
                <button className="primary" type="submit" disabled={busy || !selectedParty || selectedParty.eligibility.toLowerCase() !== "eligible" || !currentProduct()}>Review account opening</button>
              </form> : <div className="review-box">
                <h2>Review before opening</h2>
                <StateLine label="Customer">{selectedParty?.displayName ?? "Not selected"}</StateLine>
                <StateLine label="Product">{currentProduct()?.name ?? "Not selected"} · {currentProduct()?.productType ?? "Type not assigned"} · v{currentProduct()?.productVersion}</StateLine>
                <StateLine label="Initial funding">{money(Number(openingAmount), currentProduct()?.terms?.currency)}</StateLine>
                <StateLine label="Business date">{businessDate}</StateLine>
                <p className="notice">Opening succeeds only if the downstream Account API accepts the selected Party and published product. Balance is read separately after commit.</p>
                <div className="button-row"><button type="button" className="secondary" onClick={() => setOpenReview(false)} disabled={busy || pending?.operation === "open-account"}>Edit</button><button type="button" className="primary" onClick={() => void submitAccountOpen()} disabled={busy || !!pending && pending.operation !== "open-account"}>{pending?.operation === "open-account" ? "Replay unchanged opening" : "Confirm & open account"}</button></div>
              </div>}
              {openedAccount && <section className="evidence-card" role="status">
                <h3>Account opening committed</h3>
                <p>Account ID returned by Accounts. Opening amount is not a separate deposit.</p>
                <StateLine label="Account reference">{openedAccount.accountReference ?? "Reference pending"}</StateLine>
                <StateLine label="Balance read">{accountBalance ? `${money(accountBalance.availableBalance, accountBalance.currency)} available (Accounts projection; observed)` : "Not observed yet"}</StateLine>
                {!accountBalance && <button type="button" className="secondary" onClick={() => void refreshOpenedBalance()} disabled={busy}>Refresh opening balance evidence</button>}
                <details><summary>Account ID</summary><code>{openedAccount.id}</code></details>
                <div className="button-row"><button className="secondary" type="button" onClick={() => selectTask("transactions")}>Next: post a transaction</button><button className="secondary" type="button" onClick={() => selectTask("statements")}>Check existing statements</button></div>
              </section>}
            </section>}

            {view === "transactions" && canTellerWrite && <section className="flow-panel">
              <h2>3 · Confirm the account evidence</h2>
              {chosenAccount && <div className="evidence-card">
                <StateLine label="Selected account">{chosenAccount.product.name ?? "Product label pending"} · {chosenAccount.accountReference ?? "Reference pending"}</StateLine>
                <StateLine label="Available balance">{accountBalance ? `${money(accountBalance.availableBalance, accountBalance.currency)} · last Accounts projection read` : "Not observed"}</StateLine>
                <button className="secondary" type="button" onClick={() => void loadAccountEvidence()} disabled={busy}>Refresh account evidence</button>
                {accountEvidenceState === "loading" && <p role="status">Refreshing selected-account details and transaction evidence…</p>}
                {accountDetailError && <p role="alert" className="alert">{accountDetailError}</p>}
                {transactionReadError && <p role="alert" className="alert">{transactionReadError}</p>}
                {balanceReadError && <p role="alert" className="alert">{balanceReadError}</p>}
              </div>}
              {chosenAccount && !movementReview ? <form className="flow-panel" onSubmit={(event) => { event.preventDefault(); setMovementReview(true); }}>
                <h2>4 · Enter the movement</h2>
                <div className="form-grid">
                  <label>Movement<select value={movementType} onChange={(event) => setMovementType(event.target.value as "deposit" | "withdrawal")}><option value="deposit">Deposit</option><option value="withdrawal">Withdrawal</option></select></label>
                  <label>Amount ({chosenAccount.currency})<input inputMode="decimal" value={movementAmount} onChange={(event) => setMovementAmount(event.target.value)} required /></label>
                  <label>Business date<input type="date" value={movementDate} onChange={(event) => setMovementDate(event.target.value)} required /></label>
                </div>
                <p className="notice">The API is authoritative for insufficient funds. This portal does not claim concurrent available-funds safety.</p>
                <button className="primary" type="submit" disabled={busy || !/^\d+(?:\.\d{1,2})?$/.test(movementAmount) || Number(movementAmount) <= 0}>Review {movementType}</button>
              </form> : null}
              {chosenAccount && movementReview && <div className="review-box">
                <h2>Review the {movementType}</h2>
                <StateLine label="Customer">{selectedParty?.displayName ?? "Not selected"}</StateLine>
                <StateLine label="Account">{chosenAccount.product.name ?? "Product label pending"} · {chosenAccount.accountReference ?? "Reference pending"}</StateLine>
                <StateLine label="Movement">{movementType === "deposit" ? "Deposit" : "Withdrawal"} · {money(Number(movementAmount), chosenAccount.currency)}</StateLine>
                <StateLine label="Business date">{movementDate}</StateLine>
                <p className="notice">Submit once. A definitive API rejection is shown as returned; a timeout/network failure remains unresolved and will not be automatically retried.</p>
                <div className="button-row"><button className="secondary" type="button" onClick={() => setMovementReview(false)} disabled={busy || pending !== null}>Edit</button><button className="primary" type="button" onClick={() => void submitMovement()} disabled={busy || !!pending && pending.operation !== movementType}>{pending?.operation === movementType ? "Replay unchanged request" : `Confirm ${movementType}`}</button></div>
              </div>}
              {movementResult && <div className="evidence-card" role="status"><h3>Transaction result</h3><p>{movementResult}</p>{transactionObservationMessage && <p className={/unresolved|not observed/i.test(transactionObservationMessage) ? "alert" : "muted"} role={/unresolved|not observed/i.test(transactionObservationMessage) ? "alert" : "status"}>{transactionObservationMessage}</p>}{transactionTarget && <details><summary>Returned transaction ID</summary><code>{transactionTarget.transactionId}</code></details>}<button type="button" className="secondary" onClick={() => void refreshTransactionEvidence()} disabled={busy}>Reconcile transaction read</button></div>}
              {transactions && <ObservedTransactions value={transactions} />}
            </section>}

            {view === "statements" && canFinanceRead && <section className="flow-panel">
              {chosenAccount && <div className="selected-card">
                <strong>Current directory identity</strong><span>{selectedParty?.displayName} · {chosenAccount.product.name ?? "Product label pending"} · {chosenAccount.accountReference ?? "Reference pending"}</span>
                <small>This current Party/Accounts display context is separate from the immutable Finance statement revision.</small>
              </div>}
              {chosenAccount && <section>
                <h2>3 · Select a statement period</h2>
                <button type="button" className="secondary" onClick={() => void loadStatements()} disabled={busy}>Refresh statement list</button>
                {statementRows && <FreshnessView value={statementRows.freshness} />}
                {statementRows && statementRows.items.length === 0 && <p className="empty-state">No statement periods are currently visible. Empty may mean none have been projected; it does not prove account absence or failed issuance.</p>}
                {statementRows && statementRows.items.length > 0 && <label htmlFor="statement-choice">Issued statement period
                  <select id="statement-choice" value={selectedStatementId} onChange={(event) => { setSelectedStatementId(event.target.value); setStatementArtifact(null); if (event.target.value) void loadStatementArtifact(event.target.value); }}>
                    <option value="">Choose a statement</option>
                    {statementRows.items.map((item) => <option key={item.statementId} value={item.statementId}>
                      {shortDate(item.periodStart)} – {shortDate(item.periodEnd)} · revision {item.revision} · balances {item.balanceStatus}
                    </option>)}
                  </select>
                </label>}
              </section>}
              {statementArtifact && activeRevision && <section className="statement-card">
                {statementArtifact.periodStart === "2026-10-01" && statementArtifact.periodEnd === "2026-10-31" &&
                  <p className="historical-label">Prepared historical October 2026 demo statement · separate from today’s onboarding and account opening</p>}
                <h2>Statement for {selectedParty?.displayName ?? "selected customer"}</h2>
                <p>{shortDate(activeRevision.periodStart)} – {shortDate(activeRevision.periodEnd)} · revision {activeRevision.revision}</p>
                {statementArtifact.revisions.length > 1 && <label htmlFor="revision-choice">Statement revision
                  <select id="revision-choice" value={selectedRevision} onChange={(event) => setSelectedRevision(Number(event.target.value))}>
                    {statementArtifact.revisions.map((revision) => <option key={revision.revision} value={revision.revision}>
                      Revision {revision.revision}{revision.revision === statementArtifact.currentRevision ? " · current" : ""}
                    </option>)}
                  </select>
                </label>}
                {activeRevision.balances ? <dl className="balance-summary">
                  <div><dt>Opening balance</dt><dd>{money(activeRevision.balances.openingBalance, activeRevision.currency || statementArtifact.currency)}</dd></div>
                  <div><dt>Closing balance</dt><dd>{money(activeRevision.balances.closingBalance, activeRevision.currency || statementArtifact.currency)}</dd></div>
                </dl> : <p className="notice" role="status">Balances unavailable for this legacy statement revision. Zero is shown only when the selected revision contains a real zero snapshot.</p>}
                <h3>Statement movements</h3>
                {activeRevision.lines.length === 0 ? <p className="empty-state">No signed deposit-liability movements are present in this revision.</p> :
                  <div className="table-scroll"><table><caption>Signed movements from selected Finance revision</caption><thead><tr><th>Date</th><th>Movement</th><th>Amount</th></tr></thead><tbody>{activeRevision.lines.map((line) => <tr key={line.sourceEventId}><td>{shortDate(line.businessDate)}</td><td>{line.amount < 0 ? "Withdrawal or debit" : "Deposit or credit"}</td><td>{money(line.amount, line.currency)}</td></tr>)}</tbody></table></div>}
                <details><summary>Behind the scenes · Finance evidence</summary>
                  <p><strong>Finance deposit-liability ledger balance.</strong> Opening, closing, dates, signed movements, currency and revision are from the selected immutable Finance artifact. Current Party/account names are not historical Finance identity snapshots.</p>
                  <dl className="evidence">
                    <div><dt>Balance status</dt><dd>{activeRevision.balanceStatus ?? (activeRevision.balances ? "Available" : "Unavailable")}</dd></div>
                    <div><dt>Calculation version</dt><dd>{activeRevision.balances?.calculationVersion ?? "Unavailable"}</dd></div>
                    <div><dt>Revision event watermark</dt><dd>{activeRevision.eventWatermark ?? "Unavailable"}</dd></div>
                    <div><dt>Revision projection watermark</dt><dd>{activeRevision.projectionWatermark ?? "Unavailable"}</dd></div>
                    <div><dt>Statement projection</dt><dd>{statementArtifact.statementProjectionPosition} / {statementArtifact.projectionTargetPosition} · {statementArtifact.isFresh ? "fresh" : "stale"}</dd></div>
                    <div><dt>Account / statement / product IDs</dt><dd><code>{statementArtifact.accountId} / {statementArtifact.statementId} / {statementArtifact.productId} v{statementArtifact.productVersion}</code></dd></div>
                  </dl>
                </details>
              </section>}
            </section>}

            {view === "operations" && canOps && <section className="flow-panel">
              <p>Finance readiness is local evidence, not a distributed snapshot. A 202 response means accepted/queued, not completion.</p>
              <label>Completed calendar month (New York time)<input type="month" value={opsJourney.period} max={previousCompletedMonth()} onChange={(event) => {
                if (opsJourney.periodId || opsJourney.eodJobId || opsJourney.dailyRunKey) {
                  setFeedback("This month already has accepted IDs. Finish reconciliation before selecting another period.");
                  setFeedbackKind("error");
                  return;
                }
                saveOps({ period: event.target.value });
                setOpsReadiness(null);
              }} /></label>
              {range && <p className="muted">Period: {range.start} through {range.end}. End-of-day records a start event only; it does not complete this business date.</p>}
              {pending && <p className="notice">A pending write exists for this bank. Resolve it before another operation.</p>}

              <ol className="operations-list">
                <li><h2>1 · Record end-of-day start</h2>
                  <p>{opsJourney.eodRecorded ? "Start record observed; day completion is not exposed by this API." : opsJourney.eodJobId ? "Accepted job ID is retained; start record remains unobserved." : "This POST has no business-date input and does not advance the bank calendar."}</p>
                  <div className="button-row">{!opsJourney.eodJobId && <button className="primary" type="button" onClick={() => void processEod()} disabled={busy || !!pending}>Submit EOD start</button>}{opsJourney.eodJobId && <button className="secondary" type="button" onClick={() => void refreshEod()} disabled={busy}>Refresh start record</button>}</div>
                  {opsJourney.eodJobId && <details><summary>EOD audit details</summary><p>Job ID: <code>{opsJourney.eodJobId}</code></p>{eodObservation && <pre>{JSON.stringify(eodObservation, null, 2)}</pre>}</details>}
                </li>
                <li><h2>2 · Verify a customer account’s accrual inputs</h2>
                  <p>Choose an account from the customer/account lookup above. The portal checks its opening snapshot and exact source IDs with Accruals before dispatching daily or month-end work. This is selected-account evidence, not tenant-wide readiness.</p>
                  <p>{opsAccount ? `${opsAccount.product.name ?? "Product label pending"} · ${opsAccount.accountReference ?? "Reference pending"}` : "No operational account selected."}</p>
                </li>
                <li><h2>3 · Run the period’s daily accrual</h2>
                  <p>{opsJourney.dailyAccepted ? `Accepted run key ${opsJourney.dailyRunKey}; queued is not a completion receipt.` : "Runs the final business date for the selected completed month. Finance readiness must later show all applicable daily receipts."}</p>
                  <button className="primary" type="button" onClick={() => void runDaily()} disabled={busy || !!pending || !opsAccount || !range || !completedMonth(opsJourney.period) || !opsJourney.eodRecorded || opsJourney.dailyAccepted}>Run daily accrual</button>
                  {opsJourney.dailyRunKey && <details><summary>Daily run identity</summary><code>{opsJourney.dailyRunKey}</code></details>}
                </li>
                <li><h2>4 · Capitalize the completed month</h2>
                  {!canMonthEnd && <p className="notice">This Development-only capability is unavailable in the current server environment. UI capability never grants authorization.</p>}
                  <p>{opsJourney.periodId ? `Capitalization returned period ID ${opsJourney.periodId}. This exact ID is reused for Finance close.` : "Month-end requires a completed month-end date, available Development capability, and observed account input evidence."}</p>
                  <button className="primary" type="button" onClick={() => void runMonthEnd()} disabled={busy || !!pending || !canMonthEnd || !opsJourney.dailyAccepted || !!opsJourney.periodId || !opsAccount}>Run month-end capitalization</button>
                </li>
                <li><h2>5 · Review Finance prerequisites and close</h2>
                  <div className="button-row"><button className="secondary" type="button" onClick={() => void readOpsReadiness()} disabled={busy || !opsJourney.periodId}>Check Finance readiness</button>{opsJourney.closeAccepted && !opsJourney.closed && <button className="secondary" type="button" onClick={() => void observeClosedPeriod()} disabled={busy}>Refresh closed-period read</button>}</div>
                  {opsReadiness && <div className="evidence-card">
                    <StateLine label="Period status">{opsReadiness.closed ? "Closed (Finance read)" : "Not observed closed"}</StateLine>
                    <StateLine label="Trial balance">{opsReadiness.trialBalanceFresh ? "Fresh" : "Stale or unavailable"} · {opsReadiness.trialBalanceBalanced === null ? "balance unknown" : opsReadiness.trialBalanceBalanced ? "balanced" : "unbalanced"}</StateLine>
                    <StateLine label="Journals in flight">{opsReadiness.journalsInFlight ? "Yes · evidence unobserved" : "No at this check"}</StateLine>
                    <StateLine label="Missing daily receipts">{opsReadiness.missingDailyCompletions.length}</StateLine>
                    <StateLine label="Missing capitalization currencies">{opsReadiness.missingCapitalizationCurrencies.join(", ") || "None returned"}</StateLine>
                    {opsReadiness.missingDailyCompletions.length > 0 && <details><summary>Daily receipts not yet observed</summary><ul>{opsReadiness.missingDailyCompletions.map((item, index) => <li key={`${item.businessDate}-${item.productId}-${item.productVersion}-${item.currency}-${index}`}>{item.businessDate} · product v{item.productVersion} · {item.currency} <code>{item.productId}</code></li>)}</ul></details>}
                    <small>Readiness is advisory and does not prevent new messages arriving; close revalidates.</small>
                  </div>}
                  <button className="primary" type="button" onClick={() => void closePeriod()} disabled={busy || !!pending || !canClose || opsJourney.closeAccepted}>Close this period</button>
                </li>
                <li><h2>6 · Issue one account statement</h2>
                  <p>{opsJourney.closed ? "Finance confirms the period is closed. Select a customer and account above; one statement is issued for that account." : "Statement issuance stays blocked until the Finance closed-period read confirms closure."}</p>
                  <button className="primary" type="button" onClick={() => void issueStatement()} disabled={busy || !!pending || !opsJourney.closed || !opsAccount || opsJourney.statementAccepted}>Issue statement for selected account</button>
                  {opsJourney.statementId && <div className="button-row"><button className="secondary" type="button" onClick={() => void observeStatement()} disabled={busy}>Reconcile accepted statement ID</button><p className="muted">{opsJourney.statementObserved && opsJourney.statementRevision !== undefined
                    ? `Statement list and revision ${opsJourney.statementRevision} artifact observed.`
                    : opsJourney.statementListedRevision !== undefined && opsJourney.statementListFresh === false
                      ? `Period list reports revision ${opsJourney.statementListedRevision} but is stale; artifact observation remains unresolved. ${opsJourney.statementId}`
                      : opsJourney.statementListedRevision !== undefined
                      ? `Statement list reports revision ${opsJourney.statementListedRevision}; artifact observation remains unresolved. ${opsJourney.statementId}`
                      : `Accepted ID is retained; statement list/artifact observation remains unresolved. ${opsJourney.statementId}`}</p></div>}
                </li>
              </ol>
              <details><summary>Operations identifiers</summary><dl className="evidence">{opsJourney.periodId && <div><dt>Capitalization / close period ID</dt><dd><code>{opsJourney.periodId}</code></dd></div>}{opsJourney.statementId && <div><dt>Statement ID</dt><dd><code>{opsJourney.statementId}</code></dd></div>}{opsJourney.accountId && <div><dt>Account ID</dt><dd><code>{opsJourney.accountId}</code></dd></div>}</dl></details>
              {session?.capabilities?.monthEnd !== true && <p className="muted">Server capability: month-end route unavailable here. The BFF remains the authority.</p>}
            </section>}
          </>}
      </section>}

      {view === "products" && <section className="panel">
        <h2>Published products and Operations catalog</h2>
        <p>Account opening uses only the effective published list. The all-status view is for Operations and may be projection-stale.</p>
        <div className="button-row"><button type="button" className="secondary" onClick={() => void loadPublishedProducts()} disabled={busy}>Read products effective today</button>
          {canOps && <button type="button" className="secondary" onClick={() => void refreshProductViews()} disabled={busy}>Refresh catalog and effective products</button>}
        </div>
        {products.length > 0 && <ul className="product-list">{products.map((product) => <li key={`${product.productId}-${product.productVersion}`}><strong>{product.name}</strong><span>{product.productType ?? "Type not assigned"} · {product.friendlyCode ?? "No friendly code"} · v{product.productVersion} · {product.terms?.currency}</span><button type="button" className="secondary" onClick={() => { setSelectedProductId(product.productId); setFeedback(`${product.name} v${product.productVersion} selected for account opening; the Account API will revalidate its terms.`); setFeedbackKind("status"); }}>Select for account opening</button><details><summary>Product details</summary><code>{product.productId}</code></details></li>)}</ul>}
        {catalog && <><FreshnessView value={catalog.freshness} /><ul className="product-list">{catalog.items.map((product) => <li key={product.productId}><strong>{product.name}</strong><span>{product.productType ?? "Type not assigned"} · {product.friendlyCode ?? "No friendly code"} · {product.status}</span><small>{product.versions.length} version(s) · {product.hasDraftVersions ? "draft versions present" : "no draft versions"}</small><details><summary>Product identifier</summary><code>{product.productId}</code></details></li>)}</ul></>}
        {canOps && <section className="product-preparation">
          <h3>Optional Operations detour · prepare a product</h3>
          <p>Supply explicit display metadata and economics. Products assigns the product ID and version; this form carries those returned identifiers between steps.</p>
          {!productPreparation && <form onSubmit={(event) => void createProductDraft(event)}>
            <div className="form-grid">
              <label>Product name<input value={draftProductName} maxLength={120} required onChange={(event) => setDraftProductName(event.target.value)} /></label>
              <label>Product type<select value={draftProductType} required onChange={(event) => setDraftProductType(event.target.value)}><option value="">Choose type</option><option value="Checking">Checking</option><option value="Savings">Savings</option></select></label>
              <div><label htmlFor="friendly-code">Friendly code</label><input id="friendly-code" value={draftFriendlyCode} minLength={2} maxLength={20} pattern="[A-Z0-9-]{2,20}" required autoCapitalize="characters" onChange={(event) => setDraftFriendlyCode(event.target.value.toUpperCase())} /><small>2–20 uppercase letters, digits or hyphens; unique within this bank.</small></div>
            </div>
            <button type="submit" className="primary" disabled={busy || !!pending}>Create product draft</button>
          </form>}
          {productPreparation && <section className="selected-card">
            <h4>Products API draft</h4>
            <p>Draft accepted for the returned product identity. Define terms, then publish the returned version.</p>
            <details><summary>Product identifier</summary><code>{productPreparation.productId}</code></details>
            {productPreparation.productVersion === undefined && <form onSubmit={(event) => void defineProductTerms(event)}>
              <div className="form-grid">
                <label>Effective from<input type="date" value={productEffectiveFrom} required onChange={(event) => setProductEffectiveFrom(event.target.value)} /></label>
                <label>Currency<select value={productCurrency} required onChange={(event) => setProductCurrency(event.target.value)}><option value="">Choose currency</option><option value="USD">USD</option><option value="CAD">CAD</option><option value="EUR">EUR</option></select></label>
                <label>Annual interest rate<input type="number" min="0" max="1" step="0.0001" value={productRate} required onChange={(event) => setProductRate(event.target.value)} /></label>
                <label>Day-count convention<select value={productDayCount} required onChange={(event) => setProductDayCount(event.target.value)}><option value="">Choose convention</option><option value="Actual365">Actual/365</option><option value="Actual360">Actual/360</option></select></label>
                <label>Rounding policy<select value={productRounding} required onChange={(event) => setProductRounding(event.target.value)}><option value="">Choose policy</option><option value="ToEven">To even</option><option value="AwayFromZero">Away from zero</option></select></label>
              </div>
              <p className="muted">Fee rules: none. This is an explicit no-fee product draft; the service revalidates the submitted terms.</p>
              <button type="submit" className="primary" disabled={busy || !!pending || !!productPreparation.uncertainStep}>Define terms and create version</button>
            </form>}
            {productPreparation.uncertainStep && <p className="notice" role="status">This step has no confirmed response. No write is retried automatically; read the Products aggregate first.</p>}
            {productPreparation.uncertainStep && <button type="button" className="secondary" onClick={() => void reconcilePreparedProduct()} disabled={busy}>Read product state and reconcile</button>}
            {productPreparation.productVersion !== undefined && <p>Products API defined version <strong>{productPreparation.productVersion}</strong> for {productPreparation.terms?.effectiveFrom}.</p>}
            {productPreparation.productVersion !== undefined && !productPreparation.publicationAccepted && !productPreparation.uncertainStep &&
              <button type="button" className="primary" onClick={() => void publishPreparedProduct()} disabled={busy || !!pending}>Publish version {productPreparation.productVersion}</button>}
            {productPreparation.publicationAccepted && !productPreparation.publishedObserved && !productPreparation.uncertainStep && <button type="button" className="secondary" onClick={() => void reconcilePreparedProduct()} disabled={busy}>Read product state and refresh availability</button>}
            {productPreparation.publishedObserved && <p className="success" role="status">Published version is present in the effective-date list and selected for account opening.</p>}
          </section>}
          <p className="muted">Draft creation uses the saved idempotency key for an explicit replay. Terms and publish have no browser retry; an uncertain result must be reconciled with the Products read.</p>
        </section>}
      </section>}

      {view === "home" && <section className="panel">
        <h2>Prepared historical data is separate</h2>
        <p>The October 2026 historical account and statement are already prepared demo evidence. They are found using customer names and account references and are not created by today’s onboarding flow. A new account receives no statement until Operations closes a period and issues one.</p>
        {session?.role === "ops" && <p>Operations also includes Finance reads. Finance access is the existing <code>ops</code> claim, not a separate Finance role.</p>}
      </section>}
      <footer className="footer-note">Synthetic local-only demo · not a bank or production financial system · all results are returned by the signed-in bank APIs.</footer>
    </main>
  );
}

function ObservedTransactions({ value }: { value: AccountTransactions }) {
  return <section className="flow-panel"><h3>Observed account transactions</h3>
    <p className="muted">Projection position {value.projectionPosition}; account stream version {value.streamVersion}. These are different observations, not a freshness comparison.</p>
    {value.transactions.length === 0 ? <p className="empty-state">No transactions are visible in this read.</p> :
      <div className="table-scroll"><table><caption>Transactions returned by Accounts</caption><thead><tr><th>Date</th><th>Activity</th><th>Amount</th><th>Currency</th></tr></thead><tbody>{value.transactions.map((item) => <tr key={item.transactionId}><td>{item.businessDate ?? "Date unavailable"}</td><td>{item.transactionType}</td><td>{money(item.amount, item.currency)}</td><td>{item.currency}</td></tr>)}</tbody></table></div>}
  </section>;
}

function Notice() {
  return <aside className="synthetic-notice"><strong>Local synthetic sample only</strong><span>Use invented customer details and test amounts. This is not a real bank, identity-verification, payment or production service.</span></aside>;
}

function RoleNotice({ required, actual }: { required: string; actual: string[] }) {
  return <div className="role-notice"><h2>This task is not available to your signed-in role</h2><p>Required: <strong>{required}</strong>. Actual claims: <strong>{actual.join(", ") || "none"}</strong>.</p><p>Use the appropriate separate persistent browser profile and sign in normally. The portal never impersonates a role.</p></div>;
}

function FreshnessView({ value }: { value?: Freshness }) {
  if (!value) return null;
  if (value.kind === "transactional") return <p className="freshness">Party/account read is transactional at {value.checkedAt ? shortDate(value.checkedAt.slice(0, 10)) : "the returned read time"}; this is not cross-context freshness.</p>;
  return <p className={value.isFresh ? "freshness" : "stale"} role={value.isFresh ? "status" : "alert"}>
    Finance/product projection {value.isFresh ? "reports fresh" : "is stale or unresolved"} · position {value.projectionPosition ?? "unknown"} / target {value.targetPosition ?? "unknown"}.
  </p>;
}
