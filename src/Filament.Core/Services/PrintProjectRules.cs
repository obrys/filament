using Filament.Core.Abstractions;
using Filament.Core.Domain;

namespace Filament.Core.Services;

/// <summary>
/// Pure domain rules for print projects: the effective list date, the list ordering, definition
/// validation, the archive/delete guards, and the planning of a project print (one print event per
/// slot, built on <see cref="SpoolLifecycle.PlanConsume"/>, plus an explicit Open event for every
/// spool that is still sealed).
/// </summary>
public static class PrintProjectRules
{
    public const int MaxTitleLength = 256;
    public const int MaxDescriptionLength = 1024;
    public const int MaxUrlLength = 1024;
    public const int MaxPlateNameLength = 256;

    /// <summary>
    /// The date a project sorts by: its archived date when archived, else the newest enabled
    /// project print, else its creation date. Undone prints do not count.
    /// </summary>
    public static DateTimeOffset EffectiveDate(PrintProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.ArchivedAt is { } archived) return archived;
        var enabledPrints = project.Prints.Where(p => !p.IsDisabled).Select(p => p.OccurredAt).ToList();
        return enabledPrints.Count > 0 ? enabledPrints.Max() : project.CreatedAt;
    }

    /// <summary>
    /// List order: newest effective date first; ties break by title A–Z (ordinal), then project id.
    /// </summary>
    public static int Compare(PrintProject a, PrintProject b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var cmp = EffectiveDate(b).CompareTo(EffectiveDate(a));
        if (cmp != 0) return cmp;
        cmp = string.CompareOrdinal(a.Title, b.Title);
        if (cmp != 0) return cmp;
        return string.CompareOrdinal(a.Id, b.Id);
    }

    /// <summary>
    /// Validates the project-level fields (create or update). Throws
    /// <see cref="InvalidOperationException"/>/<see cref="ArgumentOutOfRangeException"/> with a
    /// user-presentable message on the first violation.
    /// </summary>
    public static void ValidateProject(string? title, string? description, string? url)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new InvalidOperationException("Title is required.");
        if (title.Length > MaxTitleLength)
            throw new ArgumentOutOfRangeException(nameof(title), $"Title must be at most {MaxTitleLength} characters.");
        if (description is not null && description.Length > MaxDescriptionLength)
            throw new ArgumentOutOfRangeException(nameof(description), $"Description must be at most {MaxDescriptionLength} characters.");
        if (url is not null && url.Length > MaxUrlLength)
            throw new ArgumentOutOfRangeException(nameof(url), $"URL must be at most {MaxUrlLength} characters.");
    }

    /// <summary>
    /// Validates a plate definition: at least one type line, each type at most once, grams a
    /// positive whole number. The same type may be used by different plates.
    /// </summary>
    public static void ValidateTypes(IReadOnlyList<PrintProjectType> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        if (types.Count == 0)
            throw new InvalidOperationException("A plate needs at least one filament type.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in types)
        {
            if (string.IsNullOrWhiteSpace(line.FilamentTypeId))
                throw new InvalidOperationException("Every line needs a filament type.");
            if (!seen.Add(line.FilamentTypeId))
                throw new InvalidOperationException($"Filament type '{line.FilamentTypeId}' is defined more than once.");
            if (line.Grams < 1)
                throw new InvalidOperationException($"Grams for type '{line.FilamentTypeId}' must be a positive whole number.");
        }
    }

    /// <summary>
    /// Validates a plate name and returns it trimmed: required, at most
    /// <see cref="MaxPlateNameLength"/> characters, unique within the project case-insensitively
    /// (archived plates included). <paramref name="exceptPlateId"/> excludes the plate being renamed.
    /// </summary>
    public static string ValidatePlateName(string? name, IEnumerable<ProjectPlate> plates, string? exceptPlateId = null)
    {
        ArgumentNullException.ThrowIfNull(plates);
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new InvalidOperationException("Plate name is required.");
        if (trimmed.Length > MaxPlateNameLength)
            throw new ArgumentOutOfRangeException(nameof(name), $"Plate name must be at most {MaxPlateNameLength} characters.");
        if (plates.Any(p => p.Id != exceptPlateId && string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"A plate named '{trimmed}' already exists in this project.");
        return trimmed;
    }

    /// <summary>"Plate N" with the smallest positive N that is not already used (case-insensitive).</summary>
    public static string NextDefaultPlateName(IEnumerable<string> existingNames)
    {
        ArgumentNullException.ThrowIfNull(existingNames);
        var used = new HashSet<string>(existingNames.Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
        for (var n = 1; ; n++)
        {
            var candidate = $"Plate {n}";
            if (!used.Contains(candidate)) return candidate;
        }
    }

    /// <summary>Archived projects are read-only except for unarchiving. <paramref name="action"/> is a verb phrase like "printed".</summary>
    public static void EnsureNotArchived(PrintProject project, string action)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.IsArchived)
            throw new InvalidOperationException($"An archived project cannot be {action} — unarchive it first.");
    }

    /// <summary>
    /// Plate-level read-only guard: both an archived project and an archived plate reject the
    /// action (print, edit types, undo, redo).
    /// </summary>
    public static void EnsurePlateNotArchived(PrintProject project, ProjectPlate plate, string action)
    {
        ArgumentNullException.ThrowIfNull(plate);
        EnsureNotArchived(project, action);
        if (plate.IsArchived)
            throw new InvalidOperationException($"An archived plate cannot be {action} — unarchive it first.");
    }

    /// <summary>Plates may be renamed at any time, except while the project itself is archived.</summary>
    public static void EnsurePlateRenamable(PrintProject project) => EnsureNotArchived(project, "changed");

    /// <summary>
    /// A project is deletable only when archived and without any enabled print on any plate.
    /// </summary>
    public static void EnsureDeletable(PrintProject project, IReadOnlyList<ProjectPrint> prints)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(prints);
        if (!project.IsArchived)
            throw new InvalidOperationException("Only an archived project can be deleted.");
        if (prints.Any(p => !p.IsDisabled))
            throw new InvalidOperationException("Undo every project print before deleting the project.");
    }

    /// <summary>
    /// A plate is deletable only when its project is not archived, the plate is archived and none
    /// of its prints is enabled.
    /// </summary>
    public static void EnsurePlateDeletable(PrintProject project, ProjectPlate plate, IReadOnlyList<ProjectPrint> prints)
    {
        ArgumentNullException.ThrowIfNull(plate);
        ArgumentNullException.ThrowIfNull(prints);
        EnsureNotArchived(project, "changed");
        if (!plate.IsArchived)
            throw new InvalidOperationException("Only an archived plate can be deleted.");
        if (prints.Any(p => p.PlateId == plate.Id && !p.IsDisabled))
            throw new InvalidOperationException("Undo every print of the plate before deleting it.");
    }

    /// <summary>
    /// Computes the full plate order after a reorder of the visible plates. The positions held by
    /// the requested plates are "slots"; the requested order is written into those slots in
    /// sequence, so plates absent from the request (hidden archived plates) keep their exact
    /// positions and their relative order. Returns the complete ordered plate-id list.
    /// </summary>
    public static IReadOnlyList<string> ReorderPlates(
        IReadOnlyList<ProjectPlate> stored, IReadOnlyList<string> requestedIds)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(requestedIds);
        if (requestedIds.Count == 0)
            throw new InvalidOperationException("The new plate order is empty.");
        var ordered = stored.OrderBy(p => p.Position).ThenBy(p => p.Id, StringComparer.Ordinal).Select(p => p.Id).ToList();
        var known = ordered.ToHashSet(StringComparer.Ordinal);
        var requested = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in requestedIds)
        {
            if (!known.Contains(id)) throw new InvalidOperationException($"Unknown plate '{id}'.");
            if (!requested.Add(id)) throw new InvalidOperationException($"Plate '{id}' appears more than once.");
        }
        var result = new List<string>(ordered);
        var next = 0;
        for (var i = 0; i < result.Count; i++)
            if (requested.Contains(result[i])) result[i] = requestedIds[next++];
        return result;
    }

    /// <summary>
    /// Validates the shape of a print selection (independent of spool state): one slot per type of
    /// the plate, a spool in every slot, at least 1 g per slot.
    /// </summary>
    public static void ValidateSelection(ProjectPlate plate, IReadOnlyList<PrintSelection> selection)
    {
        ArgumentNullException.ThrowIfNull(plate);
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Count != plate.Types.Count)
            throw new InvalidOperationException(
                "Every defined filament type needs exactly one spool in the print selection.");
        if (selection.Any(s => string.IsNullOrWhiteSpace(s.SpoolId)))
            throw new InvalidOperationException("Give a spool to every filament type before printing.");
        if (selection.Any(s => s.Grams < 1))
            throw new InvalidOperationException("Every spool in the print must get at least 1 g.");
    }

    /// <summary>
    /// Plans a project print: one <c>Print</c> event per slot (a spool used by several slots gets
    /// one event per slot), plus an explicit, independent <c>Opened</c> event for every spool that
    /// is still sealed (so the opening is an ordinary spool event that survives undo/redo of the
    /// print and can be undone on its own). Every type of the plate must be backed by a slot (no
    /// skipping); the grams summed per spool must fit its remaining balance; finished spools are
    /// rejected. All validation happens before any plan is returned, so a violation changes nothing.
    /// </summary>
    public static ProjectPrintPlan PlanPrint(
        PrintProject project,
        ProjectPlate plate,
        IReadOnlyList<PrintSelection> selection,
        IReadOnlyList<SpoolWithEvents> spools,
        DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(spools);

        ArgumentNullException.ThrowIfNull(plate);
        EnsurePlateNotArchived(project, plate, "printed");
        ValidateSelection(plate, selection);

        var spoolById = spools.ToDictionary(s => s.Spool.Id, StringComparer.Ordinal);
        var openEvents = new List<SpoolEvent>();
        var printEvents = new List<SpoolEvent>(selection.Count);

        // Spool by spool, in first-appearance order; each slot is planned against the history
        // extended with the events already planned for the same spool, so the per-spool total is
        // checked against its remaining balance.
        foreach (var spoolId in selection.Select(s => s.SpoolId).Distinct(StringComparer.Ordinal))
        {
            if (!spoolById.TryGetValue(spoolId, out var context))
                throw new InvalidOperationException($"Spool '{spoolId}' not found.");

            var working = context.Events.ToList();
            var state = SpoolLifecycle.Evaluate(context.Spool.InitialNetGrams, working);
            if (state.Status == SpoolStatus.Finished)
                throw new InvalidOperationException("Spool is already finished.");
            if (state.Status == SpoolStatus.Sealed)
            {
                var open = new SpoolEvent
                {
                    SpoolId = spoolId,
                    Kind = SpoolEventKind.Opened,
                    DeltaGrams = 0,
                    OccurredAt = occurredAt,
                };
                openEvents.Add(open);
                working.Add(open);
            }

            foreach (var slot in selection.Where(s => string.Equals(s.SpoolId, spoolId, StringComparison.Ordinal)))
            {
                var plan = SpoolLifecycle.PlanConsume(
                    spoolId,
                    context.Spool.InitialNetGrams,
                    working,
                    slot.Grams,
                    projectName: project.Title,
                    projectUrl: project.Url,
                    at: occurredAt);
                working.Add(plan.EventToAdd!);
                printEvents.Add(plan.EventToAdd!);
            }
        }
        return new ProjectPrintPlan(openEvents, printEvents);
    }
}

/// <summary>The spool events a project print creates: independent Open events and the linked Print events.</summary>
public sealed record ProjectPrintPlan(
    IReadOnlyList<SpoolEvent> OpenEvents,
    IReadOnlyList<SpoolEvent> PrintEvents);
