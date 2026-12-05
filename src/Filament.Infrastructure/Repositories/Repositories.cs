using Filament.Core.Abstractions;
using Filament.Core.Domain;
using Filament.Core.Identifiers;
using Filament.Core.Services;
using Filament.Infrastructure.Entities;
using Filament.Infrastructure.Mapping;
using Filament.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Filament.Infrastructure.Repositories;

public sealed class FilamentTypeRepository : IFilamentTypeRepository
{
    private readonly FilamentDbContext _db;
    public FilamentTypeRepository(FilamentDbContext db) => _db = db;

    public async Task<FilamentType?> GetAsync(string id, CancellationToken ct = default)
    {
        var e = await _db.FilamentTypes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return e?.ToDomain();
    }

    public async Task<IReadOnlyList<FilamentType>> ListAsync(CancellationToken ct = default)
    {
        var list = await _db.FilamentTypes.AsNoTracking()
            .OrderBy(x => x.Brand).ThenBy(x => x.Material).ThenBy(x => x.Color)
            .ToListAsync(ct);
        return list.Select(EntityMapping.ToDomain).ToList();
    }

    public async Task AddAsync(FilamentType type, CancellationToken ct = default)
    {
        _db.FilamentTypes.Add(type.ToEntity());
        await _db.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(FilamentType type, CancellationToken ct = default)
    {
        var e = await _db.FilamentTypes.FirstOrDefaultAsync(x => x.Id == type.Id, ct)
            ?? throw new InvalidOperationException($"FilamentType '{type.Id}' not found.");
        type.CopyTo(e);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        if (await HasSpoolsAsync(id, ct))
            throw new InvalidOperationException("Cannot delete a filament type that still has spools.");
        if (await _db.PrintProjectTypes.AnyAsync(t => t.FilamentTypeId == id, ct))
            throw new InvalidOperationException(
                "Cannot delete a filament type that is used by a print project — archive and delete the project first.");
        var e = await _db.FilamentTypes.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return false;
        _db.FilamentTypes.Remove(e);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public Task<bool> HasSpoolsAsync(string id, CancellationToken ct = default) =>
        _db.Spools.AnyAsync(s => s.FilamentTypeId == id, ct);
}

public sealed class SpoolRepository : ISpoolRepository
{
    private readonly FilamentDbContext _db;
    public SpoolRepository(FilamentDbContext db) => _db = db;

    public async Task<Spool?> GetAsync(string id, CancellationToken ct = default)
    {
        var e = await _db.Spools.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return e?.ToDomain();
    }

    public async Task<IReadOnlyList<Spool>> ListAsync(SpoolSort sort = SpoolSort.LastUsed, string? filamentTypeId = null, bool includeFinished = false, CancellationToken ct = default)
    {
        var q = _db.Spools.AsNoTracking().AsQueryable();
        if (filamentTypeId is not null) q = q.Where(s => s.FilamentTypeId == filamentTypeId);
        if (!includeFinished) q = q.Where(s => s.Status != (int)SpoolStatus.Finished);

        // Sorting is performed by the database in the listing query, not in application memory.
        // The fixed secondary order (lastUsedAt desc, then id asc) keeps results stable across
        // equal primary keys. ThenByDescending(LastUsedAt) is redundant under the LastUsed primary
        // but harmless and keeps one code path for the mandated secondary order.
        IOrderedQueryable<SpoolEntity> ordered = sort switch
        {
            SpoolSort.LeastRemaining => q.OrderBy(s => s.RemainingGrams),
            SpoolSort.MostRemaining => q.OrderByDescending(s => s.RemainingGrams),
            _ => q.OrderByDescending(s => s.LastUsedAt),
        };
        var entities = await ordered
            .ThenByDescending(s => s.LastUsedAt)
            .ThenBy(s => s.Id)
            .ToListAsync(ct);
        return entities.Select(EntityMapping.ToDomain).ToList();
    }

    public async Task AddAsync(Spool spool, SpoolEvent createdEvent, CancellationToken ct = default)
    {
        var entity = spool.ToEntity();
        _db.Spools.Add(entity);
        _db.SpoolEvents.Add(createdEvent.ToEntity());
        // Derive the cached state (including LastUsedAt) at creation so a fresh spool is immediately
        // consistent with the cache-writer path used by lifecycle writes and re-evaluation. A
        // Created-only spool ends up with LastUsedAt == the Created event's OccurredAt.
        var state = SpoolLifecycle.Evaluate(spool.InitialNetGrams, new[] { createdEvent });
        ApplyState(entity, state);
        await _db.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(Spool spool, SpoolEvent? newEvent = null, CancellationToken ct = default)
    {
        var e = await _db.Spools.FirstOrDefaultAsync(x => x.Id == spool.Id, ct)
            ?? throw new InvalidOperationException($"Spool '{spool.Id}' not found.");
        spool.CopyTo(e);
        if (newEvent is not null)
            _db.SpoolEvents.Add(newEvent.ToEntity());
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        var e = await _db.Spools.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return false;

        // A spool can be deleted only when every event except the immutable Created one is undone
        // (the same rule the UI applies).
        var hasActiveEvents = await _db.SpoolEvents
            .AnyAsync(ev => ev.SpoolId == id && ev.Kind != (int)SpoolEventKind.Created && !ev.IsDisabled, ct);
        if (hasActiveEvents)
            throw new InvalidOperationException(
                "Cannot delete a spool that has active events — undo them first.");

        // Undone project prints of the spool are removed as a whole — including their (undone)
        // events on other spools, which are re-evaluated afterwards.
        var printIds = await _db.SpoolEvents
            .Where(ev => ev.SpoolId == id && ev.ProjectPrintId != null)
            .Select(ev => ev.ProjectPrintId!)
            .Distinct()
            .ToListAsync(ct);
        if (printIds.Count > 0)
        {
            var prints = await _db.ProjectPrints.Where(p => printIds.Contains(p.Id)).ToListAsync(ct);
            var linkedEvents = await _db.SpoolEvents
                .Where(ev => ev.ProjectPrintId != null && printIds.Contains(ev.ProjectPrintId))
                .ToListAsync(ct);
            if (prints.Any(p => !p.IsDisabled))
                throw new InvalidOperationException(
                    "Cannot delete a spool that has project prints — undo them on the print project page first.");

            var otherSpoolIds = linkedEvents.Select(ev => ev.SpoolId).Where(sid => sid != id).Distinct().ToList();
            if (otherSpoolIds.Count > 0)
            {
                var removedIds = linkedEvents.Select(ev => ev.Id).ToHashSet();
                var otherEvents = await _db.SpoolEvents.Where(ev => otherSpoolIds.Contains(ev.SpoolId)).ToListAsync(ct);
                var otherSpools = await _db.Spools.Where(sp => otherSpoolIds.Contains(sp.Id)).ToListAsync(ct);
                foreach (var other in otherSpools)
                {
                    var kept = otherEvents
                        .Where(ev => ev.SpoolId == other.Id && !removedIds.Contains(ev.Id))
                        .Select(EntityMapping.ToDomain)
                        .ToList();
                    ApplyState(other, SpoolLifecycle.Evaluate(other.InitialNetGrams, kept));
                }
            }
            _db.SpoolEvents.RemoveRange(linkedEvents);
            _db.ProjectPrints.RemoveRange(prints);
        }

        _db.Spools.Remove(e);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<SpoolEvent>> ListEventsAsync(string spoolId, CancellationToken ct = default)
    {
        var list = await _db.SpoolEvents.AsNoTracking()
            .Where(e => e.SpoolId == spoolId)
            .OrderByDescending(e => e.OccurredAt)
            .ToListAsync(ct);
        return list.Select(EntityMapping.ToDomain).ToList();
    }

    public async Task<Spool?> ApplyLifecycleAsync(string spoolId, LifecyclePlan plan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var spool = await _db.Spools.FirstOrDefaultAsync(x => x.Id == spoolId, ct);
        if (spool is null) return null;

        var events = await _db.SpoolEvents.Where(e => e.SpoolId == spoolId).ToListAsync(ct);

        if (plan.EventToAdd is not null)
        {
            var entity = plan.EventToAdd.ToEntity();
            _db.SpoolEvents.Add(entity);
            events.Add(entity);
        }
        if (plan.EventToEnable is { } enableId)
        {
            var target = events.FirstOrDefault(e => e.Id == enableId)
                ?? throw new InvalidOperationException("Event not found.");
            target.IsDisabled = false;
        }
        if (plan.EventToDisable is { } disableId)
        {
            var target = events.FirstOrDefault(e => e.Id == disableId)
                ?? throw new InvalidOperationException("Event not found.");
            target.IsDisabled = true;
        }

        var domainEvents = events.Select(EntityMapping.ToDomain).ToList();
        var state = SpoolLifecycle.Evaluate(spool.InitialNetGrams, domainEvents);
        ApplyState(spool, state);

        await _db.SaveChangesAsync(ct);
        return spool.ToDomain();
    }

    public async Task<IReadOnlyList<SpoolReevaluation>> ReevaluateAllAsync(CancellationToken ct = default)
    {
        var spools = await _db.Spools.ToListAsync(ct);
        var allEvents = await _db.SpoolEvents.ToListAsync(ct);
        var bySpool = allEvents.GroupBy(e => e.SpoolId)
            .ToDictionary(g => g.Key, g => g.Select(EntityMapping.ToDomain).ToList());

        var report = new List<SpoolReevaluation>(spools.Count);
        foreach (var spool in spools)
        {
            var events = bySpool.TryGetValue(spool.Id, out var evs) ? evs : new List<SpoolEvent>();
            var state = SpoolLifecycle.Evaluate(spool.InitialNetGrams, events);
            var result = new SpoolReevaluation(
                spool.Id, (SpoolStatus)spool.Status, state.Status, spool.RemainingGrams, state.RemainingGrams);
            if (result.Changed)
                ApplyState(spool, state);
            report.Add(result);
        }

        await _db.SaveChangesAsync(ct);
        return report;
    }

    private static void ApplyState(SpoolEntity spool, SpoolState state)
    {
        spool.Status = (int)state.Status;
        spool.RemainingGrams = state.RemainingGrams;
        spool.OpenedAt = state.OpenedAt;
        spool.FinishedAt = state.FinishedAt;
        spool.LastUsedAt = state.LastUsedAt;
    }
}

public sealed class PrintProjectRepository : IPrintProjectRepository
{
    private readonly FilamentDbContext _db;
    public PrintProjectRepository(FilamentDbContext db) => _db = db;

    public async Task<PrintProject?> GetAsync(string id, CancellationToken ct = default)
    {
        var e = await _db.PrintProjects.AsNoTracking()
            .Include(p => p.Plates).ThenInclude(pl => pl.Types)
            .Include(p => p.Prints).ThenInclude(pr => pr.Events)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        return e?.ToDomain();
    }

    public async Task<IReadOnlyList<PrintProject>> ListAsync(bool includeArchived, CancellationToken ct = default)
    {
        var q = _db.PrintProjects.AsNoTracking();
        if (!includeArchived) q = q.Where(p => !p.IsArchived);
        var entities = await q
            .Include(p => p.Plates).ThenInclude(pl => pl.Types)
            .Include(p => p.Prints)
            .AsSplitQuery()
            .ToListAsync(ct);
        return entities.Select(EntityMapping.ToDomain).ToList();
    }

    public async Task<PrintProject> CreateAsync(PrintProject project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        _db.PrintProjects.Add(project.ToEntity());
        await _db.SaveChangesAsync(ct);
        return (await GetAsync(project.Id, ct))!;
    }

    public async Task<PrintProject> UpdateAsync(PrintProject project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        var e = await _db.PrintProjects.FirstOrDefaultAsync(x => x.Id == project.Id, ct)
            ?? throw new InvalidOperationException($"PrintProject '{project.Id}' not found.");
        e.Title = project.Title;
        e.Description = project.Description;
        e.Url = project.Url;
        await _db.SaveChangesAsync(ct);
        return (await GetAsync(project.Id, ct))!;
    }

    public async Task<PrintProject> SetArchivedAsync(string id, bool archived, DateTimeOffset at, CancellationToken ct = default)
    {
        var e = await _db.PrintProjects.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new InvalidOperationException($"PrintProject '{id}' not found.");
        e.IsArchived = archived;
        e.ArchivedAt = archived ? at : null;
        await _db.SaveChangesAsync(ct);
        return (await GetAsync(id, ct))!;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        var project = await _db.PrintProjects
            .Include(p => p.Plates).ThenInclude(pl => pl.Types)
            .Include(p => p.Prints)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (project is null) return false;

        await RemovePrintEventsAsync(project.Prints.Select(p => p.Id).ToList(), ct);
        _db.PrintProjects.Remove(project); // cascades to its plates, type lines and prints
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<ProjectPlate> AddPlateAsync(string projectId, ProjectPlate plate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plate);
        if (!await _db.PrintProjects.AnyAsync(p => p.Id == projectId, ct))
            throw new InvalidOperationException($"PrintProject '{projectId}' not found.");
        var last = await _db.ProjectPlates.Where(p => p.ProjectId == projectId)
            .MaxAsync(p => (int?)p.Position, ct);
        plate.Position = (last ?? -1) + 1;
        var entity = plate.ToEntity();
        entity.ProjectId = projectId;
        _db.ProjectPlates.Add(entity);
        await _db.SaveChangesAsync(ct);
        return await LoadPlateAsync(projectId, plate.Id, ct);
    }

    public async Task<ProjectPlate> RenamePlateAsync(string projectId, string plateId, string name, CancellationToken ct = default)
    {
        var plate = await FindPlateAsync(projectId, plateId, ct);
        plate.Name = name;
        await _db.SaveChangesAsync(ct);
        return await LoadPlateAsync(projectId, plateId, ct);
    }

    public async Task<ProjectPlate> UpdatePlateTypesAsync(
        string projectId, string plateId, IReadOnlyList<PrintProjectType> types, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(types);
        var plate = await _db.ProjectPlates.Include(p => p.Types)
            .FirstOrDefaultAsync(p => p.Id == plateId && p.ProjectId == projectId, ct)
            ?? throw new InvalidOperationException($"Plate '{plateId}' not found.");
        // Replace the definition: delete the old lines and insert the new ones (a type line is a
        // value, not an entity with its own identity worth diffing at this scale).
        _db.PrintProjectTypes.RemoveRange(plate.Types);
        plate.Types = types.Select(t => t.ToEntity()).ToList();
        await _db.SaveChangesAsync(ct);
        return await LoadPlateAsync(projectId, plateId, ct);
    }

    public async Task<ProjectPlate> SetPlateArchivedAsync(string projectId, string plateId, bool archived, CancellationToken ct = default)
    {
        var plate = await FindPlateAsync(projectId, plateId, ct);
        plate.IsArchived = archived;
        await _db.SaveChangesAsync(ct);
        return await LoadPlateAsync(projectId, plateId, ct);
    }

    public async Task<bool> DeletePlateAsync(string projectId, string plateId, CancellationToken ct = default)
    {
        var plate = await _db.ProjectPlates
            .Include(p => p.Types)
            .Include(p => p.Prints)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Id == plateId && p.ProjectId == projectId, ct);
        if (plate is null) return false;

        await RemovePrintEventsAsync(plate.Prints.Select(p => p.Id).ToList(), ct);
        _db.ProjectPlates.Remove(plate); // cascades to its type lines and prints
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task SetPlateOrderAsync(string projectId, IReadOnlyList<string> orderedPlateIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(orderedPlateIds);
        var plates = await _db.ProjectPlates.Where(p => p.ProjectId == projectId).ToListAsync(ct);
        for (var i = 0; i < orderedPlateIds.Count; i++)
        {
            var plate = plates.FirstOrDefault(p => p.Id == orderedPlateIds[i])
                ?? throw new InvalidOperationException($"Plate '{orderedPlateIds[i]}' not found.");
            plate.Position = i;
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task<ProjectPrint> PrintAsync(
        string projectId, string plateId, IReadOnlyList<PrintSelection> selection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var project = await _db.PrintProjects.AsNoTracking()
            .Include(p => p.Plates).ThenInclude(pl => pl.Types)
            .FirstOrDefaultAsync(x => x.Id == projectId, ct)
            ?? throw new InvalidOperationException($"PrintProject '{projectId}' not found.");
        var domainProject = project.ToDomain();
        var plate = domainProject.Plates.FirstOrDefault(p => p.Id == plateId)
            ?? throw new InvalidOperationException($"Plate '{plateId}' not found.");
        PrintProjectRules.EnsurePlateNotArchived(domainProject, plate, "printed");
        PrintProjectRules.ValidateSelection(plate, selection);

        var spoolIds = selection.Select(s => s.SpoolId).Distinct().ToList();
        var spools = await _db.Spools.Where(s => spoolIds.Contains(s.Id)).ToListAsync(ct);
        var events = await _db.SpoolEvents.Where(e => spoolIds.Contains(e.SpoolId)).ToListAsync(ct);

        // All validation/planning happens before any row is modified, so a rejected print changes nothing.
        var spoolMap = spools.ToDictionary(s => s.Id);
        var contexts = spoolIds
            .Select(id => new SpoolWithEvents(
                spoolMap.TryGetValue(id, out var s) ? s.ToDomain() : throw new InvalidOperationException($"Spool '{id}' not found."),
                events.Where(e => e.SpoolId == id).Select(EntityMapping.ToDomain).ToList()))
            .ToList();
        var occurredAt = DateTimeOffset.UtcNow;
        var plan = PrintProjectRules.PlanPrint(domainProject, plate, selection, contexts, occurredAt);

        var print = new ProjectPrintEntity
        {
            Id = IdentifierGenerator.NewProjectPrintId(),
            ProjectId = projectId,
            PlateId = plateId,
            OccurredAt = occurredAt,
        };
        _db.ProjectPrints.Add(print);
        var newEvents = new List<SpoolEventEntity>(plan.OpenEvents.Count + plan.PrintEvents.Count);
        // The Open events are ordinary, independent spool events (not linked to the project print):
        // undoing/redoing the print never touches them.
        foreach (var open in plan.OpenEvents)
        {
            var entity = open.ToEntity();
            newEvents.Add(entity);
            _db.SpoolEvents.Add(entity);
        }
        foreach (var printEvent in plan.PrintEvents)
        {
            var entity = printEvent.ToEntity();
            entity.ProjectPrintId = print.Id;
            newEvents.Add(entity);
            _db.SpoolEvents.Add(entity);
        }

        foreach (var spool in spools)
        {
            var all = events
                .Where(e => e.SpoolId == spool.Id)
                .Concat(newEvents.Where(e => e.SpoolId == spool.Id))
                .Select(EntityMapping.ToDomain)
                .ToList();
            ApplyState(spool, SpoolLifecycle.Evaluate(spool.InitialNetGrams, all));
        }

        await _db.SaveChangesAsync(ct);
        var saved = await _db.ProjectPrints.AsNoTracking()
            .Include(p => p.Events)
            .FirstOrDefaultAsync(p => p.Id == print.Id, ct);
        return saved!.ToDomain();
    }

    public async Task<ProjectPrint> SetPrintEnabledAsync(
        string projectId, string plateId, string printId, bool enabled, CancellationToken ct = default)
    {
        var project = await _db.PrintProjects.AsNoTracking()
            .Include(p => p.Plates)
            .FirstOrDefaultAsync(x => x.Id == projectId, ct)
            ?? throw new InvalidOperationException($"PrintProject '{projectId}' not found.");
        var domainProject = project.ToDomain();
        var plate = domainProject.Plates.FirstOrDefault(p => p.Id == plateId)
            ?? throw new InvalidOperationException($"Plate '{plateId}' not found.");
        PrintProjectRules.EnsurePlateNotArchived(domainProject, plate, enabled ? "redone" : "undone");
        var print = await _db.ProjectPrints.FirstOrDefaultAsync(
                p => p.Id == printId && p.ProjectId == projectId && p.PlateId == plateId, ct)
            ?? throw new InvalidOperationException($"ProjectPrint '{printId}' not found.");

        var printEvents = await _db.SpoolEvents
            .Where(e => e.ProjectPrintId == printId)
            .ToListAsync(ct);
        var spoolIds = printEvents.Select(e => e.SpoolId).Distinct().ToList();
        var spools = await _db.Spools.Where(s => spoolIds.Contains(s.Id)).ToListAsync(ct);
        var allEvents = await _db.SpoolEvents
            .Where(e => spoolIds.Contains(e.SpoolId))
            .ToListAsync(ct);

        // Plan every event's toggle against the current state BEFORE mutating anything, so a
        // rejected redo (e.g. the spool's Open event was undone in the meantime) changes nothing.
        foreach (var spool in spools)
        {
            var domainEvents = allEvents
                .Where(e => e.SpoolId == spool.Id)
                .Select(EntityMapping.ToDomain)
                .ToList();
            foreach (var ev in printEvents.Where(e => e.SpoolId == spool.Id))
                SpoolLifecycle.PlanSetEnabled(domainEvents, ev.Id, enabled);
        }

        foreach (var ev in printEvents)
            ev.IsDisabled = !enabled;
        print.IsDisabled = !enabled;
        foreach (var spool in spools)
        {
            var domainEvents = allEvents
                .Where(e => e.SpoolId == spool.Id)
                .Select(EntityMapping.ToDomain)
                .ToList();
            ApplyState(spool, SpoolLifecycle.Evaluate(spool.InitialNetGrams, domainEvents));
        }

        await _db.SaveChangesAsync(ct);
        var saved = await _db.ProjectPrints.AsNoTracking()
            .Include(p => p.Events)
            .FirstOrDefaultAsync(p => p.Id == printId, ct);
        return saved!.ToDomain();
    }

    public async Task<IReadOnlyList<ProjectPrint>> ListPrintsAsync(CancellationToken ct = default)
    {
        var entities = await _db.ProjectPrints.AsNoTracking()
            .Include(p => p.Events)
            .ToListAsync(ct);
        return entities.Select(EntityMapping.ToDomain).ToList();
    }

    public async Task<IReadOnlyDictionary<string, PrintLink>> GetPrintLinksAsync(
        IReadOnlyCollection<string> printIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(printIds);
        if (printIds.Count == 0) return new Dictionary<string, PrintLink>();
        var rows = await (
            from pr in _db.ProjectPrints.AsNoTracking()
            join pl in _db.ProjectPlates.AsNoTracking() on pr.PlateId equals pl.Id
            join pj in _db.PrintProjects.AsNoTracking() on pr.ProjectId equals pj.Id
            where printIds.Contains(pr.Id)
            select new { pr.Id, ProjectId = pj.Id, ProjectTitle = pj.Title, PlateId = pl.Id, PlateName = pl.Name })
            .ToListAsync(ct);
        return rows.ToDictionary(
            r => r.Id, r => new PrintLink(r.ProjectId, r.ProjectTitle, r.PlateId, r.PlateName));
    }

    private async Task<ProjectPlateEntity> FindPlateAsync(string projectId, string plateId, CancellationToken ct) =>
        await _db.ProjectPlates.FirstOrDefaultAsync(p => p.Id == plateId && p.ProjectId == projectId, ct)
        ?? throw new InvalidOperationException($"Plate '{plateId}' not found.");

    private async Task<ProjectPlate> LoadPlateAsync(string projectId, string plateId, CancellationToken ct)
    {
        var e = await _db.ProjectPlates.AsNoTracking().Include(p => p.Types)
            .FirstAsync(p => p.Id == plateId && p.ProjectId == projectId, ct);
        return e.ToDomain();
    }

    /// <summary>
    /// Marks the spool events linked to the given prints for removal and re-evaluates every touched
    /// spool from its remaining events, so cached state/remaining/last-used stay consistent
    /// (mirroring ApplyLifecycleAsync). The caller saves.
    /// </summary>
    private async Task RemovePrintEventsAsync(List<string> printIds, CancellationToken ct)
    {
        if (printIds.Count == 0) return;
        var removedEvents = await _db.SpoolEvents
            .Where(e => e.ProjectPrintId != null && printIds.Contains(e.ProjectPrintId))
            .ToListAsync(ct);
        var spoolIds = removedEvents.Select(e => e.SpoolId).Distinct().ToList();
        if (spoolIds.Count > 0)
        {
            var remainingEvents = await _db.SpoolEvents
                .Where(e => spoolIds.Contains(e.SpoolId))
                .ToListAsync(ct);
            var spools = await _db.Spools.Where(s => spoolIds.Contains(s.Id)).ToListAsync(ct);
            var removedIds = removedEvents.Select(e => e.Id).ToHashSet();
            foreach (var spool in spools)
            {
                var kept = remainingEvents
                    .Where(e => e.SpoolId == spool.Id && !removedIds.Contains(e.Id))
                    .Select(EntityMapping.ToDomain)
                    .ToList();
                ApplyState(spool, SpoolLifecycle.Evaluate(spool.InitialNetGrams, kept));
            }
        }
        _db.SpoolEvents.RemoveRange(removedEvents);
    }

    private static void ApplyState(SpoolEntity spool, SpoolState state)
    {
        spool.Status = (int)state.Status;
        spool.RemainingGrams = state.RemainingGrams;
        spool.OpenedAt = state.OpenedAt;
        spool.FinishedAt = state.FinishedAt;
        spool.LastUsedAt = state.LastUsedAt;
    }
}

public sealed class DashboardRepository : IDashboardRepository
{
    private readonly FilamentDbContext _db;
    public DashboardRepository(FilamentDbContext db) => _db = db;

    public async Task<DashboardSummary> GetSummaryAsync(CancellationToken ct = default)
    {
        var typeCount = await _db.FilamentTypes.CountAsync(ct);
        var active = await _db.Spools.Where(s => s.Status != (int)SpoolStatus.Finished).CountAsync(ct);
        var finished = await _db.Spools.Where(s => s.Status == (int)SpoolStatus.Finished).CountAsync(ct);

        // Remaining is the sum of the cached per-spool RemainingGrams of the active spools.
        var totalRemaining = await _db.Spools.Where(s => s.Status != (int)SpoolStatus.Finished)
            .SumAsync(s => (int?)s.RemainingGrams, ct) ?? 0;

        return new DashboardSummary(typeCount, active, finished, totalRemaining);
    }

    public async Task<IReadOnlyList<DailySeries>> GetSeriesAsync(int days, CancellationToken ct = default)
    {
        // UTC "today" as supplied to the pure derivation, so it stays deterministic/testable.
        var endDay = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);

        // Every spool (including finished) plus its full event history is needed so the window-start
        // running balance and finish state are right. SpoolSeries filters to enabled events, which is
        // what makes undo/redo and deletion flow straight through. Single-user scale — unbounded read
        // is intentional (see plan Risks).
        var spools = await _db.Spools.AsNoTracking()
            .Select(s => new { s.Id, s.InitialNetGrams })
            .ToListAsync(ct);
        var events = await _db.SpoolEvents.AsNoTracking().ToListAsync(ct);

        var eventsBySpool = events
            .GroupBy(e => e.SpoolId)
            .ToDictionary(g => g.Key, g => g.Select(EntityMapping.ToDomain).ToList());

        var inputs = spools
            .Select(s => new SpoolSeriesInput(
                s.Id,
                s.InitialNetGrams,
                eventsBySpool.TryGetValue(s.Id, out var evs) ? evs : new List<SpoolEvent>()))
            .ToList();

        return SpoolSeries
            .BuildSeries(inputs, endDay, days)
            .Select(p => new DailySeries(p.Day, p.ConsumedGrams, p.TotalStockGrams))
            .ToList();
    }
}
