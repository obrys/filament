using Filament.Api.Dtos;
using Filament.Api.Mapping;
using Filament.Core.Abstractions;
using Filament.Core.Domain;
using Filament.Core.Identifiers;
using Filament.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace Filament.Api.Controllers;

[ApiController]
[Route("api/print-projects")]
public sealed class PrintProjectsController : ControllerBase
{
    private readonly IPrintProjectRepository _projects;
    private readonly IFilamentTypeRepository _types;
    private readonly ISpoolRepository _spools;
    private readonly IChangeNotifier _notifier;

    public PrintProjectsController(
        IPrintProjectRepository projects, IFilamentTypeRepository types, ISpoolRepository spools, IChangeNotifier notifier)
    {
        _projects = projects;
        _types = types;
        _spools = spools;
        _notifier = notifier;
    }

    [HttpGet]
    public async Task<PrintProjectListDto> List([FromQuery] bool includeArchived, CancellationToken ct)
    {
        var projects = await _projects.ListAsync(includeArchived, ct);
        var types = await LoadTypesAsync(projects.SelectMany(p => p.Plates).SelectMany(pl => pl.Types).Select(t => t.FilamentTypeId), ct);
        // In-memory sort is deliberate: the effective date is a composite (archived / newest
        // enabled print / created) and the application is single-user scale (008 plan decision 7).
        var sorted = projects.ToList();
        sorted.Sort((a, b) => PrintProjectRules.Compare(a, b));
        return new PrintProjectListDto(sorted.Select(p => p.ToDto(id => types[id], includePrints: false)).ToList());
    }

    /// <summary>Every print of every project and plate, newest first (the "Prints" tab).</summary>
    [HttpGet("prints")]
    public async Task<ProjectPrintListDto> ListPrints(CancellationToken ct)
    {
        var projects = (await _projects.ListAsync(includeArchived: true, ct)).ToDictionary(p => p.Id);
        var prints = await _projects.ListPrintsAsync(ct);
        var spoolTypes = await LoadSpoolTypesAsync(prints.SelectMany(pr => pr.Events).Select(e => e.SpoolId), ct);
        var items = prints
            .Where(pr => projects.ContainsKey(pr.ProjectId))
            .OrderByDescending(pr => pr.OccurredAt)
            .ThenByDescending(pr => pr.Id, StringComparer.Ordinal)
            .Select(pr =>
            {
                var project = projects[pr.ProjectId];
                var plate = project.Plates.First(pl => pl.Id == pr.PlateId);
                return new ProjectPrintListItemDto(
                    pr.ToDto(plate, id => spoolTypes[id]), project.Id, project.Title, project.IsArchived);
            })
            .ToList();
        return new ProjectPrintListDto(items);
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<PrintProjectDto>> Get(string id, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        if (p is null) return NotFound();
        var types = await LoadTypesAsync(PlateTypeIds(p), ct);
        var spoolTypes = await LoadSpoolTypesAsync(p.Prints.SelectMany(pr => pr.Events).Select(e => e.SpoolId), ct);
        return p.ToDto(id => types[id], includePrints: true, id => spoolTypes[id]);
    }

    [HttpPost]
    public async Task<ActionResult<PrintProjectDto>> Create([FromBody] CreatePrintProjectDto dto, CancellationToken ct)
    {
        var shapeError = ValidateTypeLines(dto.Types);
        if (shapeError is not null) return shapeError;
        var types = ToDefinition(dto.Types);
        try
        {
            PrintProjectRules.ValidateProject(dto.Title, dto.Description, dto.Url);
            PrintProjectRules.ValidateTypes(types);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }
        var typesById = await LoadTypesAsync(types.Select(t => t.FilamentTypeId), ct);
        if (types.Any(t => !typesById.ContainsKey(t.FilamentTypeId)))
            return NotFound(new { error = "Unknown filament type." });

        var projectId = IdentifierGenerator.NewProjectId();
        var project = new PrintProject
        {
            Id = projectId,
            Title = dto.Title,
            Description = dto.Description,
            Url = dto.Url,
            Plates =
            [
                new ProjectPlate
                {
                    Id = IdentifierGenerator.NewPlateId(),
                    ProjectId = projectId,
                    Name = PrintProjectRules.NextDefaultPlateName([]),
                    Position = 0,
                    Types = types,
                },
            ],
        };
        var created = await _projects.CreateAsync(project, ct);
        await _notifier.NotifyAsync("print-project", created.Id, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created.ToDto(id => typesById[id], includePrints: false));
    }

    [HttpPut("{id}")]
    public async Task<ActionResult<PrintProjectDto>> Update(string id, [FromBody] UpdatePrintProjectDto dto, CancellationToken ct)
    {
        var existing = await _projects.GetAsync(id, ct);
        if (existing is null) return NotFound();
        try
        {
            PrintProjectRules.ValidateProject(dto.Title, dto.Description, dto.Url);
            PrintProjectRules.EnsureNotArchived(existing, "edited");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }

        var project = new PrintProject
        {
            Id = id,
            Title = dto.Title,
            Description = dto.Description,
            Url = dto.Url,
            CreatedAt = existing.CreatedAt,
        };
        var updated = await _projects.UpdateAsync(project, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        // The project title is part of the live spool-history label.
        await _notifier.NotifyAsync("spool", null, ct);
        return MapProject(updated, await LoadTypesAsync(PlateTypeIds(updated), ct));
    }

    [HttpPost("{id}/archive")]
    public async Task<ActionResult<PrintProjectDto>> Archive(string id, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        if (p is null) return NotFound();
        if (p.IsArchived) return BadRequest(new { error = "Project is already archived." });
        var updated = await _projects.SetArchivedAsync(id, archived: true, DateTimeOffset.UtcNow, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        return MapProject(updated, await LoadTypesAsync(PlateTypeIds(updated), ct));
    }

    [HttpPost("{id}/unarchive")]
    public async Task<ActionResult<PrintProjectDto>> Unarchive(string id, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        if (p is null) return NotFound();
        if (!p.IsArchived) return BadRequest(new { error = "Project is not archived." });
        var updated = await _projects.SetArchivedAsync(id, archived: false, DateTimeOffset.UtcNow, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        return MapProject(updated, await LoadTypesAsync(PlateTypeIds(updated), ct));
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        if (p is null) return NotFound();
        try
        {
            PrintProjectRules.EnsureDeletable(p, p.Prints);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }
        await _projects.DeleteAsync(id, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        await _notifier.NotifyAsync("spool", null, ct);
        return NoContent();
    }

    // ----- plates -----

    [HttpGet("{id}/plates/{plateId}")]
    public async Task<ActionResult<PlateDetailDto>> GetPlate(string id, string plateId, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        var plate = p?.Plates.FirstOrDefault(pl => pl.Id == plateId);
        if (p is null || plate is null) return NotFound();
        var types = await LoadTypesAsync(plate.Types.Select(t => t.FilamentTypeId), ct);
        var platePrints = p.Prints.Where(pr => pr.PlateId == plateId).ToList();
        var spoolTypes = await LoadSpoolTypesAsync(platePrints.SelectMany(pr => pr.Events).Select(e => e.SpoolId), ct);
        return new PlateDetailDto(
            p.Id, p.Title, p.IsArchived,
            plate.ToDto(p.Prints, id => types[id]),
            platePrints
                .OrderByDescending(pr => pr.OccurredAt)
                .ThenByDescending(pr => pr.Id, StringComparer.Ordinal)
                .Select(pr => pr.ToDto(plate, id => spoolTypes[id]))
                .ToList());
    }

    [HttpPost("{id}/plates")]
    public async Task<ActionResult<PrintProjectPlateDto>> AddPlate(string id, [FromBody] AddPlateDto dto, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        if (p is null) return NotFound();
        var shapeError = ValidateTypeLines(dto.Types);
        if (shapeError is not null) return shapeError;
        var types = ToDefinition(dto.Types);
        string name;
        try
        {
            PrintProjectRules.EnsureNotArchived(p, "changed");
            // A missing name means "use the default"; a name that is present must be valid.
            name = dto.Name is null
                ? PrintProjectRules.NextDefaultPlateName(p.Plates.Select(pl => pl.Name))
                : PrintProjectRules.ValidatePlateName(dto.Name, p.Plates);
            PrintProjectRules.ValidateTypes(types);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }
        var typesById = await LoadTypesAsync(types.Select(t => t.FilamentTypeId), ct);
        if (types.Any(t => !typesById.ContainsKey(t.FilamentTypeId)))
            return NotFound(new { error = "Unknown filament type." });

        var plate = await _projects.AddPlateAsync(id, new ProjectPlate
        {
            Id = IdentifierGenerator.NewPlateId(),
            ProjectId = id,
            Name = name,
            Types = types,
        }, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        return CreatedAtAction(nameof(GetPlate), new { id, plateId = plate.Id }, plate.ToDto([], t => typesById[t]));
    }

    [HttpPut("{id}/plates/{plateId}/name")]
    public async Task<ActionResult<PrintProjectPlateDto>> RenamePlate(string id, string plateId, [FromBody] RenamePlateDto dto, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        var plate = p?.Plates.FirstOrDefault(pl => pl.Id == plateId);
        if (p is null || plate is null) return NotFound();
        string name;
        try
        {
            PrintProjectRules.EnsurePlateRenamable(p);
            name = PrintProjectRules.ValidatePlateName(dto.Name, p.Plates, exceptPlateId: plateId);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }
        var updated = await _projects.RenamePlateAsync(id, plateId, name, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        // The plate name is part of the live spool-history label.
        await _notifier.NotifyAsync("spool", null, ct);
        var typesById = await LoadTypesAsync(updated.Types.Select(t => t.FilamentTypeId), ct);
        return updated.ToDto(p.Prints, tid => typesById[tid]);
    }

    [HttpPut("{id}/plates/{plateId}/types")]
    public async Task<ActionResult<PrintProjectPlateDto>> UpdatePlateTypes(string id, string plateId, [FromBody] UpdatePlateTypesDto dto, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        var plate = p?.Plates.FirstOrDefault(pl => pl.Id == plateId);
        if (p is null || plate is null) return NotFound();
        var shapeError = ValidateTypeLines(dto.Types);
        if (shapeError is not null) return shapeError;
        var types = ToDefinition(dto.Types);
        try
        {
            PrintProjectRules.EnsurePlateNotArchived(p, plate, "edited");
            PrintProjectRules.ValidateTypes(types);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }
        var typesById = await LoadTypesAsync(types.Select(t => t.FilamentTypeId), ct);
        if (types.Any(t => !typesById.ContainsKey(t.FilamentTypeId)))
            return NotFound(new { error = "Unknown filament type." });

        var updated = await _projects.UpdatePlateTypesAsync(id, plateId, types, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        return updated.ToDto(p.Prints, tid => typesById[tid]);
    }

    [HttpPost("{id}/plates/{plateId}/archive")]
    public Task<ActionResult<PrintProjectPlateDto>> ArchivePlate(string id, string plateId, CancellationToken ct) =>
        SetPlateArchived(id, plateId, archived: true, ct);

    [HttpPost("{id}/plates/{plateId}/unarchive")]
    public Task<ActionResult<PrintProjectPlateDto>> UnarchivePlate(string id, string plateId, CancellationToken ct) =>
        SetPlateArchived(id, plateId, archived: false, ct);

    private async Task<ActionResult<PrintProjectPlateDto>> SetPlateArchived(string id, string plateId, bool archived, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        var plate = p?.Plates.FirstOrDefault(pl => pl.Id == plateId);
        if (p is null || plate is null) return NotFound();
        try
        {
            PrintProjectRules.EnsureNotArchived(p, "changed");
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        if (plate.IsArchived == archived)
            return BadRequest(new { error = archived ? "Plate is already archived." : "Plate is not archived." });
        var updated = await _projects.SetPlateArchivedAsync(id, plateId, archived, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        var typesById = await LoadTypesAsync(updated.Types.Select(t => t.FilamentTypeId), ct);
        return updated.ToDto(p.Prints, tid => typesById[tid]);
    }

    [HttpDelete("{id}/plates/{plateId}")]
    public async Task<IActionResult> DeletePlate(string id, string plateId, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        var plate = p?.Plates.FirstOrDefault(pl => pl.Id == plateId);
        if (p is null || plate is null) return NotFound();
        try
        {
            PrintProjectRules.EnsurePlateDeletable(p, plate, p.Prints);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }
        await _projects.DeletePlateAsync(id, plateId, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        await _notifier.NotifyAsync("spool", null, ct);
        return NoContent();
    }

    [HttpPut("{id}/plates/order")]
    public async Task<IActionResult> ReorderPlates(string id, [FromBody] ReorderPlatesDto dto, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        if (p is null) return NotFound();
        if (dto.PlateIds is null || dto.PlateIds.Any(x => x is null))
            return BadRequest(new { error = "The new plate order is required." });
        IReadOnlyList<string> order;
        try
        {
            PrintProjectRules.EnsureNotArchived(p, "reordered");
            order = PrintProjectRules.ReorderPlates(p.Plates, dto.PlateIds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }
        await _projects.SetPlateOrderAsync(id, order, ct);
        await _notifier.NotifyAsync("print-project", id, ct);
        return NoContent();
    }

    // ----- plate prints -----

    [HttpPost("{id}/plates/{plateId}/prints")]
    public async Task<ActionResult<ProjectPrintDto>> Print(string id, string plateId, [FromBody] CreateProjectPrintDto dto, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        var plate = p?.Plates.FirstOrDefault(pl => pl.Id == plateId);
        if (p is null || plate is null) return NotFound();
        if (dto.Spools is null || dto.Spools.Any(s => s is null))
            return BadRequest(new { error = "The print needs a spool selection with a spool and grams for every filament type." });
        try
        {
            var selection = dto.Spools
                .Select(s => new PrintSelection(s.SpoolId, s.Grams))
                .ToList();
            var print = await _projects.PrintAsync(id, plateId, selection, ct);
            await _notifier.NotifyAsync("print-project", id, ct);
            await _notifier.NotifyAsync("spool", null, ct);
            return MapPrint(print, plate, await LoadSpoolTypesAsync(print.Events.Select(e => e.SpoolId), ct));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("{id}/plates/{plateId}/prints/{printId}/undo")]
    public Task<ActionResult<ProjectPrintDto>> Undo(string id, string plateId, string printId, CancellationToken ct) =>
        SetPrintEnabled(id, plateId, printId, enabled: false, ct);

    [HttpPost("{id}/plates/{plateId}/prints/{printId}/redo")]
    public Task<ActionResult<ProjectPrintDto>> Redo(string id, string plateId, string printId, CancellationToken ct) =>
        SetPrintEnabled(id, plateId, printId, enabled: true, ct);

    private async Task<ActionResult<ProjectPrintDto>> SetPrintEnabled(string id, string plateId, string printId, bool enabled, CancellationToken ct)
    {
        var p = await _projects.GetAsync(id, ct);
        var plate = p?.Plates.FirstOrDefault(pl => pl.Id == plateId);
        if (p is null || plate is null) return NotFound();
        if (p.Prints.All(x => x.Id != printId || x.PlateId != plateId)) return NotFound();
        try
        {
            var print = await _projects.SetPrintEnabledAsync(id, plateId, printId, enabled, ct);
            await _notifier.NotifyAsync("print-project", id, ct);
            await _notifier.NotifyAsync("spool", null, ct);
            return MapPrint(print, plate, await LoadSpoolTypesAsync(print.Events.Select(e => e.SpoolId), ct));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // ----- helpers -----

    private static IEnumerable<string> PlateTypeIds(PrintProject p) =>
        p.Plates.SelectMany(pl => pl.Types).Select(t => t.FilamentTypeId);

    /// <summary>Rejects a body with missing type lines (JSON <c>null</c> entries) before they are dereferenced.</summary>
    private static BadRequestObjectResult? ValidateTypeLines(IReadOnlyList<PrintProjectTypeLineDto>? lines) =>
        lines is null || lines.Any(t => t is null)
            ? new BadRequestObjectResult(new { error = "A plate needs at least one valid filament type line." })
            : null;

    private static List<PrintProjectType> ToDefinition(IReadOnlyList<PrintProjectTypeLineDto> lines) =>
        lines
            .Select(t => new PrintProjectType { FilamentTypeId = t.FilamentTypeId, Grams = t.Grams })
            .ToList();

    private static PrintProjectDto MapProject(PrintProject p, IReadOnlyDictionary<string, FilamentType> typesById) =>
        p.ToDto(id => typesById[id], includePrints: false);

    private static ProjectPrintDto MapPrint(ProjectPrint print, ProjectPlate plate, IReadOnlyDictionary<string, FilamentType> spoolTypesById) =>
        print.ToDto(plate, id => spoolTypesById[id]);

    private async Task<IReadOnlyDictionary<string, FilamentType>> LoadTypesAsync(IEnumerable<string> typeIds, CancellationToken ct)
    {
        var ids = typeIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<string, FilamentType>();
        var all = await _types.ListAsync(ct);
        return all.Where(t => ids.Contains(t.Id)).ToDictionary(t => t.Id);
    }

    private async Task<IReadOnlyDictionary<string, FilamentType>> LoadSpoolTypesAsync(IEnumerable<string> spoolIds, CancellationToken ct)
    {
        var ids = spoolIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<string, FilamentType>();
        var spools = await _spools.ListAsync(includeFinished: true, ct: ct);
        var spoolTypeIds = spools
            .Where(s => ids.Contains(s.Id))
            .ToDictionary(s => s.Id, s => s.FilamentTypeId);
        var types = await LoadTypesAsync(spoolTypeIds.Values, ct);
        return spoolTypeIds.ToDictionary(kv => kv.Key, kv => types[kv.Value]);
    }
}
