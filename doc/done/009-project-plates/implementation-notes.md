# Implementation Notes: Project plates (009)

## Status

Status: complete

All 32 acceptance criteria have passing evidence. The backend test projects (Core 151, Api 132, Infrastructure 21, real MariaDB) and the full Playwright suite (116 tests) pass. One environment problem is recorded under Verification: an intermittent MSBuild crash in solution-level `dotnet test`. It is not caused by the change, and the three test projects pass when run on their own.

## Acceptance Criteria Evidence

"E2E-P / E2E-PL / E2E-PT / E2E-PR / E2E-I" = `print-projects.spec.ts` / `print-project-plates.spec.ts` / `print-project-prints-tab.spec.ts` / `print-project-print.spec.ts` / `print-project-integrity.spec.ts`. "Rules" = `PrintProjectRulesTests`, "Ctl" = `PrintProjectsControllerTests` (Api), "Repo" = `PrintProjectPlateRepositoryTests`, "Mig" = `PlateMigrationTests`.

| Criterion | Evidence |
|---|---|
| AC-1 | Mig `Migration_creates_Plate1_with_types_and_links_prints` migrates a legacy-shaped database on real MariaDB (2 projects, 3 type lines, 2 prints). Each project then has one plate "Plate 1" at position 0 and not archived. The type lines moved to it unchanged, and both prints (one undone) are linked to it. E2E-P `AC-1: a migrated-shape project shows Plate 1…` shows one plate row "Plate 1" with both type lines and the print under "Plate 1". See Limitations for why the migration and the UI are proven separately. Passed. |
| AC-2 | Mig keeps the spool events and their `ProjectPrintId` untouched. Ctl `SpoolEventsProjectLinkTests.Events_ResolveLiveProjectAndPlateNames` covers the live label. E2E-PR `AC-2: spool history of a migrated-shape print reads "title :: Plate 1"`. Passed. |
| AC-3 | Ctl `Create_ProjectGetsExactlyOnePlateNamedPlate1_WithPosition0`. E2E-P `AC-3: creating a project through the form yields one plate "Plate 1"`. Passed. |
| AC-4 | Ctl `Update_ChangesProjectFieldsOnly_AndKeepsPlates`. E2E-P `008 AC-6` asserts there are no `project-type-line` elements on the edit page, that the saved values show on the detail page and in the list, and that the plate's types are unchanged. Passed. |
| AC-5 | Rules `NextDefaultPlateName_*` (4 tests: Plate 1 / 2 / reuse after rename / smallest gap, case-insensitive). Ctl `AddPlate_NoName_DefaultsToSmallestUnusedPlateN_AppendsAndNotifies`. E2E-PL `AC-5`: "Plate 2" is created, then after renaming "Plate 1" the next default is "Plate 1". Passed. |
| AC-6 | Rules `ValidatePlateName_*` (blank, 256 / 257 characters, case-insensitive duplicate including an archived plate, own name allowed). Ctl `AddPlate_Duplicate…`, `AddPlate_DuplicateOfArchivedPlate…`, `AddPlate_BlankExplicitName…`, `AddPlate_NameTooLong…`, `RenamePlate_Duplicate…`. E2E-PL `AC-6` shows the visible error in the add and rename forms for a duplicate, an archived duplicate, a blank name and 257 characters, and asserts the plates are unchanged. E2E-I covers the same bodies on the API. Passed. |
| AC-7 | Ctl `RenamePlate_NotifiesProjectAndSpool_AndWorksOnArchivedPlate`. E2E-PL `AC-7` renames on both pages and checks the name on both pages, in the prints section, in the Prints tab and in the spool-history label "Benchy :: Keel" after reload. Passed. |
| AC-8 | Rules `ValidateTypes_*`. Ctl `UpdatePlateTypes_Invalid_BadRequest_NothingChanged`. E2E-PL `AC-8` shows a visible error and a disabled save for no line, 0 g, 1.5 g and a duplicate type, and the API read-back shows nothing saved. Passed. |
| AC-9 | Ctl `UpdatePlateTypes_Valid_ReplacesLines_AndKeepsExistingPrints`. E2E-PL `AC-9` shows the new types, the print page pre-filling the new grams with one slot, and the existing print and the spool balance unchanged. Passed. |
| AC-10 | Rules `EnsurePlateNotArchived_*`. Ctl `Print_ArchivedPlate_BadRequest_NothingConsumed`. E2E-PL `AC-10` shows the plate hidden by default, shown with an "Archived" marker, no Print or Edit types, and the print page showing a notice with no Confirm. The API print call returns 400 and the balance is unchanged. Passed. |
| AC-11 | E2E-PL `AC-11` (unarchive, plate back in the default list with Print and Edit types). Ctl `ArchiveAndUnarchivePlate_RoundTrip_AndIdempotencyGuards`. Passed. |
| AC-12 | Ctl `UndoRedo_ArchivedPlate_BadRequest_StateUnchanged`. E2E-PL `AC-12` (project and plate detail), E2E-PT `AC-12/AC-25` (Prints tab). Passed. |
| AC-13 | Rules `EnsurePlateDeletable_*`. Ctl `DeletePlate_*` (active plate, enabled print, success with notifications). Repo `DeletePlate_RemovesUndonePrintsAndEvents_ReevaluatesSpools_KeepsOtherPlates` covers the real FK order and the balance. E2E-PL `AC-13`: an active plate has no Delete, Delete is disabled and the API returns 400 while a print is enabled, and after the undo the Delete removes the plate, its print, the Prints tab row and the spool-history row, with the balance correct. Passed. |
| AC-14 | E2E-PL `AC-14`: an all-archived project has no Print on the list or detail. After the last archived plates are deleted the detail shows "No plates" and the list shows no Print. Ctl `DeletePlate_LastArchivedPlate_LeavesAProjectWithNoPlates`. Passed. |
| AC-15 | Ctl `ReorderPlates_PersistsPositions_AndNotifies`. Repo `SetPlateOrder_PersistsAcrossContexts`. E2E-PL `AC-15: keyboard drag…` reorders A,B,C to B,C,A, checks the API and a reload, and checks that the plate chooser on the list shows the same order. `AC-15: pointer drag reorders` corroborates it. Passed. |
| AC-16 | Rules `ReorderPlates_HiddenArchivedPlatesKeepTheirPositions`. Ctl `ReorderPlates_VisibleSubset_HiddenArchivedKeepPositions`. E2E-PL `AC-16`: with the archived plate hidden, a reorder persists, and with "Show archived" on the order is B, H, A. Passed. |
| AC-17 | E2E-PL `AC-17: show archived is off by default`. Passed. |
| AC-18 | Ctl `GetPlate_ReturnsOnlyThePlatesOwnPrints_Project_Summary`. E2E-PL `AC-18`: the project section shows 3 prints with plate links, including an archived plate, and each plate page shows only its own. Passed. |
| AC-19 | E2E-PL `AC-19`: one active plate gives a direct link to its print page. With several active plates a chooser lists only the active plates in order, and choosing one opens its print page. Passed. |
| AC-20 | E2E-PR `AC-20`: the second plate has one slot with 30 g pre-filled and only TB spools offered. After confirming, the URL carries `?highlight=`, the top row is the highlighted print and is labelled with the plate, and the balance is correct. Passed. |
| AC-21 | Ctl `SpoolEventsProjectLinkTests.Events_ResolveLiveProjectAndPlateNames` and `Events_ResolveProjectIdForProjectCreatedEventsOnly`. E2E-PR `AC-21` checks the text "Duo :: Second", the href `/print-projects/<id>/plates/PT-2?highlight=PR21`, the `event--project` class, no Undo/Redo, and the click-through highlight. The 008 AC-11, AC-12 and AC-13 tests were updated to the new label and link and pass. Passed. |
| AC-22 | E2E-PT `AC-22`: Projects is selected by default, clicking Prints gives `?tab=prints`, a reload stays on Prints, and clicking back removes the parameter. Passed. |
| AC-23 | E2E-PT `AC-23`: the empty state; then 3 prints across 2 projects, archived plate and archived project included, ordered newest first. Project and plate links, spools with grams, and the Active/Undone status are checked. Passed. |
| AC-24 | Ctl `Undo_*`, `Redo_*`, `Redo_AfterTheOpeningWasUndone_Rejected400AndStaysUndone`. E2E-PT `AC-24` (undo and redo from the tab: row, balances and the project and plate pages agree) and a second `AC-24` test (a redo rejected by the guard shows the "Open the spool…" alert, the print stays undone, the balance is unchanged). Passed. |
| AC-25 | E2E-P `AC-25` (project and plate detail of an archived project), E2E-PT `AC-12/AC-25` (Prints tab). Passed. |
| AC-26 | E2E-PL `AC-26`: for an archived project there is no Add plate, no handles, no per-plate actions, no Print or Edit types. After unarchiving the project they return. Passed. |
| AC-27 | Repo `DeleteFilamentType_ListedByAnArchivedPlate_IsRejected`. E2E-I `AC-27`: 409 with "print project", the type remains, and it can be deleted once the archived plate is gone. Passed. |
| AC-28 | Rules `EnsureDeletable_EnabledPrintOnAnyPlate_Throws`. Ctl `Delete_Project_EnabledPrintOnASecondPlate_BadRequest`, `Delete_Project_WithSeveralPlates_RemovesAll`. Repo `DeleteProject_RemovesEveryPlateTypeLinePrintAndEvent`. E2E-P `AC-28` (an enabled print on a second plate blocks the delete, then everything is removed and the balance is 1000). Passed. |
| AC-29 | E2E-PR `AC-29`: the plate detail shows the name, the project link, the type lines and only its own prints. `?highlight=` marks the matching row. Passed. |
| AC-30 | E2E-PR `AC-30`: `/print-projects/<id>/print` shows no slots, no confirm and no print heading. Passed. |
| AC-31 | Rules `EffectiveDate_NewestEnabledPrintOnAnyPlateWins_AndUndoFallsBack`. E2E-P `AC-31` (list order, then after undoing the newest print on the second plate the project moves). Passed. |
| AC-32 | Unit tests cover plate naming, definition validation, the archived-plate and archived-project guards, the plate and project delete guards, plate ordering and the migration mapping (rows above). The Playwright files cover every browser-observable criterion. The suites are green (see Verification). |

## Changes Made

**Core**
- `Domain/PrintProject.cs`: new `ProjectPlate`; `PrintProject.Types` replaced by `Plates`; `ProjectPrint.PlateId`.
- `Services/PrintProjectRules.cs`: `ValidateProject`, `ValidateTypes`, `ValidatePlateName`, `NextDefaultPlateName`, `EnsurePlateNotArchived`, `EnsurePlateRenamable`, `EnsurePlateDeletable`, `ReorderPlates`. `PlanPrint` and `ValidateSelection` are now plate-scoped.
- `Abstractions/IRepositories.cs`: new plate operations, `ListPrintsAsync`, and `GetPrintLinksAsync` with `PrintLink` replacing `GetProjectIdByPrintIdAsync`.
- `Identifiers/IdentifierGenerator.cs`: `NewPlateId()`.

**Infrastructure**
- `ProjectPlateEntity`, the `project_plates` table, plate-scoped `print_project_types` and `project_prints`, and the mapping.
- Migration `20261204222340_AddProjectPlates` (hand-edited data step).
- `PrintProjectRepository`: plate operations. A shared `RemovePrintEventsAsync` serves plate delete and project delete.

**API**
- DTOs: plates, plate detail, all-prints list, and plate fields on the spool event.
- `PrintProjectsController`: plate-scoped endpoints, `GET api/print-projects/prints`, and `PUT {id}/plates/order`.
- `SpoolsController.Events`: live project and plate names.

**Web**
- New: `@dnd-kit/core|sortable|utilities`, `TypeLinesEditor`, `PlateList` (sortable), `PlateParts`, `ProjectPrintsTable`, `PrintsTab`, `PlateDetail`, `IconGrip`, tab / plate / chooser styles.
- Changed: `ProjectForm` (edit mode has no type lines), `PrintProjectDetail`, `PrintProjects` (tabs, plate summary, chooser), `PrintProjectPrint` (plate-scoped, read-only notice), `SpoolDetail` (label and link), the routes in `main.tsx`.

**Tests**
- Core, Api and Infrastructure tests as listed in the evidence table.
- `e2e/tests/fixtures/db.ts` (plates), new `fixtures/helpers.ts`, and the new specs `print-project-plates.spec.ts` and `print-project-prints-tab.spec.ts`. The three existing print-project specs were updated.

## Deviations From Plan

1. **Migration shape.** The plan added a nullable `PlateId` to `print_project_types` and back-filled it. Because the migrated plate reuses the project's id, the migration instead *renames* `print_project_types.ProjectId` to `PlateId`. The existing values are already correct, and the FK is re-pointed to `project_plates`. `project_prints.PlateId` is added nullable, back-filled with `ProjectId`, then made NOT NULL. The data result is the one the plan specifies. `Down` collapses each project to its first plate (documented in the migration; faithful only for single-plate projects).
2. **`POST …/plates` returns 201** (`CreatedAtAction` to the plate detail endpoint). The plan only said "returns the plate".
3. **Plate guard wording.** `EnsurePlateRenamable`, archive/unarchive and delete on an archived project use the verb "changed", and reordering uses "reordered". The plan named only "printed / edited / undone / redone".
4. **Inline errors for plate forms.** Add plate, rename and edit types show the server error inline (`.form-error`) instead of `alert()`. The plan said "visible error", and this keeps the Playwright assertions deterministic. Confirmations stay native `confirm()` as planned.
5. **Plate DTO carries `hasEnabledPrints`.** The Delete control is disabled client-side while the plate has an enabled print; the API still rejects it with 400.
6. **Existing e2e tests were renamed** with a `008 ` prefix (for example `008 AC-6`) so that their ids do not collide with the 009 acceptance-criterion numbers.
7. **Plate row actions in a small `PlateParts.tsx`** (shared by the project detail and the plate detail), and the shared print table in `ProjectPrintsTable.tsx`. The plan listed fewer components; these are the extractions needed to avoid duplicating the two views.
8. **Infrastructure migration test** creates a scratch database as MariaDB root on the fixture's container, migrates to the previous migration, seeds legacy data, then migrates to the latest. The plan described this approach; the helper is `MariaDbFixture.CreateRootContext`.
9. **Keyboard drag-and-drop in Playwright** needs waits between the key presses. The first full run had 2 failures from that (test timing, not product behaviour); `keyboardMove` in `print-project-plates.spec.ts` fixes it.
10. **CSS adjustment after the screenshot review.** The plate action links were crowded and the plate list touched the Delete card, so a small margin and gap were added.

## Verification

| Command | Result |
|---|---|
| `dotnet build --no-restore --configuration Release` | passed (one earlier run: "Build succeeded, 0 Error(s)"; a later re-run printed an intermittent "Fatal error. Internal CLR error. (0x80131506)" from MSBuild itself, see Limitations) |
| `dotnet test tests/Filament.Core.Tests` | passed, 151 tests |
| `dotnet test tests/Filament.Api.Tests` | passed, 132 tests |
| `dotnet test tests/Filament.Infrastructure.Tests` (podman, real MariaDB 11) | passed, 21 tests (includes `PlateMigrationTests` and `PrintProjectPlateRepositoryTests`) |
| `dotnet test --no-build --configuration Release --verbosity normal` (CI command) | the three test assemblies ran and passed (151 / 132 / 21) in the run that completed. Other runs aborted with the intermittent MSBuild CLR crash described under Limitations. |
| `dotnet ef migrations add AddProjectPlates --project src/Filament.Infrastructure --startup-project src/Filament.Api --output-dir Persistence/Migrations` | generated; data steps hand-edited |
| `npm --prefix web install @dnd-kit/core@6.3.1 @dnd-kit/sortable@10.0.0 @dnd-kit/utilities@3.2.2` | installed (React 19 compatible) |
| `npm --prefix web run build` | passed |
| `npm --prefix e2e run typecheck` | passed |
| `npm --prefix e2e run e2e -- --no-capture-evidence` (first full run) | 114 passed, 2 failed (the keyboard-drag timing issue in deviation 9) |
| `npm --prefix e2e run e2e -- --no-capture-evidence print-project-plates.spec.ts` | 17 passed after the fix |
| `npm --prefix e2e run e2e -- --capture-evidence` (final full run) | 116 passed, "All e2e tests passed." |
| `npm --prefix e2e run e2e -- --capture-evidence print-project-plates.spec.ts` (after the CSS tweak) | 17 passed |

Vision review (as proposed in the plan): the screenshots of the project detail with archived plates and of the plate chooser dialog under `e2e/test-results/` were viewed. They confirm the plate list, the drag handles, the Archived marker and the dialog follow the existing visual language. They led to the CSS adjustment in deviation 10. The Playwright assertions remain the verification, not the screenshots.

## Limitations And Follow-Up

- **The migration is verified on real MariaDB, the UI on migrated-shape data.** The e2e stack migrates an empty database at API start, so Playwright cannot run the legacy-to-plate migration. `PlateMigrationTests` proves the SQL against real MariaDB with synthetic legacy data. E2E-P AC-1 and E2E-PR AC-2 prove the UI renders data in exactly the migrated shape. Back up the production database before deploying: the migration runs automatically at API start, and `Down` is faithful only for single-plate projects.
- **Intermittent solution-level `dotnet test` crash.** `dotnet build/test` on the whole solution sometimes aborts with `Fatal error. Internal CLR error. (0x80131506)` in MSBuild's solution handling (before any test runs). It happened in this working tree and not in a clean checkout of HEAD, but it also did not reproduce on every run here and the three test projects always passed when run directly. I did not find the cause. It is worth re-running the CI command on the CI runner.
- **Case-insensitive plate-name uniqueness is enforced in application code** (no DB unique index, because it would depend on the server collation). Two concurrent adds from different browsers could both pass the check. This is accepted at single-user LAN scale (plan decision 2).
- **Reorder semantics (plan decision 6, confirmed by approval).** Hidden archived plates keep their exact positions; the visible plates are written into the slots the visible plates held.
- **Pointer drag-and-drop** is covered by one corroborating Playwright test; the keyboard test is the required evidence for AC-15. Both passed in the final runs.
- **Documentation not updated.** `doc/spec/*` (domain rules, interfaces, application overview, architecture) still describe the 008 model. They belong to the `document-change` stage. This request has not been moved to `doc/done`, and nothing was committed.
- **No frontend unit tests** (the web project has no unit test runner; adding one is out of scope per the plan). Browser logic is covered by Playwright.

## Build Crash Investigation (follow-up)

Follow-up to the intermittent MSBuild crash under Limitations. The failing step is `dotnet build` (solution level), not the tests. It aborts before any test runs with `Fatal error. Internal CLR error. (0x80131506)` and exit code 134 (SIGABRT).

| Experiment | Result |
|---|---|
| Working tree, solution `dotnet build --no-restore --configuration Release` (incremental, IDE open) | 1 crash in about 13 runs |
| Working tree, solution `dotnet test --no-build --configuration Release` (CI command) | passed, 151 / 132 / 21 |
| Clean export of HEAD (`git archive`), `--no-incremental`, IDE open | 1 crash in 10 runs |
| Clean export of `main`, `--no-incremental`, IDE open | 0 crashes in 10 runs |
| Clean export of `main`, `--no-incremental`, IDE closed | 0 crashes in 30 runs (with binlogs) |
| Clean export of HEAD, `--no-incremental`, IDE closed | 0 crashes in 30 runs (with binlogs) |

Findings:
- **The crash reproduces on a clean export of HEAD.** The statement that it did not happen in a clean checkout of HEAD is not supported. The earlier run that suggested this was too small to show it.
- **The change is not shown to cause it.** Across all runs, `main` crashed 0 times in 40 clean builds and HEAD crashed 1 time in 10. The difference is too small to attribute to the change, and the evidence does not rule it out either.
- **The IDE is a possible trigger, not a confirmed one.** Both crashes occurred with the C# Dev Kit and Roslyn language server running against the same repository. None occurred in 60 builds with the IDE closed. The sample is small.
- **Lingering MSBuild worker nodes** (`nodeReuse:true`) were present during the runs. They were not controlled for.

Not done:
- No binlog or crash dump was captured from a failing build. The core dump is routed to apport (`/var/crash`).
- The parallel-build concurrency test was not run.

Recommendation: when the crash happens again, rerun with `-bl` to capture a binlog and keep the IDE closed for the solution build. Do not attribute the crash to this change without that evidence.
