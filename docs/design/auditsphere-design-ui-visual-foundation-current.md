# Practice workspace visual foundation

**Status:** CURRENT

**Purpose:** The shared visual rules for AuditSphere's staff workspace, so every screen reads as one professional practice-management product. Implemented in `src/AuditSphereOps.Ui/src/styles.scss` (tokens and shared patterns), `app/app.scss` (shell) and `app/core/ui.ts` (page header, state and status components). Presentation only: these rules never change routes, contracts, commands, authorization or accessible names.

## Direction

Calm authority for regulated financial work in a dense ERP style (in the manner of Odoo or Axelor): a navy shell, white work surfaces on a cool slate canvas, one blue action accent, semantic status colours, and dense but legible data. Record pages lead with an identity strip and in-page section tabs; every page header carries its area icon. Subtle motion only. The system font stack is kept so no external font is downloaded.

## Tokens

All colours, lines, radii and elevation come from the `--as-*` custom properties on `:root`. Components reference tokens with a literal fallback so body-mounted overlays still render.

| Purpose | Token |
| --- | --- |
| Canvas, raised and sunken surfaces | `--as-canvas`, `--as-surface-raised`, `--as-surface-sunken` |
| Headings, secondary and muted text | `--as-ink`, `--as-ink-soft`, `--as-text-muted` |
| Lines and table header rule | `--as-line`, `--as-line-strong` |
| Links, focus, eyebrow accent | `--as-link`, `--as-focus`, `--as-accent-ink` |
| Radius: controls, cards, panels | `--as-radius-sm`, `--as-radius-md`, `--as-radius-lg` |
| Elevation | `--as-shadow-1`, `--as-shadow-2` |
| Content width | `--as-content-max` |

Text tokens keep at least 4.5:1 contrast on white and on the canvas; control borders keep 3:1.

## Shared patterns

| Pattern | Use | Markup |
| --- | --- | --- |
| Page header | Every page opens with it as a card: the area icon of its sidebar item (`pageIconFor`), eyebrow, title and description; projected content is page actions, shown right of the title | `<audit-page-header>` |
| Record header | The identity strip of a record page: icon, record title, status and key facts | `section.record-header` |
| Section navigation | Use jump links for long evidence pages whose sections stay visible. A copied section link keeps the record path and current query. When opening that link, move focus to the section once the authorized record renders, unless the user has already focused another control. Use selected panels for distinct tasks. Initialize those panels on demand and retain owned drafts and recovery state while they are hidden. Use one semantic control pattern with clear selection and keyboard focus. | `<audit-section-tabs [sections]>` or a feature's labelled section selector |
| Panel | A titled section of related content; its opening `h2` reads as a card header with a divider | `.panel` |
| Key figures | A row of tiles, each a short label above one tabular value, with a rotating accent stripe and an optional corner icon | `section.portfolio-metrics > article > span.tile-icon? + h2 + strong` |
| Filter strip | Stack labels above controls and align the actions with the controls. Name a search action for its result scope when workspace search appears on the same page. | `.filter-bar` (also `.lead-filters`, `.invoice-filters`, `.pipeline-filters`) |
| Segmented control | Views switched with `aria-pressed` buttons, or a record's section shortcuts | `nav.analytics-views`, `nav.queue-views`, `nav.invoice-sections`, `nav.proposal-sections` |
| Data table | Put wide tables in a named, focusable scroll region. Use a caption, scoped headers and aligned numeric cells. | `table`, `.table-scroll`, `role="region"`, `tabindex="0"` |
| Amount strip | A record's headline amounts in one line above its sections | `.amount-strip` |
| Hint | Explanatory scope or basis text under a control or heading | `.hint` |
| Status | Persisted workflow states with a semantic tone | `<audit-status>` |
| Readable codes and times | Stored status, role and reason codes in plain words; stored instants as "27 Oct 2026, 03:16 UTC". Operator diagnostic pages that deliberately show exact state codes keep them. | `codeLabel` and `utcTime` pipes |

Place a selected account editor or supporting evidence alongside its source when both fit. Stack them in source-first reading order at narrow widths. The [client progress tracker](auditsphere-design-client-progress-tracker-current.md) displays exact scoped cohort totals and separate lifecycle and task measures for each engagement.

Material form fields use `appearance="outline" subscriptSizing="dynamic"` on each field at density -3. A global default provider is not used because importing the token eagerly grew the initial bundle.

### Form controls

Most screens use native controls; one global style in `styles.scss` gives every native field the same look as the Material outline fields, so no second component library is needed and labels, form bindings and tests are unchanged.

- Text fields, selects and textareas: 40 px tall, 8 px radius (`--as-radius-control`), a 3:1 outline (`--as-control-border`), darker on hover, accent border with a soft ring on focus, and a visible keyboard focus outline. Selects use one chevron instead of the platform arrow; date and time pickers keep native pickers with a quieter icon.
- Invalid fields (`aria-invalid="true"` or a touched invalid Angular control) show a red border; disabled fields are sunken with a dashed outline; read-only fields are sunken.
- Checkboxes and radios are drawn (accent fill and white check), remain native inputs, and fall back to the platform look in forced-colours mode. Consecutive options are spaced.
- File pickers show a pill-shaped "Choose file" button; fieldsets read as light cards with a bold legend.
- Labels are small semibold text above the field. Forms that place `label[for]` directly before its control lay out as an ERP form: label on the left, field on the right, stacking on phones.
- Material outline fields take the same radius and outline colours through `mat.form-field-overrides`.

## Rules

- Do not use CSS text transforms on headings, labels or column headers; screen readers and role-based tests read the rendered text.
- Keep 44 px minimum targets for navigation and primary actions; density applies to form fields and table cells, not to buttons.
- New summaries state their scope in a `.hint`; new tables declare a caption.
- Motion is limited to the one-time page entry and short hover transitions, and is removed under `prefers-reduced-motion`.
- At 320 CSS px, keep page-level reflow and access to actions. Wide tables use a named, keyboard-scrollable region. Check desktop and tablet layouts as well as narrow layouts and 200% browser zoom.

## Designing and verifying a change

1. Identify the person, task, permissions and exact action under review. Inspect its routed Angular component and an authorized rendered state.
2. Use the reviewed Impeccable guidance to identify observable friction. Check the approved patterns above and consult UI/UX Pro Max for the relevant design decision. Use Taste only for approved customer-facing visual differentiation.
3. Implement the smallest change with existing Angular Material/CDK controls, SCSS and shared UI helpers. Use the system type stack and semantic tokens above. Prefer 8, 16 and 24 px group spacing where it fits the existing surface. Use exact display helpers for money, dates and revision identity.
4. Give each record one contextual primary action. Keep filters close to list results and distinguish total matches from the current page. Keep form labels visible, show errors by the affected control and explain how to recover. Distinguish loading, empty, unavailable, success and disabled states. Keep the current evidence and review assent adjacent to the command. Retain draft and retry state across view changes.
5. Use the relevant Emil skill when feedback, transitions, mobile behavior, performance or edge data warrant it. Motion should communicate a state change, allow interruption and honor reduced motion. Review long text, large data and extreme values while preserving readable table density.
6. Exercise the actual path in the existing browser or Playwright harness. Check keyboard order, accessible names, visible and unobscured focus, semantic status, contrast, reflow and recovery. Record observed results and remaining checks. [WCAG 2.2 AA](https://www.w3.org/TR/WCAG22/) is the design and verification target.

## Choosing a design skill

Apply guidance in this order when it conflicts. Functional, security and accessibility requirements come first, followed by approved architecture and design patterns, then usability and workflow efficiency. Consult the skills in the order UI/UX Pro Max, Impeccable, Emil, then Taste. Use a skill's local `SKILL.md` and the references relevant to the task.

| Collection | Use in AuditSphere | Codex entry point and source |
| --- | --- | --- |
| UI/UX Pro Max | Information hierarchy, dashboard and form patterns, typography, semantic colors, spacing and responsiveness | `$ui-ux-pro-max` from `~/.agents/skills/ui-ux-pro-max`. Existing installation with no upstream revision metadata. Its entry file SHA-256 is `409f57edd5cfd6f96aee143220200733fa85f16811cb2aea990fb370c7f01087`. |
| Impeccable | Audit existing interfaces, simplify repeated guidance and refine inconsistent states | `$impeccable-reviewed` from `~/.codex/skills/impeccable-reviewed`. The existing instruction-only adaptation records upstream revision [d41d9860](https://github.com/pbakaus/impeccable/tree/d41d9860b0094dcb68030657da63461212835aaa). |
| Emil's Skills | Build or review feedback and motion, address mobile friction, and test extreme data | `$animate`, `$review-animations`, `$animation-performance`, `$mobile-native` or `$break-ui`. Installed under `.agents/skills/` from [cdc447ac](https://github.com/emilkowalski/skills/tree/cdc447ac47ade70daa931b5134a56f9ba0b26e95). |
| Taste Skill | Visual composition for explicitly scoped onboarding, customer-facing and public experiences | `$design-taste-frontend` under `.agents/skills/`. Version 2.5.1 from [952435f6](https://github.com/Leonxlnx/taste-skill/tree/952435f63acece7d2fcb4b4d3c1786c1c43603e0). |

The Emil and Taste copies were installed with the upstream `skills` installer pinned at `1.9.1`, targeting Codex with an explicit skill list. The ignored `skills-lock.json` records those source refs. The following additional skills were installed in the same ignored `.agents/skills/` directory with the Codex skill installer at the listed revisions.

| Skill | Use in AuditSphere | Pinned source |
| --- | --- | --- |
| `modern-web-guidance` | Check browser support, responsive CSS and browser performance for the specific feature under review. Review any CLI command before running it. | [9eb7c288](https://github.com/GoogleChrome/modern-web-guidance/tree/9eb7c2884b645e85d6da1731fcaa96f5146f01a6) |
| `a11y-debugging` | Diagnose semantic HTML, accessible names, focus and contrast. | [dff6128a](https://github.com/ChromeDevTools/chrome-devtools-mcp/tree/dff6128a7aca57ad2b8655285adeacd00a1b4d5f) |
| `gemini-frontend-design` | Review composition, hierarchy and typography when an assigned change warrants layout work. | [6a5e3641](https://github.com/google-gemini/demolab/tree/6a5e364114af46a31afd64f833a41e3d83271da6) |
| `stitch::extract-design-md` | Trace existing Angular components and SCSS tokens. Record findings in this visual foundation so design guidance has one owner. | [74b8bcf9](https://github.com/google-labs-code/stitch-skills/tree/74b8bcf98757c27ba6038f08e79ce5c901c11f71) |

To reproduce these installations, review the pinned sources and install only the selected skills for Codex. Refresh the skill list or start a new session if Codex has yet to discover the entries.

Use the Codex built-in browser for interactive verification, including authenticated beta checks. Chrome DevTools MCP is available as a diagnostic tool when explicitly requested for a check. Keep automated Playwright results separate from authenticated beta observations. The reviewed Impeccable installation supplies text guidance. Review third-party scripts and hooks before execution. Keep authenticated records, browser profiles and diagnostic artifacts local to the authorized environment.
