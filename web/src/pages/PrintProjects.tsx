import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { api, type PrintProject, type FilamentType } from '../api/client'
import { onChange } from '../realtime/useChangeStream'
import { ProjectForm } from '../components/ProjectForm'
import { PrintsTab } from '../components/PrintsTab'
import { TypeLine } from '../components/spool-bits'
import { IconArchive, IconClose, IconInbox, IconPencil, IconPlus, IconPrinter, IconTrash } from '../components/icons'

/** Dialog listing the active plates of a project (in plate order); choosing one opens its print page. */
function PlateChooser({ project, onClose }: { project: PrintProject; onClose: () => void }) {
  const active = project.plates.filter(p => !p.isArchived)
  return (
    <div className="version-overlay">
      <div className="card print-dialog" role="dialog" aria-label="Choose plate">
        <div style={{ display: 'flex', alignItems: 'center', gap: '0.5rem' }}>
          <h2 style={{ margin: 0 }}>Choose a plate to print</h2>
          <span className="spacer" />
          <button className="icon-btn" onClick={onClose} aria-label="Close"><IconClose /></button>
        </div>
        <p className="muted">{project.title}</p>
        <div className="plate-chooser" data-testid="plate-chooser">
          {active.map(p => (
            <Link key={p.id} to={`/print-projects/${project.id}/plates/${p.id}/print`} className="button-link plate-chooser__item"
              data-testid="chooser-plate">
              <IconPrinter style={{ width: 16, height: 16 }} /> {p.name}
            </Link>
          ))}
        </div>
      </div>
    </div>
  )
}

export function PrintProjects() {
  const [params, setParams] = useSearchParams()
  const tab = params.get('tab') === 'prints' ? 'prints' : 'projects'
  const selectTab = (next: 'projects' | 'prints') => {
    const p = new URLSearchParams(params)
    if (next === 'prints') p.set('tab', 'prints'); else p.delete('tab')
    setParams(p)
  }
  const [chooser, setChooser] = useState<PrintProject | null>(null)
  const [printCount, setPrintCount] = useState<number | null>(null)
  const [projects, setProjects] = useState<PrintProject[]>([])
  const [types, setTypes] = useState<Record<string, FilamentType>>({})
  const [showArchived, setShowArchived] = useState(false)
  const [showForm, setShowForm] = useState(false)

  const load = () => {
    api.printProjects.list(showArchived).then(r => setProjects(r.items)).catch(console.error)
    api.types.list().then(r => setTypes(Object.fromEntries(r.items.map(t => [t.id, t])))).catch(console.error)
  }
  useEffect(() => {
    load()
    return onChange(m => { if (m.resource === 'print-project') load() })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [showArchived])

  const act = async (fn: () => Promise<unknown>) => {
    try { await fn(); load() } catch (err: any) { alert(err.message) }
  }

  const archive = async (p: PrintProject) => {
    if (p.isArchived) {
      if (!confirm(`Unarchive "${p.title}"?`)) return
      await act(() => api.printProjects.unarchive(p.id))
    } else {
      if (!confirm(`Archive "${p.title}"? An archived project cannot be printed or edited.`)) return
      await act(() => api.printProjects.archive(p.id))
    }
  }

  const remove = async (p: PrintProject) => {
    if (!confirm(`Delete project "${p.title}"? This removes the project, all of its prints and the linked spool events.`)) return
    await act(() => api.printProjects.delete(p.id))
  }

  // The project-level Print action: a direct link with exactly one active plate, a plate chooser
  // with several, nothing for an archived project or one without an active plate.
  const printTarget = (p: PrintProject) => {
    if (p.isArchived) return null
    const active = p.plates.filter(pl => !pl.isArchived)
    if (active.length === 0) return null
    if (active.length === 1) {
      return (
        <Link to={`/print-projects/${p.id}/plates/${active[0].id}/print`} className="link" title="Print">
          <IconPrinter style={{ width: 15, height: 15 }} /> Print
        </Link>
      )
    }
    return (
      <button className="link" title="Print" onClick={() => setChooser(p)}>
        <IconPrinter style={{ width: 15, height: 15 }} /> Print
      </button>
    )
  }

  return (
    <>
      <div className="page-head">
        <div>
          <h1>Print projects</h1>
          <p className="page-head__sub">
            {tab === 'prints'
              ? `${printCount ?? 0} print${printCount === 1 ? '' : 's'} across all projects and plates.`
              : `${projects.length} project${projects.length === 1 ? '' : 's'} in view — reusable plates for entering prints.`}
          </p>
        </div>
      </div>

      <div className="tabs" role="tablist" data-testid="project-tabs">
        <button role="tab" aria-selected={tab === 'projects'} className={`tab${tab === 'projects' ? ' tab--active' : ''}`}
          onClick={() => selectTab('projects')}>Projects</button>
        <button role="tab" aria-selected={tab === 'prints'} className={`tab${tab === 'prints' ? ' tab--active' : ''}`}
          onClick={() => selectTab('prints')}>Prints</button>
      </div>

      {tab === 'prints' && <PrintsTab onCount={setPrintCount} />}

      {tab === 'projects' && <>
      <div className="toolbar">
        <button onClick={() => setShowForm(s => !s)}>
          {showForm ? <><IconClose /> Close</> : <><IconPlus /> New project</>}
        </button>
        <label className={`control${showArchived ? ' control--on' : ''}`}>
          <input type="checkbox" checked={showArchived}
            onChange={e => setShowArchived(e.target.checked)} /> Show archived
        </label>
      </div>

      {showForm && (
        <ProjectForm
          types={Object.values(types)}
          onSaved={() => { setShowForm(false); load() }}
        />
      )}

      <div className="card card--flush table-wrap" style={{ marginTop: '1rem' }}>
        <table>
          <thead>
            <tr><th>Project</th><th>Plates</th><th>Last activity</th><th></th></tr>
          </thead>
          <tbody>
            {projects.map(p => (
              <tr key={p.id}>
                <td data-label="Project">
                  <Link to={`/print-projects/${p.id}`} className="project-title">{p.title}</Link>{' '}
                  {p.isArchived && <span className="badge badge--archived">Archived</span>}
                </td>
                <td data-label="Plates" data-testid="plate-summary">
                  {p.plates.filter(pl => !pl.isArchived).map(pl => (
                    <div key={pl.id} className="plate-summary__line">
                      <strong>{pl.name}:</strong>{' '}
                      {pl.types.map((t, i) => {
                        const ft = types[t.filamentTypeId]
                        return (
                          <span key={t.filamentTypeId}>
                            {i > 0 && <span className="muted">, </span>}
                            {ft ? <TypeLine type={ft} /> : <span className="mono muted">{t.filamentTypeId}</span>}
                            <span className="muted"> · {t.grams} g</span>
                          </span>
                        )
                      })}
                    </div>
                  ))}
                  {p.plates.every(pl => pl.isArchived) && <span className="muted">No active plates</span>}
                </td>
                <td data-label="Last activity" className="muted mono">{new Date(p.effectiveAt).toLocaleString()}</td>
                <td data-label="">
                  <span className="row-actions">
                    {printTarget(p)}
                    {!p.isArchived && (
                      <Link to={`/print-projects/${p.id}?edit=1`} className="link" title="Edit">
                        <IconPencil style={{ width: 15, height: 15 }} /> Edit
                      </Link>
                    )}
                    <button className="link" onClick={() => archive(p)} title={p.isArchived ? 'Unarchive' : 'Archive'}>
                      <IconArchive style={{ width: 15, height: 15 }} /> {p.isArchived ? 'Unarchive' : 'Archive'}
                    </button>
                    {p.isArchived && !p.hasEnabledPrints && (
                      <button className="link link--danger" onClick={() => remove(p)} title="Delete">
                        <IconTrash style={{ width: 15, height: 15 }} /> Delete
                      </button>
                    )}
                  </span>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {projects.length === 0 && (
          <div className="empty-state">
            <IconInbox />
            <strong>No print projects here</strong>
            <span>{showArchived ? 'No projects at all — create the first one to get started.' : 'Create a project, or enable "Show archived".'}</span>
          </div>
        )}
      </div>
      </>}

      {chooser && <PlateChooser project={chooser} onClose={() => setChooser(null)} />}
    </>
  )
}
