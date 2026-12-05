using Microsoft.EntityFrameworkCore;
using Filament.Core.Abstractions;
using Filament.Core.Domain;
using Filament.Core.Identifiers;
using Filament.Infrastructure.Persistence;
using Filament.Infrastructure.Repositories;
using Xunit;

namespace Filament.Infrastructure.Tests;

/// <summary>Real-SQL tests of the plate persistence: FK ordering on delete, ordering, type guard.</summary>
[Collection("MariaDb")]
public class PrintProjectPlateRepositoryTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly MariaDbFixture _fixture;
    private FilamentDbContext _db = null!;
    private Seeder _s = null!;
    private PrintProjectRepository _repo = null!;

    public PrintProjectPlateRepositoryTests(MariaDbFixture fixture) => _fixture = fixture;

    public async Task InitializeAsync()
    {
        await _fixture.ResetAsync();
        _db = _fixture.CreateContext();
        _s = new Seeder(_db);
        _repo = new PrintProjectRepository(_db);
        await _s.CreateTypeAsync("FT1");
        await _s.CreateTypeAsync("FT2");
        await _s.CreateSpoolAsync("S1", "FT1", 1000, T0);
        await _s.Spools.ApplyLifecycleAsync("S1", new Filament.Core.Services.LifecyclePlan(
            EventToAdd: new SpoolEvent { SpoolId = "S1", Kind = SpoolEventKind.Opened, OccurredAt = T0.AddHours(1) }));
    }

    public Task DisposeAsync()
    {
        _db.Dispose();
        return Task.CompletedTask;
    }

    private async Task<PrintProject> CreateProjectAsync(string id = "P1")
    {
        return await _repo.CreateAsync(new PrintProject
        {
            Id = id,
            Title = "Benchy",
            CreatedAt = T0,
            Plates =
            [
                new ProjectPlate
                {
                    Id = id + "-A", ProjectId = id, Name = "Plate 1", Position = 0, CreatedAt = T0,
                    Types = [new PrintProjectType { FilamentTypeId = "FT1", Grams = 100 }],
                },
            ],
        });
    }

    private int Count(string table, string where = "1=1") =>
#pragma warning disable EF1002 // table and where are fixed test literals, never user input (identifiers can't be parameterized)
        _db.Database.SqlQueryRaw<int>($"SELECT COUNT(*) AS `Value` FROM {table} WHERE {where}").AsEnumerable().Single();
#pragma warning restore EF1002

    private Task<ProjectPlate> AddPlateAsync(string projectId, string id, string name, string typeId = "FT1") =>
        _repo.AddPlateAsync(projectId, new ProjectPlate
        {
            Id = id, ProjectId = projectId, Name = name, CreatedAt = T0,
            Types = [new PrintProjectType { FilamentTypeId = typeId, Grams = 10 }],
        });

    [Fact]
    public async Task AddPlate_AppendsPositions_AndGetReturnsThemOrdered()
    {
        await CreateProjectAsync();
        var second = await AddPlateAsync("P1", "P1-B", "Lid");
        var third = await AddPlateAsync("P1", "P1-C", "Foot");
        Assert.Equal(1, second.Position);
        Assert.Equal(2, third.Position);

        var project = (await _repo.GetAsync("P1"))!;
        Assert.Equal(["Plate 1", "Lid", "Foot"], project.Plates.Select(p => p.Name));
        Assert.All(project.Plates, p => Assert.Single(p.Types));
    }

    [Fact]
    public async Task SetPlateOrder_PersistsAcrossContexts()
    {
        await CreateProjectAsync();
        await AddPlateAsync("P1", "P1-B", "Lid");
        await AddPlateAsync("P1", "P1-C", "Foot");

        await _repo.SetPlateOrderAsync("P1", ["P1-C", "P1-A", "P1-B"]);

        using var fresh = _fixture.CreateContext();
        var project = (await new PrintProjectRepository(fresh).GetAsync("P1"))!;
        Assert.Equal(["Foot", "Plate 1", "Lid"], project.Plates.Select(p => p.Name));
    }

    [Fact]
    public async Task RenameArchiveAndUpdateTypes_PersistOnThePlate()
    {
        await CreateProjectAsync();
        await _repo.RenamePlateAsync("P1", "P1-A", "Base");
        await _repo.SetPlateArchivedAsync("P1", "P1-A", true);
        await _repo.UpdatePlateTypesAsync("P1", "P1-A",
            [new PrintProjectType { FilamentTypeId = "FT2", Grams = 7 }, new PrintProjectType { FilamentTypeId = "FT1", Grams = 8 }]);

        var plate = (await _repo.GetAsync("P1"))!.Plates.Single();
        Assert.Equal("Base", plate.Name);
        Assert.True(plate.IsArchived);
        Assert.Equal(2, plate.Types.Count);
        Assert.Equal(7, plate.Types.Single(t => t.FilamentTypeId == "FT2").Grams);
    }

    [Fact]
    public async Task PrintAsync_LinksToThePlate_AndListsPrintsAndLinks()
    {
        await CreateProjectAsync();
        var plate2 = await AddPlateAsync("P1", "P1-B", "Lid");

        var print = await _repo.PrintAsync("P1", plate2.Id, [new PrintSelection("S1", 10)]);

        Assert.Equal("P1-B", print.PlateId);
        var all = await _repo.ListPrintsAsync();
        var listed = Assert.Single(all);
        Assert.Equal(print.Id, listed.Id);
        Assert.Single(listed.Events);

        var links = await _repo.GetPrintLinksAsync([print.Id, "missing"]);
        var link = Assert.Single(links);
        Assert.Equal(new PrintLink("P1", "Benchy", "P1-B", "Lid"), link.Value);

        // A live rename is visible in the link.
        await _repo.RenamePlateAsync("P1", "P1-B", "Cover");
        Assert.Equal("Cover", (await _repo.GetPrintLinksAsync([print.Id]))[print.Id].PlateName);
    }

    [Fact]
    public async Task PrintAsync_ArchivedPlate_Throws_NothingConsumed()
    {
        await CreateProjectAsync();
        await _repo.SetPlateArchivedAsync("P1", "P1-A", true);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _repo.PrintAsync("P1", "P1-A", [new PrintSelection("S1", 100)]));
        Assert.Equal(1000, (await _s.Spools.GetAsync("S1"))!.RemainingGrams);
    }

    [Fact]
    public async Task DeletePlate_RemovesUndonePrintsAndEvents_ReevaluatesSpools_KeepsOtherPlates()
    {
        await CreateProjectAsync();
        var plate2 = await AddPlateAsync("P1", "P1-B", "Lid");
        var onFirst = await _repo.PrintAsync("P1", "P1-A", [new PrintSelection("S1", 100)]);
        var onSecond = await _repo.PrintAsync("P1", plate2.Id, [new PrintSelection("S1", 10)]);
        Assert.Equal(890, (await _s.Spools.GetAsync("S1"))!.RemainingGrams);

        await _repo.SetPrintEnabledAsync("P1", "P1-A", onFirst.Id, enabled: false);
        await _repo.SetPlateArchivedAsync("P1", "P1-A", true);
        Assert.Equal(990, (await _s.Spools.GetAsync("S1"))!.RemainingGrams);

        Assert.True(await _repo.DeletePlateAsync("P1", "P1-A"));

        var project = (await _repo.GetAsync("P1"))!;
        var remaining = Assert.Single(project.Plates);
        Assert.Equal("P1-B", remaining.Id);
        Assert.Equal(onSecond.Id, Assert.Single(project.Prints).Id);
        var events = await _s.Spools.ListEventsAsync("S1");
        Assert.DoesNotContain(events, e => e.ProjectPrintId == onFirst.Id);
        Assert.Contains(events, e => e.ProjectPrintId == onSecond.Id);
        Assert.Equal(990, (await _s.Spools.GetAsync("S1"))!.RemainingGrams);
        Assert.Equal(0, Count("print_project_types", "PlateId = 'P1-A'"));

        Assert.False(await _repo.DeletePlateAsync("P1", "P1-A"));
    }

    [Fact]
    public async Task DeleteProject_RemovesEveryPlateTypeLinePrintAndEvent()
    {
        await CreateProjectAsync();
        var plate2 = await AddPlateAsync("P1", "P1-B", "Lid");
        var first = await _repo.PrintAsync("P1", "P1-A", [new PrintSelection("S1", 100)]);
        var second = await _repo.PrintAsync("P1", plate2.Id, [new PrintSelection("S1", 10)]);
        await _repo.SetPrintEnabledAsync("P1", "P1-A", first.Id, false);
        await _repo.SetPrintEnabledAsync("P1", plate2.Id, second.Id, false);

        Assert.True(await _repo.DeleteAsync("P1"));

        Assert.Null(await _repo.GetAsync("P1"));
        Assert.Equal(0, Count("project_plates"));
        Assert.Equal(0, Count("print_project_types"));
        Assert.Equal(0, Count("project_prints"));
        Assert.DoesNotContain(await _s.Spools.ListEventsAsync("S1"), e => e.ProjectPrintId is not null);
        Assert.Equal(1000, (await _s.Spools.GetAsync("S1"))!.RemainingGrams);
    }

    [Fact]
    public async Task DeleteFilamentType_ListedByAnArchivedPlate_IsRejected()
    {
        await CreateProjectAsync();
        await AddPlateAsync("P1", "P1-B", "Lid", typeId: "FT2");
        await _repo.SetPlateArchivedAsync("P1", "P1-B", true);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _s.Types.DeleteAsync("FT2"));
        Assert.Contains("print project", ex.Message);
        Assert.NotNull(await _s.Types.GetAsync("FT2"));
    }
}
