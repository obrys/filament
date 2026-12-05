import { useState } from 'react'
import { Link } from 'react-router'
import { api, type PrintProjectPlate } from '../api/client'
import { IconArchive, IconPencil, IconPrinter, IconTrash } from './icons'

const ico = { width: 15, height: 15 }

/** Inline rename form of a plate; a failure is shown inline (visible error) and nothing changes. */
export function RenameForm({ projectId, plate, onDone, onCancel }: {
  projectId: string
  plate: PrintProjectPlate
  onDone: () => void
  onCancel: () => void
}) {
  const [name, setName] = useState(plate.name)
  const [error, setError] = useState<string | null>(null)

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    try {
      await api.printProjects.plates.rename(projectId, plate.id, name)
      onDone()
    } catch (err: any) { setError(err.message) }
  }

  return (
    <form className="plate-rename" onSubmit={submit} data-testid="rename-form">
      <input aria-label="Plate name" value={name} autoFocus
        onChange={e => { setName(e.target.value); setError(null) }} />
      <button type="submit">Save</button>
      <button type="button" className="ghost" onClick={onCancel}>Cancel</button>
      {error && <p className="form-error" role="alert" style={{ flexBasis: '100%' }}>{error}</p>}
    </form>
  )
}

/**
 * The per-plate actions, shared by the project detail rows and the plate detail page. Each action
 * takes effect immediately. Archived plates and plates of an archived project are read-only:
 * Print/Edit types/Archive/Unarchive/Delete/Rename availability follows the specification.
 */
export function PlateActions({ projectId, projectArchived, plate, onRename, onChanged, onDeleted }: {
  projectId: string
  projectArchived: boolean
  plate: PrintProjectPlate
  onRename: () => void
  onChanged: () => void
  onDeleted: () => void
}) {
  const act = async (fn: () => Promise<unknown>, done: () => void = onChanged) => {
    try { await fn(); done() } catch (err: any) { alert(err.message) }
  }

  const toggleArchived = () => {
    if (plate.isArchived) {
      if (!confirm(`Unarchive plate "${plate.name}"?`)) return
      act(() => api.printProjects.plates.unarchive(projectId, plate.id))
    } else {
      if (!confirm(`Archive plate "${plate.name}"? An archived plate cannot be edited or printed.`)) return
      act(() => api.printProjects.plates.archive(projectId, plate.id))
    }
  }

  const remove = () => {
    if (!confirm(`Delete plate "${plate.name}"? This removes the plate, its undone prints and the linked spool events.`)) return
    act(() => api.printProjects.plates.delete(projectId, plate.id), onDeleted)
  }

  if (projectArchived) return null
  const base = `/print-projects/${projectId}/plates/${plate.id}`
  return (
    <span className="row-actions" data-testid="plate-actions">
      {!plate.isArchived && (
        <Link to={`${base}/print`} className="link" title="Print">
          <IconPrinter style={ico} /> Print
        </Link>
      )}
      {!plate.isArchived && (
        <Link to={`${base}?edit=1`} className="link" title="Edit types">
          <IconPencil style={ico} /> Edit types
        </Link>
      )}
      <button className="link" onClick={onRename} title="Rename"><IconPencil style={ico} /> Rename</button>
      <button className="link" onClick={toggleArchived} title={plate.isArchived ? 'Unarchive' : 'Archive'}>
        <IconArchive style={ico} /> {plate.isArchived ? 'Unarchive' : 'Archive'}
      </button>
      {plate.isArchived && (
        <button className="link link--danger" onClick={remove} disabled={plate.hasEnabledPrints}
          title={plate.hasEnabledPrints ? 'Undo every print of this plate before deleting it' : 'Delete'}>
          <IconTrash style={ico} /> Delete
        </button>
      )}
    </span>
  )
}
