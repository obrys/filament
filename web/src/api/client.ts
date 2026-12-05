import { observeVersion } from '../version'

export type FilamentType = {
  id: string
  brand: string
  material: string
  type: string
  color: string
  colorHex?: string | null
  defaultNetWeightGrams: number
  emptySpoolWeightGrams: number
  notes?: string | null
  createdAt: string
}

export type Spool = {
  id: string
  filamentTypeId: string
  remainingGrams: number
  initialNetGrams: number
  emptySpoolWeightGramsOverride?: number | null
  effectiveEmptySpoolGrams: number
  totalWeightGrams: number
  status: 'Sealed' | 'Open' | 'Finished'
  createdAt: string
  openedAt?: string | null
  finishedAt?: string | null
  lastUsedAt?: string | null
  notes?: string | null
}

export type SpoolEvent = {
  id: number
  spoolId: string
  kind: 'Created' | 'Opened' | 'Print' | 'Adjustment' | 'Finished'
  deltaGrams: number
  remainingAfterGrams: number | null
  isDisabled: boolean
  /** Set when the event was created by printing a print project (the linked project print id). */
  projectPrintId?: string | null
  /** The id of the print project that created this event (null when unresolvable). */
  projectId?: string | null
  plateId?: string | null
  plateName?: string | null
  projectName?: string | null
  projectUrl?: string | null
  notes?: string | null
  occurredAt: string
}

export type PrintProjectType = {
  filamentTypeId: string
  brand: string
  material: string
  type: string
  color: string
  colorHex?: string | null
  grams: number
}

export type ProjectPrintEvent = {
  spoolEventId: number
  spoolId: string
  grams: number
  brand?: string | null
  material?: string | null
  type?: string | null
  color?: string | null
  colorHex?: string | null
}

export type ProjectPrint = {
  id: string
  plateId: string
  plateName: string
  plateIsArchived: boolean
  occurredAt: string
  isDisabled: boolean
  events: ProjectPrintEvent[]
}

export type PrintProject = {
  id: string
  title: string
  description?: string | null
  url?: string | null
  isArchived: boolean
  archivedAt?: string | null
  createdAt: string
  /** Archived date when archived, else the last enabled print, else the creation date. */
  effectiveAt: string
  hasEnabledPrints: boolean
  /** Ordered by position; archived plates included. */
  plates: PrintProjectPlate[]
  /** Populated on the detail endpoint only: the prints of all plates, newest first. */
  prints?: ProjectPrint[] | null
}

export type PrintProjectPlate = {
  id: string
  projectId: string
  name: string
  position: number
  isArchived: boolean
  hasEnabledPrints: boolean
  types: PrintProjectType[]
}

export type PrintProjectList = { items: PrintProject[] }

export type TypeLine = { filamentTypeId: string; grams: number }

/** Create body: the type lines become the first plate "Plate 1". */
export type PrintProjectCreateBody = {
  title: string
  description?: string | null
  url?: string | null
  types: TypeLine[]
}

/** Update body: the project-level fields only. */
export type PrintProjectUpdateBody = {
  title: string
  description?: string | null
  url?: string | null
}

export type PlateDetail = {
  projectId: string
  projectTitle: string
  projectIsArchived: boolean
  plate: PrintProjectPlate
  prints: ProjectPrint[]
}

export type ProjectPrintListItem = {
  print: ProjectPrint
  projectId: string
  projectTitle: string
  projectIsArchived: boolean
}

export type SpoolReevalDiff = {
  spoolId: string
  oldStatus: string
  newStatus: string
  oldRemainingGrams: number
  newRemainingGrams: number
}

export type ReevaluateResult = {
  totalSpools: number
  changedSpools: number
  differences: SpoolReevalDiff[]
}

export type DashboardSummary = {
  filamentTypeCount: number
  activeSpoolCount: number
  finishedSpoolCount: number
  totalRemainingGrams: number
}

export type DailySeries = { day: string; consumedGrams: number; totalStockGrams: number }

export type FacetOption = { value: string; count: number }
export type Facets = {
  brand: FacetOption[]
  material: FacetOption[]
  type: FacetOption[]
  color: FacetOption[]
}
/** The four shared facet fields, in display order. */
export const FACET_FIELDS = ['brand', 'material', 'type', 'color'] as const
export type FacetField = (typeof FACET_FIELDS)[number]
/** A selection is a list of chosen values per facet field. */
export type FacetSelection = Record<FacetField, string[]>

export type FilamentTypeList = { items: FilamentType[]; facets: Facets }
export type SpoolList = { items: Spool[]; facets: Facets }

/** Sort keys accepted by GET /api/spools. Direction is implied by the key. */
export type SpoolSort = 'lastUsed' | 'leastRemaining' | 'mostRemaining'

/** Type guard for the `sort` URL/query value. Anything else resolves to the default. */
export function isSpoolSort(v: string | null | undefined): v is SpoolSort {
  return v === 'lastUsed' || v === 'leastRemaining' || v === 'mostRemaining'
}

async function http<T>(url: string, init?: RequestInit): Promise<T> {
  const r = await fetch(url, {
    ...init,
    headers: { 'Content-Type': 'application/json', ...(init?.headers ?? {}) },
  })
  observeVersion(r.headers.get('X-App-Version'))
  if (!r.ok) {
    let msg = `${r.status} ${r.statusText}`
    try { const body = await r.json(); if (body?.error) msg = body.error } catch { /* */ }
    throw new Error(msg)
  }
  if (r.status === 204) return undefined as unknown as T
  return r.json() as Promise<T>
}

function appendFacets(p: URLSearchParams, sel?: Partial<FacetSelection>) {
  if (!sel) return
  for (const field of FACET_FIELDS) {
    for (const value of sel[field] ?? []) p.append(field, value)
  }
}

export const api = {
  types: {
    list: (filters?: Partial<FacetSelection>) => {
      const p = new URLSearchParams()
      appendFacets(p, filters)
      const qs = p.toString()
      return http<FilamentTypeList>(`/api/filament-types${qs ? `?${qs}` : ''}`)
    },
    get: (id: string) => http<FilamentType>(`/api/filament-types/${id}`),
    create: (body: Partial<FilamentType>) =>
      http<FilamentType>('/api/filament-types', { method: 'POST', body: JSON.stringify(body) }),
    update: (id: string, body: Partial<FilamentType>) =>
      http<FilamentType>(`/api/filament-types/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
    delete: (id: string) => http<void>(`/api/filament-types/${id}`, { method: 'DELETE' }),
  },
  spools: {
    list: (opts?: { filamentTypeId?: string; includeFinished?: boolean; sort?: SpoolSort; filters?: Partial<FacetSelection> }) => {
      const p = new URLSearchParams()
      if (opts?.filamentTypeId) p.set('filamentTypeId', opts.filamentTypeId)
      if (opts?.includeFinished) p.set('includeFinished', 'true')
      if (opts?.sort) p.set('sort', opts.sort)
      appendFacets(p, opts?.filters)
      const qs = p.toString()
      return http<SpoolList>(`/api/spools${qs ? `?${qs}` : ''}`)
    },
    get: (id: string) => http<Spool>(`/api/spools/${id}`),
    events: (id: string) => http<SpoolEvent[]>(`/api/spools/${id}/events`),
    create: (body: { filamentTypeId: string; initialNetGrams?: number; emptySpoolWeightGramsOverride?: number; notes?: string }) =>
      http<Spool>('/api/spools', { method: 'POST', body: JSON.stringify(body) }),
    open: (id: string) => http<Spool>(`/api/spools/${id}/open`, { method: 'POST' }),
    finish: (id: string) => http<Spool>(`/api/spools/${id}/finish`, { method: 'POST' }),
    consume: (id: string, body: { grams: number; projectName?: string; projectUrl?: string; notes?: string }) =>
      http<Spool>(`/api/spools/${id}/consume`, { method: 'POST', body: JSON.stringify(body) }),
    adjust: (id: string, body: { newRemainingGrams: number; notes?: string }) =>
      http<Spool>(`/api/spools/${id}/adjust`, { method: 'POST', body: JSON.stringify(body) }),
    enableEvent: (id: string, eventId: number) =>
      http<Spool>(`/api/spools/${id}/events/${eventId}/enable`, { method: 'POST' }),
    disableEvent: (id: string, eventId: number) =>
      http<Spool>(`/api/spools/${id}/events/${eventId}/disable`, { method: 'POST' }),
    reevaluate: () => http<ReevaluateResult>('/api/spools/reevaluate', { method: 'POST' }),
    delete: (id: string) => http<void>(`/api/spools/${id}`, { method: 'DELETE' }),
    labelPdfUrl: (ids: string[], copies?: number) => {
      const p = new URLSearchParams()
      for (const id of ids) p.append('id', id)
      if (copies !== undefined) p.append('copies', String(copies))
      return `/api/labels?${p.toString()}`
    },
  },
  printProjects: {
    list: (includeArchived = false) =>
      http<PrintProjectList>(`/api/print-projects?includeArchived=${includeArchived}`),
    get: (id: string) => http<PrintProject>(`/api/print-projects/${id}`),
    create: (body: PrintProjectCreateBody) =>
      http<PrintProject>('/api/print-projects', { method: 'POST', body: JSON.stringify(body) }),
    update: (id: string, body: PrintProjectUpdateBody) =>
      http<PrintProject>(`/api/print-projects/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
    archive: (id: string) => http<PrintProject>(`/api/print-projects/${id}/archive`, { method: 'POST' }),
    unarchive: (id: string) => http<PrintProject>(`/api/print-projects/${id}/unarchive`, { method: 'POST' }),
    delete: (id: string) => http<void>(`/api/print-projects/${id}`, { method: 'DELETE' }),
    /** Every print of every project and plate, newest first (the "Prints" tab). */
    listPrints: () => http<{ items: ProjectPrintListItem[] }>('/api/print-projects/prints'),
    plates: {
      get: (id: string, plateId: string) =>
        http<PlateDetail>(`/api/print-projects/${id}/plates/${plateId}`),
      /** A null/omitted name means "use the default Plate N". */
      add: (id: string, body: { name?: string | null; types: TypeLine[] }) =>
        http<PrintProjectPlate>(`/api/print-projects/${id}/plates`, { method: 'POST', body: JSON.stringify(body) }),
      rename: (id: string, plateId: string, name: string) =>
        http<PrintProjectPlate>(`/api/print-projects/${id}/plates/${plateId}/name`, {
          method: 'PUT', body: JSON.stringify({ name }),
        }),
      updateTypes: (id: string, plateId: string, types: TypeLine[]) =>
        http<PrintProjectPlate>(`/api/print-projects/${id}/plates/${plateId}/types`, {
          method: 'PUT', body: JSON.stringify({ types }),
        }),
      archive: (id: string, plateId: string) =>
        http<PrintProjectPlate>(`/api/print-projects/${id}/plates/${plateId}/archive`, { method: 'POST' }),
      unarchive: (id: string, plateId: string) =>
        http<PrintProjectPlate>(`/api/print-projects/${id}/plates/${plateId}/unarchive`, { method: 'POST' }),
      delete: (id: string, plateId: string) =>
        http<void>(`/api/print-projects/${id}/plates/${plateId}`, { method: 'DELETE' }),
      /** The new order of the visible plates (hidden archived plates keep their positions). */
      reorder: (id: string, plateIds: string[]) =>
        http<void>(`/api/print-projects/${id}/plates/order`, { method: 'PUT', body: JSON.stringify({ plateIds }) }),
    },
    print: (id: string, plateId: string, spools: { spoolId: string; grams: number }[]) =>
      http<ProjectPrint>(`/api/print-projects/${id}/plates/${plateId}/prints`, {
        method: 'POST', body: JSON.stringify({ spools }),
      }),
    undoPrint: (id: string, plateId: string, printId: string) =>
      http<ProjectPrint>(`/api/print-projects/${id}/plates/${plateId}/prints/${printId}/undo`, { method: 'POST' }),
    redoPrint: (id: string, plateId: string, printId: string) =>
      http<ProjectPrint>(`/api/print-projects/${id}/plates/${plateId}/prints/${printId}/redo`, { method: 'POST' }),
  },
  dashboard: {
    summary: () => http<DashboardSummary>('/api/dashboard/summary'),
    usage: (days = 30) => http<DailySeries[]>(`/api/dashboard/usage?days=${days}`),
  },
}
