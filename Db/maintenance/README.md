# Delete sales transactions after October 1, 2026

Use `delete_sales_after_2026_10_01.sql` in a MySQL client that supports `DELIMITER` (for example MySQL Workbench or the mysql command-line client). The generated script has **not** been executed against the development database.

Scope: **all companies**, all document statuses, using transaction/document dates beginning **2026-10-02 00:00:00**. The whole of October 1 is retained, even when a stored timestamp includes a time. CreatedDate does not determine selection.

Included: Quotation, Sales Order, Delivery, Charge Invoice, Cash Invoice/POS, Payment Receipt, Sales Return, their details, corresponding journals, workflow invoice/posting registries and document relationships. Inventory movements disappear through the existing views when their source documents are removed; the script never deletes the views. Purchase and independent inventory documents, customers/items/accounts and numbering sequences are retained.

## Run sequence

1. Verify a restorable backup and stop all V1/V2 applications, APIs and import jobs that can write to this database. Use a new SQL connection with no pending transaction.
2. Select the intended database. Set `@sales_cleanup_database` to its exact name. It defaults to `negosuitedb`; no connection credentials are embedded.
3. Leave `@sales_cleanup_mode = 'PREVIEW'` and execute the complete file. Review document lists/counts by company, journal totals, balance restorations, stock changes and blockers. This creates/drops the script's helper procedure and temporary tables but changes no business rows.
4. Set mode to `REHEARSE` and execute the complete file again. All cleanup DML runs, then rolls back. Any SQL error also rolls back the transaction. A successful rehearsal does not delete business records.
5. For permanent deletion, set mode to `DELETE` and set `@sales_cleanup_confirmation = 'DELETE SALES ALL COMPANIES'`. Execute the complete file. Only this mode commits.

The script needs privileges to create/drop its helper procedure, create temporary tables, read the schema/views and read/update/delete the affected data. It requires InnoDB tables and keeps foreign-key checks and application guard triggers enabled. Temporary status changes and removal of selected workflow registrations occur inside the same transaction before physical deletion, so existing posted-document guards are satisfied without dropping triggers.

## Dependencies and balances

The date range is not silently expanded. If a retained document, journal application or purchase allocation depends on a selected document/journal, cleanup stops. Examples include a retained invoice downstream of a selected Delivery, or an earlier Payment Receipt allocated to a selected invoice. Review those records before changing scope.

Deleting a later payment or return can legitimately reopen an earlier invoice. Only the amount of posted applications being removed is added back to the retained journal and invoice balances; historical balances are not globally recalculated. Invalid resulting balances block deletion. Legacy `accounttotal` rows for affected accounts also block deletion because their rebuild contract has not been verified. Unknown foreign-key dependencies remain protected by MySQL and cause rollback, rather than orphaning data.

## Verification

Four integration tests ran successfully on disposable databases on isolated MySQL port 33316, including Charge/Cash Invoice pairs with automatic Deliveries, posted returns, multiple companies, October 1 timestamps, preview/rehearsal, confirmation enforcement, retained balances, dependency blocking and rollback on an unrecognized foreign key. Purchases, item master records and numbering were preserved.

A read-only attempt to inspect the configured development database was rejected by MySQL with error 1045 (access denied), so live schema, trigger inventory and candidate counts are **not verified**. Preview and rehearsal against the intended database remain required before permanent deletion.
