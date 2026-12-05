# Project plates

## Approval

Status: approved
Approved by: obrys
Approved on: 2026-12-04

## Purpose

A print project may consist of several plates, each a separate print with its own multi-colour pattern of filament types and grams. Today a project holds exactly one pattern. This change introduces plates so each plate is the pattern for a print, and adds an overview of all prints across all projects.

## Scope

- Replace the project's type lines with one or more named **plates**; each plate holds the type lines (filament type and grams) that serve as the print pattern.
- Migrate existing projects: each gets one plate "Plate 1" with its current type lines, and all existing project prints are linked to it.
- Plate management with immediate per-plate actions: add, rename, archive, unarchive, delete, reorder (drag and drop with `@dnd-kit`), and a "show archived" filter on the plate list.
- Plate-scoped printing, undo, and redo.
- A plate detail page showing the plate's pattern and all its prints.
- The project detail page showing all prints of all plates (archived included).
- Spool history rows of project prints displaying "project title :: plate name".
- Tabs "Projects" and "Prints" on `/print-projects`, where "Prints" lists all prints of all projects and plates with undo/redo.
- A breaking change of the print-project HTTP API; no old endpoints are retained.

## Out Of Scope

- Changing how a print consumes spools (slot selection, "other spools" dialogue, validation, separate `Opened` event), other than scoping it to a plate.
- Copying or duplicating plates or projects, moving a plate between projects, and moving prints between plates.
- Per-plate title, URL, or description (these stay on the project).
- Pagination, search, or filters on the Prints tab.
- Dashboard changes, label changes, authentication, and any change to filament types or spools other than the type-deletion guard and the history label.
- Bulk reordering through any control other than drag and drop (keyboard and touch drag via the same component are included).

## Behavior

### Data model

- A print project has: title, optional URL, optional description, archived state, and an ordered list of plates.
- A plate has: a name, an order position, an archived state, and one or more type lines (filament type, positive whole grams; each type at most once per plate; different plates may use the same type).
- A project print belongs to exactly one plate. It keeps its one-`Print`-event-per-slot structure and shared date/time from 008.

### Migration

On upgrade, every existing print project receives one plate named "Plate 1" (not archived) holding the project's former type lines, and every existing project print is linked to that plate. Project data, print dates, undo state, and spool events remain unchanged; the spool history of an existing print shows "project title :: Plate 1".

### Project creation and editing

- The create form collects title, optional URL, optional description, and the type lines of the first plate; the project is created with that plate named "Plate 1".
- The project edit page edits title, URL, and description only; it contains no type lines.
- Archive, unarchive, and delete of a project keep their 008 behavior, with "no enabled prints" meaning no enabled prints on any plate. Deleting a project removes all of its plates, prints, and linked spool events.

### Project list (`/print-projects`, tab "Projects")

- The page has two tabs, "Projects" (default) and "Prints". The active tab is reflected in the URL (`?tab=prints` for Prints) and survives a reload.
- Each row shows title (linked to the project), a compact per-plate summary, the effective date, an archived marker when archived, and the row actions. Ordering, effective date, and the "show archived" project toggle are unchanged from 008.
- The row's Print action is shown only when the project is not archived and has at least one active plate. With exactly one active plate it opens that plate's print page directly; with more than one it opens a plate chooser listing the active plates in plate order.

### Prints tab (`/print-projects?tab=prints`)

- A table lists every project print of every project and plate, including archived projects and plates, newest first (ties by print ID).
- Each row shows: date/time, project title (link to the project), plate name (link to the plate), the spools used with grams, and whether the print is active or undone.
- Active prints show an Undo action and undone prints a Redo action, except when the project or the plate is archived, where no undo/redo control is shown.
- A failed redo (spool lifecycle guard) shows a clear error and changes nothing.
- An empty state is shown when no prints exist.

### Project detail (`/print-projects/:id`)

- Shows title, description, URL as a clickable link, and the plate list in plate order with a "show archived" toggle (off by default).
- Each plate row shows the plate name (link to the plate detail) and its type lines with grams, an archived marker when archived, a drag handle, and the actions: Print (active plates only), Rename, Archive or Unarchive, Delete (only for archived plates), and Edit types (active plates only). An "Add plate" action creates a plate whose name defaults to "Plate N" (N = smallest positive integer not already used as "Plate N") and appended at the end; the user supplies at least one type line.
- The prints section lists all prints of all plates of the project, including archived plates, newest first, each with its plate name (link), spools with grams, and status, with undo/redo where permitted.
- Plate management actions take effect immediately; there is no combined save.

### Plate detail (`/print-projects/:id/plates/:plateId`)

- Shows the plate name, a link back to the project, the plate's type lines with grams, and all prints of this plate (newest first, with undo/redo where permitted).
- Actions: Print, Edit types, Rename, Archive or Unarchive, Delete, following the same availability rules as the project detail.

### Printing (`/print-projects/:id/plates/:plateId/print`)

- Behaves as the 008 print page with the plate's type lines as the slots. Confirming creates a project print linked to the plate and returns to the project detail page, where the new print appears at the top of the prints section, highlighted.
- The old `/print-projects/:id/print` route no longer exists.

### Spool history

Rows of spool events created by a project print display "project title :: plate name" (using the current names), for single-plate projects too. The text links to `/print-projects/<projectId>/plates/<plateId>?highlight=<projectPrintId>`. Rows remain visually distinguished and have no undo/redo controls. A spool shown in a project print links back to `/spools/<spoolId>?highlight=<spoolEventId>` as before.

### Plate reordering

Plates are reordered by drag and drop on the project detail (mouse, touch, and keyboard via `@dnd-kit`). The new order is persisted immediately and used by the plate list and the plate chooser. When archived plates are hidden, the visible plates can be reordered and the archived plates keep their position relative to each other and to the plate they follow.

## Rules And Edge Cases

1. **Plate name:** required, trimmed, at most 256 characters, unique within the project case-insensitively, archived plates included. Violations are rejected with `400`; the form shows a visible error.
2. **Default name:** "Plate N" where N is the smallest positive integer for which "Plate N" is not used in the project (case-insensitive). For a new project it is "Plate 1".
3. **Plate definition:** at least one type line; each grams value a positive whole number; each filament type at most once per plate; the type must exist. Violations are rejected with `400`.
4. **Rename:** allowed at any time on active and archived plates of a non-archived project; blocked while the project is archived.
5. **Archive plate:** sets the archived flag. An archived plate is read-only except for rename, unarchive, and delete (when allowed): no editing of type lines, no printing, no undo/redo of its prints (the corresponding controls are absent and the API rejects with `400`).
6. **Unarchive plate:** clears the flag; the plate is fully editable and printable again.
7. **Delete plate:** only an archived plate with no enabled prints; a confirmation dialogue is required. It removes the plate, its type lines, its undone prints, and their linked spool events; affected spool balances and history stay consistent. Otherwise the action is rejected with `400` and the Delete control is absent for active plates and disabled (or rejected with a visible error) while enabled prints exist.
8. **Zero plates and zero active plates:** a project may have all plates archived, and may have no plates after its last archived plate is deleted. Printing is then unavailable (no Print action on the list or project detail), and the project detail shows an empty plates state.
9. **Archived project:** read-only except for unarchiving. Plates cannot be added, renamed, archived, unarchived, deleted, edited, reordered, or printed from, and their prints cannot be undone or redone. Archiving a project does not change its plates' archived flags.
10. **Project delete guard:** only an archived project with no enabled prints on any plate.
11. **Filament type deletion:** rejected with `409` while any plate (archived or not) lists the type.
12. **Edits and past prints:** editing a plate's types and grams affects only future prints; existing prints keep their recorded spools and grams.
13. **Effective date and list ordering** are unchanged: archived date, else newest enabled print across all plates, else creation date; ties by title A-Z, then project ID.
14. **Unchanged 008 rules per plate:** one slot per type, no skipping, at least 1 g per slot, per-spool summed grams within the remaining balance, finished spools rejected, sealed spools opened through a separate unlinked `Opened` event, prints immutable, undo/redo toggling the print and its events together, redo failing atomically when a spool lifecycle guard rejects it, and spool events of a project print not individually undoable.
15. **Live names:** renaming a plate or the project changes the "project :: plate" label of every related spool history row and prints list row.
16. Concurrent changes from another browser are reflected on reload of the relevant view through the existing WebSocket notification.

## Acceptance Criteria

1. After the upgrade, an existing project with two type lines and one print shows, on its project detail page, one plate "Plate 1" with those two type lines and grams, and the print appears in the project's prints section under plate "Plate 1".
2. In the spool history of a spool consumed by an existing (pre-migration) project print, the row reads "<project title> :: Plate 1".
3. Creating a project through the create form with a title and one type line results in a project whose detail page lists exactly one plate named "Plate 1" with that type line.
4. The project edit page shows title, URL, and description fields and no type-line fields; saving changes them and the detail page reflects the change.
5. On the project detail page, "Add plate" with no name entered and a valid type line creates a plate named "Plate 2" when "Plate 1" exists; if "Plate 1" is renamed and a plate is then added with no name, the default is "Plate 1" again (smallest unused number).
6. Creating or renaming a plate to a name already used in the same project (compared case-insensitively, including an archived plate) shows a visible error and leaves the plates unchanged; an empty or whitespace-only name and a name longer than 256 characters are likewise rejected with a visible error.
7. A plate can be renamed on the project detail page and on the plate detail page; the new name appears immediately on both pages, in the prints section, in the Prints tab, and in the "project :: plate" label of related spool history rows after reload.
8. A plate can be saved only with at least one type line; a zero-grams, fractional, or duplicate-type line is rejected with a visible error and nothing is saved.
9. Editing a plate's type lines changes the plate's displayed types and the pre-filled grams on its print page, and does not change the spools or grams recorded for existing prints of that plate.
10. Archiving a plate requires confirmation; afterwards the plate is hidden from the plate list while "show archived" is off, appears marked as archived when it is on, and shows no Print or Edit types action; its print page URL does not allow a print to be confirmed.
11. Unarchiving an archived plate requires confirmation; afterwards it appears in the default plate list again with Print and Edit types actions.
12. The prints of an archived plate show no Undo/Redo control on the project detail page, the plate detail page, or the Prints tab.
13. The Delete action is available only for archived plates; with at least one enabled print on the plate it is rejected with a visible error (or disabled) and the plate remains; once all its prints are undone, Delete with confirmation removes the plate, and its undone prints disappear from the project's prints section, the Prints tab, and the related spool histories, while spool balances remain consistent.
14. A project whose plates are all archived has no Print action on the project list and project detail; a project with no plates at all shows an empty plates state on its detail page.
15. Dragging a plate to another position in the plate list on the project detail page changes the displayed order, and the order is unchanged after a page reload; the same order is used in the plate chooser on the project list.
16. With "show archived" off, reordering visible plates persists their order; switching "show archived" on afterwards shows the archived plates still in their position relative to each other.
17. The plate list "show archived" toggle is off by default.
18. The project detail page's prints section lists prints of all plates, including archived plates, with plate name links; the plate detail page lists only the prints of that plate.
19. On the project list, the Print action of a project with exactly one active plate opens that plate's print page directly; with two or more active plates it opens a chooser listing the active plates in plate order, and choosing one opens that plate's print page; archived plates are not offered.
20. On a plate's print page the slots correspond to that plate's type lines with their grams pre-filled; confirming a valid print returns to the project detail page with the new print at the top of the prints section, highlighted, labelled with the plate name.
21. A project print creates spool events whose history rows on the spool detail page read "<project title> :: <plate name>", link to `/print-projects/<projectId>/plates/<plateId>?highlight=<printId>`, are visually distinguished, and have no undo/redo controls.
22. The `/print-projects` page shows tabs "Projects" and "Prints"; "Projects" is selected by default; selecting "Prints" shows the prints table and sets `?tab=prints`; reloading that URL shows the Prints tab.
23. The Prints tab lists prints of all projects and plates, including archived ones, newest first, with date/time, project link, plate link, spools with grams, and active/undone status; an empty state is shown with no prints.
24. Undo on an active print in the Prints tab marks the row undone, restores the affected spools' balances, and the project's and plate's prints sections show the print as undone; Redo reverses this; a redo rejected by a spool lifecycle guard shows an error and leaves the print undone.
25. Prints of an archived project show no Undo/Redo control in the Prints tab, on the project detail, or on the plate detail page.
26. For an archived project, the plate list offers no Add plate, Rename, Archive, Unarchive, Delete, Edit types, Print, or drag handles; after unarchiving the project they return.
27. Deleting a filament type used by any plate (including an archived plate) is rejected with a visible error and the type remains.
28. A project with enabled prints on any plate cannot be deleted; once all prints on all plates are undone and the project is archived, deletion with confirmation removes the project, its plates, and its prints, and the spool balances remain consistent.
29. The plate detail page at `/print-projects/<projectId>/plates/<plateId>` shows the plate name, a link to the project, the plate's type lines with grams, and its prints; with `?highlight=<printId>` the matching print row is marked and scrolled into view.
30. The route `/print-projects/<projectId>/print` no longer shows a print page.
31. The projects list ordering and effective date show a project's newest enabled print across all plates; undoing that print moves the project to its previous effective date.
32. Unit tests cover plate naming (default and uniqueness), plate definition validation, the archived-plate and archived-project guards, plate deletion guards, the migration mapping of existing data, and plate ordering; Playwright tests cover the browser-observable criteria above.

## Constraints And Dependencies

- Introduces the npm dependency `@dnd-kit` for drag and drop (decided by the user).
- Requires a schema migration that runs automatically at API start (migration decision made by the user: existing projects get "Plate 1"; existing prints are linked to it).
- Breaking change of the print-project HTTP API and of the SPA routes; the SPA is the only known client. API paths and DTO shapes are decided in the implementation plan.
- Per-plate actions are immediate; there is no combined save of plate changes.
- Backend layering, the IDs of projects and prints (UUID v7), and the spool event ledger semantics are unchanged; plates are identified by UUID v7 consistent with projects (to be confirmed in the plan).
- Spec documents (`domain-rules.md`, `interfaces.md`, `application-overview.md`, `architecture.md`) will need updating at documentation time.
- The testing policy in `doc/spec/operations.md` applies: unit plus Playwright coverage.

## Decisions

1. Existing projects migrate to one plate "Plate 1"; existing prints link to it. (user)
2. Plate delete: archived plate with no enabled prints, with confirmation; removes its undone prints and linked events. (user)
3. Archived plates are read-only (no edit, print, undo/redo); a project may have zero active plates. (user)
4. Plates are managed through immediate per-plate actions; type lines are edited on a plate edit page. (user)
5. Plate name: required, max 256, unique per project case-insensitively; default "Plate N" with the smallest unused N. (user)
6. Drag and drop with `@dnd-kit`; order persisted per plate. (user)
7. Plate-scoped routes for detail and print; the old print route is removed; list Print action uses a plate chooser for multiple active plates. (user)
8. Tabs "Projects" and "Prints" on `/print-projects`, with undo/redo available in the Prints tab except for archived projects/plates. (user)
9. Spool history label uses live names, always shown, and links to the plate detail page. (user)
10. The project API changes in a breaking way. (user)

## Open Questions

Each has a proposed default reflected in this specification; the user confirms or revises by reviewing it.

1. May a project have no plates at all (after deleting its last archived plate)? Proposed: yes (Rule 8).
2. Is renaming a plate allowed while its project is archived? Proposed: no, since an archived project is read-only except for unarchiving (Rule 4), although the README says plates can be renamed "anytime".
3. When archived plates are hidden, where do archived plates sit relative to the visible ones after a reorder? Proposed: they keep their position relative to each other and to the plate they follow (criterion 16).
4. Is a type line for a new plate required at creation ("Add plate")? Proposed: yes, at least one type line as in Rule 3.
5. The compact per-plate summary of the project list row and the visual form of the plate chooser are left to the implementation plan.
