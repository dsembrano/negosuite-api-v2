# Sales Order invoicing with automatic Delivery

Sales Order now offers Create Invoice -> Charge Invoice / Cash Invoice alongside Create Delivery. This is immediate fulfillment: posting creates a posted Delivery and its invoice together. It does not implement billing before shipment.

The invoice editor uses only remaining undelivered order quantities. Prices, discounts, tax snapshots, customer, warehouse, terms and responsibility centers come from the saved order. Users may reduce quantities or remove lines; quantities already delivered must be invoiced through the existing Delivery. Both documents use the selected invoice date, which cannot precede the Sales Order date.

The editor displays “A Delivery will also be created” and explains the stock effect. Save & post asks for confirmation with Back to invoice, Post invoice & Delivery, and an upper-right close button. Opening, dismissing or leaving the form never creates a Delivery. Successful posting shows both document numbers with links; normal saved-document pages provide printing and Related documents.

## Additive API contract

`POST /api/sales-workflow/SO/{id}/invoices`

```json
{
  "requestKey": "a new UUID for this posting attempt, reused for retries",
  "version": 2,
  "kind": "SI",
  "referenceDate": "2026-10-27",
  "dueDate": "2026-11-26",
  "paymentModeId": null,
  "depositToAccountId": null,
  "lines": [{ "lineId": 123, "quantity": 1 }]
}
```

`SI` means Charge Invoice; `SR` means Cash Invoice and requires paymentModeId and depositToAccountId. The response includes kind, id, referenceNo, status, version, deliveryId, deliveryReferenceNo and deliveryStatus. Retry responses return the same document identities and their current statuses, including cancellations. Changing the payload or order with an already committed request key returns 409.

The operation requires invoice creation and Delivery creation permission, Sales Order access, company/scope access, and enabled order-to-sales processing. The server rechecks order status/version, remaining source quantities, valid dates, payment fields, warehouse stock, required views, accounts and journal validity.

SaveCore, PostCore and InvoiceCore reuse the existing source validation and posting rules inside one company lock and database transaction. A failure rolls back the Delivery, invoice, relationships, journals and document sequence updates. The inventory view and existing invoice registry prevent a second stock movement. Both configured COGS recognition points remain supported. Existing separate Delivery and invoice endpoints retain their public contracts.

Cancellation remains separate: cancel the invoice first, then its Delivery if fulfillment must also be undone. Cancelling an invoice alone does not restore stock. Payments, returns and downstream restrictions remain enforced.

## Verification and rollout

No new database migration is required; the existing sales workflow tables/views must already be installed. Restart the API and reload/restart the Angular client to use the new endpoint and routes. The temporary single-session override and disabled deployment workflow are unchanged.

Verification on 2026-10-27: 33 sales workflow tests passed with no skips on disposable schemas on isolated MySQL port 33316. Coverage includes both invoice kinds and COGS policies, full/partial fulfillment, existing Delivery quantities, permission denial, invalid sources/dates/version, insufficient stock, same-key concurrent retries, competing fulfillment, rollback after Delivery posting, numbering, printing data, related documents and cancellation. The production Angular build and 860 client tests passed. The new browser check passed at 1440px, 1024px and 390px using intercepted synthetic API responses; desktop and mobile screenshots were inspected. The existing ExcelJS CommonJS build warning remains.

No development-company transactions were written. Acceptance with real development data and a physical printer remains a user check: post a partial order invoice, verify both linked documents and stock, then test the cancellation sequence.
