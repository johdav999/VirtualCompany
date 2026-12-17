# Xero UK

Virtual Company connects one company to one United Kingdom Xero organisation with GBP as its base currency. Finance administrators can import customer receivables and bank balances. They can also request approval to create a sales invoice draft in Xero. The UK VAT pilot continues to use its separate HMRC sandbox connection.

## Configure the application

1. Register a confidential web application with Xero. Set its redirect URI to `https://<virtual-company-web-host>/finance/integrations/xero/callback`. Use the Web origin that company administrators sign into.
2. In Virtual Company, open **System administration → Finance providers → Xero**. Enter the client ID, secret and exact redirect URI. Keep the four requested scopes, save the configuration and run the configuration check.
3. Apply `20261201173802_AllowIntegrationFinanceRecordSources` through the normal SQL Server migration process. Enable the provider when the application and callback are ready.
4. As a company owner or administrator, open **Finance settings → Integrations → Xero** for the intended company. Connect, select one UK organisation and finish the browser flow in the same tab. The callback binds the initiating company and user. Reconnect uses the same Xero organisation.

The API host can bootstrap the application with `Xero__Enabled`, `Xero__ClientId`, `Xero__ClientSecret` and `Xero__RedirectUri`. Keep the secret in deployment secret storage. A saved platform configuration takes precedence. The requested scopes are `offline_access`, `accounting.invoices`, `accounting.settings.read` and `accounting.reports.banksummary.read`. Access and refresh tokens are encrypted on the server. Disconnect removes the local tokens. An administrator can also remove the app in Xero under Connected apps. [Xero OAuth flow](https://developer.xero.com/documentation/guides/oauth2/auth-flow/) · [Xero scopes](https://developer.xero.com/documentation/guides/oauth2/scopes/)

## Receivables and cash

The company needs an existing accounting authority period that covers the proposed change date. In **Accounting → Connections** (`/finance/accounting/connections`), select Xero, a later fiscal period and the reason for the change. Choose **Review accounting period** and inspect the boundary, counts and warnings before starting the cutover. Under **Cutover readiness**, record the opening balance, trial balance, source mapping and any conflicts. Complete the cutover once the evidence agrees with the existing books in Xero. This records ownership of the period. Moving ledger history between systems is a separate operation.

Sync requires the bank report date to fall in a Xero-authoritative or Xero migration period. Each invoice is checked against its own issue date. Reconcile overlapping cash sources before importing. A nonzero balance on another operational cash source blocks the import to prevent double counting.

Use **Sync data** to refresh the company's finance records. The importer pages through authorised, paid and voided customer invoices, matches customers by Xero contact ID, and reads each GBP bank account's closing balance from Bank Summary. The report date uses London time. Foreign-currency rows count as skipped. Sync history records failures and import counts. An incomplete response leaves the previously accepted import intact. [Xero invoices](https://developer.xero.com/documentation/api/accounting/invoices) · [Xero reports](https://developer.xero.com/documentation/api/accounting/reports)

Use **Customer invoices** and receivables aging for the open amount, due date, and partial or full settlement. A balance observation can include credits as well as payments. The collections view identifies when Virtual Company observed it. Statements and customer reminders for these invoices are handled in Xero. **Cash** reflects the closing balances from the last successful import.

## Export an invoice draft

1. Open a saved GBP sales invoice in the UK domestic VAT workflow. Save and recalculate any edits. This export supports the pilot's domestic 20% VAT lines.
2. In **Export draft to Xero**, enter the matching Xero contact ID and sales account code. Request approval.
3. Open the approval and check the company, invoice, customer, account and amount. A saved draft can be sent when Xero owns that accounting period. When Virtual Company owns the books, issue the local invoice first and use its committed number for the downstream draft. An approved request enters the normal background delivery queue.
4. Refresh the export panel to see the outcome and Xero invoice ID. The worker creates a Xero **DRAFT**. Issuing that invoice or emailing the customer is a separate action in Xero.

If a response is lost, use **Check Xero for the draft**. Reconciliation reads Xero and checks the retained reference, lines and totals. An unresolved result needs operator investigation before another export is considered. [Xero integration invoice example](https://developer.xero.com/documentation/api/accounting/invoices)

## Verify a deployment

With an authorised UK test organisation, connect in the browser, sync twice and compare one outstanding invoice, one partially settled invoice and one bank balance against Xero. Use a single test invoice to verify approval and the returned Xero draft ID. Confirm that disconnect prevents subsequent imports. Keep the application disabled until the credentials, consent flow and tenancy are confirmed for the intended deployment.
