namespace Filament.Api.Dtos;

public sealed record FilamentTypeDto(
    string Id,
    string Brand,
    string Material,
    string Type,
    string Color,
    string? ColorHex,
    int DefaultNetWeightGrams,
    int EmptySpoolWeightGrams,
    string? Notes,
    DateTimeOffset CreatedAt);

public sealed record CreateFilamentTypeDto(
    string Brand,
    string Material,
    string Type,
    string Color,
    string? ColorHex,
    int DefaultNetWeightGrams,
    int EmptySpoolWeightGrams,
    string? Notes);

public sealed record UpdateFilamentTypeDto(
    string Brand,
    string Material,
    string Type,
    string Color,
    string? ColorHex,
    int DefaultNetWeightGrams,
    int EmptySpoolWeightGrams,
    string? Notes);

public sealed record SpoolDto(
    string Id,
    string FilamentTypeId,
    int RemainingGrams,
    int InitialNetGrams,
    int? EmptySpoolWeightGramsOverride,
    int EffectiveEmptySpoolGrams,
    int TotalWeightGrams,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? OpenedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? LastUsedAt,
    string? Notes);

public sealed record CreateSpoolDto(
    string FilamentTypeId,
    int? InitialNetGrams,
    int? EmptySpoolWeightGramsOverride,
    string? Notes);

public sealed record ConsumeSpoolDto(
    int Grams,
    string? ProjectName,
    string? ProjectUrl,
    string? Notes);

public sealed record AdjustSpoolDto(int NewRemainingGrams, string? Notes);

public sealed record SpoolEventDto(
    long Id,
    string SpoolId,
    string Kind,
    int DeltaGrams,
    int? RemainingAfterGrams,
    bool IsDisabled,
    string? ProjectPrintId,
    string? ProjectId,
    string? PlateId,
    string? PlateName,
    string? ProjectName,
    string? ProjectUrl,
    string? Notes,
    DateTimeOffset OccurredAt);

/// <summary>A single spool's before/after state from a re-evaluation run.</summary>
public sealed record SpoolReevalDiffDto(
    string SpoolId,
    string OldStatus,
    string NewStatus,
    int OldRemainingGrams,
    int NewRemainingGrams);

/// <summary>Summary of a manual re-evaluation: totals plus every spool that changed.</summary>
public sealed record ReevaluateResultDto(
    int TotalSpools,
    int ChangedSpools,
    IReadOnlyList<SpoolReevalDiffDto> Differences);

public sealed record DashboardSummaryDto(
    int FilamentTypeCount,
    int ActiveSpoolCount,
    int FinishedSpoolCount,
    int TotalRemainingGrams);

public sealed record DailyUsageDto(DateOnly Day, int ConsumedGrams, int TotalStockGrams);

// --- Faceted filtering ---

/// <summary>A facet value plus how many items it would yield under the other active facets.</summary>
public sealed record FacetOptionDto(string Value, int Count);

/// <summary>The option breakdown for all four shared facets.</summary>
public sealed record FacetsDto(
    IReadOnlyList<FacetOptionDto> Brand,
    IReadOnlyList<FacetOptionDto> Material,
    IReadOnlyList<FacetOptionDto> Type,
    IReadOnlyList<FacetOptionDto> Color);

/// <summary>Filtered filament types together with their facet breakdown.</summary>
public sealed record FilamentTypeListDto(IReadOnlyList<FilamentTypeDto> Items, FacetsDto Facets);

/// <summary>Filtered spools together with their facet breakdown.</summary>
public sealed record SpoolListDto(IReadOnlyList<SpoolDto> Items, FacetsDto Facets);

// --- Print projects ---

/// <summary>A defined filament type of a print project, with its display fields and expected grams.</summary>
public sealed record PrintProjectTypeDto(
    string FilamentTypeId,
    string Brand,
    string Material,
    string Type,
    string Color,
    string? ColorHex,
    int Grams);

/// <summary>One spool consumed by a project print: the spool, the grams taken from it, and the spool's type for display.</summary>
public sealed record ProjectPrintEventDto(
    long SpoolEventId,
    string SpoolId,
    int Grams,
    string? Brand,
    string? Material,
    string? Type,
    string? Color,
    string? ColorHex);

/// <summary>A single use of a plate, with the spools it consumed.</summary>
public sealed record ProjectPrintDto(
    string Id,
    string PlateId,
    string PlateName,
    bool PlateIsArchived,
    DateTimeOffset OccurredAt,
    bool IsDisabled,
    IReadOnlyList<ProjectPrintEventDto> Events);

/// <summary>A plate of a print project with its pattern (type lines).</summary>
public sealed record PrintProjectPlateDto(
    string Id,
    string ProjectId,
    string Name,
    int Position,
    bool IsArchived,
    bool HasEnabledPrints,
    IReadOnlyList<PrintProjectTypeDto> Types);

/// <summary>A print project; <see cref="Prints"/> is populated on the detail endpoint only.</summary>
public sealed record PrintProjectDto(
    string Id,
    string Title,
    string? Description,
    string? Url,
    bool IsArchived,
    DateTimeOffset? ArchivedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset EffectiveAt,
    bool HasEnabledPrints,
    IReadOnlyList<PrintProjectPlateDto> Plates,
    IReadOnlyList<ProjectPrintDto>? Prints);

/// <summary>The print project list result.</summary>
public sealed record PrintProjectListDto(IReadOnlyList<PrintProjectDto> Items);

/// <summary>The plate detail: the plate, its project summary and the plate's own prints.</summary>
public sealed record PlateDetailDto(
    string ProjectId,
    string ProjectTitle,
    bool ProjectIsArchived,
    PrintProjectPlateDto Plate,
    IReadOnlyList<ProjectPrintDto> Prints);

/// <summary>One row of the all-prints list: a print with its project context.</summary>
public sealed record ProjectPrintListItemDto(
    ProjectPrintDto Print,
    string ProjectId,
    string ProjectTitle,
    bool ProjectIsArchived);

/// <summary>The all-prints list result (newest first).</summary>
public sealed record ProjectPrintListDto(IReadOnlyList<ProjectPrintListItemDto> Items);

/// <summary>One line of a plate definition as submitted by the client.</summary>
public sealed record PrintProjectTypeLineDto(string FilamentTypeId, int Grams);

/// <summary>Create body for a print project; the type lines become the first plate "Plate 1".</summary>
public sealed record CreatePrintProjectDto(
    string Title,
    string? Description,
    string? Url,
    IReadOnlyList<PrintProjectTypeLineDto> Types);

/// <summary>Update body for a print project (project-level fields only).</summary>
public sealed record UpdatePrintProjectDto(string Title, string? Description, string? Url);

/// <summary>Add-plate body: a null/omitted name means the default "Plate N".</summary>
public sealed record AddPlateDto(string? Name, IReadOnlyList<PrintProjectTypeLineDto> Types);

/// <summary>Rename-plate body.</summary>
public sealed record RenamePlateDto(string? Name);

/// <summary>Replace the type lines of a plate.</summary>
public sealed record UpdatePlateTypesDto(IReadOnlyList<PrintProjectTypeLineDto> Types);

/// <summary>The new order of the (visible) plates.</summary>
public sealed record ReorderPlatesDto(IReadOnlyList<string> PlateIds);

/// <summary>One slot of a project print: the chosen spool and the grams to consume from it.</summary>
public sealed record PrintSelectionDto(string SpoolId, int Grams);

/// <summary>Confirming a project print: one entry per slot.</summary>
public sealed record CreateProjectPrintDto(IReadOnlyList<PrintSelectionDto> Spools);
