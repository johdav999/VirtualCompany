# Marketing Content studio acceptance — 2026-10-22

Scope: Content workspace presentation. Existing brief and form data preserved; no content generated or published.

| Finding | Change | Verification |
|---|---|---|
| Long raw prompt dominates the workspace | Three-line plain-text preview and expandable full brief | Live existing 1,983-character brief; full disclosure opens and closes |
| Production and review actions compete with brief text | Separate single-video and format-package disclosures; review footer | Video disclosure opens with duration, format, local-template notice and Create video |
| Cramped inconsistent form | Consistent inputs, larger purpose, grouped campaign details, visible call to action | Live draft restored; validation regression passes |
| Metadata wraps poorly | Inline metadata, status pill, corrected version and singular count | Final desktop screenshot |

Validation: dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --no-restore -m:2 --filter "MarketingContentValidationTests|MarketingVideo" --verbosity quiet: 15 passed. Web compiled successfully with existing unrelated nullability warnings.

Live desktop verified with no document horizontal overflow. Responsive breakpoints implemented; narrow viewport not independently exercised because the available tab capabilities do not expose viewport resizing.

Reference: ../design/references/marketing-content-studio-reference.png
Live evidence: ../design/references/marketing-content-studio-live.png
