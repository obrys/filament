import { useEffect, useRef } from 'react'
import { Link } from 'react-router'
import { api, type ProjectPrint } from '../api/client'

/** A print together with the project context the table may need to show or act on. */
export type PrintRow = {
  print: ProjectPrint
  projectId: string
  projectTitle: string
  projectIsArchived: boolean
}

/**
 * Prints table shared by the project detail, the plate detail and the "Prints" tab. Undo/redo is
 * withheld when the project or the print's plate is archived (read-only). `highlight` marks and
 * scrolls the print row (?highlight=<printId>).
 */
export function ProjectPrintsTable({ rows, showProject = false, showPlate = true, highlight, onChanged, emptyText }: {
  rows: PrintRow[]
  showProject?: boolean
  showPlate?: boolean
  highlight?: string | null
  onChanged: () => void
  emptyText: string
}) {
  const highlightRef = useRef<HTMLTableRowElement>(null)
  useEffect(() => {
    if (highlight && highlightRef.current) highlightRef.current.scrollIntoView({ block: 'center' })
  }, [highlight, rows.length])

  const toggle = async (row: PrintRow) => {
    const { print } = row
    try {
      if (print.isDisabled) await api.printProjects.redoPrint(row.projectId, print.plateId, print.id)
      else await api.printProjects.undoPrint(row.projectId, print.plateId, print.id)
      onChanged()
    } catch (err: any) { alert(err.message) }
  }

  return (
    <div className="card card--flush table-wrap">
      <table>
        <thead>
          <tr>
            <th>When</th>
            {showProject && <th>Project</th>}
            {showPlate && <th>Plate</th>}
            <th>Spools</th>
            <th>Status</th>
            <th></th>
          </tr>
        </thead>
        <tbody>
          {rows.map(row => {
            const pr = row.print
            const isHighlighted = pr.id === highlight
            const canToggle = !row.projectIsArchived && !pr.plateIsArchived
            return (
              <tr key={pr.id} data-print-id={pr.id}
                ref={isHighlighted ? highlightRef : undefined}
                className={[pr.isDisabled ? 'event-disabled' : '', isHighlighted ? 'is-highlighted' : ''].join(' ').trim()}
                data-testid={isHighlighted ? 'highlighted-print' : 'print-row'}>
                <td data-label="When" className="muted mono">{new Date(pr.occurredAt).toLocaleString()}</td>
                {showProject && (
                  <td data-label="Project">
                    <Link to={`/print-projects/${row.projectId}`} className="project-title">{row.projectTitle}</Link>
                  </td>
                )}
                {showPlate && (
                  <td data-label="Plate">
                    <Link to={`/print-projects/${row.projectId}/plates/${pr.plateId}`} className="plate-link">{pr.plateName}</Link>
                    {pr.plateIsArchived && <> <span className="badge badge--archived">Archived</span></>}
                  </td>
                )}
                <td data-label="Spools">
                  {pr.events.map(ev => (
                    <div key={ev.spoolEventId}>
                      <Link to={`/spools/${ev.spoolId}?highlight=${ev.spoolEventId}`} className="id-pill">{ev.spoolId}</Link>
                      {ev.brand && <span className="muted"> {ev.material} {ev.type} · {ev.color}</span>}
                      <span className="num is-neg"> −{ev.grams} g</span>
                    </div>
                  ))}
                </td>
                <td data-label="Status" data-testid="print-status">{pr.isDisabled ? 'Undone' : 'Active'}</td>
                <td data-label="">
                  {canToggle && (
                    <button className="link" onClick={() => toggle(row)}>{pr.isDisabled ? 'Redo' : 'Undo'}</button>
                  )}
                </td>
              </tr>
            )
          })}
        </tbody>
      </table>
      {rows.length === 0 && (
        <div className="empty-state">
          <strong>No prints yet</strong>
          <span>{emptyText}</span>
        </div>
      )}
    </div>
  )
}
