import { useEffect, useMemo, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { api, type FilamentType, type PlateDetail as PlateDetailData } from '../api/client'
import { onChange } from '../realtime/useChangeStream'
import { PlateTypes } from '../components/PlateList'
import { PlateActions, RenameForm } from '../components/PlateParts'
import { ProjectPrintsTable } from '../components/ProjectPrintsTable'
import { TypeLinesEditor, linesFrom, toTypeLines, validateLines, type Line } from '../components/TypeLinesEditor'
import { IconArrowLeft, IconHistory } from '../components/icons'

/** Inline editor of a plate's type lines ("Edit types"); a failure is shown inline and nothing is saved. */
function EditTypes({ projectId, plate, allTypes, onSaved, onCancel }: {
  projectId: string
  plate: PlateDetailData['plate']
  allTypes: FilamentType[]
  onSaved: () => void
  onCancel: () => void
}) {
  const [lines, setLines] = useState<Line[]>(() => linesFrom(plate.types))
  const [error, setError] = useState<string | null>(null)
  const linesError = useMemo(() => validateLines(lines), [lines])

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    if (linesError) return
    try {
      await api.printProjects.plates.updateTypes(projectId, plate.id, toTypeLines(lines))
      onSaved()
    } catch (err: any) { setError(err.message) }
  }

  return (
    <form className="card card--accent" onSubmit={submit} data-testid="edit-types-form" style={{ marginTop: '1rem' }}>
      <h3>Edit types</h3>
      <TypeLinesEditor types={allTypes} lines={lines} onChange={l => { setLines(l); setError(null) }} />
      {(error ?? linesError) && <p className="form-error" role="alert">{error ?? linesError}</p>}
      <div className="toolbar" style={{ marginTop: '0.85rem' }}>
        <button type="submit" disabled={linesError !== null}>Save types</button>
        <button type="button" className="ghost" onClick={onCancel}>Cancel</button>
      </div>
    </form>
  )
}

export function PlateDetail() {
  const { id = '', plateId = '' } = useParams()
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const [data, setData] = useState<PlateDetailData | null>(null)
  const [types, setTypes] = useState<Record<string, FilamentType>>({})
  const [editing, setEditing] = useState(() => params.get('edit') === '1')
  const [renaming, setRenaming] = useState(false)
  const highlight = params.get('highlight')

  const load = async () => {
    try {
      // Fetch everything before touching state, so the editor never mounts without the type list.
      const d = await api.printProjects.plates.get(id, plateId)
      const typeMap = Object.fromEntries((await api.types.list()).items.map(t => [t.id, t]))
      setData(d)
      setTypes(typeMap)
    } catch (e) {
      // The plate (or project) no longer exists — e.g. deleted from another browser.
      console.error(e)
      navigate(`/print-projects/${id}`, { replace: true })
    }
  }
  useEffect(() => {
    load()
    return onChange(m => {
      if (m.resource === 'print-project' && (!m.id || m.id === id)) load()
      if (m.resource === 'spool' && !m.id) load()
    })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id, plateId])

  if (!data) return <p className="muted">Loading…</p>
  const { plate } = data
  const readOnly = data.projectIsArchived || plate.isArchived

  const closeEdit = () => {
    setEditing(false)
    if (params.get('edit') === '1') {
      const next = new URLSearchParams(params)
      next.delete('edit')
      setParams(next, { replace: true })
    }
  }

  return (
    <>
      <Link to={`/print-projects/${data.projectId}`} className="back-link" data-testid="back-to-project">
        <IconArrowLeft style={{ width: 15, height: 15 }} /> {data.projectTitle}
      </Link>

      <section className="spool-hero project-hero">
        <div className="spool-hero__body" style={{ flex: 1 }}>
          <h1 data-testid="plate-title">
            {plate.name}
            {plate.isArchived && <span className="badge badge--archived" style={{ marginLeft: '0.5rem' }}>Archived</span>}
          </h1>
          <p className="muted" style={{ margin: '0.25rem 0 0.5rem' }}>
            Plate of <Link to={`/print-projects/${data.projectId}`}>{data.projectTitle}</Link>
            {data.projectIsArchived && ' (archived project)'}
          </p>

          {renaming && (
            <RenameForm projectId={data.projectId} plate={plate}
              onDone={() => { setRenaming(false); load() }} onCancel={() => setRenaming(false)} />
          )}

          <PlateTypes plate={plate} types={types} />

          <div className="meta-row" style={{ marginTop: '0.75rem' }}>
            <PlateActions projectId={data.projectId} projectArchived={data.projectIsArchived} plate={plate}
              onRename={() => setRenaming(true)} onChanged={load}
              onDeleted={() => navigate(`/print-projects/${data.projectId}`)} />
          </div>
        </div>
      </section>

      {editing && !readOnly && (
        <EditTypes projectId={data.projectId} plate={plate} allTypes={Object.values(types)}
          onSaved={() => { closeEdit(); load() }} onCancel={closeEdit} />
      )}

      <div className="section-title">
        <IconHistory style={{ width: 18, height: 18, color: 'var(--accent)' }} />
        <h2>Plate prints</h2>
        <span className="section-title__rule" />
        <span className="muted mono">{data.prints.length} prints</span>
      </div>

      <ProjectPrintsTable
        rows={data.prints.map(print => ({
          print, projectId: data.projectId, projectTitle: data.projectTitle, projectIsArchived: data.projectIsArchived,
        }))}
        showPlate={false}
        highlight={highlight}
        onChanged={load}
        emptyText="Use the Print action to enter this plate's consumption." />
    </>
  )
}
