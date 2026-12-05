# Interfaces

## Web application

The SPA has these browser routes:

| Route | Purpose |
|---|---|
| `/` | Dashboard counts, used/busiest figures, and the two-line consumption graph (total stock on the left axis, consumed on the right axis) over the last 30 UTC days. |
| `/types` | Filament-type list, facets, creation, and deletion. |
| `/spools` | Spool list, facets, finished toggle, sort selector, creation, label selection with a print-copies dialog, and link to repair. |
| `/spools/:id` | Spool details, current weights/status, lifecycle actions, spool deletion, and event history. |
| `/spools/maintenance` | Re-evaluate all cached spool states. |
| `/print-projects` | Two tabs, "Projects" (default) and "Prints" (`?tab=prints`, survives reload). Projects: create form, "show archived" toggle (off by default), effective-date ordering, and per-row print, edit, archive/unarchive, and delete actions. Prints: every print of every project and plate. |
| `/print-projects/:id` | Project detail: title, description, URL as a clickable link, the plate list ("show archived" off by default, drag handles, per-plate actions, Add plate), the prints section of all plates with per-print undo/redo, and edit, archive/unarchive, and delete actions. |
| `/print-projects/:id/plates/:plateId` | Plate detail: plate name, link to the project, type lines with grams, the plate's own prints with undo/redo, and print, edit types, rename, archive/unarchive, and delete actions. `?highlight=<printId>` marks and scrolls to a print. |
| `/print-projects/:id/plates/:plateId/print` | Print page: one spool slot per type line of the plate with the type's open and sealed non-finished spools and the defined grams pre-filled, an "other spools" dialogue (all non-finished spools, filterable by brand, material, type, and colour), editable grams, live validation, and confirmation. For an archived plate or project it shows a notice and no confirmation. The former `/print-projects/:id/print` route no longer exists. |

The web container serves the SPA and reverse-proxies `/api/` and `/ws/` to the API. Browser history routes resolve to `index.html`. Hashed assets are cached for one year; the HTML shell is deliberately not cached, so a deploy can load a matching client bundle.

The dashboard's consumption graph is a hand-built inline-SVG plot (no charting library) over a fixed 30-day UTC window, rendering only the zero-filled values the usage endpoint provides. A "Total stock" line (theme `--cyan`) binds to the left axis and a "Consumed" line (theme `--accent`) to the right axis, with a two-entry legend. Each axis is a dotted kilogram ruler drawn in its line's color (including its labels): 3-6 ticks whose top snaps up to a nice kilogram multiple (steps of 0.25, 0.5, 1, 2, 2.5, 5, 10, ...), floored at 1 kg, and the two axes always use different tick counts so their grids never align. Six to eight x-axis month-day labels (always including the window's first day and today, formatted from the UTC day value) each get a grey dotted vertical gridline. Hovering (or tapping) the plot highlights the nearest day with a dashed vertical line and turns the two-entry legend into one enhanced line: each entry appends that day's value to its label and the line ends with the day's short month-day date (e.g. `■ Total stock: 1.5 kg  ■ Consumed: 150 g  — Aug 16`). The two entries sit in fixed slots that never move, moving to another day updates the single line day by day, and leaving the plot (or tapping outside it, the touch replacement) reverts the legend to the plain two entries and hides the highlight; the fixed 3-row readout box is not rendered in any state. Each value is formatted client-side (whole grams below 1 000 g, kilograms at 1 000 g and above with two decimals, half up, trailing zeros dropped); the underlying per-day values remain the exact whole-gram series from the endpoint. All chart ink uses theme variables, so it re-themes with the light/dark mode. See the completed [005 consumption graph](../done/005-consumption-graph/) and [006 onhover legend](../done/006-onhover-legend/) change requests.

## Print projects UI

The main navigation gains a "Print projects" item after "Spools". The `/print-projects` page has the tabs "Projects" and "Prints".

**Projects tab.** The list shows, per row, the title (linked to the detail page), a compact per-plate summary, the effective date, an archived marker when archived, and the row actions. The "show archived" toggle, off by default, reveals archived projects; archive, unarchive, and delete each require a confirmation dialogue. The Print action appears only for a non-archived project with at least one active plate: with one active plate it opens that plate's print page, with several it opens a chooser listing the active plates in plate order.

**Prints tab.** A table of every project print, archived projects and plates included, newest first, with date/time, project link, plate link, spools with grams, and an Active/Undone status. Undo and redo are offered except for prints of an archived project or plate; a rejected redo shows an error and leaves the print undone. An empty state is shown without prints.

**Project detail.** The plate list is in plate order and reorderable by drag and drop (`@dnd-kit`: mouse, touch, and keyboard); each reorder is persisted immediately. A plate row shows the name (linked to the plate detail), its type lines with grams, an archived marker, and the actions Print and Edit types (active plates), Rename, Archive/Unarchive, and Delete (archived plates; disabled while the plate has enabled prints). "Add plate" takes an optional name and at least one type line. Plate archive, unarchive, and delete require confirmation, and validation errors from plate forms are shown inline. An archived project offers none of these plate actions. An empty plates state is shown when no plate is visible or none exists.

On the print page, a slot may be filled with a spool of a different type through the "other spools" dialogue, and the same spool may back several slots with separate grams. Confirmation is blocked with a visible error — and nothing is consumed — while any slot is unfilled or has 0 g, or while a spool's summed grams across its slots exceed its remaining balance. A sealed spool used in the print is opened by it through a separate `Opened` spool event. After confirmation the user returns to the project detail page, where the new print appears at the top of the prints section, labelled with its plate and highlighted.

The pages link through each other with row highlighting: a project-linked row in a spool's history reads "project title :: plate name" and links to `/print-projects/<projectId>/plates/<plateId>?highlight=<projectPrintId>`, and a spool shown in a project print links to `/spools/<spoolId>?highlight=<spoolEventId>`. The highlighted row is marked and scrolled into view. Project-linked history rows are visually distinguished from regular print rows and carry no undo/redo controls; undo and redo of a project print live only in the print-project pages. See the completed [008 print project](../done/008-print-project/) and [009 project plates](../done/009-project-plates/) change requests for the full specifications.

## HTTP API

The API uses JSON and serializes enum values as strings. Successful mutations notify connected WebSocket clients. Standard error behavior is `404` for an unknown resource, `400` for invalid lifecycle input or a rejected print-project operation (definition and plate-name validation, an unknown filament type in a definition, printing, editing, or undoing/redoing on an archived project or plate, an unfilled or 0 g slot, an over-balance selection, the project and plate delete guards, and a redo rejected by a spool lifecycle guard), and `409` when a type with spools or a type used by a project plate is deleted, or a spool with active events is deleted. Malformed print-project and print bodies are rejected with `400`. The development environment exposes an OpenAPI document at `/openapi/v1.json`.

| Method and path | Behavior |
|---|---|
| `GET /api/filament-types` | List types and facets. Repeat `brand`, `material`, `type`, and `color` query keys to filter. |
| `GET/PUT/DELETE /api/filament-types/{id}` | Read, replace, or delete a type. Deletion fails if any spool or project plate (archived or not) references it. |
| `POST /api/filament-types` | Create a type; the server assigns its ID. |
| `GET /api/spools` | List spools and facets. Supports `filamentTypeId`, `includeFinished`, `sort`, and the shared facet keys. |
| `GET /api/spools/{id}` | Read a spool, including effective empty-spool and total weights. |
| `POST /api/spools` | Create a sealed spool and its immutable creation event. |
| `DELETE /api/spools/{id}` | Delete a spool and its event history; rejected (`409`) while it has any active event other than `Created`; otherwise also removes its undone project prints. |
| `GET /api/spools/{id}/events` | List history with running balances; disabled events have `remainingAfterGrams: null`. Events created by a project print additionally carry `projectPrintId`, the resolved `projectId` and `plateId`, and the live project title (`projectName`) and `plateName` (all `null` for regular events). |
| `POST /api/spools/{id}/open` | Open a sealed spool. |
| `POST /api/spools/{id}/consume` | Record `{ grams, projectName?, projectUrl?, notes? }`. |
| `POST /api/spools/{id}/adjust` | Set `{ newRemainingGrams, notes? }`. |
| `POST /api/spools/{id}/finish` | Add or redo a finish marker. |
| `POST /api/spools/{id}/events/{eventId}/disable` | Undo an event subject to lifecycle guards; rejected (`400`) for events linked to a project print. |
| `POST /api/spools/{id}/events/{eventId}/enable` | Redo an event subject to lifecycle guards; rejected (`400`) for events linked to a project print. |
| `POST /api/spools/reevaluate` | Repair cached state for all spools from their histories. |
| `GET /api/print-projects` | List print projects with their plates and effective date, ordered newest first (ties by title A–Z, then ID); `includeArchived=true` also returns archived projects. |
| `GET /api/print-projects/prints` | List every project print of every project and plate (archived included), newest first, each with its project context. |
| `GET /api/print-projects/{id}` | Read a project including its plates (in order, with type lines) and the prints of all plates (the only project endpoint that populates prints). |
| `POST /api/print-projects` | Create a project from `{ title, description?, url?, types: [{ filamentTypeId, grams }] }`; the types become the first plate "Plate 1". The server assigns the UUID v7 IDs. |
| `PUT /api/print-projects/{id}` | Replace the project's title, description, and URL; rejected while the project is archived. |
| `POST /api/print-projects/{id}/archive` | Archive the project, setting the archived flag and timestamp. |
| `POST /api/print-projects/{id}/unarchive` | Unarchive the project, clearing the archived flag and timestamp. |
| `DELETE /api/print-projects/{id}` | Delete the project, its plates, all prints (including undone ones), and the linked spool events; allowed only when archived and without enabled prints. |
| `GET /api/print-projects/{id}/plates/{plateId}` | Read a plate with its project summary and its own prints. |
| `POST /api/print-projects/{id}/plates` | Add a plate from `{ name?, types: [{ filamentTypeId, grams }] }` at the end; an omitted name becomes "Plate N". Returns `201` with the plate. |
| `PUT /api/print-projects/{id}/plates/{plateId}/name` | Rename a plate (allowed on archived plates of a non-archived project). |
| `PUT /api/print-projects/{id}/plates/{plateId}/types` | Replace a plate's type lines with `{ types: [...] }`; rejected for an archived plate. |
| `POST /api/print-projects/{id}/plates/{plateId}/archive` | Archive the plate. |
| `POST /api/print-projects/{id}/plates/{plateId}/unarchive` | Unarchive the plate. |
| `DELETE /api/print-projects/{id}/plates/{plateId}` | Delete an archived plate without enabled prints, with its type lines, undone prints, and linked spool events. |
| `PUT /api/print-projects/{id}/plates/order` | Persist a new order from `{ plateIds: [...] }` (the visible plates); hidden archived plates keep their positions. |
| `POST /api/print-projects/{id}/plates/{plateId}/prints` | Confirm a print from `{ spools: [{ spoolId, grams }] }` (one entry per type line of the plate); consumes the selected spools (one event per slot), opens any sealed one through a separate `Opened` event, and returns the created project print. Rejected for an archived plate or project. |
| `POST /api/print-projects/{id}/plates/{plateId}/prints/{printId}/undo` | Disable the project print and all of its linked spool events; rejected for an archived plate or project. |
| `POST /api/print-projects/{id}/plates/{plateId}/prints/{printId}/redo` | Re-enable the project print and its spool events, subject to the spool lifecycle guards; rejected for an archived plate or project. |
| `GET /api/dashboard/summary` | Return type, active-spool, finished-spool, and active-remaining totals. |
| `GET /api/dashboard/usage?days=30` | Return a zero-filled, consecutive per-day series: `consumedGrams` (enabled prints only) and `totalStockGrams` (reconstructed remaining grams on non-finished spools) for every day of the window; `days` is clamped to 1-365. |
| `GET /api/labels?id=ABCD&id=EFGH&copies=K` | Download labels for one or more existing spool IDs; optional `copies` (whole number 1–10, default 1) prints K identical copies per spool. |
| `GET /healthz` | Liveness response: `{"status":"ok"}`. |
| `GET /api/version` | Running backend build version; returns `503` while graceful shutdown is in progress. |

Creation and update payload fields correspond to the domain model. The server currently relies on domain workflow checks rather than a broad request-validation layer; callers should provide valid strings and sensible, non-negative weight values.

### Spool list sorting

`GET /api/spools` accepts a `sort` query parameter that selects the server-side ordering of the spool list (sorting is performed by MariaDB in the listing query, not in the client). Recognized values are case-sensitive:

| Value | Meaning |
|---|---|
| `lastUsed` | Most recent `lastUsedAt` first (descending). The default when `sort` is missing, empty, or unrecognized. |
| `leastRemaining` | Smallest `remaining_grams` first (ascending). |
| `mostRemaining` | Largest `remaining_grams` first (descending). |

An unknown `sort` value resolves to `lastUsed` and does not produce a `400`. After the chosen sort key, a fixed secondary order keeps results stable: `lastUsedAt` descending, then spool `id` ascending. Sorting applies after facet filtering and is independent of `includeFinished` and the facet counts. See the completed [001-sorting](../done/001-sorting/) change request for the full rationale.

Each `SpoolDto` returned by `GET /api/spools` and `GET /api/spools/{id}` includes a `lastUsedAt` timestamp: the `occurredAt` of the most recent enabled event on the spool, which for a spool with only the immutable `Created` event equals that event's `occurredAt` (the spool's `CreatedAt`). The SPA `/spools` page exposes the active sort through a selector bound to the URL (`/spools?sort=<key>`); a missing or unknown URL value resolves to `lastUsed` and the address bar is normalized to the resolved value. The selector does not reorder rows client-side.

## Printable labels

`GET /api/labels` returns `application/pdf` with download name `spool-labels.pdf`. Unknown IDs are skipped; if none resolve, the request returns `404`. At least one `id` query value is required.

An optional `copies` query parameter sets the number of identical labels per spool: `copies` missing or empty means 1 (one label per resolved spool, the prior behavior); a whole number from 1 to 10 produces that many contiguous copies of each spool; any other value (`0`, a negative number, a fraction such as `1.5`, a non-numeric `abc`, or `11`) returns `400` with no PDF. Copies of a spool stay adjacent and spools appear in the order their `id` values occur in the request, so `?id=A&id=B&copies=2` yields A, A, B, B; a repeated `id` occurrence each produces its own `copies` labels.

```mermaid
flowchart LR
    Select[Select spools] --> Dialog[Choose copies K: 1-10]
    Dialog --> Request[GET /api/labels?id=...&copies=K]
    Request --> Resolve[Resolve spool and filament type]
    Resolve --> Expand[K contiguous copies per spool]
    Expand --> QR[Build QR URL: public host /spools/spool-id]
    QR --> PDF[Tiled A4 PDF, ceil(n/21) pages]
    PDF --> Print[Print and attach labels]
```

The generator tiles three 66 x 35 mm bordered label panels per row on an A4 page (21 labels per page), with a 1 mm gap between adjacent panels, a 5 mm margin at the left and right page edges, and a 10 mm margin at the top and bottom edges; because QuestPDF's A4 page is 595 pt wide, the measured side margin is 4.95 mm. When the total exceeds 21, the PDF continues on additional A4 pages using the same tiling; rows are never split across pages, so the document has exactly `ceil(label count / 21)` pages. A label shows the brand (top), material · type, the colour name with an inline colour swatch only when its supplied hex value is a valid six- or eight-digit hex value, and the spool ID (bottom), distributed across the full panel height, plus a 30 x 30 mm QR code on the right side, vertically centred. Field text wraps and shrinks from its base size (brand 11 pt, material · type and colour 9 pt, spool ID 14 pt) down to an 8 pt floor; text that still does not fit at 8 pt flows under the QR code's opaque white rendering, where it is hidden on the printed page, and the spool ID is always fully visible. The QR payload is an absolute spool page URL assembled from the request scheme and host seen by the API. Generate labels through the web endpoint, not direct API port 8080: the API host does not serve the SPA route embedded in the QR code. The supplied proxy preserves the public host, but the API does not enable forwarded-header processing; its current QR URLs behind TLS termination therefore use `http` and rely on the proxy's HTTP-to-HTTPS redirect. This remains functional with the supplied proxy but is relevant when deploying behind another proxy. See the completed [004 improve the PDF layout](../done/004-improve-pdf-layout/) change request for the full specification and rationale.

On the `/spools` page, "Print labels (N)" opens an in-page dialog instead of directly opening a new tab. The dialog shows the selected spool count, a copies field (a whole number from 1 to 10, initialised from the last used value kept in browser storage or `1` when none is stored), the resulting label count (selected spools × copies), and Print / Cancel buttons. Print opens the label PDF in a new tab for the selected spools in their request order with `copies=K` and stores K as the last used value; an empty or out-of-range field falls back to `copies=1`. Cancel closes the dialog with no request and leaves the selection unchanged. See the completed [003 multiple copies of labels](../done/003-multiple-copies-of-labels/) change request for the full specification and rationale.

## Real-time and deployment behavior

Clients connect to `GET /ws/changes` as a WebSocket. Any text frame containing `ping` is answered with `{"type":"pong"}`; the SPA sends a ping every 20 seconds and reconnects after failures using exponential backoff from approximately 2 seconds up to 30 seconds.

After an inventory mutation, the server broadcasts `{"type":"change","resource":"spool|filament-type|print-project","id":"..."}`. Views reload their relevant data on receipt. During graceful API shutdown, the server sends `{"type":"server-shutdown"}`, closes sockets, and the client polls `/api/version` every five seconds. A changed version triggers a page reload; an unchanged version resumes the UI.

Every HTTP response includes `X-App-Version`. Deploy builds stamp both frontend and backend from the current Git description; dirty builds include a deterministic hash of the uncommitted diff.
