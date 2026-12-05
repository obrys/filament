import { test, expect, type Page } from '@playwright/test'
import { resetInventory, seedSpool, seedType, seedPrintProject, seedProjectPrint } from './fixtures/db'
import { ago, ev, acceptDialogs, projectOf, plateNames, spoolRemaining } from './fixtures/helpers'

// Plate management on the project detail and the plate detail pages (009).
test.beforeEach(async () => {
  await resetInventory()
})
test.afterEach(async () => {
  await resetInventory()
})

const plateRows = (page: Page) => page.getByTestId('plate-row')
const plateRow = (page: Page, name: string) => page.locator(`[data-testid="plate-row"][data-plate-name="${name}"]`)
const visibleNames = (page: Page) => page.getByTestId('plate-name').allInnerTexts()
const expectNames = (page: Page, want: string[]) =>
  expect(async () => { expect(await visibleNames(page)).toEqual(want) }).toPass()
const showArchived = (page: Page) => page.getByTestId('show-archived-plates')

// @dnd-kit keyboard sensor: focus the handle, Space lifts, ArrowDown/ArrowUp move, Space drops. The
// sensor registers its key listener a tick after the lift, so each key waits for the previous one
// to take effect.
async function keyboardMove(page: Page, name: string, steps: number) {
  const handle = plateRow(page, name).getByTestId('plate-handle')
  await handle.focus()
  await page.keyboard.press('Space')
  await expect(handle).toHaveAttribute('aria-pressed', 'true')
  await page.waitForTimeout(150)
  for (let i = 0; i < Math.abs(steps); i++) {
    await page.keyboard.press(steps > 0 ? 'ArrowDown' : 'ArrowUp')
    await page.waitForTimeout(200)
  }
  await page.keyboard.press('Space')
}

async function seedTypes() {
  await seedType({ id: 'TA', brand: 'AlphaBrand', material: 'PLA', type: 'Smooth', color: 'Red' })
  await seedType({ id: 'TB', brand: 'BetaBrand', material: 'PETG', type: 'Basic', color: 'Blue' })
}

async function seedOpenSpool(id: string, typeId: string) {
  await seedSpool({
    id, typeId, initialNetGrams: 1000, createdAt: ago(10),
    events: [ev('Created', 10), ev('Opened', 10)],
  })
}

type PlateSeed = { id: string; name: string; archived?: boolean; types?: { typeId: string; grams: number }[] }

/** A project "Benchy" with the given plates (default type line TA 10 g each). */
async function seedProject(plates: PlateSeed[], opts: { id?: string; archived?: boolean } = {}) {
  await seedTypes()
  const id = opts.id ?? 'PPL'
  await seedPrintProject({
    id, title: 'Benchy', createdAt: ago(5), archived: opts.archived, archivedAt: opts.archived ? ago(1) : undefined,
    plates: plates.map(p => ({ id: p.id, name: p.name, archived: p.archived, types: p.types ?? [{ typeId: 'TA', grams: 10 }] })),
  })
  return id
}

async function openProject(page: Page, id = 'PPL') {
  await page.goto(`/print-projects/${id}`)
  await expect(page.getByTestId('plates-section')).toBeVisible()
}

async function addPlate(page: Page, opts: { name?: string; typeId?: string; grams?: number } = {}) {
  await page.getByTestId('add-plate').click()
  const f = page.getByTestId('add-plate-form')
  if (opts.name !== undefined) await f.getByLabel('New plate name').fill(opts.name)
  const line = f.locator('[data-testid="project-type-line"]').first()
  await line.getByLabel('Filament type').selectOption(opts.typeId ?? 'TA')
  await line.locator('input[type="number"]').fill(String(opts.grams ?? 25))
  await f.getByRole('button', { name: 'Add plate', exact: true }).click()
  return f
}

// AC-5 — "Add plate" with no name: "Plate 2" when "Plate 1" exists; after renaming "Plate 1" the
// default becomes "Plate 1" again (the smallest unused number).
test('AC-5: Add plate defaults to Plate 2, then to Plate 1 after a rename', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1' }])
  await openProject(page)

  await addPlate(page)
  await expectNames(page, ['Plate 1', 'Plate 2'])

  const first = plateRow(page, 'Plate 1')
  await first.getByRole('button', { name: 'Rename' }).click()
  await page.getByTestId('rename-form').getByLabel('Plate name').fill('Base')
  await page.getByTestId('rename-form').getByRole('button', { name: 'Save' }).click()
  await expectNames(page, ['Base', 'Plate 2'])

  await addPlate(page)
  await expectNames(page, ['Base', 'Plate 2', 'Plate 1'])
  expect(await plateNames(page, 'PPL')).toEqual(['Base', 'Plate 2', 'Plate 1'])
})

// AC-6 — a duplicate (case-insensitive, archived included), a blank and an overlong name are
// rejected with a visible error and leave the plates unchanged — for adding and for renaming.
test('AC-6: duplicate, blank, and overlong plate names are rejected visibly', async ({ page }) => {
  await seedProject([
    { id: 'PL-1', name: 'Plate 1' },
    { id: 'PL-2', name: 'Lid', archived: true },
  ])
  await openProject(page)
  const before = await plateNames(page, 'PPL')

  // Adding: duplicate of an active plate (other case), of an archived plate, blank, and 257 chars.
  await page.getByTestId('add-plate').click()
  const f = page.getByTestId('add-plate-form')
  const line = f.locator('[data-testid="project-type-line"]').first()
  await line.locator('input[type="number"]').fill('25')
  const submit = f.getByRole('button', { name: 'Add plate', exact: true })
  for (const [name, message] of [
    ['PLATE 1', 'already exists'],
    ['lid', 'already exists'],
    ['   ', 'Plate name is required.'],
    ['n'.repeat(257), '256'],
  ] as const) {
    await f.getByLabel('New plate name').fill(name)
    await submit.click()
    await expect(f.locator('.form-error')).toContainText(message)
  }
  expect(await plateNames(page, 'PPL')).toEqual(before)

  // Renaming: to the name of the archived plate, blank, overlong.
  await page.reload()
  await plateRow(page, 'Plate 1').getByRole('button', { name: 'Rename' }).click()
  const rename = page.getByTestId('rename-form')
  for (const [name, message] of [
    ['LID', 'already exists'],
    ['', 'Plate name is required.'],
    ['x'.repeat(257), '256'],
  ] as const) {
    await rename.getByLabel('Plate name').fill(name)
    await rename.getByRole('button', { name: 'Save' }).click()
    await expect(rename.locator('.form-error')).toContainText(message)
  }
  expect(await plateNames(page, 'PPL')).toEqual(before)
})

// AC-7 — a rename on the project detail and on the plate detail shows up on both pages, in the
// prints section, in the Prints tab and (after reload) in the spool history label.
test('AC-7: rename on the project detail and the plate detail propagates everywhere', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1' }])
  await seedOpenSpool('S7', 'TA')
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-1', printId: 'PR7', spoolId: 'S7', grams: 10, occurredAt: ago(1) })

  // On the project detail.
  await openProject(page)
  await plateRow(page, 'Plate 1').getByRole('button', { name: 'Rename' }).click()
  await page.getByTestId('rename-form').getByLabel('Plate name').fill('Hull')
  await page.getByTestId('rename-form').getByRole('button', { name: 'Save' }).click()
  await expectNames(page, ['Hull'])
  await expect(page.getByTestId('print-row').locator('.plate-link')).toHaveText('Hull')

  // On the plate detail (the name shows there, and renaming there works too).
  await page.getByTestId('plate-name').click()
  await expect(page.getByTestId('plate-title')).toContainText('Hull')
  await page.getByTestId('plate-actions').getByRole('button', { name: 'Rename' }).click()
  await page.getByTestId('rename-form').getByLabel('Plate name').fill('Keel')
  await page.getByTestId('rename-form').getByRole('button', { name: 'Save' }).click()
  await expect(page.getByTestId('plate-title')).toContainText('Keel')

  // Project detail, Prints tab and spool history reflect the new name.
  await openProject(page)
  await expectNames(page, ['Keel'])
  await expect(page.getByTestId('print-row').locator('.plate-link')).toHaveText('Keel')
  await page.goto('/print-projects?tab=prints')
  await expect(page.getByTestId('print-row').locator('.plate-link')).toHaveText('Keel')
  await page.goto('/spools/S7')
  await expect(page.locator('tr.event--project').getByRole('link', { name: 'Benchy :: Keel' })).toBeVisible()
})

// AC-8 — a plate can only be saved with at least one type line; zero grams, fractional grams and a
// duplicate type are rejected with a visible error and nothing is saved.
test('AC-8: a plate cannot be saved with no line, 0 g, fractional, or duplicate type', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1', types: [{ typeId: 'TA', grams: 100 }] }])
  await page.goto('/print-projects/PPL/plates/PL-1?edit=1')
  const f = page.getByTestId('edit-types-form')
  const save = f.getByRole('button', { name: 'Save types' })
  const lines = f.locator('[data-testid="project-type-line"]')
  await expect(lines).toHaveCount(1)

  await lines.first().getByRole('button', { name: 'Remove line' }).click()
  await expect(f.locator('.form-error')).toHaveText('Add at least one filament type.')
  await expect(save).toBeDisabled()

  await f.getByRole('button', { name: 'Add type' }).click()
  const line = lines.first()
  await line.getByLabel('Filament type').selectOption('TA')
  await line.locator('input[type="number"]').fill('0')
  await expect(f.locator('.form-error')).toContainText('positive whole number')
  await expect(save).toBeDisabled()

  await line.locator('input[type="number"]').fill('1.5')
  await expect(f.locator('.form-error')).toContainText('positive whole number')
  await expect(save).toBeDisabled()

  await line.locator('input[type="number"]').fill('20')
  await f.getByRole('button', { name: 'Add type' }).click()
  await lines.nth(1).getByLabel('Filament type').selectOption('TA')
  await lines.nth(1).locator('input[type="number"]').fill('5')
  await expect(f.locator('.form-error')).toContainText('more than once')
  await expect(save).toBeDisabled()

  const plate = (await projectOf(page, 'PPL')).plates[0]
  expect(plate.types.map(t => `${t.filamentTypeId}:${t.grams}`)).toEqual(['TA:100'])
})

// AC-9 — editing a plate's types changes its display and the pre-filled grams of its print page,
// and leaves the spools and grams of existing prints untouched.
test('AC-9: editing a plate\'s types changes the display and print-page prefill, not past prints', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1', types: [{ typeId: 'TA', grams: 100 }, { typeId: 'TB', grams: 50 }] }])
  await seedOpenSpool('SA', 'TA')
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-1', printId: 'PR9', spoolId: 'SA', grams: 100, occurredAt: ago(1) })

  await page.goto('/print-projects/PPL/plates/PL-1?edit=1')
  const f = page.getByTestId('edit-types-form')
  const lines = f.locator('[data-testid="project-type-line"]')
  await lines.nth(1).getByRole('button', { name: 'Remove line' }).click()
  await lines.first().locator('input[type="number"]').fill('60')
  await f.getByRole('button', { name: 'Save types' }).click()

  await expect(f).not.toBeVisible()
  await expect(page.getByTestId('plate-type')).toHaveCount(1)
  await expect(page.getByTestId('plate-type').first()).toContainText('60 g')

  // The print page pre-fills the new grams, with a single slot.
  await page.goto('/print-projects/PPL/plates/PL-1/print')
  await expect(page.getByTestId('project-slot')).toHaveCount(1)
  await expect(page.getByLabel('Grams for TA')).toHaveValue('60')

  // The existing print keeps its recorded spool and grams, and the balance is unchanged.
  const project = await projectOf(page, 'PPL')
  expect(project.prints![0].events).toEqual([expect.objectContaining({ spoolId: 'SA', grams: 100 })])
  expect(await spoolRemaining(page, 'SA')).toBe(900)
})

// AC-10 — archiving a plate (confirmed) hides it by default, shows it marked when "Show archived"
// is on, removes Print and Edit types, and its print page cannot confirm a print.
test('AC-10: archiving a plate hides it by default, marks it when shown, removes Print/Edit, blocks the print page', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1' }, { id: 'PL-2', name: 'Plate 2' }])
  await seedOpenSpool('SA', 'TA')
  acceptDialogs(page)
  await openProject(page)

  await plateRow(page, 'Plate 2').getByRole('button', { name: 'Archive', exact: true }).click()
  await expectNames(page, ['Plate 1'])

  await showArchived(page).check()
  await expectNames(page, ['Plate 1', 'Plate 2'])
  const archived = plateRow(page, 'Plate 2')
  await expect(archived).toContainText('Archived')
  await expect(archived.getByRole('link', { name: 'Print', exact: true })).toHaveCount(0)
  await expect(archived.getByRole('link', { name: 'Edit types' })).toHaveCount(0)

  // The print page of the archived plate shows a notice and no Confirm; the API refuses as well.
  await page.goto('/print-projects/PPL/plates/PL-2/print')
  await expect(page.getByTestId('print-unavailable')).toContainText('archived')
  await expect(page.getByTestId('confirm-print')).toHaveCount(0)
  const res = await page.request.post('/api/print-projects/PPL/plates/PL-2/prints', { data: { spools: [{ spoolId: 'SA', grams: 10 }] } })
  expect(res.status()).toBe(400)
  expect(await spoolRemaining(page, 'SA')).toBe(1000)
})

// AC-11 — unarchiving a plate (confirmed) returns it to the default list with Print and Edit types.
test('AC-11: unarchiving a plate returns it to the default list with Print and Edit types', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1' }, { id: 'PL-2', name: 'Plate 2', archived: true }])
  acceptDialogs(page)
  await openProject(page)
  await expectNames(page, ['Plate 1'])

  await showArchived(page).check()
  await plateRow(page, 'Plate 2').getByRole('button', { name: 'Unarchive', exact: true }).click()
  await showArchived(page).uncheck()
  await expectNames(page, ['Plate 1', 'Plate 2'])
  const row = plateRow(page, 'Plate 2')
  await expect(row.getByRole('link', { name: 'Print', exact: true })).toBeVisible()
  await expect(row.getByRole('link', { name: 'Edit types' })).toBeVisible()
  expect((await projectOf(page, 'PPL')).plates.every(p => !p.isArchived)).toBeTruthy()
})

// AC-12 — the prints of an archived plate show no Undo/Redo on the project and plate detail pages.
test('AC-12: prints of an archived plate show no Undo/Redo on the project and plate detail', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1', archived: true }, { id: 'PL-2', name: 'Plate 2' }])
  await seedOpenSpool('SA', 'TA')
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-1', printId: 'PRA', spoolId: 'SA', grams: 10, occurredAt: ago(3) })
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-1', printId: 'PRB', spoolId: 'SA', grams: 10, occurredAt: ago(2), disabled: true })
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-2', printId: 'PRC', spoolId: 'SA', grams: 10, occurredAt: ago(1) })

  await openProject(page)
  await expect(page.getByTestId('print-row')).toHaveCount(3)
  // Only the print of the active plate (PRC) offers an Undo; the archived plate's two rows offer nothing.
  await expect(page.getByRole('button', { name: 'Undo', exact: true })).toHaveCount(1)
  await expect(page.getByRole('button', { name: 'Redo', exact: true })).toHaveCount(0)
  await expect(page.locator('tr[data-print-id="PRA"] button')).toHaveCount(0)
  await expect(page.locator('tr[data-print-id="PRB"] button')).toHaveCount(0)

  await page.goto('/print-projects/PPL/plates/PL-1')
  await expect(page.getByTestId('print-row')).toHaveCount(2)
  await expect(page.getByRole('button', { name: 'Undo', exact: true })).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Redo', exact: true })).toHaveCount(0)
})

// AC-13 — Delete is only offered for archived plates, is blocked while a print is enabled, and
// removes an all-undone plate with its prints and linked history; balances stay consistent.
test('AC-13: Delete is only offered for archived plates, is blocked with an enabled print, removes an all-undone plate', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1', archived: true }, { id: 'PL-2', name: 'Plate 2' }])
  await seedOpenSpool('SA', 'TA')
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-1', printId: 'PRX', spoolId: 'SA', grams: 10, occurredAt: ago(2) })
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-2', printId: 'PRY', spoolId: 'SA', grams: 20, occurredAt: ago(1) })
  acceptDialogs(page)
  await openProject(page)

  // An active plate offers no Delete.
  await expect(plateRow(page, 'Plate 2').getByRole('button', { name: 'Delete' })).toHaveCount(0)

  // The archived plate has an enabled print: Delete is disabled, and the API rejects it.
  await showArchived(page).check()
  await expect(plateRow(page, 'Plate 1').getByRole('button', { name: 'Delete' })).toBeDisabled()
  const blocked = await page.request.delete('/api/print-projects/PPL/plates/PL-1')
  expect(blocked.status()).toBe(400)
  expect((await plateNames(page, 'PPL')).sort()).toEqual(['Plate 1', 'Plate 2'])
  expect(await spoolRemaining(page, 'SA')).toBe(970)

  // Undo the plate's print (unarchive, undo, archive again through the API), then delete in the UI.
  expect((await page.request.post('/api/print-projects/PPL/plates/PL-1/unarchive')).ok()).toBeTruthy()
  expect((await page.request.post('/api/print-projects/PPL/plates/PL-1/prints/PRX/undo')).ok()).toBeTruthy()
  expect((await page.request.post('/api/print-projects/PPL/plates/PL-1/archive')).ok()).toBeTruthy()
  await page.reload()
  await showArchived(page).check()
  await plateRow(page, 'Plate 1').getByRole('button', { name: 'Delete' }).click()
  await expectNames(page, ['Plate 2'])

  // Its undone print is gone from the project, the Prints tab and the spool history; balance correct.
  await expect(page.locator('tr[data-print-id="PRX"]')).toHaveCount(0)
  await expect(page.locator('tr[data-print-id="PRY"]')).toHaveCount(1)
  await page.goto('/print-projects?tab=prints')
  await expect(page.getByTestId('print-row')).toHaveCount(1)
  await page.goto('/spools/SA')
  await expect(page.locator('tr.event--project')).toHaveCount(1)
  expect(await spoolRemaining(page, 'SA')).toBe(980)
})

// AC-14 — a project whose plates are all archived has no Print action; a project without any plate
// shows the empty plates state.
test('AC-14: all-archived project has no Print action; a project with no plates shows the empty state', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1', archived: true }, { id: 'PL-2', name: 'Plate 2', archived: true }])
  await page.goto('/print-projects')
  const listRow = page.locator('tbody tr', { hasText: 'Benchy' })
  await expect(listRow).toBeVisible()
  await expect(listRow.getByRole('link', { name: 'Print', exact: true })).toHaveCount(0)
  await expect(listRow.getByRole('button', { name: 'Print', exact: true })).toHaveCount(0)

  await openProject(page)
  await expect(page.getByRole('link', { name: 'Print', exact: true })).toHaveCount(0)
  await expect(page.getByTestId('plates-empty')).toContainText('No active plates')

  // Delete both archived plates: no plates at all.
  for (const id of ['PL-1', 'PL-2']) {
    expect((await page.request.delete(`/api/print-projects/PPL/plates/${id}`)).status()).toBe(204)
  }
  await page.reload()
  await expect(page.getByTestId('plates-empty')).toContainText('No plates')
  await page.goto('/print-projects')
  await expect(page.locator('tbody tr', { hasText: 'Benchy' }).getByRole('link', { name: 'Print', exact: true })).toHaveCount(0)
})

// Shared by the two reorder tests: three plates A, B, C.
const ABC: PlateSeed[] = [{ id: 'PL-A', name: 'A' }, { id: 'PL-B', name: 'B' }, { id: 'PL-C', name: 'C' }]

// AC-15 — keyboard drag reorders the plates; the order survives a reload and is the one the plate
// chooser on the project list uses.
test('AC-15: keyboard drag reorders and persists after reload; the chooser uses the same order', async ({ page }) => {
  await seedProject(ABC)
  await openProject(page)
  await expectNames(page, ['A', 'B', 'C'])

  await keyboardMove(page, 'A', 2)
  await expectNames(page, ['B', 'C', 'A'])

  await expect(async () => {
    expect(await plateNames(page, 'PPL')).toEqual(['B', 'C', 'A'])
  }).toPass()
  await page.reload()
  await expectNames(page, ['B', 'C', 'A'])

  await page.goto('/print-projects')
  await page.locator('tbody tr', { hasText: 'Benchy' }).getByRole('button', { name: 'Print', exact: true }).click()
  const chooser = page.getByRole('dialog', { name: 'Choose plate' })
  await expect(chooser.getByTestId('chooser-plate')).toHaveText(['B', 'C', 'A'])
})

// AC-15 (pointer) — dragging the handle with the mouse reorders as well. Uses stepwise moves because
// the @dnd-kit pointer sensor needs intermediate pointer events.
test('AC-15: pointer drag reorders', async ({ page }) => {
  await seedProject(ABC)
  await openProject(page)

  const from = await plateRow(page, 'A').getByTestId('plate-handle').boundingBox()
  const to = await plateRow(page, 'B').getByTestId('plate-handle').boundingBox()
  expect(from && to).toBeTruthy()
  await page.mouse.move(from!.x + from!.width / 2, from!.y + from!.height / 2)
  await page.mouse.down()
  await page.mouse.move(from!.x + from!.width / 2, from!.y + from!.height / 2 + 10, { steps: 5 })
  await page.mouse.move(to!.x + to!.width / 2, to!.y + to!.height / 2 + 20, { steps: 15 })
  await page.mouse.up()

  await expectNames(page, ['B', 'A', 'C'])
  await expect(async () => {
    expect(await plateNames(page, 'PPL')).toEqual(['B', 'A', 'C'])
  }).toPass()
})

// AC-16 — reordering the visible plates while an archived plate is hidden persists their order, and
// the archived plate keeps its position relative to the others when shown again.
test('AC-16: reorder with archived hidden keeps the archived plate\'s position', async ({ page }) => {
  await seedProject([
    { id: 'PL-A', name: 'A' },
    { id: 'PL-H', name: 'H', archived: true },
    { id: 'PL-B', name: 'B' },
  ])
  await openProject(page)
  await expectNames(page, ['A', 'B'])

  await keyboardMove(page, 'A', 1)
  await expectNames(page, ['B', 'A'])
  await expect(async () => {
    expect(await plateNames(page, 'PPL')).toEqual(['B', 'H', 'A'])
  }).toPass()

  await showArchived(page).check()
  await expectNames(page, ['B', 'H', 'A'])
})

// AC-17 — the plate list's "Show archived" toggle is off by default.
test('AC-17: show archived is off by default', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1' }, { id: 'PL-2', name: 'Plate 2', archived: true }])
  await openProject(page)
  await expect(showArchived(page)).not.toBeChecked()
  await expectNames(page, ['Plate 1'])
})

// AC-18 — the project's prints section covers all plates (archived included); the plate detail only
// its own prints.
test('AC-18: the project prints section covers all plates; the plate detail only its own', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1' }, { id: 'PL-2', name: 'Plate 2', archived: true }])
  await seedOpenSpool('SA', 'TA')
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-1', printId: 'P1A', spoolId: 'SA', grams: 10, occurredAt: ago(3) })
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-1', printId: 'P1B', spoolId: 'SA', grams: 10, occurredAt: ago(2) })
  await seedProjectPrint({ projectId: 'PPL', plateId: 'PL-2', printId: 'P2A', spoolId: 'SA', grams: 10, occurredAt: ago(1) })

  await openProject(page)
  await expect(page.getByTestId('print-row')).toHaveCount(3)
  await expect(page.locator('tr[data-print-id="P2A"] .plate-link')).toHaveText('Plate 2')
  await expect(page.locator('tr[data-print-id="P1A"] .plate-link')).toHaveText('Plate 1')

  await page.goto('/print-projects/PPL/plates/PL-2')
  await expect(page.getByTestId('print-row')).toHaveCount(1)
  await expect(page.locator('tr[data-print-id="P2A"]')).toHaveCount(1)
  await page.goto('/print-projects/PPL/plates/PL-1')
  await expect(page.getByTestId('print-row')).toHaveCount(2)
})

// AC-19 — a project's list Print action goes straight to the print page with one active plate and
// opens a chooser with several; archived plates are not offered.
test('AC-19: list Print goes direct for one active plate and opens the chooser for several', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1' }, { id: 'PL-2', name: 'Plate 2', archived: true }], { id: 'PONE' })
  await seedPrintProject({ id: 'PMANY', title: 'Many', createdAt: ago(4), plates: [
    { id: 'PM-1', name: 'First', types: [{ typeId: 'TA', grams: 10 }] },
    { id: 'PM-X', name: 'Gone', archived: true, types: [{ typeId: 'TA', grams: 10 }] },
    { id: 'PM-2', name: 'Second', types: [{ typeId: 'TA', grams: 10 }] },
  ] })

  await page.goto('/print-projects')
  // One active plate: a direct link.
  const one = page.locator('tbody tr', { hasText: 'Benchy' })
  await one.getByRole('link', { name: 'Print', exact: true }).click()
  await expect(page).toHaveURL(/\/print-projects\/PONE\/plates\/PL-1\/print$/)

  // Several active plates: a chooser listing the active plates in plate order.
  await page.goto('/print-projects')
  await page.locator('tbody tr', { hasText: 'Many' }).getByRole('button', { name: 'Print', exact: true }).click()
  const chooser = page.getByRole('dialog', { name: 'Choose plate' })
  await expect(chooser.getByTestId('chooser-plate')).toHaveText(['First', 'Second'])
  await chooser.getByTestId('chooser-plate').nth(1).click()
  await expect(page).toHaveURL(/\/print-projects\/PMANY\/plates\/PM-2\/print$/)
})

// AC-26 — an archived project's plate list offers no management or print actions and no drag
// handles; unarchiving the project brings them back.
test('AC-26: an archived project\'s plate list is read-only; unarchiving restores the actions', async ({ page }) => {
  await seedProject([{ id: 'PL-1', name: 'Plate 1' }, { id: 'PL-2', name: 'Plate 2', archived: true }], { archived: true })
  acceptDialogs(page)
  await openProject(page)
  await showArchived(page).check()
  await expect(plateRows(page)).toHaveCount(2)

  await expect(page.getByTestId('add-plate')).toHaveCount(0)
  await expect(page.getByTestId('plate-handle')).toHaveCount(0)
  await expect(page.getByTestId('plate-actions')).toHaveCount(0)
  for (const name of ['Rename', 'Archive', 'Unarchive', 'Delete']) {
    await expect(plateRows(page).getByRole('button', { name, exact: true })).toHaveCount(0)
  }
  await expect(page.getByRole('link', { name: 'Print', exact: true })).toHaveCount(0)
  await expect(page.getByRole('link', { name: 'Edit types' })).toHaveCount(0)

  await page.locator('.project-hero').getByRole('button', { name: 'Unarchive' }).click()
  await expect(page.getByTestId('add-plate')).toBeVisible()
  await expect(page.getByTestId('plate-handle')).toHaveCount(2)
  await expect(plateRow(page, 'Plate 1').getByRole('button', { name: 'Rename' })).toBeVisible()
  await expect(plateRow(page, 'Plate 1').getByRole('link', { name: 'Print', exact: true })).toBeVisible()
  await expect(plateRow(page, 'Plate 2').getByRole('button', { name: 'Unarchive', exact: true })).toBeVisible()
})
