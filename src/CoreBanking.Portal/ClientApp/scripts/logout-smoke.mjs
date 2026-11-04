import assert from "node:assert/strict";
import { readFile, mkdir } from "node:fs/promises";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright";

// Local synthetic fixtures only. Do not print credentials, request bodies, URLs or browser traces.
const portal = "http://localhost:18088";
const runtime = fileURLToPath(new URL("../../../../artifacts/platform-portal-review/browser-runtime/", import.meta.url));
await mkdir(runtime, { recursive: true });
process.env.TMPDIR = runtime;
const browser = await chromium.launch();
let step = "initialization";
try {
  for (const realm of ["demobank", "harborcu"]) {
    const fixtures = JSON.parse(await readFile(new URL(`../../../../realms/${realm}-realm.json`, import.meta.url), "utf8"));
    const identity = role => {
      const fixture = fixtures.users.find(user => user.enabled && user.realmRoles?.includes(role));
      assert(fixture);
      return { user: fixture.username, password: fixture.credentials.find(credential => credential.type === "password").value };
    };
    const context = await browser.newContext();
    const page = await context.newPage();
    let cspViolation = false;
    let tokenInUrl = false;
    let topLevelLogoutPost = false;
    let returnedThroughCallback = false;
    page.on("console", message => {
      if (/Content Security Policy|form-action|connect-src/i.test(message.text())) cspViolation = true;
    });
    page.on("request", request => {
      const url = new URL(request.url());
      if (["access_token", "id_token", "id_token_hint", "refresh_token", "code"].some(key => url.searchParams.has(key)))
        tokenInUrl = true;
      if (url.pathname === "/auth/logout" && request.method() === "POST" && request.isNavigationRequest())
        topLevelLogoutPost = true;
      if (url.pathname === `/signout-callback/${realm}` && request.isNavigationRequest())
        returnedThroughCallback = true;
    });
    async function signIn(role) {
      step = `${realm} ${role} sign-in`;
      await page.goto(`${portal}/auth/login/${realm}`);
      await page.locator("#username").waitFor();
      const fixture = identity(role);
      await page.locator("#username").fill(fixture.user);
      await page.locator("#password").fill(fixture.password);
      await page.locator("#kc-login").click();
      await page.getByRole("heading", { name: "Demo tasks" }).waitFor();
      const session = await page.evaluate(async () => {
        const response = await fetch("/bff/session");
        return response.json();
      });
      assert.equal(session.tenantId, realm);
      assert(session.roles.includes(role));
      assert(!("accessToken" in session) && !("idToken" in session));
    }
    async function signOut() {
      step = `${realm} top-level protected sign-out`;
      await page.getByRole("button", { name: "Sign out", exact: true }).click();
      // client_id (without an id_token_hint) intentionally requires issuer confirmation.
      await page.locator("#kc-logout").click();
      await page.getByRole("heading", { name: "Choose your bank sign-in" }).waitFor();
      assert.equal((await context.request.get(`${portal}/bff/session`)).status(), 401);
      assert(!(await context.cookies(portal)).some(cookie => cookie.name === "corebanking.portal.dev"));
    }
    await signIn("teller");
    await signOut();
    // Same browser context: a fresh credential form proves the issuer SSO session is gone.
    await signIn("ops");
    await signOut();
    assert(topLevelLogoutPost && returnedThroughCallback);
    assert(!cspViolation && !tokenInUrl);
    await context.close();
    console.log(`${realm}: teller → protected POST → issuer confirmation → callback → anonymous → fresh ops login → logout PASS; no CSP violation or token/code in URLs`);
  }
} catch {
  console.error(`Logout smoke FAILED at ${step}; details suppressed to protect fixture credentials/protocol material.`);
  process.exitCode = 1;
} finally {
  await browser.close();
}
