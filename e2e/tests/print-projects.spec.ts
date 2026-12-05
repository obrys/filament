import { test, expect, type Page } from '@playwright/test'
import {
  resetInventory, seedSpool, seedType, seedPrintProject, seedProjectPrint,
  type SeedEvent,
} from './fixtures/db'

// Every test starts from — and leaves — a clean database so the spec is self-isolating.
test.beforeEach(async () => {
  await resetInventory()
})
test.afterEach(async () => {
  await resetInventory()
})

// UTC noon `n` days before today — safely mid-day, no UTC-day boundary ambiguity.
function ago(n: number): Date {
  const d = new Date()
  d.setUTCHours(12, 0, 0, 0)
  d.setUTCDate(d.getUTCDate() - n)
  return d
}

const ev = (part: { kind: SeedEvent['kind']; deltaGrams: number; ago: number }): SeedEvent => ({
  kind: part.kind,
  deltaGrams: part.deltaGrams,
  occurredAt: ago(part.ago),
})

// Auto-accept native confirm() dialogues (archive/unarchive/delete). Idempotent: a second
// handler on the same page would throw "dialog already handled" when a confirm appears.
const dialogAccepting = new WeakSet<Page>()
function acceptDialogs(page: Page) {
  if (dialogAccepting.has(page)) return
  dialogAccepting.add(page)
  page.on('dialog', d => d.accept())
}

// The list page, gated on the table (or the empty state) being rendered.
async function openList(page: Page) {
  await page.goto('/print-projects')
  await expect(page.getByRole('heading', { name: 'Print projects' })).toBeVisible()
  await expect(page.locator('.card--flush, .empty-state').first()).toBeVisible()
}

// The project-title cells in list order.
const titles = (page: Page) => page.locator('tbody tr .project-title').allInnerTexts()

// Polling list-order assertion: `resolves` on a locator promise is only awaited once, so wrap
// the query in toPass() to re-run it on every retry.
const expectTitles = (page: Page, want: string[]) =>
  expect(async () => { expect(await titles(page)).toEqual(want) }).toPass()

// Project title cells in the list (for per-row actions).
function row(page: Page, title: string) {
  return page.locator('tbody tr', { hasText: title })
}

// The project's prints table on the detail page.
function printRow(page: Page, spoolId: string) {
  return page.locator('.card--flush tbody tr', { has: page.locator(`.id-pill:has-text("${spoolId}")`) })
}

// The project form on the list or detail page.
function form(page: Page) {
  return page.getByTestId('project-form')
}

// Fill the form's first (default) type line and submit; returns nothing — callers assert.
async function createViaForm(page: Page, opts: {
  title: string
  description?: string
  url?: string
  types: string[] // type ids, in line order (first line prefilled, rest added)
  grams?: number[]
}) {
  await page.getByRole('button', { name: 'New project' }).click()
  const f = form(page)
  await f.getByLabel('Title', { exact: true }).fill(opts.title)
  if (opts.description) await f.getByLabel('Description', { exact: true }).fill(opts.description)
  if (opts.url) await f.getByLabel('URL', { exact: true }).fill(opts.url)
  for (let i = 0; i < opts.types.length; i++) {
    if (i > 0) await page.getByRole('button', { name: 'Add type' }).click()
    const line = f.locator('[data-testid="project-type-line"]').nth(i)
    await line.getByLabel('Filament type').selectOption(opts.types[i])
    const grams = opts.grams?.[i] ?? 100
    await line.locator('input[type="number"]').fill(String(grams))
  }
  await f.getByRole('button', { name: 'Create' }).click()
}

// 008 AC-1 — the "Print projects" nav item sits after "Spools"; the list opens to its empty state.
test('008 AC-1: Print projects nav item after Spools, empty list state', async ({ page }) => {
  await page.goto('/print-projects')
  const names = await page.locator('nav a').allInnerTexts()
  expect(names).toContain('Print projects')
  expect(names.indexOf('Print projects')).toBe(names.indexOf('Spools') + 1)

  await openList(page)
  await expect(page.locator('.empty-state strong')).toHaveText('No print projects here')
  await expect(page.locator('tbody tr')).toHaveCount(0)
})

// 008 AC-2 — create through the list form; empty title and a missing type line are rejected visibly
// without a request being accepted.
test('008 AC-2: create via the form; empty title and no type line are rejected visibly', async ({ page }) => {
  await seedType({ id: 'TA2', brand: 'BrandA', material: 'PLA', type: 'Basic', color: 'Red' })
  await seedType({ id: 'TB2', brand: 'BrandB', material: 'PETG', type: 'Basic', color: 'Blue' })

  // Empty title: the error is visible and the submit is blocked.
  await page.goto('/print-projects')
  await page.getByRole('button', { name: 'New project' }).click()
  const f = form(page)
  await f.getByLabel('Filament type').selectOption('TA2')
  await f.locator('input[type="number"]').fill('100')
  await expect(f.locator('.form-error')).toHaveText('Title is required.')
  await expect(f.getByRole('button', { name: 'Create' })).toBeDisabled()

  // A form with no type line: remove the single line, the error appears, submit blocked.
  await f.getByLabel('Title', { exact: true }).fill('Temp')
  await f.locator('[data-testid="project-type-line"]').getByRole('button', { name: 'Remove line' }).click()
  await expect(f.locator('.form-error')).toHaveText('Add at least one filament type.')
  await expect(f.getByRole('button', { name: 'Create' })).toBeDisabled()
  await expect(page.locator('tbody tr')).toHaveCount(0)

  // Close the (toggling) form, then do a valid create: it lands the row with the title.
  await page.getByRole('button', { name: 'Close' }).click()
  await createViaForm(page, {
    title: 'Benchy v3',
    description: 'The classic test model',
    url: 'https://example.com/benchy',
    types: ['TA2', 'TB2'],
    grams: [100, 50],
  })
  const r = row(page, 'Benchy v3')
  await expect(r).toBeVisible()
  await expect(r.locator('.project-title')).toHaveText('Benchy v3')
})

// 008 AC-3 — archiving via its confirmation dialogue removes the project from the default list; the
// "Show archived" toggle brings it back with an archived marker.
test('008 AC-3: archive hides the project by default, shows it archived via the toggle', async ({ page }) => {
  await seedType({ id: 'TA3' })
  await seedPrintProject({ id: 'PP3', title: 'Archive me', createdAt: ago(1), types: [{ typeId: 'TA3', grams: 100 }] })

  await openList(page)
  await expect(row(page, 'Archive me')).toBeVisible()

  acceptDialogs(page)
  await row(page, 'Archive me').getByRole('button', { name: 'Archive' }).click()
  await expect(row(page, 'Archive me')).not.toBeVisible()

  await page.getByLabel('Show archived').check()
  const archivedRow = row(page, 'Archive me')
  await expect(archivedRow).toBeVisible()
  await expect(archivedRow).toContainText('Archived')
})

// 008 AC-4 — newest effective date first; ties by title A–Z; undoing a project's newest print moves it
// back to its creation-date position.
test('008 AC-4: effective-date order with title tie-break; undo falls back to creation date', async ({ page }) => {
  await seedType({ id: 'TA4' })
  await seedSpool({
    id: 'SB4', typeId: 'TA4', initialNetGrams: 1000, createdAt: ago(20),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 20 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 20 })],
  })
  await seedSpool({
    id: 'SA4', typeId: 'TA4', initialNetGrams: 1000, createdAt: ago(14),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 14 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 14 })],
  })

  // Effective dates: PC 1d (created), PB 2d (print), Alpha/Beta 5d (created, tied), PA 12d (print).
  await seedPrintProject({ id: 'PC', title: 'PC', createdAt: ago(1), types: [{ typeId: 'TA4', grams: 100 }] })
  await seedPrintProject({ id: 'PB', title: 'PB', createdAt: ago(20), types: [{ typeId: 'TA4', grams: 100 }] })
  await seedProjectPrint({ projectId: 'PB', printId: 'PRB1', spoolId: 'SB4', grams: 100, occurredAt: ago(2) })
  await seedPrintProject({ id: 'PA', title: 'PA', createdAt: ago(10), types: [{ typeId: 'TA4', grams: 100 }] })
  await seedProjectPrint({ projectId: 'PA', printId: 'PRA1', spoolId: 'SA4', grams: 50, occurredAt: ago(12) })
  await seedPrintProject({ id: 'PAlpha', title: 'Alpha', createdAt: ago(5), types: [{ typeId: 'TA4', grams: 100 }] })
  await seedPrintProject({ id: 'PBeta', title: 'Beta', createdAt: ago(5), types: [{ typeId: 'TA4', grams: 100 }] })

  await openList(page)
  await expectTitles(page, ['PC', 'PB', 'Alpha', 'Beta', 'PA'])

  // Undo PB's only print: its effective date falls back to its creation (20 days ago) -> last.
  await page.goto('/print-projects/PB')
  await printRow(page, 'SB4').getByRole('button', { name: 'Undo', exact: true }).click()
  await expect(printRow(page, 'SB4').getByRole('button', { name: 'Redo', exact: true })).toBeVisible()

  await openList(page)
  await expectTitles(page, ['PC', 'Alpha', 'Beta', 'PA', 'PB'])
})

// 008 AC-5 — the detail page shows the title, description, URL as a clickable external link, the
// defined types with grams, and the project prints section.
test('008 AC-5: detail shows title, description, external URL link, plate types with grams, prints section', async ({ page }) => {
  await seedType({ id: 'TA5', brand: 'BrandA', material: 'PLA', type: 'Basic', color: 'Red' })
  await seedType({ id: 'TB5', brand: 'BrandB', material: 'PETG', type: 'Basic', color: 'Blue' })
  await seedSpool({
    id: 'S5', typeId: 'TA5', initialNetGrams: 1000, createdAt: ago(10),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 10 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 10 })],
  })
  await seedPrintProject({
    id: 'PP5', title: 'Benchy v3', description: 'A description line', url: 'https://example.com/benchy',
    createdAt: ago(3), types: [{ typeId: 'TA5', grams: 120 }, { typeId: 'TB5', grams: 80 }],
  })
  await seedProjectPrint({ projectId: 'PP5', printId: 'PR5', spoolId: 'S5', grams: 120, occurredAt: ago(1) })

  await page.goto('/print-projects/PP5')
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Benchy v3')
  await expect(page.locator('.project-description')).toHaveText('A description line')

  const url = page.getByRole('link', { name: 'https://example.com/benchy' })
  await expect(url).toHaveAttribute('href', 'https://example.com/benchy')
  await expect(url).toHaveAttribute('target', '_blank')

  // The defined types are shown on the project's plate (a project has plates since 009).
  const plate = page.getByTestId('plate-row')
  await expect(plate).toContainText('120 g')
  await expect(plate).toContainText('80 g')
  await expect(plate).toContainText('BrandA')
  await expect(page.getByRole('heading', { name: 'Project prints' })).toBeVisible()
  await expect(printRow(page, 'S5')).toContainText('120')
})

// 008 AC-6 (009 AC-4) — the edit page changes title, description and URL only; it has no type
// lines. The saved values persist, the plate's types and the existing print stay unchanged.
test('008 AC-6: edit persists, reflects in list and detail, plate and prints unchanged', async ({ page }) => {
  await seedType({ id: 'TA6', brand: 'BrandA', material: 'PLA', type: 'Basic', color: 'Red' })
  await seedSpool({
    id: 'S6', typeId: 'TA6', initialNetGrams: 1000, createdAt: ago(10),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 10 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 10 })],
  })
  await seedPrintProject({
    id: 'PP6', title: 'Before edit', url: 'https://example.com/old',
    createdAt: ago(5), types: [{ typeId: 'TA6', grams: 100 }],
  })
  await seedProjectPrint({ projectId: 'PP6', printId: 'PR6', spoolId: 'S6', grams: 100, occurredAt: ago(1) })

  await page.goto('/print-projects/PP6')
  await page.locator('.project-hero').getByRole('button', { name: 'Edit' }).click()
  const f = form(page)
  // 009 AC-4: no type-line fields on the project edit page.
  await expect(f.getByLabel('Title', { exact: true })).toBeVisible()
  await expect(f.getByLabel('Description', { exact: true })).toBeVisible()
  await expect(f.getByLabel('URL', { exact: true })).toBeVisible()
  await expect(f.locator('[data-testid="project-type-line"]')).toHaveCount(0)
  await f.getByLabel('Title', { exact: true }).fill('After edit')
  await f.getByLabel('Description', { exact: true }).fill('New description')
  await f.getByLabel('URL', { exact: true }).fill('https://example.com/new')
  await f.getByRole('button', { name: 'Save changes' }).click()

  // The detail page only reloads once the save has committed — gate on it before reading the API.
  await expect(page.getByRole('heading', { level: 1 })).toContainText('After edit')
  await expect(page.locator('.project-description')).toHaveText('New description')
  await expect(page.getByRole('link', { name: 'https://example.com/new' })).toBeVisible()

  // The API is the source of truth for what was persisted.
  const res = await page.request.get('/api/print-projects/PP6')
  expect(res.ok()).toBeTruthy()
  const body = (await res.json()) as {
    title: string; description: string | null; url: string | null
    plates: { name: string; types: { filamentTypeId: string; grams: number }[] }[]
  }
  expect(body.title).toBe('After edit')
  expect(body.description).toBe('New description')
  expect(body.url).toBe('https://example.com/new')
  expect(body.plates).toHaveLength(1)
  expect(body.plates[0].types.map(t => `${t.filamentTypeId}:${t.grams}`)).toEqual(['TA6:100'])

  // The pre-existing print kept its recorded spool and grams.
  await expect(printRow(page, 'S6')).toContainText('100')

  // The list row reflects the new title.
  await openList(page)
  await expect(row(page, 'After edit')).toBeVisible()
  await expect(page.locator('tbody tr', { hasText: 'Before edit' })).toHaveCount(0)
})

// 008 AC-14 — archiving hides Print/Edit/undo actions and drops the project from the default list
// (it appears via the toggle, sorted by its archived date); unarchiving restores the actions.
test('008 AC-14: archive hides actions and re-sorts by archived date; unarchive restores', async ({ page }) => {
  await seedType({ id: 'TA14' })
  await seedSpool({
    id: 'S14', typeId: 'TA14', initialNetGrams: 1000, createdAt: ago(30),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 30 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 30 })],
  })
  // Two projects: PP14 was created long ago but archived most recently; PP14B is recent.
  await seedPrintProject({
    id: 'PP14', title: 'Older', createdAt: ago(30), types: [{ typeId: 'TA14', grams: 100 }],
  })
  await seedProjectPrint({ projectId: 'PP14', printId: 'PR14', spoolId: 'S14', grams: 100, occurredAt: ago(10) })
  await seedPrintProject({ id: 'PP14B', title: 'Recent', createdAt: ago(1), types: [{ typeId: 'TA14', grams: 100 }] })

  await page.goto('/print-projects/PP14')
  await expect(page.getByRole('link', { name: 'Print', exact: true })).toBeVisible()
  await expect(page.locator('.project-hero').getByRole('button', { name: 'Edit' })).toBeVisible()
  await expect(printRow(page, 'S14').getByRole('button', { name: 'Undo', exact: true })).toBeVisible()

  acceptDialogs(page)
  await page.locator('.project-hero').getByRole('button', { name: 'Archive' }).click()

  // Actions are gone on the detail page; only unarchive (and delete) remain.
  await expect(page.getByRole('link', { name: 'Print', exact: true })).not.toBeVisible()
  await expect(page.locator('.project-hero').getByRole('button', { name: 'Edit' })).not.toBeVisible()
  await expect(page.getByRole('button', { name: 'Undo', exact: true })).not.toBeVisible()
  await expect(page.getByRole('button', { name: 'Unarchive' })).toBeVisible()

  // Default list: gone; with the toggle: present, and — sorted by archived date — before "Recent".
  await openList(page)
  await expect(page.locator('tbody tr', { hasText: 'Older' })).toHaveCount(0)
  await expect(page.locator('tbody tr', { hasText: 'Recent' })).toBeVisible()
  await page.getByLabel('Show archived').check()
  await expectTitles(page, ['Older', 'Recent'])

  // Unarchive restores the actions. (The dialog handler registered above persists across the
  // navigation — registering a second one would throw "already handled" on the confirm.)
  await page.goto('/print-projects/PP14')
  await page.getByRole('button', { name: 'Unarchive' }).click()
  await expect(page.getByRole('link', { name: 'Print', exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Edit' })).toBeVisible()
  await expect(printRow(page, 'S14').getByRole('button', { name: 'Undo', exact: true })).toBeVisible()
})

// 008 AC-15 — delete is available only for archived projects with no enabled prints; after the
// confirmation the project, all its prints and the linked spool rows are gone, balances restored.
test('008 AC-15: delete only for archived without enabled prints; cascade keeps balances consistent', async ({ page }) => {
  await seedType({ id: 'TA15' })
  await seedSpool({
    id: 'S15', typeId: 'TA15', initialNetGrams: 1000, createdAt: ago(10),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 10 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 10 })],
  })
  await seedPrintProject({ id: 'PP15', title: 'Doomed', createdAt: ago(5), types: [{ typeId: 'TA15', grams: 100 }] })
  await seedProjectPrint({ projectId: 'PP15', printId: 'PR15', spoolId: 'S15', grams: 100, occurredAt: ago(1) })

  // Not archived: the delete control is locked with an explanation.
  await page.goto('/print-projects/PP15')
  const del = page.getByTestId('delete-project')
  await expect(del).toBeDisabled()
  await expect(del).toHaveAttribute('title', 'A project can be deleted only when it is archived and has no active prints.')

  // Undo the print first (undo is hidden on archived projects); not archived, so still locked.
  await printRow(page, 'S15').getByRole('button', { name: 'Undo', exact: true }).click()
  await expect(del).toBeDisabled()

  // Archived with no enabled prints: delete unlocks.
  acceptDialogs(page)
  await page.locator('.project-hero').getByRole('button', { name: 'Archive' }).click()
  await expect(del).toBeEnabled()

  await del.click()
  await expect(page).toHaveURL(/\/print-projects(\?.*)?$/)

  // The project is gone, the spool's linked history row with it, and the balance is back to 1000 g.
  const res = await page.request.get('/api/print-projects/PP15')
  expect(res.status()).toBe(404)
  const spool = (await (await page.request.get('/api/spools/S15')).json()) as { remainingGrams: number }
  expect(spool.remainingGrams).toBe(1000)
  const events = (await (await page.request.get('/api/spools/S15/events')).json()) as { kind: string; projectPrintId: string | null }[]
  expect(events.map(e => e.kind).sort()).toEqual(['Created', 'Opened'])
  expect(events.every(e => e.projectPrintId === null)).toBeTruthy()
})

// 008 AC-17 — a project created in one browser context appears in a second context's list without a
// manual reload (change stream).
test('008 AC-17: a create in one context appears in another without reload', async ({ browser }) => {
  await seedType({ id: 'TA17', brand: 'BrandA', material: 'PLA', type: 'Basic', color: 'Red' })
  const a = await browser.newContext()
  const b = await browser.newContext()
  const pa = await a.newPage()
  const pb = await b.newPage()
  try {
    await openList(pb)
    await expect(pb.locator('tbody tr')).toHaveCount(0)

    await pa.goto('/print-projects')
    await createViaForm(pa, { title: 'From context A', types: ['TA17'], grams: [100] })
    await expect(pa.locator('tbody tr', { hasText: 'From context A' })).toBeVisible()

    // Context B picks it up via the change stream — no reload.
    await expect(pb.locator('tbody tr', { hasText: 'From context A' })).toBeVisible({ timeout: 15000 })
  } finally {
    await a.close()
    await b.close()
  }
})

// ===================================================================================
// 009 — project plates
// ===================================================================================

const plateRows = (page: Page) => page.getByTestId('plate-row')

// 009 AC-1 — a project in exactly the shape the migration produces (one plate "Plate 1" holding the
// former type lines, plate id = project id, its prints linked to it) renders as one plate with
// both type lines and the print under "Plate 1". (The migration SQL itself is proven against a real
// MariaDB by PlateMigrationTests; the e2e stack migrates an empty database.)
test('AC-1: a migrated-shape project shows Plate 1 with its two type lines and the print under Plate 1', async ({ page }) => {
  await seedType({ id: 'TA', brand: 'BrandA', material: 'PLA', type: 'Basic', color: 'Red' })
  await seedType({ id: 'TB', brand: 'BrandB', material: 'PETG', type: 'Basic', color: 'Blue' })
  await seedSpool({
    id: 'S1', typeId: 'TA', initialNetGrams: 1000, createdAt: ago(10),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 10 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 10 })],
  })
  await seedPrintProject({
    id: 'PPM', title: 'Legacy', createdAt: ago(5),
    types: [{ typeId: 'TA', grams: 120 }, { typeId: 'TB', grams: 80 }],
  })
  await seedProjectPrint({ projectId: 'PPM', printId: 'PRM', spoolId: 'S1', grams: 120, occurredAt: ago(1) })

  await page.goto('/print-projects/PPM')
  await expect(plateRows(page)).toHaveCount(1)
  const plate = plateRows(page).first()
  await expect(plate.getByTestId('plate-name')).toHaveText('Plate 1')
  await expect(plate.getByTestId('plate-type')).toHaveCount(2)
  await expect(plate).toContainText('120 g')
  await expect(plate).toContainText('80 g')
  await expect(printRow(page, 'S1').locator('.plate-link')).toHaveText('Plate 1')
})

// 009 AC-3 — creating a project through the form yields exactly one plate "Plate 1" with the type line.
test('AC-3: creating a project through the form yields one plate "Plate 1"', async ({ page }) => {
  await seedType({ id: 'TA3N', brand: 'BrandA', material: 'PLA', type: 'Basic', color: 'Red' })
  await page.goto('/print-projects')
  await createViaForm(page, { title: 'Fresh', types: ['TA3N'], grams: [77] })
  await expect(row(page, 'Fresh')).toBeVisible()
  await row(page, 'Fresh').locator('.project-title').click()

  await expect(plateRows(page)).toHaveCount(1)
  await expect(plateRows(page).first().getByTestId('plate-name')).toHaveText('Plate 1')
  await expect(plateRows(page).first().getByTestId('plate-type')).toHaveCount(1)
  await expect(plateRows(page).first()).toContainText('77 g')
})

// 009 AC-25 — the prints of an archived project show no Undo/Redo on the project detail or the
// plate detail page (the Prints tab is covered in the prints-tab spec).
test('AC-25: project detail and plate detail of an archived project show no Undo/Redo', async ({ page }) => {
  await seedType({ id: 'TA25' })
  await seedSpool({
    id: 'S25', typeId: 'TA25', initialNetGrams: 1000, createdAt: ago(10),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 10 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 10 })],
  })
  await seedPrintProject({
    id: 'PP25', title: 'Frozen', archived: true, archivedAt: ago(1), createdAt: ago(8),
    types: [{ typeId: 'TA25', grams: 100 }],
  })
  await seedProjectPrint({ projectId: 'PP25', printId: 'PR25A', spoolId: 'S25', grams: 100, occurredAt: ago(3) })
  await seedProjectPrint({ projectId: 'PP25', printId: 'PR25B', spoolId: 'S25', grams: 10, occurredAt: ago(2), disabled: true })

  for (const url of ['/print-projects/PP25', '/print-projects/PP25/plates/PP25']) {
    await page.goto(url)
    await expect(page.getByTestId('print-row')).toHaveCount(2)
    await expect(page.getByRole('button', { name: 'Undo', exact: true })).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'Redo', exact: true })).toHaveCount(0)
  }
})

// 009 AC-28 — a project with an enabled print on ANY plate cannot be deleted; once all prints on all
// plates are undone and the project is archived, deleting removes the project, its plates and prints
// and the spool balances are consistent.
test('AC-28: a project with enabled prints on any plate cannot be deleted; after undoing all, delete removes everything', async ({ page }) => {
  await seedType({ id: 'TA28' })
  await seedSpool({
    id: 'S28', typeId: 'TA28', initialNetGrams: 1000, createdAt: ago(10),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 10 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 10 })],
  })
  await seedPrintProject({
    id: 'PP28', title: 'Two plates', createdAt: ago(8),
    plates: [
      { id: 'PP28-A', name: 'Plate 1', types: [{ typeId: 'TA28', grams: 100 }] },
      { id: 'PP28-B', name: 'Plate 2', types: [{ typeId: 'TA28', grams: 40 }] },
    ],
  })
  await seedProjectPrint({ projectId: 'PP28', plateId: 'PP28-A', printId: 'PR28A', spoolId: 'S28', grams: 100, occurredAt: ago(3) })
  await seedProjectPrint({ projectId: 'PP28', plateId: 'PP28-B', printId: 'PR28B', spoolId: 'S28', grams: 40, occurredAt: ago(2) })

  acceptDialogs(page)
  await page.goto('/print-projects/PP28')
  const del = page.getByTestId('delete-project')
  // Undo the print of plate 1 only: the enabled print on plate 2 still blocks the delete.
  await printRow(page, 'S28').filter({ hasText: '100' }).getByRole('button', { name: 'Undo', exact: true }).click()
  await page.locator('.project-hero').getByRole('button', { name: 'Archive' }).click()
  await expect(page.getByRole('button', { name: 'Unarchive' })).toBeVisible()
  await expect(del).toBeDisabled()
  const blocked = await page.request.delete('/api/print-projects/PP28')
  expect(blocked.status()).toBe(400)

  // Unarchive, undo the print of plate 2, archive again: delete unlocks.
  await page.locator('.project-hero').getByRole('button', { name: 'Unarchive' }).click()
  await printRow(page, 'S28').filter({ hasText: '40' }).getByRole('button', { name: 'Undo', exact: true }).click()
  await expect(page.getByRole('button', { name: 'Redo', exact: true })).toHaveCount(2)
  await page.locator('.project-hero').getByRole('button', { name: 'Archive' }).click()
  await expect(del).toBeEnabled()
  await del.click()
  await expect(page).toHaveURL(/\/print-projects(\?.*)?$/)

  expect((await page.request.get('/api/print-projects/PP28')).status()).toBe(404)
  const spool = (await (await page.request.get('/api/spools/S28')).json()) as { remainingGrams: number }
  expect(spool.remainingGrams).toBe(1000)
  const events = (await (await page.request.get('/api/spools/S28/events')).json()) as { projectPrintId: string | null }[]
  expect(events.every(e => e.projectPrintId === null)).toBeTruthy()
})

// 009 AC-31 — the list order and effective date use the newest enabled print across all plates;
// undoing that print moves the project to its previous effective date.
test('AC-31: list order uses the newest enabled print across plates; undo falls back', async ({ page }) => {
  await seedType({ id: 'TA31' })
  await seedSpool({
    id: 'S31', typeId: 'TA31', initialNetGrams: 1000, createdAt: ago(20),
    events: [ev({ kind: 'Created', deltaGrams: 0, ago: 20 }), ev({ kind: 'Opened', deltaGrams: 0, ago: 20 })],
  })
  // "Multi": plate 1 print 6 days ago, plate 2 print 1 day ago. "Other": created 3 days ago.
  await seedPrintProject({
    id: 'PMULTI', title: 'Multi', createdAt: ago(15),
    plates: [
      { id: 'PMULTI-1', name: 'Plate 1', types: [{ typeId: 'TA31', grams: 10 }] },
      { id: 'PMULTI-2', name: 'Plate 2', types: [{ typeId: 'TA31', grams: 10 }] },
    ],
  })
  await seedProjectPrint({ projectId: 'PMULTI', plateId: 'PMULTI-1', printId: 'PRM1', spoolId: 'S31', grams: 10, occurredAt: ago(6) })
  await seedProjectPrint({ projectId: 'PMULTI', plateId: 'PMULTI-2', printId: 'PRM2', spoolId: 'S31', grams: 10, occurredAt: ago(1) })
  await seedPrintProject({ id: 'POTHER', title: 'Other', createdAt: ago(3), types: [{ typeId: 'TA31', grams: 10 }] })

  await openList(page)
  await expectTitles(page, ['Multi', 'Other'])

  // Undo the newest print (plate 2): Multi falls back to plate 1's print (6 days ago) -> after Other.
  await page.goto('/print-projects/PMULTI/plates/PMULTI-2')
  await page.getByTestId('print-row').getByRole('button', { name: 'Undo', exact: true }).click()
  await expect(page.getByTestId('print-row').getByRole('button', { name: 'Redo', exact: true })).toBeVisible()
  await openList(page)
  await expectTitles(page, ['Other', 'Multi'])
})
