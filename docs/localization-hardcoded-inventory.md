# Swedish localization coverage

The Web shell already resolved `sv-SE` through the saved user preference, cookie, and request culture. At baseline commit `9ca41548`, all 10,306 source resource keys had nonblank Swedish values. The main gap was text rendered directly by feature pages, outside those catalogs. The audit found 2,312 Web markup sites with fixed or mixed text at baseline, including navigation, actions, empty states, descriptions and accessible names. Some sites contained language-neutral text.

## Source measurements

Recorded on 1 December 2026. The working-tree snapshot includes concurrent work in the same checkout.

The Support localization changes cover existing operator pages and legacy wording. The concurrent SME Support implementation owns its new feature catalogs and customer-facing reply language. Both sets of catalogs are included in the working-tree totals.

| Measure | Baseline | Working tree |
| --- | ---: | ---: |
| Resource families with a Swedish catalog | 19/19 | 40/40 |
| Source keys with nonblank Swedish values | 10,306/10,306 | 14,482/14,482 |
| Source keys with nonblank values directly in `sv-SE` | 10,306 | 14,459 |
| Values identical in English and Swedish | 105 | 123 |
| Duplicate, missing, blank, extra-key or numbered-placeholder findings | 0 | 0 |
| Teams package name and description fields supplied by its declared Swedish dictionary | 0/4 | 4/4 |

The key denominator counts distinct names in each neutral source catalog across production `src`. The audit first checks the exact `sv-SE` catalog, then the Swedish parent catalog `sv`, as .NET does. English fallback does not count as Swedish coverage. Equality flags entries for review. Several valid translations use the same spelling, including “Version” and “Status”. The audit compares placeholder index multiplicity, so Swedish may change word order.

| Markup surface | Files before → after | Direct localized sites before → after | Fixed sites before → after | Mixed sites before → after | Dynamic sites before → after |
| --- | ---: | ---: | ---: | ---: | ---: |
| Web Razor excluding Teams | 316 → 333 | 7,939 → 10,379 | 1,916 → 126 | 325 → 77 | 4,679 → 4,739 |
| Web Teams Razor | 8 → 8 | 53 → 119 | 70 → 5 | 1 → 0 | 63 → 63 |
| Mobile XAML | 6 → 6 | 40 → 40 | 10 → 10 | 0 → 0 | 21 → 21 |

Across these three surfaces, the share of directly localized sites among **direct localized + fixed + mixed** sites rose from **77.6% to 98.0%**. Each counted site is one markup text node or recognized display attribute. This measures resource use in the declarative UI. Programmatic output and data-bound content require separate verification.

## Interpretation and residuals

- **Direct localized** means that the site contains a recognized injected Razor localizer lookup or the mobile localization extension and has no remaining alphabetic literal. **Fixed** means plain text with letters. **Mixed** means text with letters appears alongside a binding, expression or lookup. **Dynamic** means the site contains an expression or binding and has no visible fixed wording detected.
- The named attributes include accessible names, descriptions, alternative text, placeholders, tooltips, titles, headings, labels, messages and empty/loading-state copy. Results include product names, initials, sample addresses, currency codes, version markers and technical examples. Their presence accounts for many remaining candidates, including the ten mobile sites.
- The recorded gaps included Web agent handoffs, marketing video approval and speech timing, sales presentations and meetings, finance and shared workspaces, accessible labels, weekly and monthly management report explanations, and Teams manifest copy. The implementation uses translated resources at presentation boundaries. Resource availability can be verified without a running provider or device.
- The audit does not render components or evaluate C#, JavaScript, dictionaries of state labels, code-generated reports, notifications, validation responses, provider or AI output. Wrappers around localized text can appear dynamic. Conditional branches or text intertwined with Razor control flow can evade detection. A resource percentage cannot establish whole-product language coverage.
- The repository can change while audits run. Use the details command to locate residual candidates in the current checkout. Inspect the owning template and selected-culture output before counting a candidate as an English-language defect.

## Runtime verification

The local Web build was also exercised with paired `Accept-Language: sv-SE` and `en-GB` requests. Each route returned HTTP 200, the requested HTML language and the following rendered heading.

| Route | Swedish | English |
| --- | --- | --- |
| `/settings/calendar-connections` | Kalenderanslutningar | Calendar connections |
| `/dashboard` | Välj en företagsöversikt eller fortsätt introduktionen | Choose a company dashboard or continue onboarding |
| `/settings/profile` | Användarinställningar | User preferences |
| `/contact` | Driv ditt företag med ett AI-ledningsteam | Run your company with an AI management team |

These read-only checks used the isolated Web host. Authenticated mobile summary, Teams packaging, notifications and retained financial reports have separate automated checks. Live Teams installation and physical mobile-device rendering remain unverified.

All 124 focused Web tests passed, including culture selection, catalog parity, period reporting, the Teams meeting surface, and finance workflows. Against the built API assemblies, 28 tests passed across report rendering and caching, chart exports, recipient-language notifications, and Teams packaging. Two additional authenticated mobile-summary tests passed on the API test host.

The broader briefing cadence run timed out during `Urgent_is_separate_and_honors_hours_unless_explicitly_enabled_outside`. The last logged event was completion of the briefing update job. The end-to-end urgent delivery scenario remains unverified.

## Reproduce

Run the following commands from the repository root.

```powershell
python scripts/audit-swedish-localization.py --baseline 9ca41548
python scripts/audit-swedish-localization.py --details
python scripts/audit-swedish-localization.py --identical
```

The baseline reads Git blobs in one batch. The working-tree scan reads tracked and unignored source files. It excludes historical checkpoints, build outputs, technical logs, and provider or customer data. Source locations in the details listing point to the owning markup for manual review.
