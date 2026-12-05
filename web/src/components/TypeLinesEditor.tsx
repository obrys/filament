import type { FilamentType, TypeLine } from '../api/client'
import { IconClose, IconPlus } from './icons'

/** One editable type line; grams stays '' while the input is empty. */
export type Line = { filamentTypeId: string; grams: number | '' }

export const newLine = (types: FilamentType[]): Line => ({ filamentTypeId: types[0]?.id ?? '', grams: '' })

export const linesFrom = (types: { filamentTypeId: string; grams: number }[]): Line[] =>
  types.map(t => ({ filamentTypeId: t.filamentTypeId, grams: t.grams }))

export const toTypeLines = (lines: Line[]): TypeLine[] =>
  lines.map(l => ({ filamentTypeId: l.filamentTypeId, grams: Number(l.grams) }))

/** Mirrors the server's PrintProjectRules.ValidateTypes (visible inline error + disabled submit). */
export function validateLines(lines: Line[]): string | null {
  if (lines.length === 0) return 'Add at least one filament type.'
  const seen = new Set<string>()
  for (const line of lines) {
    if (!line.filamentTypeId) return 'Pick a filament type for every line.'
    if (seen.has(line.filamentTypeId)) return `Filament type ${line.filamentTypeId} is defined more than once.`
    seen.add(line.filamentTypeId)
    const grams = Number(line.grams)
    if (line.grams === '' || !Number.isInteger(grams) || grams < 1) {
      return `Grams for ${line.filamentTypeId} must be a positive whole number.`
    }
  }
  return null
}

/**
 * The filament-type lines (type + grams) of a plate pattern. Shared by the project create form,
 * the "Add plate" form and the plate "Edit types" editor.
 */
export function TypeLinesEditor({ types, lines, onChange }: {
  types: FilamentType[]
  lines: Line[]
  onChange: (lines: Line[]) => void
}) {
  const setLine = (index: number, patch: Partial<Line>) =>
    onChange(lines.map((l, i) => (i === index ? { ...l, ...patch } : l)))

  return (
    <>
      <h4 style={{ marginBottom: '0.35rem' }}>Filament types</h4>
      {lines.map((line, i) => (
        <div className="grid grid--type-line" key={i} data-testid="project-type-line">
          <label>Filament type
            <select value={line.filamentTypeId} onChange={e => setLine(i, { filamentTypeId: e.target.value })}>
              {types.map(t => <option key={t.id} value={t.id}>{t.id} — {t.brand} · {t.material} · {t.type} · {t.color}</option>)}
            </select>
          </label>
          <label>Grams
            <input type="number" min={1} step={1} aria-label={`Grams for type ${i + 1}`}
              value={line.grams} onChange={e => setLine(i, { grams: e.target.value === '' ? '' : +e.target.value })} />
          </label>
          <button type="button" className="icon-btn" title="Remove line" aria-label="Remove line"
            onClick={() => onChange(lines.filter((_, j) => j !== i))}>
            <IconClose />
          </button>
        </div>
      ))}
      <button type="button" className="ghost" onClick={() => onChange([...lines, newLine(types)])}>
        <IconPlus /> Add type
      </button>
    </>
  )
}
