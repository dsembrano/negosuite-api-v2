# Sales EWT in V2 (shared V1 database)

Implemented 2026-12-01. This is an application port of the current V1 behavior, not a second EWT schema or a database conversion.

## Database and deployment

V1 and V2 use the same `salesewtcode`, `salesewtallocation`, `salesewtcertificate`, and `salesewtcertificateallocation` tables; customer default, config CWT account, and invoice snapshot/revision columns are also shared. V2 maps them in `Models/negosuiteContext.Ewt.cs`. The existing V2 partial model configuration still runs.

The prerequisite schema is V1 migrations `001_sales_ewt_foundation.sql`, `002_sales_ewt_invoice_revision.sql`, and `003_sales_ewt_settlement.sql` in the sibling V1 API `Db/migrations` directory. If already applied to the shared database, **do not rerun them for V2**. No migration, trigger change, or application database write was made for this port. V1 remains unchanged. V2 uses its own signed identity/company access service; no V1 JWT or access-token schema change is needed for V2.

Deploy the V2 API and web bundle together after acceptance. Retain the current V1/V2 session configuration during side-by-side testing. Existing codes, customer defaults, invoice snapshots, allocations, and pending certificates are immediately shared. Do not backfill or recalculate old invoices simply because V2 opens them.

## Supported behavior

- Administrator maintenance: Master Data > Sales EWT Codes, after Tax Codes. Code, description, optional BIR ATC, explicitly entered rate, active status, revision protection. Deactivate rather than delete. The optional default CWT Receivable account is configured on the same page; receipt adjustment rows may choose another valid company asset account.
- Customer Maintenance: optional Default Sales EWT Code. Omitted API fields preserve the existing default; explicit null clears it. A changed default must reference an active code belonging to the company. An unchanged inactive default can remain on an existing customer.
- Charge Invoice: Notes-style show/hide checkbox. New invoices prefill an active customer default and expand the section; otherwise remain blank/collapsed. Hiding never clears EWT. Manual selection works without a default. Manual selection/clearing survives customer changes. A selected manual code requires review for the current customer; blank/cleared EWT does not require an invisible review checkbox.
- One code covers the entire eligible after-discount VAT-exclusive base. Users confirm all lines are eligible; different ATCs or mixed eligibility require separate invoices. Mixed VAT rates use each line's configured VAT treatment. Rates are never inferred from goods/services categories.
- Direct invoices validate existing V1 line-calculation conventions, including the exact midpoint behavior reported for invoice 017895. Monetary EWT base and amount round to cents away from zero. EWT invoice posting reconciles proven sales rounding residuals while keeping full invoice A/R and output VAT; raw unit prices/quantities retain four decimals. Direct non-EWT invoices now use the same monetary precision normalization on create/edit; see `ar-precision-cleanup.md`.
- Order-to-sales invoices, including invoices generated directly from orders and from deliveries, calculate the base from the authoritative proportionally sliced source amounts less saved VAT. Source VAT is not recalculated using the direct-invoice legacy algorithm. The UI preview for these workflows is an estimate of those slices; posting validates the selected revision and stores the server result atomically with the existing delivery/invoice workflow.
- Posted snapshots retain code/description/ATC/rate/base/EWT/net payable. Ordinary edits to unsettled direct EWT invoices remain available, with the existing saved rate retained when the code is unchanged. Drafts use the current code revision. Settlement history protects invoices from ordinary mutation. V2 workflow-source edit/cancel restrictions continue to apply independently of EWT.
- Standard invoice output displays Invoice Total, Less Expected EWT, and Net Amount Payable using saved values. `PrintDocument.hasEwt`, `expectedEwtAmount`, and `netAmountPayable` are prepared for Custom Degalen stationery; custom coordinates were deliberately not changed. Manual placement and actual printer acceptance remain separate.

## Receipts and accounting

Use existing Receive Payments / Item Level Adjustment, not a separate settlement screen. Confirmed EWT selects Deduct from balance and debits the selected CWT asset account. Confirmation Evidence and the separate Form 2307/reversal panel remain hidden, matching current V1. Positive EWT confirmation and editing/deleting tracked receipts require administrator access. Ordinary cash collection permissions remain supported.

For 100,000 sales plus 12,000 VAT, invoice posting is Dr A/R 112,000, Cr Sales 100,000, Cr Output VAT 12,000. Expected EWT 1,000 is only a snapshot. Full collection posts Dr Cash 111,000, Dr CWT 1,000, Cr A/R 112,000. Cash-only collection of 111,000 leaves 1,000 outstanding. Receipt header Amount and existing receipt list Amount Received remain cash; receipt detail/print carries confirmed EWT separately.

New EWT receipts retain V1's one-invoice, fully-applied-cash creation contract (including partial and EWT-only settlement). Saved tracked receipts can redistribute across multiple EWT and ordinary invoices, retaining fully paid original targets alongside the customer's other unpaid invoices, and may retain unapplied cash. Existing ordinary receipts cannot be converted in-place into tracked EWT receipts; create an EWT receipt for the withholding. Draft EWT receipts are not supported.

The server locks the company, invoices and A/R, caps confirmed withholding by remaining expected EWT, checks invoice/allocation revisions, and builds all journals. A stable request key/hash protects creation retries. Editing restores only this receipt's previous applications then replaces active journals in one transaction; old journals retain audit snapshots. Delete restores all applications once. Consumed unapplied credit and verified certificate links prevent unsafe edits/deletion. Generic receipt/general journal routes cannot bypass tracking for EWT invoices. Sales returns against EWT sources or credit applications to EWT invoices are blocked pending a withholding-aware returns design.

Every positive confirmation creates a Pending Form 2307 record/link; certificate arrival does not reduce A/R again. Existing backend certificate/link/reversal endpoints are retained with company/admin controls, even though their separate UI remains deferred. Document hosting and BIR filing/export are outside this port.

## API integration points

- `Controllers/SalesEwtCodesController.cs`: company-scoped lookup and admin maintenance.
- `Services/CustomerService.cs` and customer DTOs: default validation/presence handling.
- `SalesInvoiceController.PreviewEwt`, `SalesEwtInvoices`, `SalesInvoicePrecision`, `SalesInvoiceCredits`: direct preview, snapshots, and posting validation.
- `SalesWorkflowInvoices.InvoiceCore` / `SalesOrderInvoices`: workflow EWT with source-derived totals.
- `SalesInvoicePaymentsController` `/ewt` POST/PUT/DELETE; `SalesEwtSettlements` / `SalesEwtReceiptEditing`: tracked settlement and ordinary receipt DTO responses.
- `JournalLookupService`: unpaid rows include invoice ID, revision and remaining withholding.
- `SalesEwtGuards`, transaction filter and workflow/return guards: prevent untracked alternative writes.

Web implementation lives in `src/app/shared/ewt`, `features/sales-ewt-codes`, and the existing customer, sales-invoice, delivery-invoice, customer-payment and print components. The shared EWT editor has actual direct/workflow consumers; it does not duplicate the V1 form architecture.

## Verification and acceptance

Automated checks include the exact 017895 payload; the 19,900 VAT-inclusive journal case; default/manual/cleared selection and customer changes; new order-to-invoice EWT; full A/R and historical saved rate; cash plus withholding settlement; duplicate receipt retry; partial receipt edit; excess withholding rejection; and deletion restoring both invoice and journal balances. Database-backed tests run only against the existing disposable MySQL fixture on port 33316, not the shared application database.

Before production acceptance, test actual shared V1 records through both clients: create a V2 EWT invoice and view/reprint in V1, edit a V1 EWT receipt in V2, inspect ledger and customer balances after partial settlement/edit/delete, test customer-default/deactivated-code changes, and check Custom Degalen physical placement. Automated fixture tests and builds do not establish production database/trigger or printer acceptance.
