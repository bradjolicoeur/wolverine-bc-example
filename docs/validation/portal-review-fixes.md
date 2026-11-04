# Portal review-fix validation — 2026-11-04

Platform independently revised the existing dirty staff portal implementation.
No commit, push, domain API, realm/client change, or E16 evidence rewrite was
made in this revision. The original
[E16 statement report](e16-portal-statement.md) remains historical evidence of
the earlier issued-statement walkthrough, not a claim that issuance was rerun.

## Fixes and observable limits

1. **Logout:** a native CSRF-protected POST form navigates to `/auth/logout`.
   The BFF clears the local cookie/ticket and initiates the validated issuer's
   logout with `client_id`, callback and state, **without an ID-token URL hint**.
   Keycloak's logout confirmation is intentional and must be completed.
   CSP still restricts fetches to self; form targets allow only self and the
   exact configured issuer logout endpoints. No bearer token reaches JavaScript.
2. **Rejected writes:** a first definitive `400` validation/precondition
   rejection unlocks Party, draft, account-opening and deposit inputs for a
   corrected submission/new key. API field errors are displayed. An uncertain
   network/5xx outcome or conflict retains the original body/key; even a
   subsequent `400` cannot settle an earlier unknown result.
3. **Account evidence:** database positions and per-account stream versions
   are not comparable targets. A seq=17/version=1 opening-only snapshot
   cannot establish deposit completion. Deposit polling instead looks for
   the real transaction ID returned by POST in the existing transactions API,
   with at most ten reads/sixty seconds and manual refresh. Observing that
   transaction confirms only its presence in that projection. Separate balance
   freshness remains unknown, even when the transaction was observed.
4. **Publish:** generated assets are added after the client build to
   `ResolvedFileToPublish`, retaining `ClientApp/dist/...` and replacing any
   already-evaluated asset items. Both initially absent `dist` and repeated
   publish were tested.

## Automated checks

Run from the repository root unless a `cd` is shown:

```sh
cd src/CoreBanking.Portal/ClientApp
npm ci
npm test
npm run build
cd ../../..
dotnet test tests/CoreBanking.Portal.Tests --no-restore
dotnet build CoreBanking.slnx --no-restore
dotnet test tests/CoreBanking.Tests --no-build --no-restore \
  --filter FullyQualifiedName~PartyRealmFixtureTests
dotnet publish src/CoreBanking.Portal -c Release --no-restore \
  -o artifacts/portal-publish
```

Results: **29 React submission/UI tests**, **24 BFF security tests**, and
**1 affected realm-fixture test passed**. TypeScript typecheck, Vite production
build and solution build passed. Existing central-package-source `NU1507`
warnings remain (19 warnings / zero errors in the solution build).

React tests submit actual forms, inspect outgoing bodies/keys, correct rejected
inputs, and exercise 500/502/504/network/conflict followed by rejected retries.
They also cover native logout form/CSRF markup, stale account watermarks,
unobserved deposit polling and eventual observation of the returned transaction
ID. BFF tests cover both-bank logout CSRF rejection, issuer selection, no token
hint, cookie deletion, the real OIDC sign-out callback/state, exact CSP targets,
and existing authorization/tenant/CSRF/cookie regressions.

## Real Chromium logout/role handoff

With the owned default-profile Podman AppHost running:

```sh
cd src/CoreBanking.Portal/ClientApp
npx playwright install chromium
npm run test:logout
```

The committed smoke script loads only local synthetic realm fixture credentials
into process memory; it emits no credentials, protocol URLs, traces or storage
state. Both **Demo Bank and Harbor Credit Union passed** this sequence:

- Sign in as teller through authorization code + PKCE.
- Click Sign out: assert a **top-level POST**, complete Keycloak confirmation,
  and observe the issuer-specific `/signout-callback/{realm}` navigation.
- Return to anonymous launcher; `/bff/session` returns **401** and the local
  session cookie is absent.
- In the **same browser context**, choose the same bank: a fresh credential
  form appears rather than silently reusing teller SSO. Authenticate the ops
  fixture, verify its validated tenant/role, then sign out again.
- Assert no CSP violation and no token or authorization code in request URLs.

This sequence passed twice for both banks. It validates real navigation and
issuer session removal, not just a mocked logout response.

## Published-output startup

A real Release publish was performed after moving the generated `dist`
directory out of the source tree **before project evaluation**. The output
contained `ClientApp/dist/index.html` plus the current CSS and JS assets.
Repeating publish with source `dist` present also succeeded without duplicate
publish-file errors.

The published DLL was started **from the publish directory**, on owned
alternate port **19088**, in Production with an explicitly configured trusted
HTTPS issuer. `/health`, `/` and the generated JS asset each returned **200**.
This is a static/startup smoke, not a Production OIDC login test. A Production
launch with the unmodified local HTTP issuer defaults correctly refuses those
authorities; configure trusted HTTPS `BankTenants` and HTTPS hosting for real
Production use. Local HTTP fixture login remains Development-only.

All owned browser/runtime processes were closed. AppHost shutdown was followed
by explicit cleanup of its verified orphan dcp tree. Ports **18080–18088,
15888 and 19088** and owned containers were confirmed clear. Scratch output was
confined to and removed from `artifacts/platform-portal-review`.

No unresolved review finding remains. This did not repeat the full
onboard/open/fund/Finance issuance walkthrough, test concurrency safety, or
turn the synthetic sample into a production banking application.
