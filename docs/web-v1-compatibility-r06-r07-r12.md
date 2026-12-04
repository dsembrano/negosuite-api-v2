# Web V1 compatibility follow-up — 2 December 2026

API V2 will replace API V1 while continuing to serve Web V1. Web V2 remains a separate deployment phase. The original review is a historical snapshot; this follow-up records subsequent fixes.

| Finding | Implemented resolution | Evidence |
| --- | --- | --- |
| R06 | Web V1 sends the reset link's URL `id` as `identifier`; submission requires a validated email log and enabled, valid form. Server-issued link validation remains enforced. | Four focused headless Chrome tests; existing API reset security regression passed with isolated MySQL enabled. |
| R07 | Customer list DTO and query projection include nullable `defaultSalesEwtCodeId`. | HTTP regression checks populated and null defaults in unpaged and paged/search results. |
| R12 | Unpaid invoices expose V1 `ewtRevision` and `remainingEwt`, retaining V2 `ewtInvoiceRevision` and `remainingExpectedEwt`. V1 revision stays null without an invoice; V2 revision stays zero. | HTTP checks cover both response forms, receipt creation using V1 fields, and remaining EWT after a partial-payment edit. |
| R13 | Journal lookup regression asserts required fields and values instead of a stale exact property count. | The previously failing targeted test passed, including tenant, paging and authentication checks. |

## Verification

- API suite without MySQL: **404 passed, 0 failed, 119 skipped**. Skipped database tests are not acceptance evidence.
- Targeted run with disposable MySQL enabled: **15 passed, 0 failed, 0 skipped**. Includes CustomerTests, SalesEwtTests, journal lookup compatibility and server-issued reset-link security. The complete MySQL suite was not rerun.
- Web V1 focused reset tests: **4 passed** in headless Chrome using `tsconfig.reset-password-spec.json`. The initial generic runner failed before execution on unrelated existing spec/type errors; the focused configuration follows the repository's existing pattern.
- Web V1 production build passed with existing bundle-budget and CommonJS warnings.
- API TRX evidence: `negosuite-api-v2/bin/r06-r07-r12-verification/{compatibility,mysql-targeted}.trx`. Web logs: `negosuite-api/bin/r06-r07-r12/`.

## Performance and scope

These are compatibility corrections, not measured performance optimizations. Customer defaults are selected in the existing query. EWT aliases reuse the same DTO values and do not add database round trips; they slightly increase JSON payload size. No latency or throughput improvement is claimed.

AI Chat source remains preserved and unused in Web V1. No production/shared database changes, external emails, credential rotation or deployment were performed. The isolated MySQL fixture was shut down after testing.

R06, R07 and R12 are locally verified; R13's assertion is corrected and its targeted regression passes. Before production cutover, resolve R11 token/identity transition, assess R08 session enforcement under the deliberate test override, complete R09 CI and R10 dependency readiness, finish R05 credential rotation/revocation, and execute Web V1 staging acceptance with rollback evidence. These results do not establish overall deployment readiness.
