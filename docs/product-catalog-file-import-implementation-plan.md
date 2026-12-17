# Product catalog file imports

Company owners and administrators can preview a CSV or Excel workbook from Products, map its columns, and save validated rows as offering drafts. The release includes Generic, Shopify, WooCommerce, and QuickBooks Online presets.

Follow [production implementation instructions](../production-implementation.md), [architecture rules](architecture-rules.md), and the [design system](design.md). The reference-first UI workflow applies to the new import panel. Use the [generated import panel reference](design/references/product-catalog-file-import-reference.png) for layout and visual comparison. The work uses the existing catalog tables and approval target, so it requires no schema migration or external credentials.

| Milestone | Prerequisite | Owner | Deliverable and verification |
|---|---|---|---|
| M1. Shared contract | None | Coordination | Define preview and commit contracts, source presets, limits, and ownership. Verify all implementations consume the same Shared transport types. |
| M2. CSV and Excel readers | M1 | Sales file reader | Read CSV and XLSX, suggest preset mappings, normalize sellable rows and variants, and surface file and row issues. Verify against representative exports and malformed inputs. |
| M3. Catalog commands and approvals | M1 | Sales and Products API | Preview changes under company authorization. Revalidate the upload and revision state at commit, then save the batch as drafts using the catalog commands. Verify isolation, retry behavior, stale preview handling, and publication through existing approvals. |
| M4. Products import panel | M1 and generated design reference | Web | Add the file picker, source preset, worksheet selection, column mapping, localized validation and draft summary under Products. Verify keyboard-ready controls, English and Swedish text, and recovery from invalid uploads. |
| M5. Integrated verification | M2, M3, M4 | Coordination | Run the owner import and approval flow, regression tests, and a broader build. Record local verification and any environment limits. |

M2 and M3 can run concurrently once M1 is available. M4 can join them when its design reference is available.

## Import behavior

- Accept CSV and XLSX up to 5 MiB, with up to 500 data rows and 128 columns. Detect comma, semicolon, and tab delimiters. Offer worksheet selection for workbooks and column overrides for varying export schemas. Preserve SKU strings and leading zeros. A formula or spreadsheet error in a mapped cell requires correction before import.
- Suggest mappings for Shopify product and variant rows, WooCommerce products and variations, and QuickBooks Online products and services. Group store variants under their parent product, with a separate offering for each sellable variant. Flag rows whose identity, category, or price cannot be resolved. [Shopify CSV](https://help.shopify.com/en/manual/products/import-export/using-csv) · [WooCommerce CSV](https://woocommerce.com/document/product-csv-importer-exporter/) · [QuickBooks Online columns](https://quickbooks.intuit.com/learn-support/en-us/help-article/list-management/import-products-services-quickbooks-online/L4o3mXx2u_US_en_US)
- Show the source row, intended offering, price, new or updated draft, unchanged results, and errors before any write. Detect the decimal format from the file by default and let the user override it. Flag prices that could have different values without more evidence and files that mix decimal separators. Require valid currency and tax basis for fixed prices. When a new item has no price, prepare a quote-based draft that can be corrected before submission.
- Require the same file and preview on commit. The preview expires after 30 minutes and binds the upload to the signed-in actor, company, mappings, and current catalog revisions. A batch with blocking errors creates zero drafts. Re-importing the same effective data creates zero revisions. Existing manual drafts and pending approvals surface as conflicts when an import proposes a change.
- Use the existing **Save draft → Submit for approval → Approve or reject** lifecycle. Drafts remain visible to catalog managers, and submitted revisions use the existing approval target and reviewer authorization. Approval publishes the new revision. Existing campaign and deal references continue to resolve their original revisions.
- Keep document-based catalog suggestions available in the existing Products import view. File imports do not synchronize inventory, create provider connections, or write to Shopify, WooCommerce, or QuickBooks.

The acceptance flow covers an owner importing a product and a service, re-importing the same file, submitting a changed price for approval, and verifying when the approved offering changes. It also covers rejected requests from an employee or another company and a file with invalid rows.

## Verification results

- M1–M4 delivered the shared contracts, file readers and presets, tenant-scoped commands, and localized Products panel. The design reference was generated with the built-in ImageGen tool and compared with the running panel on desktop and at 390 px.
- Eight reader cases passed, covering the presets, workbook selection and mapping, identifiers, localized amounts, and malformed inputs. Two catalog API tests passed against a disposable SQLite-backed API. The Web component test passed and English and Swedish contained the same 73 import resource keys.
- The disposable browser run imported two Shopify variants under one product, requested approval for one draft, approved it, and confirmed the published offering through the API. The panel fit the narrow viewport and kept horizontal scrolling inside the preview table.
- The builds and browser checks ran locally. Production SQL Server concurrency and deployment were outside this verification run.

<details>
<summary>Design reference prompt</summary>

Generate a high-fidelity desktop screenshot reference for the EXISTING Virtual Company product operations SaaS, 1440 × 1000. Enterprise light theme, Inter, near-black text, thin cool gray borders, #F7F9FC canvas, white flat cards with 12px corners, restrained #2563EB primary buttons, readable compact table. Preserve a 240px company workspace navigation sidebar with Overview, Sales, Products selected, Finance, Support, Agents and an existing Products page header. Design the new inline 'Import product catalog' card within Products, using the existing workspace conventions. Top right Close. Card layout: upload input caption 'Catalog file' showing sample-catalog.xlsx, dropdown 'Format preset' set to Shopify (options include Generic, WooCommerce, QuickBooks), sheet and number format selectors, optional price currency and tax basis, then blue 'Preview import'. Below, collapsed 'Column mapping' disclosure, a compact preview table with Row, Product, Offering, Price, Result and calm Draft update/Unchanged badges, and an inline sentence 'Imported offers are saved as drafts. Submit them for approval from Products.' Bottom has blue 'Create 2 drafts'. Use realistic product names with example SKU preserving leading zeros, no random KPI widgets, no decorative imagery and no new brand or logos. Keep inputs aligned in two to three columns and provide clear spacing and a plausible responsive flow. Render as a clean straight-on application screenshot. The reference is for visual review only.

</details>
