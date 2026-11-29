# UK VAT operational pilot and HMRC sandbox

The UK VAT pilot is available at `/finance/accounting/uk-vat-pilot?companyId=…`, linked from Accounting navigation. It joins guided bookkeeping upgrades, supplier invoice evidence, quarterly draft preparation and an optional HMRC sandbox connection. It does not finalize a live VAT return or expose a production HMRC endpoint.

## Company and accounting scope

Use an isolated regular company containing synthetic pilot data. Simulation/test-company and demo-company external-action restrictions remain in force: HMRC connection and dispatch reject those companies rather than bypassing their policy. The sandbox test organisation's nine-digit VAT number is explicitly entered when connecting; it is separate from the company's legal profile.

Accounting assumptions are unchanged from [the domestic VAT candidate](uk-domestic-vat.md): GBP accrual accounting, a GB private limited company, domestic 20% sales and fully recoverable purchases, supported invoice tax points, and explicit retained evidence. This implementation does not provide a qualified UK accounting opinion.

### Guided upgrade

1. Open the pilot for an existing UK bookkeeping company.
2. Follow **Complete or review UK legal profile**. The existing setup editor opens its six-step GB legal-profile flow without recreating the company's chart.
3. Select the effective date and the input/output VAT accounts. **Create missing starter VAT accounts** creates 1103 and 2201 only when those codes are absent; existing accounts are not overwritten. Account creation is a real, audited accounting change.
4. Preview the upgrade. The backend checks the legal profile, account classes, normal balances, account effective dates and policy-history boundary. The upgrade must be later than the existing selection and cannot be backdated before today.
5. Confirm the reviewed change and apply it with the configuration's expected version. Changing the date or account choices clears the UI review. Applying the change records a new policy selection and retains the old selection and journals.

The helper intentionally leaves already-created accounts in place if a subsequent operation fails. Refresh and choose those accounts before retrying. The starter codes are editable through the normal account workflows.

### Supplier invoice registration

Select an existing GBP supplier bill. Enter the supplier's actual invoice identity, GB VAT number, address, issue/supply dates, payment terms and standard-rate lines. Review before registering. The server verifies the retained source number, currency and gross total, legal-profile scope and statutory document rules. Registration produces an immutable snapshot and displays its checksum; posting still requires the original attachment and the existing accounting review.

The invoice's accounting date follows its issue date within this candidate's supported tax-point scope. No VAT amount or tax-point attestation is guessed. The existing bill attachment page remains the source-file workflow. This panel handles supplier invoices; full supplier credits retain their documented API workflow.

## Sandbox configuration

Register an HMRC Developer Hub sandbox application with VAT API access and create an organisation test user. Configure the following on the **API host**, using the existing secret configuration mechanism for `ClientSecret` (never commit it):

```text
HmrcSandbox__Enabled=true
HmrcSandbox__ClientId=<sandbox application client id>
HmrcSandbox__ClientSecret=<sandbox application secret>
HmrcSandbox__RedirectUri=https://<web-host>/finance/accounting/hmrc-sandbox/callback
HmrcSandbox__VendorVersion=<deployed application version>
HmrcSandbox__VendorPublicIp=<observed public ingress IP, when applicable>
```

The callback must be registered with HMRC exactly. HTTPS is required except for a loopback development URL; query strings and fragments are not accepted. Use the same browser tab to return from HMRC. The browser stores only the initiating company ID in session storage. OAuth state is random, expires after ten minutes, is bound to company and actor, and is consumed before exchange. PKCE uses S256. The server encrypts the verifier and access token with the existing company-scoped field-encryption service. The browser receives neither credentials nor tokens. Disconnect deletes retained authorization locally; revoke the application separately in HMRC when needed.

Authorization requests use `https://test-www.tax.service.gov.uk/oauth/authorize`; all API requests use `https://test-api.service.hmrc.gov.uk`. Hosts are hardcoded, HTTP redirects are disabled, and no live-environment option exists. Access-token expiry is bounded to four hours. This pilot requires interactive reconnection rather than retaining or rotating refresh tokens.

Run the existing outbox/background dispatcher as in a normal deployment. The HTTP queue command does not POST a return directly to HMRC.

### Fraud-prevention evidence

The originating browser collects its persistent device UUID, user agent, screen/window dimensions and timezone. A same-origin uncached endpoint observes the connection IP/port and capture time. The API supplies the authenticated internal user ID and configured vendor identity/version. A review requires fresh browser evidence. The development collector omits unavailable public IP/port, MFA and licence values rather than fabricating them. HMRC requires developers to discuss missing headers with its support team before relying on omissions; that discussion has not occurred in this session.

This initial collector covers direct hosting and local/private connections. Deployment-specific WAF/proxy/TLS hop chains, additional sign-in identifiers and MFA metadata still require verification against the actual hosting/authentication architecture before any production proposal. The collector does not trust arbitrary forwarded headers. HMRC fraud-header validation has not been run against a configured sandbox application in this implementation session.

## Review, submission and recovery

Load obligations for a range of at most 366 days. **Prepare matching draft** creates or reuses a GBP filing period matching the selected obligation's exact dates, without a single-month fiscal-period link. Existing overlapping periods are rejected by the filing-period service. VAT periods cannot include bookkeeping before VAT policy activation; for a historical synthetic quarter, start with a fresh UK VAT company configured for that period rather than backdating an upgrade.

The nine-box review verifies that the obligation is open, dates match, the draft is current and not superseded, no blocking issues remain, and amounts fit the supported domestic rules. The review fingerprint includes company, sandbox connection/version/VRN, return identity/input hash/checksum, dates and exact provider payload. The declaration is specific to the sandbox; it never creates a statutory VAT approval or finalizes the source return.

Queuing persists the reviewed payload, encrypted fraud headers, actor, timestamps and a durable outbox message together. The unique company/VRN/period boundary and stable outbox key prevent duplicate submission records. The worker rechecks active accounting membership, company policy, connection, current return sources, the fingerprint and open obligation immediately before sending. Reviews expire after five minutes in the queue.

| State | Meaning and action |
|---|---|
| queued | Awaiting the normal outbox worker. Refresh status. |
| sending | A worker claimed the request. A crash after this point is treated as uncertain; no second POST is issued. |
| accepted | HMRC returned a successful sandbox response and form-bundle reference; receipt ID is retained when supplied. |
| blocked | A preflight check or definite provider rejection stopped the request. Review the reason and the retained evidence. |
| reconciliation required | The provider may have accepted the POST, returned duplicate submission, or recorded different values. Use **Check HMRC recorded values**. |
| reconciled | HMRC's retrieved period and all nine amounts match the retained payload. This is evidence of matching stored values, not a manufactured receipt. |

Reconciliation never sends a return. Missing or mismatched remote values do not clear the uncertainty. A stalled sending attempt can be reconciled after two minutes. This pilot deliberately does not overwrite or automatically requeue a blocked/uncertain period; use a new sandbox test organisation/period for another independent test after investigating the original. Production correction and retry workflows remain outside this candidate.

## Persistence and validation

Migration `20261105170409_AddHmrcSandboxPilot` adds company-scoped connection and submission tables, an optimistic concurrency version, a unique submission boundary and a composite company/return foreign key. It follows the same SQL Server migration path for local and Docker deployments. Apply it through the normal migration process before enabling the feature. It was generated and inspected, not applied to a running SQL Server database during implementation. No original VAT-table or wire-field type is changed.

Automated validation covers the guided upgrade and retained history, quarterly pence/basis totals, API role/company authorization, OAuth replay, duplicate queueing, stale dispatch, unknown outcomes, exact reconciliation, sandbox-only HTTP requests and UI confirmation/disabled states. See [the pilot validation record](uk-vat-pilot-uat.md). The reference image and written prompt are `../design/references/uk-vat-pilot-reference.png` and `uk-vat-pilot-prompt.txt`, generated with the built-in image tool.

## Authoritative integration references

Checked 5 November 2026:

- [HMRC VAT API overview](https://developer.service.hmrc.gov.uk/api-documentation/docs/api/service/vat-api/1.0): sandbox endpoints and API capabilities.
- [HMRC's published VAT OpenAPI definition](https://raw.githubusercontent.com/hmrc/vat-api/main/resources/public/api/conf/1.0/application.yaml): obligation dates/keys, nine-box payload, declaration, receipts and retrieval.
- [User-restricted authorization](https://developer.service.hmrc.gov.uk/api-documentation/docs/authorisation/user-restricted-endpoints): authorization-code flow, PKCE, token expiry and reconnection.
- [Web application via server fraud headers](https://developer.service.hmrc.gov.uk/guides/fraud-prevention/connection-method/web-app-via-server/): originating-device and vendor evidence.
- [Missing fraud-header data](https://developer.service.hmrc.gov.uk/guides/fraud-prevention/getting-it-right/#missing-header-data): required discussion with HMRC about unavailable observations.

A live HMRC sandbox exercise still needs a configured developer application and test-user consent. Professional policy review, a real SQL Server upgrade exercise and production fraud-header validation are separate release evidence, not inferred from mocked tests.
