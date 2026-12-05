import { test, expect, type Page } from '@playwright/test'
import {
  resetInventory, seedSpool, seedType, seedPrintProject, seedProjectPrint,
  type SeedEvent,
} from './fixtures/db'

test.beforeEach(async () => {
  await resetInventory()
})
test.afterEach(async () => {
  await resetInventory()
})

function ago(n: number): Date {
  const d = new Date()
  d.setUTCHours(12, 0, 0, 0)
  d.setUTCDate(d.getUTCDate() - n)
  return d
}

const ev = (kind: SeedEvent['kind'], daysAgo: number, deltaGrams = 0): SeedEvent => ({
  kind, deltaGrams, occurredAt: ago(daysAgo),
})

const PROJECT = 'PPI'
// The seeded project's default "Plate 1" has the project's id.
const PLATE = PROJECT
const PLATE_API = `/api/print-projects/${PROJECT}/plates/${PLATE}`

// Types TA/TB, open spools SA (TA) and SD (TB), project PPI with TA 100 g + TB 50 g.
async function seedFixture() {
  await seedType({ id: 'TA', brand: 'AlphaBrand', material: 'PLA', type: 'Smooth', color: 'Red' })
  await seedType({ id: 'TB', brand: 'BetaBrand', material: 'PETG', type: 'Basic', color: 'Blue' })
  await seedSpool({
    id: 'SA', typeId: 'TA', initialNetGrams: 1000, createdAt: ago(6),
    events: [ev('Created', 6), ev('Opened', 6)],
  })
  await seedSpool({
    id: 'SD', typeId: 'TB', initialNetGrams: 1000, createdAt: ago(6),
    events: [ev('Created', 6), ev('Opened', 6)],
  })
  await seedPrintProject({
    id: PROJECT, title: 'Benchy', createdAt: ago(2),
    types: [{ typeId: 'TA', grams: 100 }, { typeId: 'TB', grams: 50 }],
  })
}

type SpoolEventJson = { id: number; kind: string; isDisabled: boolean; projectPrintId: string | null }

async function eventsOf(page: Page, spoolId: string): Promise<SpoolEventJson[]> {
  const res = await page.request.get(`/api/spools/${spoolId}/events`)
  expect(res.ok()).toBeTruthy()
  return (await res.json()) as SpoolEventJson[]
}

async function remaining(page: Page, spoolId: string): Promise<number> {
  const res = await page.request.get(`/api/spools/${spoolId}`)
  expect(res.ok()).toBeTruthy()
  return ((await res.json()) as { remainingGrams: number }).remainingGrams
}

async function printViaApi(page: Page, spools: { spoolId: string; grams: number }[]): Promise<string> {
  const res = await page.request.post(`${PLATE_API}/prints`, { data: { spools } })
  expect(res.ok()).toBeTruthy()
  return ((await res.json()) as { id: string }).id
}

// A project-linked spool event cannot be undone/redone on its own through the spool API: it
// would desynchronise the project print from its events.
test('project-linked spool events cannot be disabled or enabled through the spool API', async ({ page }) => {
  await seedFixture()
  const printId = await printViaApi(page, [{ spoolId: 'SA', grams: 100 }, { spoolId: 'SD', grams: 50 }])
  const linked = (await eventsOf(page, 'SA')).find(e => e.projectPrintId === printId)!

  const disable = await page.request.post(`/api/spools/SA/events/${linked.id}/disable`)
  expect(disable.status()).toBe(400)
  expect(((await disable.json()) as { error: string }).error).toContain('print project page')
  expect(await remaining(page, 'SA')).toBe(900)

  // Undo the print the proper way, then try to enable the event directly.
  const undo = await page.request.post(`${PLATE_API}/prints/${printId}/undo`)
  expect(undo.ok()).toBeTruthy()
  const enable = await page.request.post(`/api/spools/SA/events/${linked.id}/enable`)
  expect(enable.status()).toBe(400)
  expect(await remaining(page, 'SA')).toBe(1000)
})

// A spool with any active event (other than Created) cannot be deleted through the API either —
// the same rule the UI applies — and becomes deletable once those events are undone.
test('a spool with active events cannot be deleted; undoing them makes it deletable', async ({ page }) => {
  await seedFixture()

  const blocked = await page.request.delete('/api/spools/SA')
  expect(blocked.status()).toBe(409)
  expect(((await blocked.json()) as { error: string }).error).toContain('active events')
  expect((await page.request.get('/api/spools/SA')).ok()).toBeTruthy()

  const opened = (await eventsOf(page, 'SA')).find(e => e.kind === 'Opened')!
  expect((await page.request.post(`/api/spools/SA/events/${opened.id}/disable`)).ok()).toBeTruthy()
  expect((await page.request.delete('/api/spools/SA')).status()).toBe(204)
  expect((await page.request.get('/api/spools/SA')).status()).toBe(404)
})

// A spool with an enabled project print cannot be deleted.
test('a spool with an enabled project print cannot be deleted', async ({ page }) => {
  await seedFixture()
  await seedProjectPrint({ projectId: PROJECT, printId: 'PRI1', spoolId: 'SA', grams: 100, occurredAt: ago(1) })

  const res = await page.request.delete('/api/spools/SA')
  expect(res.status()).toBe(409)
  expect(((await res.json()) as { error: string }).error).toContain('active events')
  expect((await page.request.get('/api/spools/SA')).ok()).toBeTruthy()
  expect(await remaining(page, 'SA')).toBe(900)
})

// Deleting a spool whose project prints are all undone removes those prints as a whole,
// including their (undone) events on the other spools.
test('deleting a spool removes its undone project prints and their events on other spools', async ({ page }) => {
  await seedFixture()
  const printId = await printViaApi(page, [{ spoolId: 'SA', grams: 100 }, { spoolId: 'SD', grams: 50 }])
  const undo = await page.request.post(`${PLATE_API}/prints/${printId}/undo`)
  expect(undo.ok()).toBeTruthy()
  // The print's own opening is none of the print's business: undo it before deleting the spool.
  const opened = (await eventsOf(page, 'SA')).find(e => e.kind === 'Opened')!
  expect((await page.request.post(`/api/spools/SA/events/${opened.id}/disable`)).ok()).toBeTruthy()

  const res = await page.request.delete('/api/spools/SA')
  expect(res.status()).toBe(204)
  expect((await page.request.get('/api/spools/SA')).status()).toBe(404)

  const project = (await (await page.request.get(`/api/print-projects/${PROJECT}`)).json()) as { prints: unknown[] }
  expect(project.prints).toHaveLength(0)
  expect((await eventsOf(page, 'SD')).filter(e => e.projectPrintId !== null)).toHaveLength(0)
  expect(await remaining(page, 'SD')).toBe(1000)
})

// A filament type used by a project definition cannot be deleted until the project is gone.
test('a filament type used by a print project cannot be deleted; archive and delete the project first', async ({ page }) => {
  await seedType({ id: 'TZ', brand: 'ZetaBrand', material: 'PLA', type: 'Basic', color: 'Green' })
  await seedPrintProject({ id: 'PPZ', title: 'Zed', createdAt: ago(1), types: [{ typeId: 'TZ', grams: 10 }] })

  const blocked = await page.request.delete('/api/filament-types/TZ')
  expect(blocked.status()).toBe(409)
  expect(((await blocked.json()) as { error: string }).error).toContain('print project')

  expect((await page.request.post('/api/print-projects/PPZ/archive')).ok()).toBeTruthy()
  expect((await page.request.delete('/api/print-projects/PPZ')).status()).toBe(204)
  expect((await page.request.delete('/api/filament-types/TZ')).status()).toBe(204)
})

// Malformed bodies are rejected with 400 instead of failing with a server error.
test('malformed print and project bodies are rejected with 400', async ({ page }) => {
  await seedFixture()

  const nullSlot = await page.request.post(`${PLATE_API}/prints`, {
    data: { spools: [{ spoolId: 'SA', grams: 100 }, null] },
  })
  expect(nullSlot.status()).toBe(400)

  const nullSpool = await page.request.post(`${PLATE_API}/prints`, {
    data: { spools: [{ spoolId: null, grams: 100 }, { spoolId: 'SD', grams: 50 }] },
  })
  expect(nullSpool.status()).toBe(400)

  const noSpools = await page.request.post(`${PLATE_API}/prints`, { data: {} })
  expect(noSpools.status()).toBe(400)

  const nullLine = await page.request.post('/api/print-projects', {
    data: { title: 'X', description: null, url: null, types: [null] },
  })
  expect(nullLine.status()).toBe(400)

  const noTypes = await page.request.post('/api/print-projects', { data: { title: 'X' } })
  expect(noTypes.status()).toBe(400)

  expect(await remaining(page, 'SA')).toBe(1000)
  const project = (await (await page.request.get(`/api/print-projects/${PROJECT}`)).json()) as { prints: unknown[] }
  expect(project.prints).toHaveLength(0)
})

// 009 AC-27 — a filament type listed by ANY plate (also an archived one) cannot be deleted.
test('AC-27: deleting a filament type used by an archived plate returns 409 and the type remains', async ({ page }) => {
  await seedType({ id: 'TA' })
  await seedType({ id: 'TB' })
  await seedPrintProject({
    id: 'PPA', title: 'Two plates', createdAt: ago(1),
    plates: [
      { id: 'PPA-1', name: 'Plate 1', types: [{ typeId: 'TA', grams: 10 }] },
      { id: 'PPA-2', name: 'Plate 2', archived: true, types: [{ typeId: 'TB', grams: 10 }] },
    ],
  })

  const blocked = await page.request.delete('/api/filament-types/TB')
  expect(blocked.status()).toBe(409)
  expect(((await blocked.json()) as { error: string }).error).toContain('print project')
  const types = (await (await page.request.get('/api/filament-types')).json()) as { items: { id: string }[] }
  expect(types.items.map(t => t.id)).toContain('TB')

  // Once the (archived) plate is deleted, the type can go.
  expect((await page.request.delete('/api/print-projects/PPA/plates/PPA-2')).status()).toBe(204)
  expect((await page.request.delete('/api/filament-types/TB')).status()).toBe(204)
})

// Plate bodies that are malformed or violate the plate rules are rejected with 400 and change nothing.
test('malformed and rule-violating plate bodies are rejected with 400', async ({ page }) => {
  await seedFixture()
  const plates = async () =>
    ((await (await page.request.get(`/api/print-projects/${PROJECT}`)).json()) as { plates: { name: string }[] }).plates

  const noTypes = await page.request.post(`/api/print-projects/${PROJECT}/plates`, { data: { name: 'X' } })
  expect(noTypes.status()).toBe(400)
  const nullLine = await page.request.post(`/api/print-projects/${PROJECT}/plates`, { data: { name: 'X', types: [null] } })
  expect(nullLine.status()).toBe(400)
  const emptyLines = await page.request.post(`/api/print-projects/${PROJECT}/plates`, { data: { types: [] } })
  expect(emptyLines.status()).toBe(400)
  const blankName = await page.request.post(`/api/print-projects/${PROJECT}/plates`,
    { data: { name: '   ', types: [{ filamentTypeId: 'TA', grams: 5 }] } })
  expect(blankName.status()).toBe(400)
  const dupName = await page.request.post(`/api/print-projects/${PROJECT}/plates`,
    { data: { name: 'plate 1', types: [{ filamentTypeId: 'TA', grams: 5 }] } })
  expect(dupName.status()).toBe(400)
  const badRename = await page.request.put(`${PLATE_API}/name`, { data: { name: '' } })
  expect(badRename.status()).toBe(400)
  const badTypes = await page.request.put(`${PLATE_API}/types`,
    { data: { types: [{ filamentTypeId: 'TA', grams: 0 }] } })
  expect(badTypes.status()).toBe(400)
  const badOrder = await page.request.put(`/api/print-projects/${PROJECT}/plates/order`, { data: { plateIds: ['nope'] } })
  expect(badOrder.status()).toBe(400)
  const unknownPlate = await page.request.put(`/api/print-projects/${PROJECT}/plates/nope/name`, { data: { name: 'Z' } })
  expect(unknownPlate.status()).toBe(404)

  expect((await plates()).map(p => p.name)).toEqual(['Plate 1'])
})

// An archived plate is read-only at the API: no print, undo or redo, and no type edits.
test('an archived plate rejects print, undo, redo and type edits with 400', async ({ page }) => {
  await seedFixture()
  const printId = await printViaApi(page, [{ spoolId: 'SA', grams: 100 }, { spoolId: 'SD', grams: 50 }])
  expect((await page.request.post(`${PLATE_API}/archive`)).ok()).toBeTruthy()

  const print = await page.request.post(`${PLATE_API}/prints`,
    { data: { spools: [{ spoolId: 'SA', grams: 100 }, { spoolId: 'SD', grams: 50 }] } })
  expect(print.status()).toBe(400)
  expect(((await print.json()) as { error: string }).error).toContain('archived plate')
  expect((await page.request.post(`${PLATE_API}/prints/${printId}/undo`)).status()).toBe(400)
  const edit = await page.request.put(`${PLATE_API}/types`, { data: { types: [{ filamentTypeId: 'TA', grams: 5 }] } })
  expect(edit.status()).toBe(400)
  // Nothing changed: still one print, balances as after the first print.
  expect(await remaining(page, 'SA')).toBe(900)
  const project = (await (await page.request.get(`/api/print-projects/${PROJECT}`)).json()) as { prints: { isDisabled: boolean }[] }
  expect(project.prints).toHaveLength(1)
  expect(project.prints[0].isDisabled).toBe(false)

  // Unarchived and undone, the same plate can be archived again and then redo is rejected too.
  expect((await page.request.post(`${PLATE_API}/unarchive`)).ok()).toBeTruthy()
  expect((await page.request.post(`${PLATE_API}/prints/${printId}/undo`)).ok()).toBeTruthy()
  expect((await page.request.post(`${PLATE_API}/archive`)).ok()).toBeTruthy()
  expect((await page.request.post(`${PLATE_API}/prints/${printId}/redo`)).status()).toBe(400)
  expect(await remaining(page, 'SA')).toBe(1000)
})
