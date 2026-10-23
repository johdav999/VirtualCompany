# Test company R2 template and supplier controls reference

Use case: ui-mockup. Generate a high fidelity desktop SaaS Settings screen and a narrow mobile inset for Virtual Company, extending its existing test-company controls.

Use the authoritative design.md: Inter type, 600-weight headings, #F7F9FC background, white cards with 12px corners and 16–20px padding, subtle borders, #2563EB primary actions, amber test-company badges. Preserve the 240px sidebar with Overview, Agent team, Finance, Sales, Support, Work and bottom Settings. Main workspace heading “Test company controls”, company context “Workshop practice” and an amber “Test company” badge. Preserve the existing setup and email permissions section above the new cards.

Main new full-width card “Populate company”: real labelled Template/version select (“Fictional workshop / 1”), description, compact counts for customers/suppliers/products/history, opening cash, seed, size, start/end date inputs. Show maximum 366-day window and pinned version/hash/generation provenance in a wrapping secondary line. Show capabilities and connection prerequisites in a small inset, with ordinary mailbox/accounting setup links. Primary “Populate company”.

Next full-width card “Supplier scenarios”: labelled scenario select (“Duplicate invoice / 1”), prerequisite text, explicit intended-duplicate explanation, net amount and purchase reference, sender/receiving mailbox selects, supplier, bounded invoice count, seed, invoice/due dates, read-only currency. Keep an original bill ID input only for credit notes. Primary “Run supplier scenario”. History below shows pinned scenario/version, expected outcome, observed review state, retained PDF and normal message/extraction/duplicate/review links. Amber review states are separate from approved completion. No automatic business approval.

Final card “Create fresh company”: source company context, labelled template/version select and its bounded counts, new name, seed, size, date range, deliberate confirmation checkbox and “Create fresh company”. An existing recovery item shows pinned version and generation, source/result company links, “Resume operation”, “Select and inspect new company”, and separate mailbox/accounting setup links. State that connections and credentials are configured separately.

Mobile inset stacks the same labelled fields in one column; buttons wrap, long provenance wraps, no horizontal page overflow. Preserve existing navigation and card language. No schedule/reset/payment placeholder controls, charts, fake success or decorative imagery.
