# V2 A/R Precision Cleanup

The API ports V1's selected historical corrections to the shared database. It does not perform automatic cleanup or write off genuine cent balances. V2 web navigation and a cleanup screen are not included in this API change.

## Shared schema

Reuse `arprecisionbatch` and its existing V1 history. If V1 migration `Db/migrations/004_ar_precision_cleanup.sql` has already run against the shared database, do not rerun it. If absent, apply that V1 additive audit migration once after its prerequisites. V2 migration 004 is a different migration (Sales Return guards). No new production migration is introduced here; the copy under tests/Fixtures is only for disposable test databases.

## API contract

All routes require authentication, matching configUuid and current active-company administrator membership using V2 CompanyAccessService. UserConfigId must match that membership; callers cannot select another company by changing the payload.

- POST `/api/ar-precision-cleanup/preview`: `{userConfigId,from,to,invoiceNo?,customer?}`. Returns company identity, rows and truncated flag. Date range is limited to ten years; up to 200 candidates. Preview writes nothing.
- POST `/api/ar-precision-cleanup/apply`: `{userConfigId,requestKey,confirmation:"APPLY SELECTED CORRECTIONS",selections:[{invoiceId,fingerprint}]}`. Select 1-100 distinct invoices. Financial amounts are recomputed by the server, never accepted from the client.
- GET `/api/ar-precision-cleanup/batches?userConfigId=...`: latest 50 company batches.
- GET `/api/ar-precision-cleanup/batches/{id}?userConfigId=...`: full company-scoped audit, including ResultsJson before/after records.

Keep the same request key and payload when retrying an uncertain Apply response. Changed data is skipped and audited. Reusing a key with different selections is rejected. Apply locks the company and financial records in a serializable transaction and commits corrections and audit together, or rolls back both.

## Eligibility

Candidates have a nonzero invoice/original A/R balance strictly between -0.015 and 0.015. Correction requires the rounded original A/R minus valid cents-only payment applications to be exactly zero. A genuine 0.01 balance is skipped.

Invoice amount/balance, original A/R and output-tax journals, and saved tax summaries are corrected to cents (midpoint away from zero). Sales, quantities, unit rates, costs and receipts are retained. The original and revised journals must balance exactly; tax snapshots and applications must reconcile.

EWT data/allocation history, stored account totals for affected accounts, cross-company links, posted Sales Returns, workflow invoice registrations and workflow posting records block correction. Reviewed V2 trigger bodies are recognized by exact signatures; unknown/modified triggers block it. No triggers are disabled or bypassed. API credentials need trigger metadata visibility.

Historical corrections can affect reprints. Preview, organization authorization and a database backup should precede selected application. There is no automatic rollback endpoint.

## Prevention of new residuals

Direct Charge Invoice create/edit now invokes SalesInvoicePrecision for ordinary invoices as well as EWT invoices. It normalizes invoice, A/R, VAT and monetary journal totals; reconciles only proven sales rounding differences; retains line calculation precision; checks existing applications; and rejects inconsistent posting data. It does not recalculate historical invoices on read.

Order/direct-from-order/delivery invoicing uses the existing workflow: commercial totals are calculated in cents and partial slices use cumulative rounded differences through SalesReturnSourceService.Portion. That source-based calculation remains separate from the direct legacy invoice normalizer.

## Verification

Run `scripts/Test-Phase3MySql.ps1 -Filter 'FullyQualifiedName~ArPrecisionCleanupTests|FullyQualifiedName~InvoicePrecisionTests|FullyQualifiedName~SalesEwtTests'` against the existing disposable loopback fixture. Tests cover migration compatibility, read-only preview, administrator/company isolation, cent rejection, stale previews, retries, balanced journals, tax snapshots, EWT/cache/trigger/link guards and atomic audit rollback. Invoice HTTP tests cover ordinary create/edit and retained line precision; workflow slice tests cover cents and full allocation.

The shared application database is not used by these tests. Live preview, production schema/trigger verification and UI acceptance remain deployment checks.