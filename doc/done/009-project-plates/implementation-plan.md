# Implementation Plan: Project plates (009)

## Approval

Status: approved
Approved by: obrys
Approved on: 2026-12-04

## Summary

Implements the approved `specification.md`. A print project stops owning a single filament-type
pattern; it owns an ordered list of **plates**, each with its own type lines. A project print
belongs to one plate. The work consists of:

- **Persistence:** a new `project_plates` table, plate-scoped type lines, a `PlateId` on
  `project_prints`, and one migration that backfills "Plate 1" for every existing project.
- **Core rules:** plate naming, default name, plate guards, plate deletion guard, plate
  reordering, and plate-aware printing, all as pure functions in `PrintProjectRules`.
- **Repository and API:** plate-scoped endpoints (a breaking change; no old endpoints kept) and
  a live "project :: plate" label on spool events.
- **SPA:**
  - plate list with `@dnd-kit` reordering on the project detail page;
  - new plate detail page;
  - plate-scoped print page;
  - tabs "Projects" / "Prints" on `/print-projects`;
  - plate chooser;
  - new spool-history label and link.

**One pull request.** The criteria cross-cut: the label, the plate-scoped print, the delete
guards, and the Prints tab all read the same plate model. The steps are ordered so that steps
1-14 (Core, persistence, repository, API) form a reviewable backend state, and steps 15-27
(SPA) build on it. The Prints tab (steps 22-23) is the most separable piece. If you would
rather review it separately, say so at approval and I will move it to a follow-up request.

## Preconditions And Decisions

### Confirmed preconditions

- Exactly one request directory: `doc/todo/009-project-plates/` with the immutable `README.md`,
  `amendment.md`, and `specification.md` (`Status: approved`, obrys, 2026-12-04).
- Read: `doc/spec/{application-overview,domain-rules,interfaces,architecture,operations}.md`
  (via the 008 amendment), `doc/done/008-print-project/` (plan and notes), and the code paths
  below.
- Code traced (`file:line` as of branch `009-project-plates`):
  - Core:
    - `Domain/PrintProject.cs`
    - `Services/PrintProjectRules.cs` (`EffectiveDate` 63, `Compare` 74, `ValidateDefinition`
      90, `EnsureNotArchived` 117, `EnsureDeletable` 125, `ValidateSelection` 139,
      `PlanPrint` 160)
    - `Abstractions/IRepositories.cs` (`IPrintProjectRepository` 56-90)
    - `Identifiers/IdentifierGenerator.cs` (`NewProjectId` 23)
  - Infrastructure:
    - `Entities/Entities.cs` (65-98)
    - `Mapping/EntityMapping.cs` (118-173)
    - `Persistence/FilamentDbContext.cs` (71-111)
    - `Repositories/Repositories.cs` (`PrintProjectRepository` 251-480;
      `FilamentTypeRepository.DeleteAsync` 45-57, which guards on `PrintProjectTypes`)
    - latest migration `20261127093836_RestrictPrintProjectTypeFilamentTypeDelete`
  - API:
    - `Controllers/PrintProjectsController.cs`
    - `Controllers/SpoolsController.cs` (`Events` 79-96)
    - `Dtos/Dtos.cs` (118-179)
    - `Mapping/DtoMapping.cs` (25-71)
  - Web:
    - `main.tsx` routes
    - `api/client.ts` (91-155, 278-295)
    - `pages/PrintProjects.tsx`, `PrintProjectDetail.tsx`, `PrintProjectPrint.tsx`,
      `SpoolDetail.tsx` (169-215)
    - `components/ProjectForm.tsx`
  - Tests: `tests/Filament.{Core,Api,Infrastructure}.Tests`, and `e2e/tests/fixtures/db.ts`
    plus the three `print-project*.spec.ts` files.
- Tooling: `dotnet-ef` 9.0.23 is installed globally at `/home/obrys/.dotnet/tools/dotnet-ef`.
  `podman` is available for the infrastructure tests and the e2e stack. `web/package.json` has
  no `@dnd-kit`. The web Dockerfile deletes `package-lock.json` and runs `npm install`, so a
  new dependency only needs `package.json` plus a refreshed lockfile.

### Plan-level decisions (within the bounds the specification leaves open)

1. **Plate identity.** Plate IDs are UUID v7 strings (`Guid.CreateVersion7()`, new
   `IdentifierGenerator.NewPlateId()`), char(36), consistent with projects and prints. This
   confirms the specification's "to be confirmed in the plan". Migrated "Plate 1" rows reuse
   the **project's own ID** as the plate ID. That is deterministic, needs no UUID generation
   in SQL, and makes the backfill and `Down` simple. IDs are opaque everywhere, so nothing
   depends on plate ID != project ID.
2. **Schema.**
   - `project_plates`:
     - `Id` char(36) PK
     - `ProjectId` char(36) FK to `print_projects`, cascade
     - `Name` varchar(256) required
     - `Position` int
     - `IsArchived` bool default 0
     - `CreatedAt` datetime(6)
     - index `(ProjectId, Position)`
     - **no DB unique index on the name.** Case-insensitive uniqueness depends on the server
       collation, so it is enforced in `PrintProjectRules` (single-user scale, as with 008's
       other app-level rules).
   - `print_project_types`: drop `ProjectId`. Add `PlateId` char(36) FK to `project_plates`,
     cascade. The unique index becomes `(PlateId, FilamentTypeId)`. The `FilamentTypeId` FK
     stays **Restrict**, which is the DB-level type-deletion guard and automatically covers
     archived plates.
   - `project_prints`: add `PlateId` char(36) FK to `project_plates`, cascade. `ProjectId`
     stays, to keep the project-level queries (effective date, the project's prints section)
     join-free. The repository keeps `ProjectId == plate.ProjectId`.
   - `spool_events.ProjectPrintId` FK stays **Restrict**, so every plate or project delete
     removes the linked events first (the existing 008 pattern).
3. **Migration.** `dotnet ef migrations add AddProjectPlates`, then hand-edit the generated
   `Up` so the order is:
   1. create `project_plates`;
   2. `INSERT INTO project_plates (Id, ProjectId, Name, Position, IsArchived, CreatedAt)
      SELECT Id, Id, 'Plate 1', 0, 0, CreatedAt FROM print_projects`;
   3. add the `PlateId` columns **nullable** to `print_project_types` and `project_prints`;
   4. `UPDATE ... SET PlateId = ProjectId` on both;
   5. alter them to NOT NULL, add the FKs and indexes, drop the old unique index and the
      `print_project_types.ProjectId` FK, index and column.

   `Down` reverses this. It copies the type lines of each project's first plate back, so it
   is faithful only for projects with a single plate; this is documented in the migration and
   in Risks.
4. **Event label.**
   - Events keep their stored `ProjectName` (the project title at print time) for history.
   - The spool events API ignores that stored value for project-linked events. It resolves
     the live names through a new repository method,
     `GetPrintLinksAsync(printIds) -> id -> PrintLink(ProjectId, ProjectTitle, PlateId, PlateName)`.
   - `SpoolEventDto` gains `plateId`, `plateName`, and the live `projectName` (the live title).
   - The SPA renders `"{projectName} :: {plateName}"`.
   - This replaces `GetProjectIdByPrintIdAsync`, so the fakes change.
5. **API** (JSON, enums as strings, `{ error }` on 400, 404 for an unknown project or plate, as
   in 008):
   - `GET /api/print-projects?includeArchived=` returns `{ items }`. Each project carries its
     plates, with types and flags, but no prints.
   - `GET /api/print-projects/{id}` returns `plates` (ordered) and `prints` (all plates, with
     `plateId`, `plateName`, `plateIsArchived`).
   - `POST /api/print-projects` takes `{ title, description?, url?, types }`. It creates the
     project and its first plate "Plate 1".
   - `PUT /api/print-projects/{id}` takes `{ title, description?, url? }` (no types).
   - Archive, unarchive, and delete of the project are unchanged.
   - `GET /api/print-projects/prints` returns all prints of all projects and plates, newest
     first, each with `projectId`, `projectTitle`, `projectIsArchived`, `plateId`, `plateName`,
     `plateIsArchived`. The literal segment wins over `{id}`; IDs are UUIDs.
   - `GET /api/print-projects/{id}/plates/{plateId}` returns the plate (types), the project
     summary (`projectId`, `projectTitle`, `projectIsArchived`), and the plate's prints.
   - `POST /api/print-projects/{id}/plates` takes `{ name?, types }`. A missing or null name
     means "default name"; a present name that is blank is a 400. It returns 201 with the plate.
   - `PUT .../plates/{plateId}/name` takes `{ name }`. `PUT .../plates/{plateId}/types` takes
     `{ types }`.
   - `POST .../plates/{plateId}/archive`, `.../unarchive`, and `DELETE .../plates/{plateId}`.
   - `PUT .../plates/order` takes `{ plateIds }`. The list is the currently visible plates in
     their new order. Subsets are accepted (decision 6).
   - `POST .../plates/{plateId}/prints`, and `POST .../plates/{plateId}/prints/{printId}/undo`
     and `/redo`.
   - No old endpoints (`.../prints`, `.../prints/{printId}/undo|redo` at project level) are
     retained.
6. **Reorder semantics (needs your confirmation at approval).** The specification says hidden
   archived plates "keep their position relative to each other and to the plate they follow".
   Those two guarantees cannot both hold for every reorder. Proposed rule,
   `PrintProjectRules.ReorderPlates`:
   - take the stored order;
   - the positions held by the submitted (visible) plates are the "slots";
   - the submitted order is written into those slots in sequence;
   - plates not in the request keep their exact positions.

   Hidden plates therefore never change position or relative order (this is what criterion 16
   tests). With nothing hidden, it is a plain reorder. The alternative, moving each hidden
   plate together with the visible plate preceding it, can flip the relative order of two
   hidden plates, so I did not choose it.
7. **Add plate.** The name defaults only when omitted/null (AC-5). A blank name sent
   explicitly is rejected (AC-6). The UI sends `null` for an empty field, and sends the raw text
   otherwise, so whitespace-only input is rejected visibly.
8. **Plate edit UI.** Type lines are edited inline on the plate detail page with `?edit=1`,
   mirroring 008's `?edit=1` on the project detail. There is no separate edit route. Rename is
   an inline text field on both pages. Confirmations stay native `confirm()` and errors stay
   `alert()` as everywhere else, so the existing e2e dialog handling still applies.
9. **Plate chooser.** A `div.version-overlay > div.card[role=dialog][aria-label="Choose plate"]`
   dialog (the 008 "Other spools" pattern) listing the active plates in plate order as links to
   the plate's print page.
10. **Compact per-plate summary** in a list row: one line per **active** plate,
    `"{name}: {type} · {grams} g, ..."`. "No active plates" when none. Archived plates are not
    summarised.
11. **Drag and drop.** Packages: `@dnd-kit/core` (6.3.1), `@dnd-kit/sortable` (10.0.0), and
    `@dnd-kit/utilities` (3.2.2). All peer on `react >=16.8`, so they are compatible with
    React 19. Sensors:
    - `PointerSensor` with an activation distance, so clicks still work;
    - `KeyboardSensor` with `sortableKeyboardCoordinates`.

    The drag handle is a button with `touch-action: none`, which gives touch support.
    The new order is posted on drop, and on failure the list reloads.
12. **Prints tab and highlight.** `?tab=prints` selects the tab. Plate detail reads
    `?highlight=<printId>` (same mechanics as 008's project detail). The print page returns to
    `/print-projects/:id?highlight=<printId>` as in 008. An archived plate or project opened
    on its print page shows a notice instead of slots, and Confirm is absent.
13. **Realtime.**
    - All plate and print mutations notify `("print-project", projectId)`.
    - Print, undo, redo, plate delete, and project delete also notify `("spool", null)`.
    - Plate rename and project update also notify `("spool", null)`, because the spool
      history label is live.
14. **Zero plates.** A project created through the API always has Plate 1, but deleting the
    last archived plate is allowed (Rule 8). The list and detail handle an empty plate array.

### Vision usage proposal (advisory only)

After the new pages exist (steps 18-24), capture screenshots of the project detail with the
plate list and drag handles, the plate detail, the Prints tab, and the plate chooser.
`npm --prefix e2e run e2e` already leaves per-test screenshots under `e2e/test-results/`. I
would review them with vision to check that the new pages follow the 008 visual language
(cards, toolbar, badges, `version-overlay` dialog, `tr.is-highlighted`) and that the drag
handle is visible and aligned. **Failure case:** if the vision output is unavailable or
misreads a screenshot, treat the existing CSS classes and components as ground truth. The
Playwright assertions in the test matrix, not the screenshot review, are the verification.

## Implementation Steps

### Core (domain and rules)

1. `src/Filament.Core/Domain/PrintProject.cs`:
   - Add `ProjectPlate` (`Id`, `ProjectId`, `Name`, `Position`, `IsArchived`, `CreatedAt`,
     `List<PrintProjectType> Types`).
   - Remove `Types` from `PrintProject`; add `List<ProjectPlate> Plates`. `Prints` stays on the
     project (flat).
   - Add `PlateId` (required, init) to `ProjectPrint`.
2. `src/Filament.Core/Identifiers/IdentifierGenerator.cs`: add `NewPlateId()` returning
   `Guid.CreateVersion7().ToString("D")`.
3. `src/Filament.Core/Services/PrintProjectRules.cs`:
   - Split `ValidateDefinition` into `ValidateProject(title, description, url)` and
     `ValidateTypes(types)` (same limits and messages: at least one line, no duplicate type,
     grams >= 1, non-blank type ID).
   - Add `ValidatePlateName(string? name, IEnumerable<ProjectPlate> plates, string? exceptPlateId)`:
     required, trimmed, at most 256 characters, unique case-insensitively among all plates
     including archived. It returns the trimmed name.
   - Add `NextDefaultPlateName(IEnumerable<string> existingNames)`: "Plate N" with the smallest
     positive N not used, case-insensitive.
   - Keep `EnsureNotArchived(project, action)` for the project. Add
     `EnsurePlateNotArchived(project, plate, action)`, which throws for an archived project or
     an archived plate (verbs: "printed", "edited", "undone", "redone").
   - Add `EnsurePlateRenamable(project)` (blocked only while the project is archived; archived
     plates may be renamed).
   - Add `EnsurePlateDeletable(project, plate, prints)`: the project is not archived, the
     plate is archived, and the plate has no enabled print.
   - Change `EnsureDeletable(project)` to use all project prints. Its semantics are unchanged.
   - Add `ReorderPlates(IReadOnlyList<ProjectPlate> stored, IReadOnlyList<string> requestedIds)`
     per decision 6. It returns the full ordered ID list, and throws on unknown or duplicate
     IDs, or an empty request.
   - `ValidateSelection(plate, selection)` and
     `PlanPrint(project, plate, selection, spools, occurredAt)`:
     - the slot count comes from `plate.Types`;
     - `EnsurePlateNotArchived(..., "printed")` first;
     - the rest (one slot per type, sealed spools opened by a separate `Opened` event, one
       `Print` event per slot) is unchanged.
   - `EffectiveDate` and `Compare` are unchanged (they already use the flat `Prints`).
4. `src/Filament.Core/Abstractions/IRepositories.cs`: update `IPrintProjectRepository`:
   - `GetAsync`, `ListAsync`, `CreateAsync`, `UpdateAsync` (project fields only),
     `SetArchivedAsync`, `DeleteAsync`: the graph now includes `Plates` with their `Types`.
   - Add `AddPlateAsync(projectId, ProjectPlate)` (assigns `Position = max + 1`),
     `RenamePlateAsync(projectId, plateId, name)`,
     `UpdatePlateTypesAsync(projectId, plateId, types)`,
     `SetPlateArchivedAsync(projectId, plateId, archived)`,
     `DeletePlateAsync(projectId, plateId)` (returns `bool`),
     `SetPlateOrderAsync(projectId, orderedPlateIds)`, and `ListPrintsAsync()` (all prints with
     events).
   - Change `PrintAsync(projectId, plateId, selection)` and
     `SetPrintEnabledAsync(projectId, plateId, printId, enabled)`.
   - Replace `GetProjectIdByPrintIdAsync` with
     `GetPrintLinksAsync(IReadOnlyCollection<string> printIds)`, backed by the
     `PrintLink(ProjectId, ProjectTitle, PlateId, PlateName)` record.

### Infrastructure (persistence)

5. `src/Filament.Infrastructure/Entities/Entities.cs`:
   - Add `ProjectPlateEntity` (`Id`, `ProjectId`, `Project`, `Name`, `Position`, `IsArchived`,
     `CreatedAt`, `Types`, `Prints`).
   - Change `PrintProjectTypeEntity` to `PlateId`/`Plate` (drop `ProjectId`/`Project`).
   - Add `PlateId`/`Plate` to `ProjectPrintEntity`.
   - Add `Plates` to `PrintProjectEntity` and remove its `Types`.
6. `src/Filament.Infrastructure/Persistence/FilamentDbContext.cs`:
   - Add the `ProjectPlates` DbSet.
   - Map `project_plates` per decision 2, including the `(ProjectId, Position)` index.
   - Rewire `print_project_types`: FK to the plate (cascade) and the unique
     `(PlateId, FilamentTypeId)` index. The type FK stays Restrict.
   - Add the plate FK (cascade) on `project_prints`.
7. `src/Filament.Infrastructure/Persistence/Migrations/`: generate `AddProjectPlates` with
   `dotnet ef migrations add AddProjectPlates --project src/Filament.Infrastructure
   --startup-project src/Filament.Api --output-dir Persistence/Migrations`. Then hand-edit
   `Up`/`Down` into the order in decision 3, adding `migrationBuilder.Sql(...)` for the
   backfill, in the style of `20260802000000_AddSpoolLastUsedAt`. The snapshot and designer
   files are generated. Review the generated SQL with
   `dotnet ef migrations script 20261127093836_RestrictPrintProjectTypeFilamentTypeDelete` to
   confirm there is no data-losing step before the backfill.
8. `src/Filament.Infrastructure/Mapping/EntityMapping.cs`: map `ProjectPlate` and the changed
   type and print mappings (`PlateId` both ways).
9. `src/Filament.Infrastructure/Repositories/Repositories.cs` (`PrintProjectRepository`):
   - `GetAsync` and `ListAsync` include `Plates.Types`. Plates are ordered by `Position`, then
     `Id`.
   - `CreateAsync` inserts the project together with its first plate.
   - `UpdateAsync` copies title, description, and URL only.
   - `AddPlateAsync`, `RenamePlateAsync`, `UpdatePlateTypesAsync` (remove and re-add the type
     lines, as the 008 `UpdateAsync` did) and `SetPlateArchivedAsync`. Each loads the plate
     scoped by `(projectId, plateId)` and throws `InvalidOperationException` for a missing
     one; the controller maps that to 404 before calling.
   - `DeletePlateAsync`:
     - collect the plate's print IDs;
     - load the linked `spool_events` and the touched spools;
     - re-evaluate each spool from its remaining events (the `DeleteAsync` pattern);
     - remove the events, then the plate (cascading types and prints);
     - single `SaveChanges`; return `false` when missing.
   - `DeleteAsync` (project) works unchanged; the plate cascade is covered by the same event
     removal.
   - `SetPlateOrderAsync` writes `Position = index` for the supplied full ID list.
   - `PrintAsync` and `SetPrintEnabledAsync` load the plate, call the new rules (including
     `EnsurePlateNotArchived`), set `PlateId` and `ProjectId` on the new print, and keep their
     all-validation-before-any-write structure.
   - `ListPrintsAsync` returns all prints with events.
   - `GetPrintLinksAsync` is one join query over `project_prints`, `project_plates`, and
     `print_projects`.
10. `src/Filament.Infrastructure/Repositories/Repositories.cs`
    (`FilamentTypeRepository.DeleteAsync`): no logic change; `PrintProjectTypes.AnyAsync` now
    sees plate type lines of archived and active plates. Re-verify the 409 message still
    contains "print project".
    `SpoolRepository.DeleteAsync` (undone project-print removal) only touches prints and
    events, so it stays valid with `PlateId` columns; re-verified by the integrity e2e.

### API

11. `src/Filament.Api/Dtos/Dtos.cs`:
    - Add `PrintProjectPlateDto(Id, ProjectId, Name, Position, IsArchived, HasEnabledPrints,
      Types)`.
    - Add `PlateDetailDto(ProjectId, ProjectTitle, ProjectIsArchived, Plate, Prints)`.
    - Add `ProjectPrintListItemDto(Print, ProjectId, ProjectTitle, ProjectIsArchived)`.
    - Add `ProjectPrintListDto(Items)`.
    - Add `UpdatePrintProjectDto(Title, Description?, Url?)`.
    - Add `AddPlateDto(Name?, Types)`, `RenamePlateDto(Name)`, `UpdatePlateTypesDto(Types)`,
      and `ReorderPlatesDto(PlateIds)`.
    - Change `PrintProjectDto`: remove `Types`, add `Plates`.
    - Change `ProjectPrintDto`: add `PlateId`, `PlateName`, `PlateIsArchived`.
    - Extend `SpoolEventDto` with `PlateId` and `PlateName` (next to `ProjectId`).
    - `CreatePrintProjectDto` is unchanged (its `Types` form the first plate).
12. `src/Filament.Api/Mapping/DtoMapping.cs`: map the plate DTOs and the changed print DTO
    (`PlateName`, `PlateIsArchived` resolved from the project's plates). Extend the
    `SpoolEvent` mapping to take a `PrintLink?` and override `ProjectName`, `ProjectId`,
    `PlateId`, and `PlateName` live for project-linked events.
13. `src/Filament.Api/Controllers/PrintProjectsController.cs`:
    - Implement the endpoints in decision 5. Shared helpers keep the existing
      404/400/`ApplyLifecycle`-style mapping (`InvalidOperationException` /
      `ArgumentOutOfRangeException` -> 400).
    - Plate actions check `EnsurePlateNotArchived` or `EnsurePlateRenamable` as appropriate;
      the delete action checks `EnsurePlateDeletable`.
    - A plate that does not belong to the project is a 404.
    - Create calls `ValidateProject` plus `ValidateTypes`, builds the project with the plate
      "Plate 1" (`NextDefaultPlateName([])`), and returns 201.
    - The listing of prints sorts by `OccurredAt` descending, then `Id`.
    - Notifications follow decision 13.
14. `src/Filament.Api/Controllers/SpoolsController.cs` (`Events`): resolve the distinct
    `ProjectPrintId`s in one `GetPrintLinksAsync` call and pass the links to the mapping.
    The `RejectProjectLinked` guard on enable/disable is unchanged.

### Web (SPA)

15. `web/package.json` (+ refreshed `package-lock.json`): add `@dnd-kit/core`,
    `@dnd-kit/sortable`, and `@dnd-kit/utilities` (versions per decision 11). Run
    `npm --prefix web install` to update the lockfile and confirm `npm run build` passes.
16. `web/src/api/client.ts`:
    - Types: `PrintProjectPlate`; `PrintProject` with `plates` (no `types`); `ProjectPrint`
      with `plateId`, `plateName`, `plateIsArchived`; `PlateDetail`; `ProjectPrintListItem`;
      `SpoolEvent` with `plateId` and `plateName`.
    - `api.printProjects`: `list`, `get`, `create`, `update` (no types), `archive`,
      `unarchive`, `delete`, `listPrints`.
    - `api.printProjects.plates`: `get(id, plateId)`, `add(id, body)`,
      `rename(id, plateId, name)`, `updateTypes(id, plateId, types)`, `archive`, `unarchive`,
      `delete`, `reorder(id, plateIds)`.
    - Plate-scoped `print`, `undoPrint`, and `redoPrint`.
17. `web/src/components/icons.tsx`: add `IconGrip` (drag handle). `web/src/styles.css`: styles
    for tabs (`.tabs`, `.tab`, `.tab--active`), the plate list row (`.plate-row`,
    `.plate-handle`, a dragging state, an archived state), `.plate-summary`, and the chooser,
    on existing theme variables.
18. `web/src/components/TypeLinesEditor.tsx` (new): the type-line rows, extracted from
    `ProjectForm.tsx`. It keeps the filament-type select, the grams input, "Add type", and
    "Remove line", plus the same client-side validation messages. It is shared by project
    create, add plate, and edit types. It keeps the `data-testid="project-type-line"` test IDs
    so the existing selectors still work.
19. `web/src/components/ProjectForm.tsx`: two modes. `create` has title, URL, description, and
    the `TypeLinesEditor` for the first plate. `edit` has title, URL, and description only.
20. `web/src/components/PlateList.tsx` (new), used by the project detail:
    - `DndContext` + `SortableContext` with a handle per row (decision 11).
    - A "Show archived" checkbox, off by default.
    - Per row: name linked to the plate detail; type lines with grams; an Archived badge; the
      Print link (active plate in a non-archived project); inline Rename; Archive/Unarchive
      with `confirm()`; Delete (archived plates only, `confirm()`; enabled prints give the API
      400 shown via `alert`, and the control is disabled while the plate has enabled prints);
      "Edit types" link (`plates/:plateId?edit=1`, active plate only).
    - An "Add plate" inline form (optional name, `TypeLinesEditor`).
    - Everything above is hidden for an archived project (read-only).
    - An empty state for zero plates.
    - After each action it calls a reload callback.
21. `web/src/pages/PrintProjectDetail.tsx`:
    - Replace the type list with `PlateList`.
    - The prints section lists all prints with a plate-name link
      (`/print-projects/:id/plates/:plateId?highlight=<printId>`). Undo/Redo is shown only
      when `!project.isArchived && !print.plateIsArchived`.
    - The edit form is the `edit`-mode `ProjectForm`.
    - Reload on `print-project` / `spool` notifications as before.
22. `web/src/pages/PlateDetail.tsx` (new, route `/print-projects/:id/plates/:plateId`): plate
    name, a link back to the project, the type lines, and the plate's prints with
    Undo/Redo under the same availability rule. Actions: Print, Edit types (`?edit=1` toggles
    the `TypeLinesEditor` with Save/Cancel), Rename, Archive/Unarchive, Delete. It reads
    `?highlight=<printId>` (class `is-highlighted`, `data-testid="highlighted-print"`,
    `scrollIntoView`). It reloads on notifications. On a 404 (for example the plate was
    deleted elsewhere) it navigates to the project.
23. `web/src/pages/PrintProjects.tsx`:
    - Tabs "Projects" (default) and "Prints", with the active tab in `?tab=prints`.
    - Projects tab: the per-plate summary (decision 10) replaces the type summary. A project
      Print action is shown only when the project is not archived and has at least one
      active plate. With one active plate it is a link to that plate's print page; with more
      than one it opens the chooser (decision 9).
    - Prints tab: new `PrintsTab` component (`web/src/components/PrintsTab.tsx`), a table with
      date/time, project link, plate link, spools with grams, an active/undone status, and
      Undo/Redo (hidden for an archived project or plate). A failed redo is shown via `alert`.
      An empty state when there are no prints.
24. `web/src/pages/PrintProjectPrint.tsx` (route
    `/print-projects/:id/plates/:plateId/print`): the slots come from the plate's types;
    `load()` keeps the single batched state update that fixed the 008 crash. An archived
    plate or project shows a notice and no slots or Confirm. Confirm calls the plate-scoped
    `print` and navigates to `/print-projects/:id?highlight=<printId>`.
25. `web/src/pages/SpoolDetail.tsx`: for project-linked history rows, the project cell reads
    `"{projectName} :: {plateName}"` and links to
    `/print-projects/{projectId}/plates/{plateId}?highlight={projectPrintId}`. The row is
    still distinguished with no Undo/Redo.
26. `web/src/main.tsx`: replace the `/print-projects/:id/print` route with
    `/print-projects/:id/plates/:plateId` and `/print-projects/:id/plates/:plateId/print`.
27. `web/src/pages/FilamentTypes.tsx`: no change (the 409 message is already shown through
    `alert`).

### Tests

28. `tests/Filament.Core.Tests/Services/PrintProjectRulesTests.cs`: adapt the existing
    definition, selection, `PlanPrint`, and `EnsureDeletable` tests to the plate model. Add
    these new tests:
    - `ValidatePlateName_*`:
      - required, whitespace-only, and 257-character names throw;
      - a 256-character name is accepted;
      - the name is trimmed;
      - a case-insensitive duplicate throws, including against an archived plate;
      - a rename to its own name, or only a different case of its own name, is allowed
        (`exceptPlateId`).
    - `NextDefaultPlateName_*`: no plates gives "Plate 1"; {Plate 1} gives "Plate 2";
      {Plate 2} gives "Plate 1"; {Plate 1, Plate 3} gives "Plate 2"; matching is
      case-insensitive; custom names are ignored.
    - `ValidateTypes_*`: the old `ValidateDefinition` type cases (none, duplicate, zero or
      negative grams, blank ID), plus the same type allowed in two different plates.
    - `EnsurePlateNotArchived_*` and `EnsurePlateRenamable_*`: an archived plate or archived
      project blocks print/edit/undo/redo; rename is blocked only by an archived project.
    - `EnsurePlateDeletable_*`: an active plate throws; an archived plate with an enabled
      print throws; an archived plate with only undone prints passes; an archived project
      throws.
    - `ReorderPlates_*`: a full reorder; a visible subset with hidden plates keeping their
      positions (the criterion 16 scenario); unknown ID, duplicate ID, and empty request
      throw.
    - `EffectiveDate_*` across plates: the newest enabled print on any plate wins; undoing it
      falls back to the previous one.
    - `PlanPrint_*` on a plate: an archived plate is rejected; the slot count is that of the
      plate; two plates of one project plan independently.
29. `tests/Filament.Core.Tests/Identifiers/IdentifierGeneratorTests.cs` (or the existing file's
    location): `NewPlateId` is a 36-character UUID with version nibble 7, and unique.
30. `tests/Filament.Api.Tests/Fakes.cs`: update `FakePrintProjectRepository` for
    `GetPrintLinksAsync`; stub the other new members with `NotSupportedException`, as the file
    already does. `tests/Filament.Api.Tests/PrintProjectsControllerTests.cs`: extend
    `FakePrintProjectStore` for plates (every new interface member, mirroring the real
    repository's rules), update the existing 33 tests, and add:
    - Create makes exactly one plate "Plate 1" carrying the type lines.
    - Update changes the project fields only and rejects a body that tries to carry types.
    - Add plate: default name "Plate 2"; the smallest-unused case; a duplicate name is 400
      and leaves plates unchanged; a blank name is 400; no types is 400; an archived project
      is 400; an unknown project is 404.
    - Rename: a duplicate case-insensitive name is 400; the notification includes
      `("spool", null)`; rename of an archived plate of an active project succeeds; rename
      while the project is archived is 400.
    - Update types: an invalid line is 400 and changes nothing; an archived plate is 400;
      existing prints are unchanged.
    - Archive/unarchive plate: round trip; unarchive while the project is archived is 400.
    - Delete plate: an active plate is 400; an archived plate with an enabled print is 400;
      success removes undone prints and their events and notifies `print-project` and `spool`.
    - Reorder: subset semantics via the store; unknown or duplicate IDs are 400.
    - Print: an archived plate is 400; a plate from another project is 404; the print is
      linked to the plate.
    - Undo/redo: an archived plate is 400; a rejected redo is still 400 with nothing changed.
    - Prints list: all plates and archived ones, newest first.
    - `SpoolEventsProjectLinkTests`: the event DTO carries the live `"title"`, `plateName`,
      `plateId`, and `projectId` after a rename; non-project events are unchanged.
31. `tests/Filament.Infrastructure.Tests/PlateMigrationTests.cs` (new, real MariaDB):
    - Create a dedicated database on the fixture's MariaDB server (using the root credentials
      the fixture container already sets).
    - Migrate to `20261127093836_RestrictPrintProjectTypeFilamentTypeDelete`.
    - Seed with raw SQL two projects (one with two type lines and two prints, one archived
      with none) plus spool events linked to the prints.
    - Migrate to the latest.
    - Assert: each project has one plate named "Plate 1" at position 0, not archived; its
      type lines moved to that plate unchanged; every print has that `PlateId`; the
      project's events still reference their prints.
    - `MariaDbFixture` gets a small helper to expose the server connection string for a
      named database, and `ResetAsync` is extended to clear `project_prints`,
      `print_project_types`, `project_plates`, and `print_projects`.
32. `tests/Filament.Infrastructure.Tests/PrintProjectPlateRepositoryTests.cs` (new, real
    MariaDB): `DeletePlateAsync` removes the plate, its type lines, its undone prints, and
    their linked events (this exercises the Restrict FK ordering), re-evaluates the spools,
    and leaves other plates intact; `SetPlateOrderAsync` persists across a fresh context;
    deleting a project removes every plate; deleting a filament type that only an archived
    plate lists is rejected with the "print project" message.
33. `e2e/tests/fixtures/db.ts`:
    - `resetInventory()` deletes in the order `spool_events`, `print_project_types`,
      `project_prints`, `project_plates`, `print_projects`, `spools`, `filament_types`.
    - `seedPrintProject` gains an optional `plates: [{ id?, name, position?, archived?,
      types }]`. Without `plates`, its `types` become one plate "Plate 1" whose ID equals the
      project ID (the migration's output shape).
    - `seedProjectPrint` gains an optional `plateId`, defaulting to the project's "Plate 1";
      it writes `project_prints.PlateId`.
34. `e2e/tests/print-projects.spec.ts` (update the 008 tests to the new model): create flow
    with one plate; the edit form without type lines; archive/delete; effective-date ordering
    across plates; migrated-shape rendering (AC-1/2).
35. `e2e/tests/print-project-plates.spec.ts` (new): plate list and management on the project
    detail and plate detail pages; reorder by keyboard and by pointer drag; chooser.
36. `e2e/tests/print-project-prints-tab.spec.ts` (new): the Prints tab.
37. `e2e/tests/print-project-print.spec.ts` (update): plate-scoped routes, the print flow, the
    spool history label and link, the plate detail highlight, and the removed route.
38. `e2e/tests/print-project-integrity.spec.ts` (update): type deletion guard with an
    archived plate; malformed plate bodies; archived-plate guards through the API; spool
    deletion with plates.

## Test Matrix

Test names are the planned `test(...)` titles or xUnit method prefixes. "E2E-P" =
`print-projects.spec.ts`, "E2E-PL" = `print-project-plates.spec.ts`, "E2E-PT" =
`print-project-prints-tab.spec.ts`, "E2E-PR" = `print-project-print.spec.ts`, "E2E-I" =
`print-project-integrity.spec.ts`.

| Acceptance criterion | Test layer | Test | Expected evidence |
|---|---|---|---|
| AC-1 | Infrastructure (real SQL) | `PlateMigrationTests.Migration_creates_Plate1_with_types_and_links_prints` (step 31) | After migrating a legacy-shaped database: one plate "Plate 1" per project; type lines on it; all prints carry the `PlateId`. |
| AC-1 | Playwright | E2E-P `AC-1: a migrated-shape project shows Plate 1 with its two type lines and the print under Plate 1` | The project detail shows one plate row "Plate 1" with both types and grams, and the print row names "Plate 1". The test seeds the migration's output shape through the SQL helpers (see the note below the matrix). |
| AC-2 | Infrastructure (real SQL) | `PlateMigrationTests` (same test) | Event `ProjectPrintId` still points to the print, whose plate is "Plate 1". |
| AC-2 | Unit (Api) | `SpoolEventsProjectLinkTests.Events_ResolveLiveProjectAndPlateNames` | The DTO label parts are the live title and plate name. |
| AC-2 | Playwright | E2E-PR `AC-2: spool history of a migrated-shape print reads "title :: Plate 1"` | The spool detail row reads "<title> :: Plate 1". |
| AC-3 | Unit (Api) | `PrintProjectsControllerTests.Create_*_CreatesPlateOne` | One plate "Plate 1" holding the submitted type lines. |
| AC-3 | Playwright | E2E-P `AC-3: creating a project through the form yields one plate "Plate 1"` | The detail page lists exactly one plate "Plate 1" with that type line. |
| AC-4 | Unit (Api) | `PrintProjectsControllerTests.Update_ChangesProjectFieldsOnly` | Title, URL, and description changed; plates untouched. |
| AC-4 | Playwright | E2E-P `AC-4: the project edit page has no type lines; saving updates the detail` | No `project-type-line` elements; the detail shows the new values. |
| AC-5 | Unit (Core) | `PrintProjectRulesTests.NextDefaultPlateName_*` | "Plate 2" after "Plate 1"; "Plate 1" again after "Plate 1" is renamed. |
| AC-5 | Unit (Api) | `Add_Plate_DefaultsName_*` | An omitted name gives the default. |
| AC-5 | Playwright | E2E-PL `AC-5: Add plate defaults to Plate 2, then to Plate 1 after a rename` | The new plate rows carry the expected names. |
| AC-6 | Unit (Core) | `PrintProjectRulesTests.ValidatePlateName_*` | Empty, whitespace, 257 characters, and case-insensitive duplicates (archived included) throw; 256 characters and a trimmed name pass. |
| AC-6 | Unit (Api) | `Add_Plate_DuplicateName_Returns400`, `Rename_DuplicateName_Returns400` (plates unchanged) | 400 with `{ error }`. |
| AC-6 | Playwright | E2E-PL `AC-6: duplicate, blank, and overlong plate names are rejected visibly` | An error is shown (alert text asserted) and the plate list is unchanged, for add and rename and for an archived duplicate. |
| AC-7 | Unit (Api) | `Rename_Plate_NotifiesProjectAndSpool` | Notifications for `print-project` and `spool`. |
| AC-7 | Playwright | E2E-PL `AC-7: rename on the project detail and the plate detail propagates everywhere` | The new name shows on both pages, in the prints section, in the Prints tab, and (after reload) in the spool history label. |
| AC-8 | Unit (Core) | `PrintProjectRulesTests.ValidateTypes_*` | No lines, zero or fractional grams, and a duplicate type throw. |
| AC-8 | Unit (Api) | `UpdatePlateTypes_Invalid_Returns400_NothingChanged` | 400 and unchanged types. |
| AC-8 | Playwright | E2E-PL `AC-8: a plate cannot be saved with no line, 0 g, fractional, or duplicate type` | Visible validation error for each case; nothing persisted (API read-back). |
| AC-9 | Unit (Api) | `UpdatePlateTypes_DoesNotTouchExistingPrints` | Existing print events keep their spools and grams. |
| AC-9 | Playwright | E2E-PL `AC-9: editing a plate's types changes the display and print-page prefill, not past prints` | The new types are shown; the print page pre-fills the new grams; the seeded print is unchanged. |
| AC-10 | Unit (Core) | `EnsurePlateNotArchived_*` | An archived plate blocks print, edit, undo, and redo. |
| AC-10 | Unit (Api) | `Print_ArchivedPlate_Returns400` | 400 and nothing consumed. |
| AC-10 | Playwright | E2E-PL `AC-10: archiving a plate (confirmed) hides it by default, marks it when shown, removes Print/Edit, blocks the print page` | After the confirm: hidden; shown with an Archived marker; no Print or Edit types; the print page URL shows a notice with no Confirm, and the API print call returns 400. |
| AC-11 | Playwright | E2E-PL `AC-11: unarchiving a plate (confirmed) returns it to the default list with Print and Edit types` | The row is back with both actions. |
| AC-12 | Unit (Api) | `Undo_ArchivedPlate_Returns400`, `Redo_ArchivedPlate_Returns400` | 400. |
| AC-12 | Playwright | E2E-PL `AC-12: prints of an archived plate show no Undo/Redo on the project and plate detail` | No Undo/Redo control on either page. |
| AC-12 | Playwright | E2E-PT `AC-12: the Prints tab shows no Undo/Redo for an archived plate's prints` | No control in those rows. |
| AC-13 | Unit (Core) | `EnsurePlateDeletable_*` | Matches the guards. |
| AC-13 | Unit (Api) | `Delete_Plate_*` (active, enabled print, success) | 400/400/204, with the notifications. |
| AC-13 | Infrastructure (real SQL) | `PrintProjectPlateRepositoryTests.DeletePlate_RemovesUndonePrintsAndEvents_ReevaluatesSpools` | The plate, prints, and events are gone; the spool balance is consistent; other plates are intact. |
| AC-13 | Playwright | E2E-PL `AC-13: Delete is only offered for archived plates, is rejected with an enabled print, and removes an all-undone plate` | The plate remains with an error while a print is enabled; after undoing everything and confirming, the plate vanishes, along with its prints in the project prints section, the Prints tab, and the spool history; the spool balance matches the pre-print value. |
| AC-14 | Playwright | E2E-PL `AC-14: all-archived project has no Print action; a project with no plates shows the empty state` | No Print on the list or the detail; after deleting the last archived plate, the empty plates state. |
| AC-15 | Unit (Api) | `Reorder_*` (persists the order) | The store holds the new positions. |
| AC-15 | Infrastructure (real SQL) | `PrintProjectPlateRepositoryTests.SetPlateOrder_PersistsAcrossContexts` | The order survives a fresh context. |
| AC-15 | Playwright | E2E-PL `AC-15: keyboard drag reorders and persists after reload; the chooser uses the same order`; `AC-15: pointer drag reorders` | The order changes and is the same after reload; the chooser lists the same sequence. The keyboard test is the required evidence; the pointer test (stepwise `mouse.move`) corroborates it. |
| AC-16 | Unit (Core) | `ReorderPlates_HiddenArchivedKeepPositions` | Hidden plates keep their positions and relative order. |
| AC-16 | Playwright | E2E-PL `AC-16: reorder with archived hidden keeps archived plates' relative positions` | After the reorder, switching "show archived" on shows the archived plates in their original relative positions. |
| AC-17 | Playwright | E2E-PL `AC-17: show archived is off by default` | The checkbox is unchecked and the archived plate is hidden on load. |
| AC-18 | Playwright | E2E-PL `AC-18: the project prints section covers all plates; the plate detail only its own` | The counts and plate links match. |
| AC-19 | Playwright | E2E-PL `AC-19: list Print goes direct for one active plate and opens the chooser for several` | A single active plate navigates straight to its print page; several show the chooser in plate order without archived plates, and choosing one opens its print page. |
| AC-20 | Playwright | E2E-PR `AC-20: print page slots follow the plate's types and confirm returns to the highlighted project print` | The slots and pre-filled grams match; after confirming, the project detail shows the new top row, highlighted, labelled with the plate name. |
| AC-21 | Unit (Api) | `SpoolEventsProjectLinkTests.Events_ResolveLiveProjectAndPlateNames` | The DTO has `projectId`, `plateId`, and `plateName`. |
| AC-21 | Playwright | E2E-PR `AC-21: spool history rows read "title :: plate", link to the plate with highlight, and have no undo` | The row text and the `href` (`/print-projects/<id>/plates/<plateId>?highlight=<printId>`); the row has the `event--project` class and no Undo/Redo button. |
| AC-22 | Playwright | E2E-PT `AC-22: tabs Projects and Prints; the URL carries ?tab=prints and survives reload` | "Projects" is selected by default; clicking "Prints" shows the table and sets the URL; a reload stays on the Prints tab. |
| AC-23 | Playwright | E2E-PT `AC-23: the Prints tab lists all prints newest first with links and status; empty state` | The order, the project and plate links, spools with grams, and active/undone status, including archived projects and plates; the empty state with no prints. |
| AC-24 | Unit (Api) | `Undo_*`, `Redo_*`, `Redo_RejectedByLifecycle_Returns400_NothingChanged` | Per-plate toggle; atomic rejection. |
| AC-24 | Playwright | E2E-PT `AC-24: undo and redo from the Prints tab; a rejected redo shows an error` | The row turns undone, the balance is restored, and the project and plate sections agree; redo reverses it; a rejected redo shows an error and leaves the print undone. |
| AC-25 | Playwright | E2E-PT `AC-25: prints of an archived project show no Undo/Redo` (Prints tab); E2E-P `AC-25: project detail and plate detail of an archived project show no Undo/Redo` | No controls on any of the three pages. |
| AC-26 | Playwright | E2E-PL `AC-26: an archived project's plate list offers no management or print actions; unarchiving restores them` | No Add plate, Rename, Archive/Unarchive, Delete, Edit types, Print, or drag handles; after unarchiving the project they return. |
| AC-27 | Infrastructure (real SQL) | `PrintProjectPlateRepositoryTests.DeleteFilamentType_ListedByArchivedPlate_IsRejected` | An `InvalidOperationException` containing "print project". |
| AC-27 | Playwright | E2E-I `AC-27: deleting a filament type used by an archived plate returns 409 and the type remains` | Status 409, the message contains "print project", and the type is still listed. |
| AC-28 | Unit (Core) | `EnsureDeletable_*` (all plates) | The project is deletable only when archived with no enabled print on any plate. |
| AC-28 | Infrastructure (real SQL) | `PrintProjectPlateRepositoryTests.DeleteProject_RemovesAllPlates` | The plates, prints, and events are removed. |
| AC-28 | Playwright | E2E-P `AC-28: a project with enabled prints on any plate cannot be deleted; after undoing all and archiving, delete removes everything` | The enabled print on a second plate blocks Delete; afterwards the project, plates, prints, and history rows are gone, and the balances are restored. |
| AC-29 | Playwright | E2E-PR `AC-29: the plate detail shows name, project link, types, and prints; ?highlight marks the print` | The content is correct; the `highlighted-print` row exists and is scrolled into view. |
| AC-30 | Playwright | E2E-PR `AC-30: /print-projects/<id>/print no longer shows a print page` | No `project-slot` or `confirm-print` element. |
| AC-31 | Unit (Core) | `EffectiveDate_*` across plates | As in step 28. |
| AC-31 | Playwright | E2E-P `AC-31: list order uses the newest enabled print across plates; undo falls back` | The seeded order; after undoing the newest print on the second plate, the project moves to its previous effective date. |
| AC-32 | Unit + Playwright | The rows above | Core tests cover plate naming, definition validation, the archived-plate and archived-project guards, the plate deletion guards, and ordering. `PlateMigrationTests` covers the migration mapping. The Playwright files cover every browser-observable criterion. Evidence is all suites green (commands below). |

**Notes on the matrix:**

- **Why the migration is verified in two layers.** The e2e stack migrates an empty database
  at API start, so Playwright cannot run the legacy-to-plate migration. The migration SQL is
  proven by `PlateMigrationTests` against real MariaDB. The Playwright AC-1/AC-2 tests prove
  that the UI renders data in exactly the migrated shape (plate ID equal to the project ID,
  name "Plate 1", prints linked to it). If a container runtime is unavailable for the
  infrastructure tests, that is reported as a gap. In that case I would run the migration
  manually against a copy of a legacy database.
- **Omitted layers.** No test layer is omitted for the user-visible criteria. There are no
  frontend unit tests because the web project has no unit test runner, and adding one is out
  of scope. Browser-observable web logic is covered by Playwright.

## Test Commands

~~~text
# Backend build and unit tests (Core and Api need no container)
dotnet build
dotnet test tests/Filament.Core.Tests
dotnet test tests/Filament.Api.Tests

# Real-SQL tests (podman/docker required)
dotnet test tests/Filament.Infrastructure.Tests

# Whole suite, as CI runs it
dotnet restore
dotnet build --no-restore --configuration Release
dotnet test --no-build --configuration Release --verbosity normal

# Migration generation (step 7) and review
dotnet ef migrations add AddProjectPlates --project src/Filament.Infrastructure --startup-project src/Filament.Api --output-dir Persistence/Migrations
dotnet ef migrations script 20261127093836_RestrictPrintProjectTypeFilamentTypeDelete AddProjectPlates --project src/Filament.Infrastructure --startup-project src/Filament.Api

# Frontend dependency, type check and build
npm --prefix web install
npm --prefix web run build

# E2E (starts the disposable stack; typecheck first)
npm --prefix e2e run typecheck
npm --prefix e2e run e2e
npm --prefix e2e run e2e -- print-project-plates.spec.ts
npm --prefix e2e run e2e -- print-project-prints-tab.spec.ts
~~~

## Out Of Scope

- Everything listed under "Out Of Scope" in `specification.md`: slot selection and the "other
  spools" dialogue behaviour, copying plates or moving them between projects, per-plate
  title/URL/description, filters and pagination on the Prints tab, dashboard and label changes.
- A database-level unique constraint on the plate name (see decision 2).
- A frontend unit test runner.
- Updating `doc/spec/*` (that belongs to the `document-change` stage after verification).
- Any change to `Opened`-event behaviour, `SpoolLifecycle`, or `SpoolRepository` logic beyond
  re-verifying that undone-print removal still works with plates.

## Risks And Rollback Notes

- **Migration on real data.** The backfill is plain SQL and is covered by
  `PlateMigrationTests`, but only against synthetic legacy data. Back up the production
  database before deploying, because the migration runs automatically at API start.
  `Down` is faithful only for single-plate projects (type lines from one plate are copied
  back to the project), so rollback after multi-plate data exists means restoring the backup.
- **Breaking API.** The SPA is the only known client (specification decision 10). The SPA and
  API must be deployed together.
- **Reorder interpretation (decision 6).** If the "plate they follow" reading is preferred,
  `ReorderPlates` and its tests change. The API and UI are unaffected.
- **Drag-and-drop flakiness in Playwright.** The keyboard path is the required evidence; the
  pointer test uses stepwise mouse moves and, if it proves flaky on CI, would be reported
  rather than silently dropped. The `@dnd-kit` sortable API is for the stable `core` +
  `sortable` packages, not the newer `@dnd-kit/react` rewrite.
- **Live label depends on one join per history load.** `GetPrintLinksAsync` is one query per
  `Events` call, at single-user scale.
- **Case-insensitive uniqueness is app-level.** Two concurrent adds from different browsers
  could both pass the check. This is accepted at single-user LAN scale.
- **Print page for archived plates/projects.** A deep link to an archived plate's print page
  shows a notice; the API remains the authority and returns 400.
- **Rollback of the code** is a plain revert of the pull request plus restoring the database
  backup, because the migration is not safely reversible with multi-plate data.
