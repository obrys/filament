import { test, expect, type Page } from '@playwright/test'
import { resetInventory, seedSpool, seedType, seedPrintProject, seedProjectPrint } from './fixtures/db'
import { ago, ev, spoolRemaining } from './fixtures/helpers'

// The "Prints" tab of /print-projects (009): all prints of all projects and plates.
test.beforeEach(async () => {
  await resetInventory()
})
test.afterEach(async () => {
  await resetInventory()
})

const rows = (page: Page) => page.getByTestId('print-row')
const rowIds = (page: Page) => page.locator('tbody tr[data-print-id]').evaluateAll(els => els.map(e => e.getAttribute('data-print-id')))
const printRow = (page: Page, id: string) => page.locator(`tr[data-print-id="${id}"]`)

async function seedBase() {
  await seedType({ id: 'TA', brand: 'AlphaBrand', material: 'PLA', type: 'Smooth', color: 'Red' })
  await seedSpool({
    id: 'SA', typeId: 'TA', initialNetGrams: 1000, createdAt: ago(20),
    events: [ev('Created', 20), ev('Opened', 20)],
  })
}

// AC-22 — "Projects" is the default tab; selecting "Prints" shows the prints table and sets
// ?tab=prints; a reload of that URL stays on the Prints tab.
test('AC-22: tabs Projects and Prints; the URL carries ?tab=prints and survives reload', async ({ page }) => {
  await seedBase()
  await seedPrintProject({ id: 'P1', title: 'Benchy', createdAt: ago(5), types: [{ typeId: 'TA', grams: 10 }] })
  await seedProjectPrint({ projectId: 'P1', printId: 'PR1', spoolId: 'SA', grams: 10, occurredAt: ago(1) })

  await page.goto('/print-projects')
  const projectsTab = page.getByRole('tab', { name: 'Projects' })
  const printsTab = page.getByRole('tab', { name: 'Prints' })
  await expect(projectsTab).toHaveAttribute('aria-selected', 'true')
  await expect(printsTab).toHaveAttribute('aria-selected', 'false')
  await expect(page.locator('tbody tr .project-title')).toHaveText('Benchy')
  await expect(page).not.toHaveURL(/tab=/)

  await printsTab.click()
  await expect(page).toHaveURL(/\/print-projects\?tab=prints$/)
  await expect(printsTab).toHaveAttribute('aria-selected', 'true')
  await expect(rows(page)).toHaveCount(1)

  await page.reload()
  await expect(page.getByRole('tab', { name: 'Prints' })).toHaveAttribute('aria-selected', 'true')
  await expect(rows(page)).toHaveCount(1)

  await page.getByRole('tab', { name: 'Projects' }).click()
  await expect(page).not.toHaveURL(/tab=/)
  await expect(page.locator('tbody tr .project-title')).toHaveText('Benchy')
})

// AC-23 — every print of every project and plate (archived included), newest first, with date,
// project link, plate link, spools with grams and an active/undone status; an empty state otherwise.
test('AC-23: the Prints tab lists all prints newest first with links and status; empty state', async ({ page }) => {
  await page.goto('/print-projects?tab=prints')
  await expect(page.locator('.empty-state strong')).toHaveText('No prints yet')
  await expect(rows(page)).toHaveCount(0)

  await seedBase()
  await seedPrintProject({
    id: 'PA', title: 'Alpha', createdAt: ago(15),
    plates: [
      { id: 'PA-1', name: 'Base', types: [{ typeId: 'TA', grams: 10 }] },
      { id: 'PA-2', name: 'Lid', archived: true, types: [{ typeId: 'TA', grams: 10 }] },
    ],
  })
  await seedPrintProject({
    id: 'PB', title: 'Bravo', createdAt: ago(14), archived: true, archivedAt: ago(1),
    types: [{ typeId: 'TA', grams: 10 }],
  })
  await seedProjectPrint({ projectId: 'PA', plateId: 'PA-1', printId: 'P-OLD', spoolId: 'SA', grams: 10, occurredAt: ago(9) })
  await seedProjectPrint({ projectId: 'PB', printId: 'P-MID', spoolId: 'SA', grams: 20, occurredAt: ago(5) })
  await seedProjectPrint({ projectId: 'PA', plateId: 'PA-2', printId: 'P-NEW', spoolId: 'SA', grams: 30, occurredAt: ago(2), disabled: true })

  await page.reload()
  await expect(rows(page)).toHaveCount(3)
  expect(await rowIds(page)).toEqual(['P-NEW', 'P-MID', 'P-OLD'])

  const newest = printRow(page, 'P-NEW')
  await expect(newest.getByRole('link', { name: 'Alpha' })).toHaveAttribute('href', '/print-projects/PA')
  await expect(newest.getByRole('link', { name: 'Lid' })).toHaveAttribute('href', '/print-projects/PA/plates/PA-2')
  await expect(newest.getByRole('link', { name: 'SA' })).toBeVisible()
  await expect(newest).toContainText('−30 g')
  await expect(newest.getByTestId('print-status')).toHaveText('Undone')
  await expect(printRow(page, 'P-MID').getByTestId('print-status')).toHaveText('Active')
  await expect(printRow(page, 'P-MID').getByRole('link', { name: 'Bravo' })).toBeVisible()
  await expect(printRow(page, 'P-OLD').getByRole('link', { name: 'Base' })).toBeVisible()
  await expect(printRow(page, 'P-OLD')).toContainText('−10 g')
})

// AC-12 / AC-25 — the Prints tab shows no Undo/Redo for prints of an archived plate or an archived project.
test('AC-12/AC-25: no Undo/Redo for prints of an archived plate or an archived project', async ({ page }) => {
  await seedBase()
  await seedPrintProject({
    id: 'PA', title: 'Alpha', createdAt: ago(15),
    plates: [
      { id: 'PA-1', name: 'Active', types: [{ typeId: 'TA', grams: 10 }] },
      { id: 'PA-2', name: 'Archived', archived: true, types: [{ typeId: 'TA', grams: 10 }] },
    ],
  })
  await seedPrintProject({
    id: 'PB', title: 'Bravo', createdAt: ago(14), archived: true, archivedAt: ago(1), types: [{ typeId: 'TA', grams: 10 }],
  })
  await seedProjectPrint({ projectId: 'PA', plateId: 'PA-1', printId: 'P-ACTIVE', spoolId: 'SA', grams: 10, occurredAt: ago(4) })
  await seedProjectPrint({ projectId: 'PA', plateId: 'PA-2', printId: 'P-PLATE', spoolId: 'SA', grams: 10, occurredAt: ago(3) })
  await seedProjectPrint({ projectId: 'PA', plateId: 'PA-2', printId: 'P-PLATE-UNDONE', spoolId: 'SA', grams: 10, occurredAt: ago(2), disabled: true })
  await seedProjectPrint({ projectId: 'PB', printId: 'P-PROJ', spoolId: 'SA', grams: 10, occurredAt: ago(1) })

  await page.goto('/print-projects?tab=prints')
  await expect(rows(page)).toHaveCount(4)
  await expect(printRow(page, 'P-ACTIVE').getByRole('button', { name: 'Undo', exact: true })).toBeVisible()
  for (const id of ['P-PLATE', 'P-PLATE-UNDONE', 'P-PROJ']) {
    await expect(printRow(page, id).locator('button')).toHaveCount(0)
  }
})

// AC-24 — undo/redo from the Prints tab: the row, the balances and the project/plate sections agree.
test('AC-24: undo and redo from the Prints tab update the print everywhere', async ({ page }) => {
  await seedBase()
  await seedPrintProject({ id: 'PA', title: 'Alpha', createdAt: ago(15), types: [{ typeId: 'TA', grams: 100 }] })
  await seedProjectPrint({ projectId: 'PA', printId: 'PR1', spoolId: 'SA', grams: 100, occurredAt: ago(1) })
  expect(await spoolRemaining(page, 'SA')).toBe(900)

  await page.goto('/print-projects?tab=prints')
  const row = printRow(page, 'PR1')
  await row.getByRole('button', { name: 'Undo', exact: true }).click()
  await expect(row.getByTestId('print-status')).toHaveText('Undone')
  await expect(row).toHaveClass(/event-disabled/)
  await expect(row.getByRole('button', { name: 'Redo', exact: true })).toBeVisible()
  await expect.poll(() => spoolRemaining(page, 'SA')).toBe(1000)

  // The project and plate sections show the print as undone.
  for (const url of ['/print-projects/PA', '/print-projects/PA/plates/PA']) {
    await page.goto(url)
    await expect(printRow(page, 'PR1').getByTestId('print-status')).toHaveText('Undone')
  }

  await page.goto('/print-projects?tab=prints')
  await printRow(page, 'PR1').getByRole('button', { name: 'Redo', exact: true }).click()
  await expect(printRow(page, 'PR1').getByTestId('print-status')).toHaveText('Active')
  await expect.poll(() => spoolRemaining(page, 'SA')).toBe(900)
})

// AC-24 (rejected redo) — a redo refused by a spool lifecycle guard shows an error and leaves the
// print undone.
test('AC-24: a redo rejected by a spool lifecycle guard shows an error and keeps the print undone', async ({ page }) => {
  await seedType({ id: 'TA', brand: 'AlphaBrand', material: 'PLA', type: 'Smooth', color: 'Red' })
  // A sealed spool: the print opens it through its own Opened event.
  await seedSpool({ id: 'SS', typeId: 'TA', initialNetGrams: 1000, createdAt: ago(10), events: [ev('Created', 10)] })
  await seedPrintProject({ id: 'PA', title: 'Alpha', createdAt: ago(5), types: [{ typeId: 'TA', grams: 100 }] })
  const printed = await page.request.post('/api/print-projects/PA/plates/PA/prints', { data: { spools: [{ spoolId: 'SS', grams: 100 }] } })
  expect(printed.ok()).toBeTruthy()
  const printId = ((await printed.json()) as { id: string }).id
  expect((await page.request.post(`/api/print-projects/PA/plates/PA/prints/${printId}/undo`)).ok()).toBeTruthy()
  // Undo the opening on its own: the spool is sealed again and the redo can no longer be applied.
  const events = (await (await page.request.get('/api/spools/SS/events')).json()) as { id: number; kind: string }[]
  const opened = events.find(e => e.kind === 'Opened')!
  expect((await page.request.post(`/api/spools/SS/events/${opened.id}/disable`)).ok()).toBeTruthy()

  await page.goto('/print-projects?tab=prints')
  const dialogPromise = page.waitForEvent('dialog')
  await printRow(page, printId).getByRole('button', { name: 'Redo', exact: true }).click()
  const dialog = await dialogPromise
  await dialog.accept()
  expect(dialog.message()).toContain('Open the spool')

  await expect(printRow(page, printId).getByTestId('print-status')).toHaveText('Undone')
  expect(await spoolRemaining(page, 'SS')).toBe(1000)
})
