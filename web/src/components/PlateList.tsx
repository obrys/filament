import { useEffect, useMemo, useState } from 'react'
import { Link } from 'react-router'
import {
  DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent,
} from '@dnd-kit/core'
import {
  SortableContext, arrayMove, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy,
} from '@dnd-kit/sortable'
import { CSS } from '@dnd-kit/utilities'
import { api, type FilamentType, type PrintProject, type PrintProjectPlate } from '../api/client'
import { TypeLine } from './spool-bits'
import { IconGrip, IconInbox, IconPlus } from './icons'
import { PlateActions, RenameForm } from './PlateParts'
import { TypeLinesEditor, newLine, toTypeLines, validateLines, type Line } from './TypeLinesEditor'

/** The type lines of a plate with their grams (read-only). */
export function PlateTypes({ plate, types }: { plate: PrintProjectPlate; types: Record<string, FilamentType> }) {
  return (
    <div className="plate-types">
      {plate.types.map(t => {
        const ft = types[t.filamentTypeId]
        return (
          <div key={t.filamentTypeId} data-testid="plate-type">
            {ft ? <TypeLine type={ft} /> : <span className="mono muted">{t.filamentTypeId}</span>}
            <span className="muted"> · {t.grams} g</span>
          </div>
        )
      })}
    </div>
  )
}

function PlateRow({ project, plate, types, draggable, onChanged }: {
  project: PrintProject
  plate: PrintProjectPlate
  types: Record<string, FilamentType>
  draggable: boolean
  onChanged: () => void
}) {
  const [renaming, setRenaming] = useState(false)
  const { attributes, listeners, setNodeRef, setActivatorNodeRef, transform, transition, isDragging } =
    useSortable({ id: plate.id, disabled: !draggable })
  const style = { transform: CSS.Transform.toString(transform), transition, opacity: isDragging ? 0.6 : 1 }

  return (
    <div ref={setNodeRef} style={style} className={`plate-row${plate.isArchived ? ' plate-row--archived' : ''}`}
      data-testid="plate-row" data-plate-name={plate.name}>
      {draggable && (
        <button type="button" ref={setActivatorNodeRef} className="plate-handle" data-testid="plate-handle"
          aria-label={`Drag to reorder ${plate.name}`} {...attributes} {...listeners}>
          <IconGrip style={{ width: 18, height: 18 }} />
        </button>
      )}
      <div className="plate-row__body">
        <div className="plate-row__title">
          {renaming ? (
            <RenameForm projectId={project.id} plate={plate}
              onDone={() => { setRenaming(false); onChanged() }} onCancel={() => setRenaming(false)} />
          ) : (
            <>
              <Link to={`/print-projects/${project.id}/plates/${plate.id}`} className="plate-link" data-testid="plate-name">
                {plate.name}
              </Link>
              {plate.isArchived && <span className="badge badge--archived">Archived</span>}
            </>
          )}
        </div>
        <PlateTypes plate={plate} types={types} />
      </div>
      <PlateActions projectId={project.id} projectArchived={project.isArchived} plate={plate}
        onRename={() => setRenaming(true)} onChanged={onChanged} onDeleted={onChanged} />
    </div>
  )
}

/** "Add plate" form: optional name (default "Plate N" is chosen by the server) plus type lines. */
function AddPlateForm({ project, allTypes, onAdded }: {
  project: PrintProject
  allTypes: FilamentType[]
  onAdded: () => void
}) {
  const [name, setName] = useState('')
  const [lines, setLines] = useState<Line[]>([newLine(allTypes)])
  const [error, setError] = useState<string | null>(null)
  const linesError = useMemo(() => validateLines(lines), [lines])

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    if (linesError) return
    try {
      // An empty field asks for the default name; anything else (even blanks) is sent as typed.
      await api.printProjects.plates.add(project.id, { name: name === '' ? null : name, types: toTypeLines(lines) })
      onAdded()
    } catch (err: any) { setError(err.message) }
  }

  return (
    <form className="card card--accent" onSubmit={submit} data-testid="add-plate-form" style={{ marginTop: '0.75rem' }}>
      <h3>Add plate</h3>
      <label style={{ display: 'block' }}>Plate name
        <input aria-label="New plate name" value={name} placeholder="Plate N (default)"
          onChange={e => { setName(e.target.value); setError(null) }} />
      </label>
      <TypeLinesEditor types={allTypes} lines={lines} onChange={l => { setLines(l); setError(null) }} />
      {(error ?? linesError) && <p className="form-error" role="alert">{error ?? linesError}</p>}
      <button type="submit" disabled={linesError !== null} style={{ marginTop: '0.85rem' }}>Add plate</button>
    </form>
  )
}

/**
 * The plate list of a project: drag-and-drop ordering (`@dnd-kit`, pointer/touch/keyboard), a
 * "Show archived" filter (off by default) and the "Add plate" action. Everything that changes
 * data is hidden for an archived project (read-only).
 */
export function PlateList({ project, types, onChanged }: {
  project: PrintProject
  types: Record<string, FilamentType>
  onChanged: () => void
}) {
  const [showArchived, setShowArchived] = useState(false)
  const [showAdd, setShowAdd] = useState(false)
  const visibleFromProps = useMemo(
    () => project.plates.filter(p => showArchived || !p.isArchived),
    [project.plates, showArchived],
  )
  // Local order so a drop is reflected immediately; re-synced whenever the server data changes.
  const [visible, setVisible] = useState(visibleFromProps)
  useEffect(() => setVisible(visibleFromProps), [visibleFromProps])

  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 5 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }),
  )

  const onDragEnd = async (event: DragEndEvent) => {
    const { active, over } = event
    if (!over || active.id === over.id) return
    const from = visible.findIndex(p => p.id === active.id)
    const to = visible.findIndex(p => p.id === over.id)
    if (from < 0 || to < 0) return
    const next = arrayMove(visible, from, to)
    setVisible(next)
    try {
      await api.printProjects.plates.reorder(project.id, next.map(p => p.id))
    } catch (err: any) { alert(err.message) }
    onChanged()
  }

  const allTypes = useMemo(() => Object.values(types), [types])
  const draggable = !project.isArchived

  return (
    <section data-testid="plates-section">
      <div className="toolbar">
        <h2 style={{ margin: 0 }}>Plates</h2>
        <label className={`control${showArchived ? ' control--on' : ''}`}>
          <input type="checkbox" checked={showArchived} data-testid="show-archived-plates"
            onChange={e => setShowArchived(e.target.checked)} /> Show archived
        </label>
        {!project.isArchived && (
          <button onClick={() => setShowAdd(s => !s)} data-testid="add-plate">
            <IconPlus /> Add plate
          </button>
        )}
      </div>

      {showAdd && !project.isArchived && (
        <AddPlateForm project={project} allTypes={allTypes} onAdded={() => { setShowAdd(false); onChanged() }} />
      )}

      <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
        <SortableContext items={visible.map(p => p.id)} strategy={verticalListSortingStrategy}>
          <div className="plate-list" data-testid="plate-list">
            {visible.map(p => (
              <PlateRow key={p.id} project={project} plate={p} types={types} draggable={draggable} onChanged={onChanged} />
            ))}
          </div>
        </SortableContext>
      </DndContext>

      {visible.length === 0 && (
        <div className="card empty-state" data-testid="plates-empty">
          <IconInbox />
          <strong>{project.plates.length === 0 ? 'No plates' : 'No active plates'}</strong>
          <span>
            {project.plates.length === 0
              ? 'This project has no plates. Add a plate to be able to print it.'
              : 'Every plate is archived. Enable "Show archived" or add a plate.'}
          </span>
        </div>
      )}
    </section>
  )
}
