import { useMemo, useState } from 'react'
import { api, type FilamentType, type PrintProject } from '../api/client'
import { TypeLinesEditor, newLine, toTypeLines, validateLines, type Line } from './TypeLinesEditor'

const MAX_TITLE = 256
const MAX_DESCRIPTION = 1024
const MAX_URL = 1024

/** Mirrors the server's PrintProjectRules.ValidateProject. */
function validateProject(title: string, description: string, url: string): string | null {
  if (!title.trim()) return 'Title is required.'
  if (title.length > MAX_TITLE) return `Title must be at most ${MAX_TITLE} characters.`
  if (description.length > MAX_DESCRIPTION) return `Description must be at most ${MAX_DESCRIPTION} characters.`
  if (url.length > MAX_URL) return `URL must be at most ${MAX_URL} characters.`
  return null
}

/**
 * Shared create/edit form for print projects. Without `project` it creates: it also collects the
 * type lines of the first plate ("Plate 1"). With `project` it edits title, URL and description
 * only (plates are managed on the project detail page). Server-side validation re-checks
 * everything; API errors surface via alert.
 */
export function ProjectForm({ types, project, onSaved }: {
  types: FilamentType[]
  project?: PrintProject
  onSaved: () => void
}) {
  const [title, setTitle] = useState(project?.title ?? '')
  const [description, setDescription] = useState(project?.description ?? '')
  const [url, setUrl] = useState(project?.url ?? '')
  const [lines, setLines] = useState<Line[]>([newLine(types)])

  const error = useMemo(
    () => validateProject(title, description, url) ?? (project ? null : validateLines(lines)),
    [title, description, url, lines, project],
  )

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    if (error) return
    try {
      if (project) {
        await api.printProjects.update(project.id, { title, description: description || null, url: url || null })
      } else {
        await api.printProjects.create({
          title, description: description || null, url: url || null, types: toTypeLines(lines),
        })
      }
      onSaved()
    } catch (err: any) { alert(err.message) }
  }

  return (
    <form className="card card--accent" onSubmit={submit} style={{ marginTop: '1rem' }} data-testid="project-form">
      <h3>{project ? 'Edit project' : 'New project'}</h3>
      <div className="grid">
        <label>Title
          <input value={title} onChange={e => setTitle(e.target.value)} maxLength={MAX_TITLE} placeholder="Benchy v3" />
        </label>
        <label>URL
          <input value={url} onChange={e => setUrl(e.target.value)} maxLength={MAX_URL} placeholder="https://…" />
        </label>
      </div>
      <label style={{ display: 'block' }}>Description
        <textarea value={description} onChange={e => setDescription(e.target.value)} maxLength={MAX_DESCRIPTION} rows={3} />
      </label>

      {!project && <TypeLinesEditor types={types} lines={lines} onChange={setLines} />}

      {error && <p className="form-error" role="alert">{error}</p>}
      <button type="submit" disabled={error !== null} style={{ marginTop: '0.85rem' }}>
        {project ? 'Save changes' : 'Create'}
      </button>
    </form>
  )
}
