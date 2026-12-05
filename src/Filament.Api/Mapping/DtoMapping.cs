using Filament.Api.Dtos;
using Filament.Core.Abstractions;
using Filament.Core.Domain;
using Filament.Core.Faceting;
using Filament.Core.Services;

namespace Filament.Api.Mapping;

internal static class DtoMapping
{
    public static FilamentTypeDto ToDto(this FilamentType d) => new(
        d.Id, d.Brand, d.Material, d.Type, d.Color, d.ColorHex,
        d.DefaultNetWeightGrams, d.EmptySpoolWeightGrams, d.Notes, d.CreatedAt);

    public static SpoolDto ToDto(this Spool s, FilamentType type)
    {
        var empty = SpoolWeightService.EffectiveEmptySpoolGrams(s, type);
        return new SpoolDto(
            s.Id, s.FilamentTypeId, s.RemainingGrams, s.InitialNetGrams,
            s.EmptySpoolWeightGramsOverride, empty,
            s.RemainingGrams + empty,
            s.Status.ToString(),
            s.CreatedAt, s.OpenedAt, s.FinishedAt, s.LastUsedAt, s.Notes);
    }

    /// <summary>
    /// Maps a spool event. For a project-linked event the live project title, plate and ids come
    /// from <paramref name="link"/> (so renames are reflected); the stored name is the fallback.
    /// </summary>
    public static SpoolEventDto ToDto(this SpoolEvent e, int? remainingAfterGrams, PrintLink? link = null) => new(
        e.Id, e.SpoolId, e.Kind.ToString(), e.DeltaGrams, remainingAfterGrams, e.IsDisabled,
        e.ProjectPrintId, link?.ProjectId, link?.PlateId, link?.PlateName,
        link?.ProjectTitle ?? e.ProjectName, e.ProjectUrl, e.Notes, e.OccurredAt);

    public static FacetsDto ToDto(this Facets f) => new(
        f.Brand.Select(ToDto).ToList(),
        f.Material.Select(ToDto).ToList(),
        f.Type.Select(ToDto).ToList(),
        f.Color.Select(ToDto).ToList());

    private static FacetOptionDto ToDto(FacetOption o) => new(o.Value, o.Count);

    // --- Print projects ---

    public static PrintProjectTypeDto ToDto(this PrintProjectType t, FilamentType type) => new(
        t.FilamentTypeId, type.Brand, type.Material, type.Type, type.Color, type.ColorHex, t.Grams);

    public static ProjectPrintEventDto ToDto(this SpoolEvent e, FilamentType? spoolType) => new(
        e.Id, e.SpoolId, -e.DeltaGrams,
        spoolType?.Brand, spoolType?.Material, spoolType?.Type, spoolType?.Color, spoolType?.ColorHex);

    public static ProjectPrintDto ToDto(
        this ProjectPrint p, ProjectPlate plate, Func<string, FilamentType?> spoolTypeOf) => new(
        p.Id, plate.Id, plate.Name, plate.IsArchived, p.OccurredAt, p.IsDisabled,
        p.Events
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .Select(e => e.ToDto(spoolTypeOf(e.SpoolId)))
            .ToList());

    public static PrintProjectPlateDto ToDto(
        this ProjectPlate plate, IEnumerable<ProjectPrint> projectPrints, Func<string, FilamentType?> typeOf) => new(
        plate.Id, plate.ProjectId, plate.Name, plate.Position, plate.IsArchived,
        projectPrints.Any(pr => pr.PlateId == plate.Id && !pr.IsDisabled),
        plate.Types.Select(t => t.ToDto(
            typeOf(t.FilamentTypeId) ?? throw new InvalidOperationException(
                $"Filament type '{t.FilamentTypeId}' not found for plate '{plate.Id}'."))).ToList());

    public static PrintProjectDto ToDto(
        this PrintProject p, Func<string, FilamentType?> typeOf, bool includePrints,
        Func<string, FilamentType?>? spoolTypeOf = null)
    {
        spoolTypeOf ??= _ => null;
        var plates = p.Plates.ToDictionary(pl => pl.Id);
        return new PrintProjectDto(
            p.Id, p.Title, p.Description, p.Url, p.IsArchived, p.ArchivedAt, p.CreatedAt,
            PrintProjectRules.EffectiveDate(p),
            p.Prints.Any(x => !x.IsDisabled),
            p.Plates
                .OrderBy(pl => pl.Position).ThenBy(pl => pl.Id, StringComparer.Ordinal)
                .Select(pl => pl.ToDto(p.Prints, typeOf))
                .ToList(),
            includePrints
                ? p.Prints
                    .OrderByDescending(pr => pr.OccurredAt)
                    .ThenByDescending(pr => pr.Id)
                    .Select(pr => pr.ToDto(plates[pr.PlateId], spoolTypeOf))
                    .ToList()
                : null);
    }
}
