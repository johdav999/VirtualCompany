# Company logo

A company owner or administrator can upload an optional logo during the company-profile onboarding step, or later through **Settings > Company logo**. Preview the image and save the company/profile to persist it. In Settings, replacement and removal take effect only after **Save logo**. Members can view the saved logo; editing requires owner/admin access.

Use a PNG of at most 256 KiB and 2048 x 2048 pixels. Transparent backgrounds are supported. The server validates the PNG structure, dimensions and chunk checksums. SVG and arbitrary remote image URLs are not accepted by the logo upload API. Older remote branding references are never fetched by local video production and can be replaced or removed in Settings.

The logo is embedded in the existing company branding JSON. Other branding settings are preserved. No database migration is required; restart the rebuilt API and Web applications to expose the feature. Saves include a checksum to reject stale edits.

New local template videos receive a frozen copy of the saved logo through VideoAIAgent's existing brand.logoDataUrl contract. Changing the saved logo changes subsequent campaign-package input identity. Existing videos, revision inputs and approvals retain their original branding. This feature does not add logo insertion to AI video workflows, invoices or PDFs.

See [local acceptance](acceptance/company-logo.md).
