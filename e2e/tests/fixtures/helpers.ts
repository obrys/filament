import { expect, type Page } from '@playwright/test'
import type { SeedEvent } from './db'

/** UTC noon `n` days before today — safely mid-day, no UTC-day boundary ambiguity. */
export function ago(n: number): Date {
  const d = new Date()
  d.setUTCHours(12, 0, 0, 0)
  d.setUTCDate(d.getUTCDate() - n)
  return d
}

export const ev = (kind: SeedEvent['kind'], daysAgo: number, deltaGrams = 0): SeedEvent => ({
  kind, deltaGrams, occurredAt: ago(daysAgo),
})

// Auto-accept native confirm() dialogues. Idempotent: a second handler on the same page would
// throw "dialog already handled" when a confirm appears.
const dialogAccepting = new WeakSet<Page>()
export function acceptDialogs(page: Page) {
  if (dialogAccepting.has(page)) return
  dialogAccepting.add(page)
  page.on('dialog', d => d.accept())
}

export type PlateJson = {
  id: string
  name: string
  position: number
  isArchived: boolean
  hasEnabledPrints: boolean
  types: { filamentTypeId: string; grams: number }[]
}

export type ProjectJson = {
  id: string
  title: string
  isArchived: boolean
  plates: PlateJson[]
  prints: { id: string; plateId: string; plateName: string; isDisabled: boolean; events: { spoolId: string; grams: number }[] }[] | null
}

/** The project as the API reports it — the source of truth for what was persisted. */
export async function projectOf(page: Page, id: string): Promise<ProjectJson> {
  const res = await page.request.get(`/api/print-projects/${id}`)
  expect(res.ok()).toBeTruthy()
  return (await res.json()) as ProjectJson
}

export async function plateNames(page: Page, id: string): Promise<string[]> {
  return (await projectOf(page, id)).plates.map(p => p.name)
}

export async function spoolRemaining(page: Page, id: string): Promise<number> {
  const res = await page.request.get(`/api/spools/${id}`)
  expect(res.ok()).toBeTruthy()
  return ((await res.json()) as { remainingGrams: number }).remainingGrams
}
