using Filament.Api.Controllers;
using Filament.Api.Dtos;
using Filament.Core.Abstractions;
using Filament.Core.Domain;
using Filament.Core.Identifiers;
using Filament.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace Filament.Api.Tests;

/// <summary>Records the ("resource", id) pairs it was notified with, for notification assertions.</summary>
public sealed class RecordingChangeNotifier : IChangeNotifier
{
    public List<(string Resource, string? Id)> Notifications { get; } = [];

    public Task NotifyAsync(string resource, string? id, CancellationToken ct = default)
    {
        Notifications.Add((resource, id));
        return Task.CompletedTask;
    }
}

/// <summary>
/// In-memory spool view over <see cref="FakePrintProjectStore"/>: the read paths the
/// controllers use (list/get spools, list events).
/// </summary>
public sealed class FakeSpoolView : ISpoolRepository
{
    private readonly FakePrintProjectStore _store;
    public FakeSpoolView(FakePrintProjectStore store) => _store = store;

    public Task<Spool?> GetAsync(string id, CancellationToken ct = default) =>
        Task.FromResult(_store.SpoolOrNull(id));

    public Task<IReadOnlyList<Spool>> ListAsync(
        SpoolSort sort = SpoolSort.LastUsed, string? filamentTypeId = null, bool includeFinished = false, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Spool>>(_store.ListSpools(filamentTypeId, includeFinished));

    public Task<IReadOnlyList<SpoolEvent>> ListEventsAsync(string spoolId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SpoolEvent>>(_store.Events(spoolId));

    public Task AddAsync(Spool spool, SpoolEvent createdEvent, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task UpdateAsync(Spool spool, SpoolEvent? newEvent = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<bool> DeleteAsync(string id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Spool?> ApplyLifecycleAsync(string spoolId, LifecyclePlan plan, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<SpoolReevaluation>> ReevaluateAllAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();
}

/// <summary>
/// In-memory print-project + spool store mirroring <c>PrintProjectRepository</c>: prints are
/// planned through <see cref="PrintProjectRules.PlanPrint"/> (sealed spools auto-open via
/// evaluation), undo/redo toggles every linked event through the
/// <see cref="SpoolLifecycle.PlanSetEnabled"/> guards (all planned before anything mutates),
/// and every change re-evaluates the touched spools' cached state. Exposes the spool side to
/// controllers via <see cref="SpoolRepository"/> (<see cref="FakeSpoolView"/>).
/// </summary>
public sealed class FakePrintProjectStore : IPrintProjectRepository
{
    private readonly Dictionary<string, PrintProject> _projects = [];
    private readonly Dictionary<string, Spool> _spools = [];
    private readonly Dictionary<string, List<SpoolEvent>> _events = [];

    public FakeSpoolView SpoolRepository { get; }
    public FakePrintProjectStore() => SpoolRepository = new(this);

    // ----- seeding / inspection helpers -----

    public void AddProject(PrintProject project) => _projects[project.Id] = project;

    public void AddSpool(Spool spool, params SpoolEvent[] events)
    {
        _spools[spool.Id] = spool;
        _events[spool.Id] = events.ToList();
        Rerun(spool.Id);
    }

    public void Reevaluate(string spoolId) => Rerun(spoolId);

    public void AddEvent(string spoolId, SpoolEvent ev)
    {
        _events[spoolId].Add(ev);
        Rerun(spoolId);
    }

    public PrintProject? Project(string id) => _projects.TryGetValue(id, out var p) ? p : null;
    public IReadOnlyCollection<PrintProject> Projects => _projects.Values;
    public Spool Spool(string id) => _spools[id];
    public Spool? SpoolOrNull(string id) => _spools.TryGetValue(id, out var s) ? s : null;
    public IReadOnlyList<SpoolEvent> Events(string spoolId) => _events[spoolId];

    public IReadOnlyList<Spool> ListSpools(string? filamentTypeId, bool includeFinished) =>
        _spools.Values
            .Where(s => filamentTypeId is null || s.FilamentTypeId == filamentTypeId)
            .Where(s => includeFinished || s.Status != SpoolStatus.Finished)
            .ToList();

    public long NextEventId() =>
        _events.Values.SelectMany(e => e).Select(e => e.Id).DefaultIfEmpty(0).Max() + 1;

    private void Rerun(string spoolId)
    {
        var spool = _spools[spoolId];
        var state = SpoolLifecycle.Evaluate(spool.InitialNetGrams, _events[spoolId]);
        spool.Status = state.Status;
        spool.RemainingGrams = state.RemainingGrams;
        spool.OpenedAt = state.OpenedAt;
        spool.FinishedAt = state.FinishedAt;
        spool.LastUsedAt = state.LastUsedAt;
    }

    // ----- IPrintProjectRepository -----

    public Task<PrintProject?> GetAsync(string id, CancellationToken ct = default) =>
        Task.FromResult(Project(id));

    public Task<IReadOnlyList<PrintProject>> ListAsync(bool includeArchived, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PrintProject>>(
            _projects.Values.Where(p => includeArchived || !p.IsArchived).ToList());

    public Task<PrintProject> CreateAsync(PrintProject project, CancellationToken ct = default)
    {
        _projects[project.Id] = project;
        return Task.FromResult(project);
    }

    public Task<PrintProject> UpdateAsync(PrintProject project, CancellationToken ct = default)
    {
        var existing = Project(project.Id)
            ?? throw new InvalidOperationException($"PrintProject '{project.Id}' not found.");
        existing.Title = project.Title;
        existing.Description = project.Description;
        existing.Url = project.Url;
        return Task.FromResult(existing);
    }

    public Task<PrintProject> SetArchivedAsync(string id, bool archived, DateTimeOffset at, CancellationToken ct = default)
    {
        var p = Project(id) ?? throw new InvalidOperationException($"PrintProject '{id}' not found.");
        p.IsArchived = archived;
        p.ArchivedAt = archived ? at : null;
        return Task.FromResult(p);
    }

    public Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        var project = Project(id);
        if (project is null) return Task.FromResult(false);

        var printIds = project.Prints.Select(p => p.Id).ToHashSet();
        var spoolIds = _events
            .Where(kv => kv.Value.Any(e => e.ProjectPrintId is not null && printIds.Contains(e.ProjectPrintId)))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var spoolId in spoolIds)
            _events[spoolId] = _events[spoolId].Where(e => e.ProjectPrintId is null || !printIds.Contains(e.ProjectPrintId)).ToList();
        foreach (var spoolId in spoolIds)
            Rerun(spoolId);

        _projects.Remove(id);
        return Task.FromResult(true);
    }

    public Task<ProjectPlate> AddPlateAsync(string projectId, ProjectPlate plate, CancellationToken ct = default)
    {
        var project = Project(projectId)
            ?? throw new InvalidOperationException($"PrintProject '{projectId}' not found.");
        plate.Position = project.Plates.Count == 0 ? 0 : project.Plates.Max(p => p.Position) + 1;
        project.Plates.Add(plate);
        return Task.FromResult(plate);
    }

    private ProjectPlate FindPlate(string projectId, string plateId) =>
        (Project(projectId) ?? throw new InvalidOperationException($"PrintProject '{projectId}' not found."))
        .Plates.FirstOrDefault(p => p.Id == plateId)
        ?? throw new InvalidOperationException($"Plate '{plateId}' not found.");

    public Task<ProjectPlate> RenamePlateAsync(string projectId, string plateId, string name, CancellationToken ct = default)
    {
        var plate = FindPlate(projectId, plateId);
        plate.Name = name;
        return Task.FromResult(plate);
    }

    public Task<ProjectPlate> UpdatePlateTypesAsync(string projectId, string plateId, IReadOnlyList<PrintProjectType> types, CancellationToken ct = default)
    {
        var plate = FindPlate(projectId, plateId);
        plate.Types = types.ToList();
        return Task.FromResult(plate);
    }

    public Task<ProjectPlate> SetPlateArchivedAsync(string projectId, string plateId, bool archived, CancellationToken ct = default)
    {
        var plate = FindPlate(projectId, plateId);
        plate.IsArchived = archived;
        return Task.FromResult(plate);
    }

    public Task<bool> DeletePlateAsync(string projectId, string plateId, CancellationToken ct = default)
    {
        var project = Project(projectId);
        var plate = project?.Plates.FirstOrDefault(p => p.Id == plateId);
        if (project is null || plate is null) return Task.FromResult(false);

        var printIds = project.Prints.Where(p => p.PlateId == plateId).Select(p => p.Id).ToHashSet();
        foreach (var spoolId in _events.Keys.ToList())
        {
            if (!_events[spoolId].Any(e => e.ProjectPrintId is not null && printIds.Contains(e.ProjectPrintId))) continue;
            _events[spoolId] = _events[spoolId].Where(e => e.ProjectPrintId is null || !printIds.Contains(e.ProjectPrintId)).ToList();
            Rerun(spoolId);
        }
        project.Prints.RemoveAll(p => p.PlateId == plateId);
        project.Plates.Remove(plate);
        return Task.FromResult(true);
    }

    public Task SetPlateOrderAsync(string projectId, IReadOnlyList<string> orderedPlateIds, CancellationToken ct = default)
    {
        var project = Project(projectId)
            ?? throw new InvalidOperationException($"PrintProject '{projectId}' not found.");
        for (var i = 0; i < orderedPlateIds.Count; i++)
            project.Plates.First(p => p.Id == orderedPlateIds[i]).Position = i;
        return Task.CompletedTask;
    }

    public Task<ProjectPrint> PrintAsync(string projectId, string plateId, IReadOnlyList<PrintSelection> selection, CancellationToken ct = default)
    {
        var project = Project(projectId)
            ?? throw new InvalidOperationException($"PrintProject '{projectId}' not found.");
        var plate = FindPlate(projectId, plateId);
        PrintProjectRules.EnsurePlateNotArchived(project, plate, "printed");
        PrintProjectRules.ValidateSelection(plate, selection);
        var contexts = selection.Select(s => s.SpoolId).Distinct()
            .Select(id => new SpoolWithEvents(Spool(id), _events[id]))
            .ToList();
        var occurredAt = DateTimeOffset.UtcNow;
        var plan = PrintProjectRules.PlanPrint(project, plate, selection, contexts, occurredAt);

        var print = new ProjectPrint { Id = IdentifierGenerator.NewProjectPrintId(), ProjectId = projectId, PlateId = plateId, OccurredAt = occurredAt };
        // Open events are independent spool events; Print events are linked to the project print.
        foreach (var template in plan.OpenEvents.Concat(plan.PrintEvents))
        {
            var linked = template.Kind == SpoolEventKind.Print;
            var ev = new SpoolEvent
            {
                Id = NextEventId(),
                SpoolId = template.SpoolId,
                Kind = template.Kind,
                DeltaGrams = template.DeltaGrams,
                ProjectName = template.ProjectName,
                ProjectUrl = template.ProjectUrl,
                Notes = template.Notes,
                ProjectPrintId = linked ? print.Id : null,
                OccurredAt = template.OccurredAt,
            };
            _events[ev.SpoolId].Add(ev);
            if (linked) print.Events.Add(ev);
            Rerun(ev.SpoolId);
        }
        project.Prints.Add(print);
        return Task.FromResult(print);
    }

    public Task<ProjectPrint> SetPrintEnabledAsync(string projectId, string plateId, string printId, bool enabled, CancellationToken ct = default)
    {
        var project = Project(projectId)
            ?? throw new InvalidOperationException($"PrintProject '{projectId}' not found.");
        var plate = FindPlate(projectId, plateId);
        PrintProjectRules.EnsurePlateNotArchived(project, plate, enabled ? "redone" : "undone");
        var print = project.Prints.FirstOrDefault(p => p.Id == printId && p.PlateId == plateId)
            ?? throw new InvalidOperationException($"ProjectPrint '{printId}' not found.");

        // Plan every event's toggle against the current state before mutating anything, so a
        // rejected redo changes nothing.
        foreach (var ev in print.Events)
            SpoolLifecycle.PlanSetEnabled(_events[ev.SpoolId], ev.Id, enabled);

        foreach (var ev in print.Events)
        {
            ev.IsDisabled = !enabled;
            Rerun(ev.SpoolId);
        }
        print.IsDisabled = !enabled;
        return Task.FromResult(print);
    }

    public Task<IReadOnlyList<ProjectPrint>> ListPrintsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ProjectPrint>>(_projects.Values.SelectMany(p => p.Prints).ToList());

    public Task<IReadOnlyDictionary<string, PrintLink>> GetPrintLinksAsync(IReadOnlyCollection<string> printIds, CancellationToken ct = default)
    {
        var links = new Dictionary<string, PrintLink>();
        foreach (var project in _projects.Values)
            foreach (var print in project.Prints.Where(p => printIds.Contains(p.Id)))
            {
                var plate = project.Plates.FirstOrDefault(pl => pl.Id == print.PlateId);
                if (plate is not null) links[print.Id] = new PrintLink(project.Id, project.Title, plate.Id, plate.Name);
            }
        return Task.FromResult<IReadOnlyDictionary<string, PrintLink>>(links);
    }
}

public class PrintProjectsControllerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly FilamentType T1 = new()
    {
        Id = "T1", Brand = "BrandA", Material = "PLA", Type = "Basic", Color = "Red",
    };
    private static readonly FilamentType T2 = new()
    {
        Id = "T2", Brand = "BrandB", Material = "PETG", Type = "Basic", Color = "Blue",
    };

    /// <summary>P1 "Benchy" (T1 100 g + T2 50 g); S1 open 1000 g, S2 sealed 1000 g.</summary>
    private static (PrintProjectsController Controller, FakePrintProjectStore Store, RecordingChangeNotifier Notifier) Create()
    {
        var store = new FakePrintProjectStore();
        store.AddSpool(
            new Spool { Id = "S1", FilamentTypeId = "T1", InitialNetGrams = 1000, RemainingGrams = 1000 },
            new SpoolEvent { Id = 1, SpoolId = "S1", Kind = SpoolEventKind.Created, OccurredAt = T0 },
            new SpoolEvent { Id = 2, SpoolId = "S1", Kind = SpoolEventKind.Opened, OccurredAt = T0 });
        store.AddSpool(
            new Spool { Id = "S2", FilamentTypeId = "T2", InitialNetGrams = 1000, RemainingGrams = 1000 },
            new SpoolEvent { Id = 3, SpoolId = "S2", Kind = SpoolEventKind.Created, OccurredAt = T0 });
        store.AddProject(new PrintProject
        {
            Id = "P1",
            Title = "Benchy",
            Url = "https://example.com/benchy",
            CreatedAt = T0,
            Plates =
            [
                new ProjectPlate
                {
                    Id = "P1-A", ProjectId = "P1", Name = "Plate 1", Position = 0, CreatedAt = T0,
                    Types =
                    [
                        new PrintProjectType { FilamentTypeId = "T1", Grams = 100 },
                        new PrintProjectType { FilamentTypeId = "T2", Grams = 50 },
                    ],
                },
            ],
        });
        var notifier = new RecordingChangeNotifier();
        var controller = new PrintProjectsController(store, new FakeTypeRepository(T1, T2), store.SpoolRepository, notifier);
        return (controller, store, notifier);
    }

    private static string Error(BadRequestObjectResult result) =>
        (string)result.Value!.GetType().GetProperty("error")!.GetValue(result.Value)!;

    /// <summary>ActionResult&lt;T&gt; wraps NotFound()/BadRequest() in its <c>Result</c> slot; unwrap it.</summary>
    private static IActionResult Unwrap(ActionResult<PrintProjectDto> result) =>
        Unwrap(result.Result);

    private static IActionResult Unwrap(ActionResult<ProjectPrintDto> result) =>
        Unwrap(result.Result);

    private static IActionResult Unwrap(ActionResult? result)
    {
        if (result is { } r) return r;
        Assert.Fail("expected an error result, got a value");
        return new ObjectResult(null);
    }

    // Bare IActionResult actions (Delete) pass through unchanged.
    private static IActionResult Unwrap(IActionResult result) => result;

    private static async Task<ProjectPrintDto> PrintAsync(
        PrintProjectsController c, string id, params (string Spool, int Grams)[] slots)
    {
        var dto = await c.Print(id, id + "-A", new CreateProjectPrintDto(
            slots.Select(s => new PrintSelectionDto(s.Spool, s.Grams)).ToList()), CancellationToken.None);
        return dto.Value!;
    }

    // ---------------- Create ----------------

    [Fact]
    public async Task Create_Valid_Returns201AndNotifiesProject()
    {
        var (controller, store, notifier) = Create();

        var result = await controller.Create(new CreatePrintProjectDto(
            "Boltzmann", "desc", "https://example.com/boltzmann",
            [new PrintProjectTypeLineDto("T1", 250)]), CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(Unwrap(result));
        var body = (PrintProjectDto)created.Value!;
        Assert.False(string.IsNullOrEmpty(body.Id));
        Assert.Equal("Boltzmann", body.Title);
        var plate = Assert.Single(body.Plates);
        Assert.Equal("Plate 1", plate.Name);
        Assert.Single(plate.Types);
        Assert.False(body.IsArchived);
        Assert.Null(body.Prints);

        var stored = store.Project(body.Id);
        Assert.NotNull(stored);
        Assert.Equal(250, Assert.Single(stored!.Plates).Types[0].Grams);

        Assert.Contains(("print-project", body.Id), notifier.Notifications);
    }

    [Fact]
    public async Task Create_BlankTitle_BadRequest()
    {
        var (controller, store, _) = Create();
        var result = await controller.Create(new CreatePrintProjectDto(
            "  ", null, null, [new PrintProjectTypeLineDto("T1", 100)]), CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Equal("Title is required.", Error(bad));
        Assert.Single(store.Projects);
    }

    [Fact]
    public async Task Create_DuplicateType_BadRequest()
    {
        var (controller, _, _) = Create();
        var result = await controller.Create(new CreatePrintProjectDto(
            "X", null, null,
            [new PrintProjectTypeLineDto("T1", 100), new PrintProjectTypeLineDto("T1", 50)]), CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Contains("more than once", Error(bad));
    }

    [Fact]
    public async Task Create_UnknownType_NotFound()
    {
        var (controller, _, _) = Create();
        var result = await controller.Create(new CreatePrintProjectDto(
            "X", null, null, [new PrintProjectTypeLineDto("T9", 100)]), CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(Unwrap(result));
    }

    // ---------------- Get / Update ----------------

    [Fact]
    public async Task Get_Unknown_NotFound()
    {
        var (controller, _, _) = Create();
        var result = await controller.Get("nope", CancellationToken.None);
        Assert.IsType<NotFoundResult>(Unwrap(result));
    }

    [Fact]
    public async Task Get_Valid_IncludesPrintsWithSpoolTypes()
    {
        var (controller, store, _) = Create();
        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));

        var dto = (await controller.Get("P1", CancellationToken.None)).Value!;
        var listed = Assert.Single(dto.Prints!);
        Assert.Equal(print.Id, listed.Id);
        Assert.Equal(2, listed.Events.Count);
        var s2 = Assert.Single(listed.Events, e => e.SpoolId == "S2");
        Assert.Equal(50, s2.Grams);
        Assert.Equal("BrandB", s2.Brand);
        Assert.Equal("PETG", s2.Material);
        Assert.Equal("Blue", s2.Color);

        // The store really holds one linked event per spool.
        Assert.Equal(1, store.Events("S1").Count(e => e.ProjectPrintId == print.Id));
        Assert.Equal(1, store.Events("S2").Count(e => e.ProjectPrintId == print.Id));
    }

    [Fact]
    public async Task Update_ChangesProjectFieldsOnly_AndKeepsPlates()
    {
        var (controller, store, notifier) = Create();

        var dto = (await controller.Update("P1", new UpdatePrintProjectDto("Benchy v2", "d", "https://x"), CancellationToken.None)).Value!;

        Assert.Equal("Benchy v2", dto.Title);
        var plate = Assert.Single(dto.Plates);
        Assert.Equal(2, plate.Types.Count);
        var stored = store.Project("P1")!;
        Assert.Equal("d", stored.Description);
        Assert.Equal(T0, stored.CreatedAt);
        Assert.False(stored.IsArchived);
        Assert.Equal(2, stored.Plates[0].Types.Count);
        Assert.Contains(("print-project", "P1"), notifier.Notifications);
        // The title is part of the live spool-history label.
        Assert.Contains(("spool", null), notifier.Notifications);
    }

    [Fact]
    public async Task Update_Archived_BadRequest()
    {
        var (controller, store, _) = Create();
        await controller.Archive("P1", CancellationToken.None);
        var result = await controller.Update("P1", new UpdatePrintProjectDto("X", null, null), CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Contains("edited", Error(bad));
        Assert.Equal("Benchy", store.Project("P1")!.Title);
    }

    [Fact]
    public async Task Update_BlankTitle_BadRequest()
    {
        var (controller, store, _) = Create();
        var result = await controller.Update("P1", new UpdatePrintProjectDto("  ", null, null), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Equal("Benchy", store.Project("P1")!.Title);
    }

    // ---------------- Archive / unarchive ----------------

    [Fact]
    public async Task Archive_SetsArchivedAndDate()
    {
        var (controller, store, notifier) = Create();
        var dto = (await controller.Archive("P1", CancellationToken.None)).Value!;
        Assert.True(dto.IsArchived);
        Assert.NotNull(dto.ArchivedAt);
        Assert.Contains(("print-project", "P1"), notifier.Notifications);

        // The default list no longer returns it; the archived-inclusive list does.
        var def = await controller.List(false, CancellationToken.None);
        Assert.DoesNotContain(def.Items, p => p.Id == "P1");
        var withArchived = await controller.List(true, CancellationToken.None);
        Assert.Contains(withArchived.Items, p => p.Id == "P1");
    }

    [Fact]
    public async Task Archive_AlreadyArchived_BadRequest()
    {
        var (controller, _, _) = Create();
        await controller.Archive("P1", CancellationToken.None);
        var result = await controller.Archive("P1", CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(Unwrap(result));
    }

    [Fact]
    public async Task Unarchive_ClearsArchivedDate()
    {
        var (controller, store, _) = Create();
        await controller.Archive("P1", CancellationToken.None);
        var dto = (await controller.Unarchive("P1", CancellationToken.None)).Value!;
        Assert.False(dto.IsArchived);
        Assert.Null(dto.ArchivedAt);
        Assert.Null(store.Project("P1")!.ArchivedAt);
    }

    // ---------------- Delete ----------------

    [Fact]
    public async Task Delete_NotArchived_BadRequest()
    {
        var (controller, store, _) = Create();
        var result = await controller.Delete("P1", CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Equal("Only an archived project can be deleted.", Error(bad));
        Assert.NotNull(store.Project("P1"));
    }

    [Fact]
    public async Task Delete_ArchivedWithEnabledPrint_BadRequest()
    {
        var (controller, store, _) = Create();
        await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        await controller.Archive("P1", CancellationToken.None);
        var result = await controller.Delete("P1", CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Contains("Undo every project print", Error(bad));
        Assert.NotNull(store.Project("P1"));
    }

    [Fact]
    public async Task Delete_ArchivedWithoutEnabledPrints_RemovesProjectPrintsAndEvents()
    {
        var (controller, store, notifier) = Create();
        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        await controller.Undo("P1", "P1-A", print.Id, CancellationToken.None);
        await controller.Archive("P1", CancellationToken.None);

        var result = await controller.Delete("P1", CancellationToken.None);
        Assert.IsType<NoContentResult>(result);

        Assert.Null(store.Project("P1"));
        Assert.DoesNotContain(store.Events("S1"), e => e.ProjectPrintId == print.Id);
        Assert.DoesNotContain(store.Events("S2"), e => e.ProjectPrintId == print.Id);
        // Balances re-evaluated back to full.
        Assert.Equal(1000, store.Spool("S1").RemainingGrams);
        Assert.Equal(1000, store.Spool("S2").RemainingGrams);
        Assert.Contains(("spool", null), notifier.Notifications);
    }

    // ---------------- Print ----------------

    [Fact]
    public async Task Print_Valid_ConsumesSpoolsAutoOpensSealedAndNotifiesBoth()
    {
        var (controller, store, notifier) = Create();

        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));

        Assert.False(print.IsDisabled);
        var s1Event = Assert.Single(print.Events, e => e.SpoolId == "S1");
        var s2Event = Assert.Single(print.Events, e => e.SpoolId == "S2");
        Assert.Equal(100, s1Event.Grams);
        Assert.Equal(50, s2Event.Grams);

        Assert.Equal(900, store.Spool("S1").RemainingGrams);
        // S2 was sealed: the print consumed 50 g and opened it at the print's timestamp through a
        // separate, independent Open event (not linked to the project print).
        var s2 = store.Spool("S2");
        Assert.Equal(950, s2.RemainingGrams);
        Assert.Equal(SpoolStatus.Open, s2.Status);
        Assert.Equal(print.OccurredAt, s2.OpenedAt);
        var opened = Assert.Single(store.Events("S2"), e => e.Kind == SpoolEventKind.Opened);
        Assert.Null(opened.ProjectPrintId);
        Assert.Equal(print.OccurredAt, opened.OccurredAt);
        // The already-open S1 gets no extra Open event.
        Assert.Single(store.Events("S1"), e => e.Kind == SpoolEventKind.Opened);

        var s2PrintEvent = store.Events("S2").First(e => e.ProjectPrintId == print.Id);
        Assert.Equal("Benchy", s2PrintEvent.ProjectName);
        Assert.Equal("https://example.com/benchy", s2PrintEvent.ProjectUrl);
        Assert.Equal(-50, s2PrintEvent.DeltaGrams);

        Assert.Contains(("print-project", "P1"), notifier.Notifications);
        Assert.Contains(("spool", null), notifier.Notifications);
    }

    [Fact]
    public async Task Print_Archived_BadRequest()
    {
        var (controller, store, _) = Create();
        await controller.Archive("P1", CancellationToken.None);
        var result = await controller.Print("P1", "P1-A", new CreateProjectPrintDto(
        [new PrintSelectionDto("S1", 100), new PrintSelectionDto("S2", 50)]), CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Contains("printed", Error(bad));
        Assert.Empty(store.Project("P1")!.Prints);
    }

    [Fact]
    public async Task Print_OverBalance_BadRequestAndChangesNothing()
    {
        var (controller, store, _) = Create();
        var result = await controller.Print("P1", "P1-A", new CreateProjectPrintDto(
        [new PrintSelectionDto("S1", 1500), new PrintSelectionDto("S2", 50)]), CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Contains("only 1000g remaining", Error(bad));
        Assert.Equal(1000, store.Spool("S1").RemainingGrams);
        Assert.Empty(store.Project("P1")!.Prints);
    }

    [Fact]
    public async Task Print_UnknownProject_NotFound()
    {
        var (controller, _, _) = Create();
        var result = await controller.Print("nope", "P1-A", new CreateProjectPrintDto(
        [new PrintSelectionDto("S1", 100)]), CancellationToken.None);
        Assert.IsType<NotFoundResult>(Unwrap(result));
    }

    // ---------------- Undo / redo ----------------

    [Fact]
    public async Task Undo_RestoresBalancesAndMarksPrintDisabled()
    {
        var (controller, store, _) = Create();
        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));

        var dto = (await controller.Undo("P1", "P1-A", print.Id, CancellationToken.None)).Value!;
        Assert.True(dto.IsDisabled);
        Assert.Equal(1000, store.Spool("S1").RemainingGrams);
        var s2 = store.Spool("S2");
        Assert.Equal(1000, s2.RemainingGrams);
        // The opening is its own spool event: undoing the print does not seal the spool again.
        Assert.Equal(SpoolStatus.Open, s2.Status);
        Assert.True(store.Events("S1").All(e => e.ProjectPrintId != print.Id || e.IsDisabled));
    }

    [Fact]
    public async Task Redo_AfterUndo_ReappliesConsumption_EvenOnAutoOpenedSpool()
    {
        var (controller, store, _) = Create();
        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        await controller.Undo("P1", "P1-A", print.Id, CancellationToken.None);

        var dto = (await controller.Redo("P1", "P1-A", print.Id, CancellationToken.None)).Value!;
        Assert.False(dto.IsDisabled);
        Assert.Equal(900, store.Spool("S1").RemainingGrams);
        var s2 = store.Spool("S2");
        Assert.Equal(950, s2.RemainingGrams);
        Assert.Equal(SpoolStatus.Open, s2.Status);
        Assert.Equal(print.OccurredAt, s2.OpenedAt);
    }

    [Fact]
    public async Task Redo_AfterTheOpeningWasUndone_Rejected400AndStaysUndone()
    {
        // The print opened sealed S2 through its own Open event. After the print is undone the user
        // may undo that opening on the spool page; re-enabling the print is then rejected by the
        // "Open the spool before re-enabling prints" lifecycle guard and nothing changes.
        var (controller, store, _) = Create();
        store.AddProject(new PrintProject
        {
            Id = "P2",
            Title = "Sealed only",
            CreatedAt = T0,
            Plates =
            [
                new ProjectPlate
                {
                    Id = "P2-A", ProjectId = "P2", Name = "Plate 1", CreatedAt = T0,
                    Types = [new PrintProjectType { FilamentTypeId = "T2", Grams = 50 }],
                },
            ],
        });
        var print = await PrintAsync(controller, "P2", ("S2", 50));
        Assert.Equal(SpoolStatus.Open, store.Spool("S2").Status);
        await controller.Undo("P2", "P2-A", print.Id, CancellationToken.None);

        store.Events("S2").Single(e => e.Kind == SpoolEventKind.Opened).IsDisabled = true;
        store.Reevaluate("S2");
        Assert.Equal(SpoolStatus.Sealed, store.Spool("S2").Status);

        var result = await controller.Redo("P2", "P2-A", print.Id, CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Contains("Open the spool", Error(bad));

        Assert.True(store.Project("P2")!.Prints[0].IsDisabled);
        var s2 = store.Spool("S2");
        Assert.Equal(1000, s2.RemainingGrams);
        Assert.Equal(SpoolStatus.Sealed, s2.Status);
    }

    [Fact]
    public async Task Print_SameSpoolInTwoSlots_CreatesOneEventPerSlot()
    {
        var (controller, store, _) = Create();

        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S1", 50));

        Assert.Equal(2, print.Events.Count);
        Assert.Equal([100, 50], print.Events.Select(e => e.Grams).OrderByDescending(g => g));
        Assert.Equal(2, store.Events("S1").Count(e => e.ProjectPrintId == print.Id));
        Assert.Equal(850, store.Spool("S1").RemainingGrams);
    }

    [Fact]
    public async Task Print_SameSpoolInTwoSlots_SummedOverBalance_BadRequestAndChangesNothing()
    {
        var (controller, store, _) = Create();
        var result = await controller.Print("P1", "P1-A", new CreateProjectPrintDto(
            [new PrintSelectionDto("S1", 600), new PrintSelectionDto("S1", 500)]), CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Contains("remaining", Error(bad));
        Assert.Equal(1000, store.Spool("S1").RemainingGrams);
        Assert.Empty(store.Project("P1")!.Prints);
    }

    [Fact]
    public async Task Print_NullSelectionOrNullSlot_BadRequest()
    {
        var (controller, store, _) = Create();

        var noSpools = await controller.Print("P1", "P1-A", new CreateProjectPrintDto(null!), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(Unwrap(noSpools));

        var nullSlot = await controller.Print("P1", "P1-A", new CreateProjectPrintDto(
            [new PrintSelectionDto("S1", 100), null!]), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(Unwrap(nullSlot));

        var nullSpoolId = await controller.Print("P1", "P1-A", new CreateProjectPrintDto(
            [new PrintSelectionDto(null!, 100), new PrintSelectionDto("S2", 50)]), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(Unwrap(nullSpoolId));

        Assert.Empty(store.Project("P1")!.Prints);
        Assert.Equal(1000, store.Spool("S1").RemainingGrams);
    }

    [Fact]
    public async Task Create_NullTypesOrNullTypeLine_BadRequest()
    {
        var (controller, store, _) = Create();
        var before = store.Projects.Count;

        var noTypes = await controller.Create(new CreatePrintProjectDto("X", null, null, null!), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(Unwrap(noTypes));

        var nullLine = await controller.Create(new CreatePrintProjectDto("X", null, null, [null!]), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(Unwrap(nullLine));

        var blankType = await controller.Create(new CreatePrintProjectDto(
            "X", null, null, [new PrintProjectTypeLineDto("  ", 10)]), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(Unwrap(blankType));

        Assert.Equal(before, store.Projects.Count);
    }

    [Fact]
    public async Task Undo_Archived_BadRequest()
    {
        var (controller, store, _) = Create();
        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        await controller.Archive("P1", CancellationToken.None);
        var result = await controller.Undo("P1", "P1-A", print.Id, CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(Unwrap(result));
        Assert.Contains("undone", Error(bad));
        Assert.False(store.Project("P1")!.Prints[0].IsDisabled);
    }

    [Fact]
    public async Task Undo_UnknownPrint_NotFound()
    {
        var (controller, _, _) = Create();
        var result = await controller.Undo("P1", "P1-A", "nope", CancellationToken.None);
        Assert.IsType<NotFoundResult>(Unwrap(result));
    }

    // ---------------- Plates ----------------

    private static string Err<T>(ActionResult<T> result) =>
        Error(Assert.IsType<BadRequestObjectResult>(result.Result));

    private static readonly PrintProjectTypeLineDto[] OneLine = [new("T1", 40)];

    /// <summary>Adds an archived-ready second plate "Plate 2" (T1 40 g) to P1 through the controller.</summary>
    private static async Task<PrintProjectPlateDto> AddPlate2(PrintProjectsController c, string? name = null)
    {
        var added = await c.AddPlate("P1", new AddPlateDto(name, OneLine), CancellationToken.None);
        var created = Assert.IsType<CreatedAtActionResult>(added.Result);
        return Assert.IsType<PrintProjectPlateDto>(created.Value);
    }

    [Fact]
    public async Task AddPlate_NoName_DefaultsToSmallestUnusedPlateN_AppendsAndNotifies()
    {
        var (controller, store, notifier) = Create();

        var plate = await AddPlate2(controller);
        Assert.Equal("Plate 2", plate.Name);
        Assert.Equal(1, plate.Position);
        Assert.Contains(("print-project", "P1"), notifier.Notifications);

        // Renaming "Plate 1" frees the number: the next default is "Plate 1" again.
        await controller.RenamePlate("P1", "P1-A", new RenamePlateDto("Base"), CancellationToken.None);
        var third = await AddPlate2(controller);
        Assert.Equal("Plate 1", third.Name);
        Assert.Equal(["Base", "Plate 2", "Plate 1"], store.Project("P1")!.Plates.Select(p => p.Name));
    }

    [Fact]
    public async Task AddPlate_ExplicitName_IsTrimmedAndStored()
    {
        var (controller, store, _) = Create();
        var plate = await AddPlate2(controller, "  Lid  ");
        Assert.Equal("Lid", plate.Name);
        Assert.Equal(2, store.Project("P1")!.Plates.Count);
    }

    [Fact]
    public async Task AddPlate_DuplicateNameCaseInsensitive_BadRequest_PlatesUnchanged()
    {
        var (controller, store, _) = Create();
        var result = await controller.AddPlate("P1", new AddPlateDto("PLATE 1", OneLine), CancellationToken.None);
        Assert.Contains("already exists", Err(result));
        Assert.Single(store.Project("P1")!.Plates);
    }

    [Fact]
    public async Task AddPlate_DuplicateOfArchivedPlate_BadRequest()
    {
        var (controller, store, _) = Create();
        await AddPlate2(controller, "Lid");
        await controller.ArchivePlate("P1", store.Project("P1")!.Plates[1].Id, CancellationToken.None);
        var result = await controller.AddPlate("P1", new AddPlateDto("lid", OneLine), CancellationToken.None);
        Assert.Contains("already exists", Err(result));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AddPlate_BlankExplicitName_BadRequest(string name)
    {
        var (controller, store, _) = Create();
        var result = await controller.AddPlate("P1", new AddPlateDto(name, OneLine), CancellationToken.None);
        Assert.Equal("Plate name is required.", Err(result));
        Assert.Single(store.Project("P1")!.Plates);
    }

    [Fact]
    public async Task AddPlate_NameTooLong_BadRequest()
    {
        var (controller, _, _) = Create();
        var result = await controller.AddPlate("P1", new AddPlateDto(new string('n', 257), OneLine), CancellationToken.None);
        Assert.Contains("256", Err(result));
    }

    [Fact]
    public async Task AddPlate_NoTypesOrNullLine_BadRequest()
    {
        var (controller, store, _) = Create();
        Assert.IsType<BadRequestObjectResult>((await controller.AddPlate("P1", new AddPlateDto(null, []), CancellationToken.None)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.AddPlate("P1", new AddPlateDto(null, null!), CancellationToken.None)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.AddPlate("P1", new AddPlateDto(null, [null!]), CancellationToken.None)).Result);
        Assert.Single(store.Project("P1")!.Plates);
    }

    [Fact]
    public async Task AddPlate_UnknownTypeIsNotFound_ArchivedProjectAndUnknownProject()
    {
        var (controller, store, _) = Create();
        var unknownType = await controller.AddPlate("P1", new AddPlateDto(null, [new("T9", 5)]), CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(unknownType.Result);

        var unknownProject = await controller.AddPlate("nope", new AddPlateDto(null, OneLine), CancellationToken.None);
        Assert.IsType<NotFoundResult>(unknownProject.Result);

        await controller.Archive("P1", CancellationToken.None);
        var archived = await controller.AddPlate("P1", new AddPlateDto(null, OneLine), CancellationToken.None);
        Assert.Contains("archived project", Err(archived));
        Assert.Single(store.Project("P1")!.Plates);
    }

    [Fact]
    public async Task RenamePlate_Duplicate_BadRequest_AndOwnNameAllowed()
    {
        var (controller, store, _) = Create();
        await AddPlate2(controller, "Lid");
        var dup = await controller.RenamePlate("P1", "P1-A", new RenamePlateDto("lid"), CancellationToken.None);
        Assert.Contains("already exists", Err(dup));
        Assert.Equal("Plate 1", store.Project("P1")!.Plates[0].Name);

        var sameCase = await controller.RenamePlate("P1", "P1-A", new RenamePlateDto("PLATE 1"), CancellationToken.None);
        Assert.Equal("PLATE 1", sameCase.Value!.Name);
    }

    [Fact]
    public async Task RenamePlate_NotifiesProjectAndSpool_AndWorksOnArchivedPlate()
    {
        var (controller, store, notifier) = Create();
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);
        notifier.Notifications.Clear();

        var renamed = await controller.RenamePlate("P1", "P1-A", new RenamePlateDto(" Base "), CancellationToken.None);
        Assert.Equal("Base", renamed.Value!.Name);
        Assert.True(renamed.Value.IsArchived);
        Assert.Contains(("print-project", "P1"), notifier.Notifications);
        Assert.Contains(("spool", null), notifier.Notifications);
    }

    [Fact]
    public async Task RenamePlate_ArchivedProject_BadRequest_UnknownPlate_NotFound()
    {
        var (controller, store, _) = Create();
        Assert.IsType<NotFoundResult>((await controller.RenamePlate("P1", "nope", new RenamePlateDto("x"), CancellationToken.None)).Result);
        await controller.Archive("P1", CancellationToken.None);
        var result = await controller.RenamePlate("P1", "P1-A", new RenamePlateDto("x"), CancellationToken.None);
        Assert.Contains("archived project", Err(result));
        Assert.Equal("Plate 1", store.Project("P1")!.Plates[0].Name);
    }

    [Fact]
    public async Task UpdatePlateTypes_Valid_ReplacesLines_AndKeepsExistingPrints()
    {
        var (controller, store, _) = Create();
        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));

        var updated = await controller.UpdatePlateTypes("P1", "P1-A",
            new UpdatePlateTypesDto([new("T1", 30)]), CancellationToken.None);

        var line = Assert.Single(updated.Value!.Types);
        Assert.Equal(30, line.Grams);
        // Past prints keep their recorded spools and grams.
        var stored = Assert.Single(store.Project("P1")!.Prints);
        Assert.Equal(print.Id, stored.Id);
        Assert.Equal([100, 50], stored.Events.Select(e => -e.DeltaGrams).OrderByDescending(g => g));
        Assert.Equal(900, store.Spool("S1").RemainingGrams);
    }

    [Fact]
    public async Task UpdatePlateTypes_Invalid_BadRequest_NothingChanged()
    {
        var (controller, store, _) = Create();
        foreach (var lines in new PrintProjectTypeLineDto[][]
                 {
                     [],
                     [new("T1", 0)],
                     [new("T1", -3)],
                     [new("T1", 5), new("T1", 6)],
                 })
        {
            var result = await controller.UpdatePlateTypes("P1", "P1-A", new UpdatePlateTypesDto(lines), CancellationToken.None);
            Assert.IsType<BadRequestObjectResult>(result.Result);
        }
        Assert.Equal(2, store.Project("P1")!.Plates[0].Types.Count);
    }

    [Fact]
    public async Task UpdatePlateTypes_ArchivedPlateOrProject_BadRequest()
    {
        var (controller, store, _) = Create();
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);
        var plate = await controller.UpdatePlateTypes("P1", "P1-A", new UpdatePlateTypesDto(OneLine), CancellationToken.None);
        Assert.Contains("archived plate", Err(plate));

        await controller.UnarchivePlate("P1", "P1-A", CancellationToken.None);
        await controller.Archive("P1", CancellationToken.None);
        var project = await controller.UpdatePlateTypes("P1", "P1-A", new UpdatePlateTypesDto(OneLine), CancellationToken.None);
        Assert.Contains("archived project", Err(project));
        Assert.Equal(2, store.Project("P1")!.Plates[0].Types.Count);
    }

    [Fact]
    public async Task ArchiveAndUnarchivePlate_RoundTrip_AndIdempotencyGuards()
    {
        var (controller, store, _) = Create();
        Assert.True((await controller.ArchivePlate("P1", "P1-A", CancellationToken.None)).Value!.IsArchived);
        Assert.Equal("Plate is already archived.", Err(await controller.ArchivePlate("P1", "P1-A", CancellationToken.None)));
        Assert.False((await controller.UnarchivePlate("P1", "P1-A", CancellationToken.None)).Value!.IsArchived);
        Assert.Equal("Plate is not archived.", Err(await controller.UnarchivePlate("P1", "P1-A", CancellationToken.None)));
        Assert.False(store.Project("P1")!.Plates[0].IsArchived);
    }

    [Fact]
    public async Task ArchiveAndUnarchivePlate_ArchivedProject_BadRequest()
    {
        var (controller, store, _) = Create();
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);
        await controller.Archive("P1", CancellationToken.None);
        Assert.Contains("archived project", Err(await controller.UnarchivePlate("P1", "P1-A", CancellationToken.None)));
        Assert.True(store.Project("P1")!.Plates[0].IsArchived);
    }

    [Fact]
    public async Task DeletePlate_ActivePlate_BadRequest()
    {
        var (controller, store, _) = Create();
        var result = await controller.DeletePlate("P1", "P1-A", CancellationToken.None);
        Assert.Equal("Only an archived plate can be deleted.", Error(Assert.IsType<BadRequestObjectResult>(result)));
        Assert.Single(store.Project("P1")!.Plates);
    }

    [Fact]
    public async Task DeletePlate_ArchivedWithEnabledPrint_BadRequest()
    {
        var (controller, store, _) = Create();
        await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);
        var result = await controller.DeletePlate("P1", "P1-A", CancellationToken.None);
        Assert.Contains("Undo every print", Error(Assert.IsType<BadRequestObjectResult>(result)));
        Assert.Single(store.Project("P1")!.Plates);
        Assert.Equal(900, store.Spool("S1").RemainingGrams);
    }

    [Fact]
    public async Task DeletePlate_ArchivedWithOnlyUndonePrints_RemovesPlatePrintsAndEvents_Notifies()
    {
        var (controller, store, notifier) = Create();
        await AddPlate2(controller);
        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        await controller.Undo("P1", "P1-A", print.Id, CancellationToken.None);
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);
        notifier.Notifications.Clear();

        Assert.IsType<NoContentResult>(await controller.DeletePlate("P1", "P1-A", CancellationToken.None));

        var project = store.Project("P1")!;
        Assert.DoesNotContain(project.Plates, p => p.Id == "P1-A");
        Assert.Single(project.Plates);
        Assert.Empty(project.Prints);
        Assert.DoesNotContain(store.Events("S1"), e => e.ProjectPrintId == print.Id);
        Assert.Equal(1000, store.Spool("S1").RemainingGrams);
        Assert.Contains(("print-project", "P1"), notifier.Notifications);
        Assert.Contains(("spool", null), notifier.Notifications);
    }

    [Fact]
    public async Task DeletePlate_LastArchivedPlate_LeavesAProjectWithNoPlates()
    {
        var (controller, store, _) = Create();
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);
        Assert.IsType<NoContentResult>(await controller.DeletePlate("P1", "P1-A", CancellationToken.None));
        var dto = (await controller.Get("P1", CancellationToken.None)).Value!;
        Assert.Empty(dto.Plates);
    }

    [Fact]
    public async Task DeletePlate_ArchivedProject_BadRequest_UnknownPlate_NotFound()
    {
        var (controller, _, _) = Create();
        Assert.IsType<NotFoundResult>(await controller.DeletePlate("P1", "nope", CancellationToken.None));
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);
        await controller.Archive("P1", CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(await controller.DeletePlate("P1", "P1-A", CancellationToken.None));
    }

    [Fact]
    public async Task ReorderPlates_PersistsPositions_AndNotifies()
    {
        var (controller, store, notifier) = Create();
        await AddPlate2(controller, "Lid");
        await AddPlate2(controller, "Foot");
        var ids = store.Project("P1")!.Plates.Select(p => p.Id).ToList();

        var result = await controller.ReorderPlates("P1",
            new ReorderPlatesDto([ids[2], ids[0], ids[1]]), CancellationToken.None);
        Assert.IsType<NoContentResult>(result);

        var dto = (await controller.Get("P1", CancellationToken.None)).Value!;
        Assert.Equal(["Foot", "Plate 1", "Lid"], dto.Plates.Select(p => p.Name));
        Assert.Contains(("print-project", "P1"), notifier.Notifications);
    }

    [Fact]
    public async Task ReorderPlates_VisibleSubset_HiddenArchivedKeepPositions()
    {
        var (controller, store, _) = Create();
        await AddPlate2(controller, "Lid");     // position 1, will be archived
        await AddPlate2(controller, "Foot");    // position 2
        var ids = store.Project("P1")!.Plates.Select(p => p.Id).ToList();
        await controller.ArchivePlate("P1", ids[1], CancellationToken.None);

        // Visible: Plate 1, Foot  ->  Foot, Plate 1; the archived "Lid" stays in the middle.
        await controller.ReorderPlates("P1", new ReorderPlatesDto([ids[2], ids[0]]), CancellationToken.None);

        var dto = (await controller.Get("P1", CancellationToken.None)).Value!;
        Assert.Equal(["Foot", "Lid", "Plate 1"], dto.Plates.Select(p => p.Name));
    }

    [Fact]
    public async Task ReorderPlates_UnknownDuplicateOrNull_BadRequest_ArchivedProject_BadRequest()
    {
        var (controller, store, _) = Create();
        Assert.IsType<BadRequestObjectResult>(await controller.ReorderPlates("P1", new ReorderPlatesDto(["nope"]), CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.ReorderPlates("P1", new ReorderPlatesDto(["P1-A", "P1-A"]), CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.ReorderPlates("P1", new ReorderPlatesDto(null!), CancellationToken.None));
        Assert.IsType<NotFoundResult>(await controller.ReorderPlates("nope", new ReorderPlatesDto(["P1-A"]), CancellationToken.None));
        await controller.Archive("P1", CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(await controller.ReorderPlates("P1", new ReorderPlatesDto(["P1-A"]), CancellationToken.None));
    }

    [Fact]
    public async Task Print_ArchivedPlate_BadRequest_NothingConsumed()
    {
        var (controller, store, _) = Create();
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);
        var result = await controller.Print("P1", "P1-A", new CreateProjectPrintDto(
            [new PrintSelectionDto("S1", 100), new PrintSelectionDto("S2", 50)]), CancellationToken.None);
        Assert.Contains("archived plate", Error(Assert.IsType<BadRequestObjectResult>(Unwrap(result))));
        Assert.Empty(store.Project("P1")!.Prints);
        Assert.Equal(1000, store.Spool("S1").RemainingGrams);
    }

    [Fact]
    public async Task Print_PlateOfAnotherProject_NotFound_AndPrintIsLinkedToItsPlate()
    {
        var (controller, store, _) = Create();
        var wrong = await controller.Print("P1", "nope", new CreateProjectPrintDto([new PrintSelectionDto("S1", 100)]), CancellationToken.None);
        Assert.IsType<NotFoundResult>(Unwrap(wrong));

        var plate2 = await AddPlate2(controller);
        var print = (await controller.Print("P1", plate2.Id, new CreateProjectPrintDto([new PrintSelectionDto("S1", 40)]), CancellationToken.None)).Value!;
        Assert.Equal(plate2.Id, print.PlateId);
        Assert.Equal("Plate 2", print.PlateName);
        Assert.Equal(plate2.Id, Assert.Single(store.Project("P1")!.Prints).PlateId);
    }

    [Fact]
    public async Task Print_SlotCountComesFromThePlate()
    {
        var (controller, _, _) = Create();
        var plate2 = await AddPlate2(controller);  // one type line
        var twoSlots = await controller.Print("P1", plate2.Id, new CreateProjectPrintDto(
            [new PrintSelectionDto("S1", 40), new PrintSelectionDto("S2", 10)]), CancellationToken.None);
        Assert.Contains("exactly one spool", Error(Assert.IsType<BadRequestObjectResult>(Unwrap(twoSlots))));
    }

    [Fact]
    public async Task UndoRedo_ArchivedPlate_BadRequest_StateUnchanged()
    {
        var (controller, store, _) = Create();
        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);

        var undo = await controller.Undo("P1", "P1-A", print.Id, CancellationToken.None);
        Assert.Contains("archived plate", Error(Assert.IsType<BadRequestObjectResult>(Unwrap(undo))));
        Assert.False(store.Project("P1")!.Prints[0].IsDisabled);

        // Undone while active, then archived: redo is rejected too.
        await controller.UnarchivePlate("P1", "P1-A", CancellationToken.None);
        await controller.Undo("P1", "P1-A", print.Id, CancellationToken.None);
        await controller.ArchivePlate("P1", "P1-A", CancellationToken.None);
        var redo = await controller.Redo("P1", "P1-A", print.Id, CancellationToken.None);
        Assert.Contains("archived plate", Error(Assert.IsType<BadRequestObjectResult>(Unwrap(redo))));
        Assert.True(store.Project("P1")!.Prints[0].IsDisabled);
        Assert.Equal(1000, store.Spool("S1").RemainingGrams);
    }

    [Fact]
    public async Task Undo_PrintOfAnotherPlate_NotFound()
    {
        var (controller, _, _) = Create();
        var plate2 = await AddPlate2(controller);
        var print = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        var result = await controller.Undo("P1", plate2.Id, print.Id, CancellationToken.None);
        Assert.IsType<NotFoundResult>(Unwrap(result));
    }

    [Fact]
    public async Task GetPlate_ReturnsOnlyThePlatesOwnPrints_Project_Summary()
    {
        var (controller, _, _) = Create();
        var plate2 = await AddPlate2(controller);
        var onFirst = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        var onSecond = (await controller.Print("P1", plate2.Id, new CreateProjectPrintDto([new PrintSelectionDto("S1", 40)]), CancellationToken.None)).Value!;

        var detail = (await controller.GetPlate("P1", plate2.Id, CancellationToken.None)).Value!;
        Assert.Equal("Benchy", detail.ProjectTitle);
        Assert.False(detail.ProjectIsArchived);
        Assert.Equal("Plate 2", detail.Plate.Name);
        Assert.True(detail.Plate.HasEnabledPrints);
        Assert.Equal(onSecond.Id, Assert.Single(detail.Prints).Id);

        var project = (await controller.Get("P1", CancellationToken.None)).Value!;
        Assert.Equal(2, project.Prints!.Count);
        Assert.Contains(project.Prints, p => p.Id == onFirst.Id && p.PlateName == "Plate 1");

        Assert.IsType<NotFoundResult>((await controller.GetPlate("P1", "nope", CancellationToken.None)).Result);
    }

    [Fact]
    public async Task ListPrints_AllPlatesIncludingArchivedProjects_NewestFirst()
    {
        var (controller, store, _) = Create();
        var plate2 = await AddPlate2(controller);
        var first = await PrintAsync(controller, "P1", ("S1", 100), ("S2", 50));
        await Task.Delay(5);
        var second = (await controller.Print("P1", plate2.Id, new CreateProjectPrintDto([new PrintSelectionDto("S1", 40)]), CancellationToken.None)).Value!;
        await controller.Undo("P1", plate2.Id, second.Id, CancellationToken.None);
        await controller.ArchivePlate("P1", plate2.Id, CancellationToken.None);
        await controller.Archive("P1", CancellationToken.None);

        var list = await controller.ListPrints(CancellationToken.None);

        Assert.Equal([second.Id, first.Id], list.Items.Select(i => i.Print.Id));
        Assert.All(list.Items, i =>
        {
            Assert.Equal("Benchy", i.ProjectTitle);
            Assert.True(i.ProjectIsArchived);
        });
        Assert.Equal("Plate 2", list.Items[0].Print.PlateName);
        Assert.True(list.Items[0].Print.PlateIsArchived);
        Assert.True(list.Items[0].Print.IsDisabled);
    }

    [Fact]
    public async Task Delete_Project_WithSeveralPlates_RemovesAll()
    {
        var (controller, store, _) = Create();
        var plate2 = await AddPlate2(controller);
        var print = (await controller.Print("P1", plate2.Id, new CreateProjectPrintDto([new PrintSelectionDto("S1", 40)]), CancellationToken.None)).Value!;
        await controller.Undo("P1", plate2.Id, print.Id, CancellationToken.None);
        await controller.Archive("P1", CancellationToken.None);
        Assert.IsType<NoContentResult>(await controller.Delete("P1", CancellationToken.None));
        Assert.Null(store.Project("P1"));
        Assert.Equal(1000, store.Spool("S1").RemainingGrams);
    }

    [Fact]
    public async Task Delete_Project_EnabledPrintOnASecondPlate_BadRequest()
    {
        var (controller, store, _) = Create();
        var plate2 = await AddPlate2(controller);
        await controller.Print("P1", plate2.Id, new CreateProjectPrintDto([new PrintSelectionDto("S1", 40)]), CancellationToken.None);
        await controller.Archive("P1", CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(await controller.Delete("P1", CancellationToken.None));
        Assert.NotNull(store.Project("P1"));
    }

    [Fact]
    public async Task Create_ProjectGetsExactlyOnePlateNamedPlate1_WithPosition0()
    {
        var (controller, store, _) = Create();
        var created = Assert.IsType<CreatedAtActionResult>(Unwrap(await controller.Create(
            new CreatePrintProjectDto("New", null, null, [new("T1", 5), new("T2", 6)]), CancellationToken.None)));
        var body = (PrintProjectDto)created.Value!;
        var plate = Assert.Single(body.Plates);
        Assert.Equal("Plate 1", plate.Name);
        Assert.Equal(0, plate.Position);
        Assert.Equal(2, plate.Types.Count);
        Assert.Equal(body.Id, plate.ProjectId);
    }
}

/// <summary>
/// <c>SpoolsController.Events</c> project-link resolution: project-created events carry the
/// owning project id, manual events do not, and an unresolvable print id maps to null.
/// </summary>
public class SpoolEventsProjectLinkTests
{
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly FilamentType T1 = new()
    {
        Id = "T1", Brand = "BrandA", Material = "PLA", Type = "Basic", Color = "Red",
    };

    private static (SpoolsController Controller, FakePrintProjectStore Store) Create()
    {
        var store = new FakePrintProjectStore();
        var manual = new SpoolEvent { Id = 1, SpoolId = "S1", Kind = SpoolEventKind.Print, DeltaGrams = -20, OccurredAt = T0 };
        var projectEvent = new SpoolEvent
        {
            Id = 2, SpoolId = "S1", Kind = SpoolEventKind.Print, DeltaGrams = -50,
            ProjectName = "Benchy", ProjectPrintId = "PR1", OccurredAt = T0,
        };
        store.AddSpool(
            new Spool { Id = "S1", FilamentTypeId = "T1", InitialNetGrams = 1000, RemainingGrams = 1000 },
            new SpoolEvent { Id = 0, SpoolId = "S1", Kind = SpoolEventKind.Created, OccurredAt = T0 },
            manual, projectEvent);
        store.AddProject(new PrintProject
        {
            Id = "P1",
            Title = "Benchy",
            CreatedAt = T0,
            Plates =
            [
                new ProjectPlate
                {
                    Id = "P1-A", ProjectId = "P1", Name = "Plate 1", CreatedAt = T0,
                    Types = [new PrintProjectType { FilamentTypeId = "T1", Grams = 50 }],
                },
            ],
            Prints =
            [
                new ProjectPrint
                {
                    Id = "PR1",
                    ProjectId = "P1",
                    PlateId = "P1-A",
                    OccurredAt = T0,
                    Events = [projectEvent],
                },
            ],
        });
        return (new SpoolsController(store.SpoolRepository, new FakeTypeRepository(T1), store, new FakeChangeNotifier()), store);
    }

    [Fact]
    public async Task DisableAndEnableEvent_ProjectLinked_BadRequest()
    {
        var (controller, _) = Create();

        var disable = await controller.DisableEvent("S1", 2, CancellationToken.None);
        var disableBad = Assert.IsType<BadRequestObjectResult>(disable.Result);
        Assert.Contains("print project page", (string)disableBad.Value!.GetType().GetProperty("error")!.GetValue(disableBad.Value)!);

        var enable = await controller.EnableEvent("S1", 2, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(enable.Result);
    }

    [Fact]
    public async Task Events_ResolveProjectIdForProjectCreatedEventsOnly()
    {
        var (controller, _) = Create();

        var result = await controller.Events("S1", CancellationToken.None);
        var events = (IReadOnlyList<SpoolEventDto>)Assert.IsType<OkObjectResult>(result.Result).Value!;

        var manual = Assert.Single(events, e => e.Id == 1);
        Assert.Null(manual.ProjectPrintId);
        Assert.Null(manual.ProjectId);

        var projectEvent = Assert.Single(events, e => e.Id == 2);
        Assert.Equal("PR1", projectEvent.ProjectPrintId);
        Assert.Equal("P1", projectEvent.ProjectId);
        Assert.Equal("P1-A", projectEvent.PlateId);
        Assert.Equal("Plate 1", projectEvent.PlateName);
        Assert.Equal("Benchy", projectEvent.ProjectName);
        Assert.Null(manual.PlateId);
        Assert.Null(manual.PlateName);
    }

    [Fact]
    public async Task Events_ResolveLiveProjectAndPlateNames()
    {
        var (controller, store) = Create();
        // Rename both after the event was written: the stored name is "Benchy", the live one wins.
        store.Project("P1")!.Title = "Benchy v2";
        store.Project("P1")!.Plates[0].Name = "Hull";

        var result = await controller.Events("S1", CancellationToken.None);
        var events = (IReadOnlyList<SpoolEventDto>)Assert.IsType<OkObjectResult>(result.Result).Value!;
        var projectEvent = Assert.Single(events, e => e.Id == 2);
        Assert.Equal("Benchy v2", projectEvent.ProjectName);
        Assert.Equal("Hull", projectEvent.PlateName);
        Assert.Equal("P1-A", projectEvent.PlateId);
        Assert.Equal("P1", projectEvent.ProjectId);
    }
}
