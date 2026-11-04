// @vitest-environment jsdom
import { cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { App } from "./App";

const partyId = "11111111-1111-1111-1111-111111111111";
const productId = "22222222-2222-2222-2222-222222222222";
const accountId = "33333333-3333-3333-3333-333333333333";
const transactionId = "44444444-4444-4444-4444-444444444444";
type Mutation = { path: string; body: string; key: string };
let mutations: Mutation[];
let reply: () => Response | Promise<Response>;
let transactionReads: number;
let observedAfter: number;
const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

beforeEach(() => {
  sessionStorage.clear();
  sessionStorage.setItem("core-banking-portal.tenantId", "demobank");
  sessionStorage.setItem("core-banking-portal.accountId", accountId);
  mutations = [];
  transactionReads = 0;
  observedAfter = Infinity;
  reply = () => json({ error: "Only SYNTHETIC names and DEMO- documents are accepted." }, 400);
  vi.stubGlobal("fetch", vi.fn(async (path: string, init?: RequestInit) => {
    if (path === "/bff/session") return json({
      user: "fixture-staff", bank: "Demo Bank", tenantId: "demobank",
      role: "teller", roles: ["teller", "ops"], csrfToken: "test-csrf",
    });
    if (init?.method === "POST") {
      mutations.push({
        path, body: init.body as string,
        key: (init.headers as Record<string, string>)["Idempotency-Key"],
      });
      return reply();
    }
    if (path.includes("/onboarding")) return json({ partyId, state: "Eligible" });
    if (path.startsWith("/bff/products?")) return json([{ productId, productVersion: 1, published: true }]);
    if (path.endsWith("/transactions")) {
      transactionReads++;
      return json({
        transactions: [{ transactionId: accountId }, ...(transactionReads >= observedAfter ? [{ transactionId }] : [])],
        streamVersion: transactionReads >= observedAfter ? 2 : 1, projectionPosition: 17,
      });
    }
    if (path.endsWith("/balance")) return json({
      accountId, currency: "USD", currentBalance: 10, heldAmount: 0, availableBalance: 10,
      streamVersion: 1, projectionPosition: 17,
    });
    return json({ id: accountId, status: "Open", openingAmount: 10, currency: "USD" });
  }));
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

type Operation = "party" | "product" | "opening" | "deposit";
async function prepare(operation: Operation) {
  const user = userEvent.setup();
  render(<App />);
  await screen.findByText("fixture-staff");
  if (operation === "party") {
    await user.type(screen.getByLabelText("Synthetic name"), "Missing prefix");
    await user.type(screen.getByLabelText("Synthetic document"), "DEMO-TEST");
    return { user, input: screen.getByLabelText("Synthetic name") as HTMLInputElement,
      submit: () => user.click(screen.getByRole("button", { name: /Register synthetic Party|Retry unchanged request/ })) };
  }
  if (operation === "product") {
    await user.type(screen.getByLabelText("Product name"), "Synthetic product");
    await user.type(screen.getByLabelText("Effective from (bank business date)"), "2026-11-03");
    return { user, input: screen.getByLabelText("Product name") as HTMLInputElement,
      submit: () => user.click(screen.getByRole("button", { name: /Create product draft|Retry unchanged draft/ })) };
  }
  if (operation === "opening") {
    await user.type(screen.getByLabelText("Party ID"), partyId);
    await user.type(screen.getByLabelText("Published Product ID"), productId);
    await user.type(screen.getByLabelText("As-of bank business date"), "2026-11-03");
    await user.click(screen.getByRole("button", { name: "Verify Party and published product" }));
    await screen.findByText(/Party API reports Eligible; published Product/);
    return { user, input: screen.getByLabelText("Opening amount") as HTMLInputElement,
      submit: () => user.click(screen.getByRole("button", { name: /Open account$|Retry unchanged opening/ })) };
  }
  await user.type(screen.getByLabelText("Deposit amount"), "25.00");
  await user.type(screen.getByLabelText("Bank business date"), "2026-11-03");
  return { user, input: screen.getByLabelText("Deposit amount") as HTMLInputElement,
    submit: () => user.click(screen.getByRole("button", { name: /Post deposit$|Retry unchanged deposit/ })) };
}

describe.each<Operation>(["party", "product", "opening", "deposit"])("%s submission", operation => {
  it("allows correcting a definitive 400 rejection and sends a new body/key", async () => {
    reply = () => json({ errors: { Input: ["Correct this synthetic input."] } }, 400);
    const form = await prepare(operation);
    await form.submit();
    await screen.findByText(/Input: Correct this synthetic input.*Request rejected before execution/);
    expect(form.input.disabled).toBe(false);
    await form.user.clear(form.input);
    await form.user.type(form.input, operation === "party" ? "SYNTHETIC Corrected" :
      operation === "product" ? "Corrected product" : "15.00");
    if (operation === "opening") {
      await form.user.click(screen.getByRole("button", { name: "Verify Party and published product" }));
      await screen.findByText(/Party API reports Eligible; published Product/);
    }
    await form.submit();
    await waitFor(() => expect(mutations).toHaveLength(2));
    expect(mutations[1].body).not.toBe(mutations[0].body);
    expect(mutations[1].key).not.toBe(mutations[0].key);
  });

  it.each([500, 502, 504, 409, "network"] as const)("retains exact body/key after %s, even if a later retry is rejected", async status => {
    reply = () => {
      if (status === "network") return Promise.reject(new TypeError("Network unavailable"));
      return json({ detail: "The write outcome could not be established." }, status);
    };
    const form = await prepare(operation);
    await form.submit();
    await screen.findByText(/Outcome unresolved/);
    expect(form.input.disabled).toBe(true);
    reply = () => json({ error: "Rejected retry does not settle the earlier outcome." }, 400);
    await form.submit();
    await screen.findByText(/Rejected retry.*Outcome unresolved/);
    expect(form.input.disabled).toBe(true);
    expect(mutations).toHaveLength(2);
    expect(mutations[1]).toEqual(mutations[0]);
  });
});

function immediatePolling() {
  const original = window.setTimeout.bind(window);
  vi.spyOn(window, "setTimeout").mockImplementation(((handler: TimerHandler, delay?: number, ...args: unknown[]) => {
    if (delay && delay >= 1000 && typeof handler === "function") {
      queueMicrotask(() => handler(...args));
      return 0;
    }
    return original(handler, delay, ...args);
  }) as typeof window.setTimeout);
}

it("shows a real synthetic-data validation error and unlocks the name", async () => {
  const form = await prepare("party");
  await form.submit();
  await screen.findByText(/Only SYNTHETIC names and DEMO- documents are accepted.*Correct the inputs/);
  expect(form.input.disabled).toBe(false);
  reply = () => json({ partyId, onboardingCaseId: productId }, 201);
  await form.user.clear(form.input);
  await form.user.type(form.input, "SYNTHETIC Corrected");
  await form.submit();
  await screen.findByText(/Onboarding state and positions below are returned by the Party API/);
  expect(mutations).toHaveLength(2);
  expect(JSON.parse(mutations[1].body).syntheticName).toBe("SYNTHETIC Corrected");
  expect(mutations[1].key).not.toBe(mutations[0].key);
  expect(form.input.value).toBe("");
  expect(form.input.disabled).toBe(false);
});

it("renders logout as a protected top-level form, never a fetch", async () => {
  await prepare("party");
  const button = screen.getByRole("button", { name: "Sign out" });
  const form = button.closest("form")!;
  expect(form.method).toBe("post");
  expect(form.getAttribute("action")).toBe("/auth/logout");
  expect((form.elements.namedItem("__RequestVerificationToken") as HTMLInputElement).value).toBe("test-csrf");
  expect(mutations).toHaveLength(0);
});

it("does not compare unrelated seq17/ver1 watermarks or claim deposit completion", async () => {
  const form = await prepare("deposit");
  immediatePolling();
  reply = () => json({ transactionId }, 201);
  await form.submit();
  await screen.findByText(/was not observed within the bounded refresh/);
  expect(transactionReads).toBe(10);
  expect(screen.getByText(/17 \/ 1 — observed watermarks; freshness unknown/)).toBeTruthy();
  expect(screen.queryByText(/caught up|current balance and transaction projection/)).toBeNull();
  await form.user.click(screen.getByRole("button", { name: "Refresh account evidence" }));
  await waitFor(() => expect(transactionReads).toBe(20));
  expect(mutations).toHaveLength(1);
});

it("polls until the returned deposit ID is observed without asserting balance freshness", async () => {
  const form = await prepare("deposit");
  immediatePolling();
  observedAfter = 2;
  reply = () => json({ transactionId }, 201);
  await form.submit();
  await screen.findByText(/was observed in the transaction projection.*Balance freshness is unknown/);
  expect(transactionReads).toBe(2);
  expect(screen.getByText(/17 \/ 1 — observed watermarks; freshness unknown/)).toBeTruthy();
});

it("shows unknown freshness when only a snapshot with no operation target is available", async () => {
  const form = await prepare("deposit");
  await form.user.click(screen.getByRole("button", { name: "Refresh account evidence" }));
  await screen.findByText(/Freshness is unknown: database projection position and account stream version are different watermarks/);
  expect(transactionReads).toBe(1);
  expect(screen.queryByText(/caught up/)).toBeNull();
});
