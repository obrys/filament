import { useEffect, useState } from 'react'
import { api, type ProjectPrintListItem } from '../api/client'
import { onChange } from '../realtime/useChangeStream'
import { ProjectPrintsTable } from './ProjectPrintsTable'

/** The "Prints" tab: every print of every project and plate, newest first, with undo/redo where allowed. */
export function PrintsTab({ onCount }: { onCount?: (n: number) => void }) {
  const [items, setItems] = useState<ProjectPrintListItem[] | null>(null)

  const load = () => {
    api.printProjects.listPrints()
      .then(r => { setItems(r.items); onCount?.(r.items.length) })
      .catch(console.error)
  }
  useEffect(() => {
    load()
    return onChange(m => {
      if (m.resource === 'print-project' || (m.resource === 'spool' && !m.id)) load()
    })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  if (!items) return <p className="muted">Loading…</p>
  return (
    <ProjectPrintsTable
      rows={items.map(i => ({
        print: i.print, projectId: i.projectId, projectTitle: i.projectTitle, projectIsArchived: i.projectIsArchived,
      }))}
      showProject
      onChanged={load}
      emptyText="Print a plate of a project to see it here." />
  )
}
