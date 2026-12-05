using Filament.Core.Domain;
using Filament.Core.Services;

namespace Filament.Core.Abstractions;

public interface IFilamentTypeRepository
{
    Task<FilamentType?> GetAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<FilamentType>> ListAsync(CancellationToken ct = default);
    Task AddAsync(FilamentType type, CancellationToken ct = default);
    Task UpdateAsync(FilamentType type, CancellationToken ct = default);
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);
    Task<bool> HasSpoolsAsync(string id, CancellationToken ct = default);
}

public interface ISpoolRepository
{
    Task<Spool?> GetAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<Spool>> ListAsync(SpoolSort sort = SpoolSort.LastUsed, string? filamentTypeId = null, bool includeFinished = false, CancellationToken ct = default);
    Task AddAsync(Spool spool, SpoolEvent createdEvent, CancellationToken ct = default);
    Task UpdateAsync(Spool spool, SpoolEvent? newEvent = null, CancellationToken ct = default);
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<SpoolEvent>> ListEventsAsync(string spoolId, CancellationToken ct = default);

    /// <summary>
    /// Atomically applies a lifecycle plan (add/enable/disable an event), recomputes the spool's
    /// cached state and remaining weight from its enabled events, and persists everything.
    /// Returns the updated spool, or null if the spool does not exist.
    /// </summary>
    Task<Spool?> ApplyLifecycleAsync(string spoolId, LifecyclePlan plan, CancellationToken ct = default);

    /// <summary>
    /// Recomputes every spool's cached state and remaining weight from its enabled events, persists
    /// any differences, and returns a per-spool report (differences flagged).
    /// </summary>
    Task<IReadOnlyList<SpoolReevaluation>> ReevaluateAllAsync(CancellationToken ct = default);
}

/// <summary>Result of re-evaluating a single spool: stored vs. recomputed state and weight.</summary>
public sealed record SpoolReevaluation(
    string SpoolId,
    SpoolStatus OldStatus,
    SpoolStatus NewStatus,
    int OldRemainingGrams,
    int NewRemainingGrams)
{
    public bool Changed => OldStatus != NewStatus || OldRemainingGrams != NewRemainingGrams;
}

/// <summary>One slot of a project print: the chosen spool and the grams to consume from it.</summary>
public sealed record PrintSelection(string SpoolId, int Grams);

/// <summary>A spool together with its full event history — the planning input for a project print.</summary>
public sealed record SpoolWithEvents(Spool Spool, IReadOnlyList<SpoolEvent> Events);

/// <summary>The live project and plate names behind a project print (for the spool-history label).</summary>
public sealed record PrintLink(string ProjectId, string ProjectTitle, string PlateId, string PlateName);

public interface IPrintProjectRepository
{
    /// <summary>The full graph: plates with their types, prints, and each print's spool events.</summary>
    Task<PrintProject?> GetAsync(string id, CancellationToken ct = default);

    /// <summary>Projects with plates (and types) and prints (no events); archived ones only when included.</summary>
    Task<IReadOnlyList<PrintProject>> ListAsync(bool includeArchived, CancellationToken ct = default);

    /// <summary>Creates the project together with the plates it carries (its first plate).</summary>
    Task<PrintProject> CreateAsync(PrintProject project, CancellationToken ct = default);

    /// <summary>Updates title, description and URL only.</summary>
    Task<PrintProject> UpdateAsync(PrintProject project, CancellationToken ct = default);
    Task<PrintProject> SetArchivedAsync(string id, bool archived, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>
    /// Removes the project, all of its plates and prints (including undone ones) and the linked
    /// spool events, re-evaluating the touched spools so balances and history stay consistent.
    /// False when absent.
    /// </summary>
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);

    /// <summary>Appends a plate (Position = last + 1) with its type lines.</summary>
    Task<ProjectPlate> AddPlateAsync(string projectId, ProjectPlate plate, CancellationToken ct = default);
    Task<ProjectPlate> RenamePlateAsync(string projectId, string plateId, string name, CancellationToken ct = default);
    Task<ProjectPlate> UpdatePlateTypesAsync(string projectId, string plateId, IReadOnlyList<PrintProjectType> types, CancellationToken ct = default);
    Task<ProjectPlate> SetPlateArchivedAsync(string projectId, string plateId, bool archived, CancellationToken ct = default);

    /// <summary>
    /// Removes the plate, its type lines, its prints and their linked spool events (re-evaluating
    /// the touched spools). False when the plate does not exist in the project.
    /// </summary>
    Task<bool> DeletePlateAsync(string projectId, string plateId, CancellationToken ct = default);

    /// <summary>Persists the given complete plate order (Position = index).</summary>
    Task SetPlateOrderAsync(string projectId, IReadOnlyList<string> orderedPlateIds, CancellationToken ct = default);

    /// <summary>
    /// Atomically creates a plate print plus one Print spool event per slot (a sealed spool gets an
    /// independent Opened event). All validation happens before any row is modified, so a rejected
    /// print changes nothing.
    /// </summary>
    Task<ProjectPrint> PrintAsync(string projectId, string plateId, IReadOnlyList<PrintSelection> selection, CancellationToken ct = default);

    /// <summary>
    /// Atomically disables (undo) or re-enables (redo) a plate print and all of its linked spool
    /// events. A guard rejection (e.g. the spool's Open event was undone in the meantime) changes
    /// nothing.
    /// </summary>
    Task<ProjectPrint> SetPrintEnabledAsync(string projectId, string plateId, string printId, bool enabled, CancellationToken ct = default);

    /// <summary>Every print of every project and plate, with its spool events.</summary>
    Task<IReadOnlyList<ProjectPrint>> ListPrintsAsync(CancellationToken ct = default);

    /// <summary>Live project/plate names of the given prints; unresolvable ids are omitted.</summary>
    Task<IReadOnlyDictionary<string, PrintLink>> GetPrintLinksAsync(IReadOnlyCollection<string> printIds, CancellationToken ct = default);
}

public interface IDashboardRepository
{
    Task<DashboardSummary> GetSummaryAsync(CancellationToken ct = default);
    Task<IReadOnlyList<DailySeries>> GetSeriesAsync(int days, CancellationToken ct = default);
}

public sealed record DashboardSummary(
    int FilamentTypeCount,
    int ActiveSpoolCount,
    int FinishedSpoolCount,
    int TotalRemainingGrams);

/// <summary>One day of the consumption series: grams printed and remaining stock, zero-filled.</summary>
public sealed record DailySeries(DateOnly Day, int ConsumedGrams, int TotalStockGrams);

/// <summary>Broadcasts data-change notifications to connected clients.</summary>
public interface IChangeNotifier
{
    Task NotifyAsync(string resource, string? id, CancellationToken ct = default);
}
