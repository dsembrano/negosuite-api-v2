# Sales and purchase stock-view coexistence

After migration `011_purchase_workflow_views.sql`, the active `inventorytransaction` view reads the preserved `inventorytransaction_before_purchaseworkflow` view. That preserved definition includes the Delivery movements installed by migration 007, and in turn reads the Sales Return stock view preserved by migration 003.

Checking only the active view's SQL text incorrectly reported that the sales workflow migration was missing. The same assumption affected Sales Return posting and voiding after the purchase migration.

`ReportingViewReadiness` now traverses same-database dependencies reported by `information_schema.VIEW_TABLE_USAGE`, starting from the active reporting views. Delivery posting and delivery-based invoicing require the reachable sales workflow tables and preserved stock view. Sales Return posting/voiding require reachable return tables in both inventory and sales reporting. Detached backup views do not satisfy these checks. Metadata is read for each operation; there is no cached migration state.

This is an API correction; it does not require a new migration. Do not rerun older stock-view migrations over migration 011 to address this false warning: that would replace the active purchase-aware view. Rebuild/restart the API, then retry posting the existing Delivery draft.

On 2026-10-26, read-only inspection of the configured local database confirmed that migrations 007 and 011 were composed correctly and their dependency metadata was visible. No local database data or definitions were changed. The regression suite reproduces the original 409 with the composed views, exercises Delivery -> partial charge/cash invoicing -> Sales Return -> void/cancellation under both COGS policies, and checks that disconnected stock/reporting views still block writes.

Verification: all four new combined-migration flow cases reproduced the original error before the fix. After the fix, all 45 selected Sales Workflow, Sales Return and Purchase Workflow tests passed on isolated MySQL, with no failures or skips. The Release build passed with existing report/test warnings. Live transaction posting remains for client acceptance after restarting the API.
