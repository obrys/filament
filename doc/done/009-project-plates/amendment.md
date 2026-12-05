# Amendment — 009 Project plates

Refinement notes for `doc/todo/009-project-plates/`. `README.md` remains the immutable original request.

## References consulted

- `README.md` (this directory) — original request: split a print project's single filament-type pattern into one or more named plates (default "Plate 1"); spool events show "project name :: plate 1"; plates can be added, archived/unarchived, deleted (archived only), renamed anytime, reordered by drag and drop (widely used npm package), filtered by an "include archived" toggle; project detail shows all prints of all plates; plate detail shows the plate's prints; the print projects page gains a list of all prints (tabs suggested).
- `doc/spec/application-overview.md` — print-project concept, user capabilities, trusted-LAN boundary.
- `doc/spec/domain-rules.md` — print-project rules (effective date and ordering, editing, archive, delete guard, planning a print, project prints and undo/redo, spool-history integration), type-deletion guard, ledger rules.
- `doc/spec/interfaces.md` — current routes (`/print-projects`, `/print-projects/:id`, `/print-projects/:id/print`), HTTP API for projects and prints, error conventions, WebSocket change notifications.
- `doc/spec/architecture.md` — data ownership, cascade/restrict relationships, migrations at API start.
- `doc/spec/operations.md` — testing policy (unit plus Playwright; browser-verifiable acceptance criteria).
- `doc/done/008-print-project/amendment.md` — conventions and previously decided rules that this change extends.
- `web/package.json` — no drag-and-drop dependency exists yet.

## Questions asked and answered

1. **Migration of existing data** (user): every existing project receives one plate named "Plate 1" holding its current type lines; all existing project prints are linked to it. Spool history then shows "project :: Plate 1".
2. **Plate deletion rule** (user): a plate can be deleted only when it is archived and has no enabled prints. Deleting removes the plate, its type lines, its undone prints, and their linked spool events. A confirmation dialogue is required.
3. **Archived plates and prints** (user): archived plates are read-only: no editing of types/grams, no printing, and no undo/redo of their prints. A project is allowed to have zero active plates (all plates archived); printing is then simply unavailable. Renaming is possible anytime (README).
4. **Plate management UX** (user): immediate per-plate actions (add, rename, archive, unarchive, delete, reorder) with their own API endpoints; type/grams are edited on a plate edit page. There is no single combined "save everything" form for plates.
5. **Plate naming** (user): name required, trimmed, max 256 characters, unique within the project case-insensitively (archived plates included). Default for a new plate is "Plate N" where N is the smallest positive number not already used as "Plate N".
6. **Drag-and-drop package** (user): `@dnd-kit` (touch and keyboard support). Order is persisted per plate; new plates are appended; archived plates keep their stored position when hidden by the filter.
7. **Printing entry points and routes** (user): plate-scoped routes — plate detail `/print-projects/:id/plates/:plateId`, printing `/print-projects/:id/plates/:plateId/print`. Each active plate has its own Print action on the list and the project detail; on the list a project-level Print action opens a plate chooser when the project has more than one active plate and goes directly to the print page when exactly one. The old `/print-projects/:id/print` route is removed.
8. **Prints tab** (user): tabs "Projects" and "Prints" on `/print-projects`. The prints table lists all prints of all projects and plates (including archived), and undo/redo is available in it (except where the project or plate is archived).
9. **Spool history label** (user): "project :: plate" uses the live project title and live plate name (renames are reflected everywhere), shown always (also for single-plate projects); the link goes to the plate detail page with the print highlighted.
10. **API compatibility** (user): a breaking change is acceptable; types move from the project body to plates, print endpoints become plate-scoped; no old endpoints are retained.

## Assumptions recorded

These follow existing 008 conventions or are the direct consequence of the answers above. They are explicit for review in `specification.md`; they were not individually asked.

- A plate keeps the 008 definition rules: at least one filament type line, each with a positive whole number of grams, and a type at most once per plate. Different plates may list the same type.
- Creating a project also creates its first plate "Plate 1" (the create form therefore also collects that plate's type lines), so a new project is immediately printable.
- An archived project stays read-only except for unarchiving, as in 008: plates of an archived project cannot be added, renamed, archived, unarchived, deleted, edited, reordered, printed from, or have their prints undone/redone. Archiving a project does not change the archived flags of its plates.
- Plate archive/unarchive/delete each require a confirmation dialogue, like the project actions.
- The project-level archive/unarchive/delete rules are unchanged, except that "no enabled project prints" now means no enabled prints on any plate. Deleting a project removes all of its plates.
- A filament type referenced by any plate (archived or not) cannot be deleted (`409`), extending the 008 rule.
- Editing a plate's types and grams affects only future prints (pre-filled print-page values), as in 008. Project title, URL, and description are edited on the project edit page, which no longer contains type lines.
- Plate ordering applies to the plate list on the project detail page and to the plate chooser; the "show archived" filter is off by default.
- A project's effective date and list ordering are unchanged: archived date, else newest enabled print across all plates, else creation date.
- Print immutability, undo/redo semantics, redo guards, the separate `Opened` event for sealed spools, and the one-slot-per-type planning rules from 008 apply per plate.
- The Prints tab is ordered by print date/time, newest first (ties by print ID), shows the project title and plate name as links, and has no pagination or filters (private LAN scale).
- WebSocket change notifications are broadcast for plate and print mutations (`print-project` resource) and views reload.
- The project list row shows a compact per-plate summary instead of the former single type summary.

## Open decisions

Flagged for the user's review of `specification.md`; none blocks approval if the proposed defaults are accepted.

1. Zero plates: the answer "allow zero active plates" is recorded as "all plates may be archived". Whether a project may have no plates at all (deleting its last archived plate) is proposed as **allowed**. Printing is unavailable and the project page shows an empty plates state.
2. Renaming on archived projects: README says plates can be renamed anytime, but 008 makes an archived project read-only. Proposed: renaming is allowed on archived plates of an active project, and blocked while the project itself is archived.
3. Reorder semantics with the archived filter off: proposed that the dropped order of visible plates is persisted and hidden archived plates keep their position relative to each other and the plate they follow.

## Items left to the implementation plan

Exact API paths and DTO shapes, database table and column names and the migration mechanics, the plate chooser's visual form, the plate edit page layout, and confirmation wording, within the bounds of the specification.
