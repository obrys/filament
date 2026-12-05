using Filament.Core.Abstractions;
using Filament.Core.Domain;
using Filament.Core.Services;
using Xunit;

namespace Filament.Core.Tests.Services;

public class PrintProjectRulesTests
{
    private const int Initial = 1000;
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static PrintProject Project(
        string id = "P1",
        string title = "Benchy",
        bool archived = false,
        DateTimeOffset? archivedAt = null,
        params (string TypeId, int Grams)[] types) => new()
    {
        Id = id,
        Title = title,
        Url = "https://example.com/benchy",
        IsArchived = archived,
        ArchivedAt = archivedAt,
        CreatedAt = T0,
        Plates = [Plate(id + "-A", id, "Plate 1", 0, types: types)],
    };

    private static ProjectPlate Plate(
        string id, string projectId, string name, int position = 0, bool archived = false,
        params (string TypeId, int Grams)[] types) => new()
    {
        Id = id,
        ProjectId = projectId,
        Name = name,
        Position = position,
        IsArchived = archived,
        CreatedAt = T0,
        Types = types.Select(t => new PrintProjectType { FilamentTypeId = t.TypeId, Grams = t.Grams }).ToList(),
    };

    private static ProjectPrint Print(string id, DateTimeOffset occurredAt, bool disabled = false, string plateId = "P1-A") => new()
    {
        Id = id,
        ProjectId = "P1",
        PlateId = plateId,
        OccurredAt = occurredAt,
        IsDisabled = disabled,
    };

    private static SpoolEvent Ev(long id, string spoolId, SpoolEventKind kind, int delta = 0,
        DateTimeOffset? at = null, bool disabled = false) => new()
    {
        Id = id,
        SpoolId = spoolId,
        Kind = kind,
        DeltaGrams = delta,
        IsDisabled = disabled,
        OccurredAt = at ?? T0,
    };

    private static Spool Spool(string id, int initial = Initial, SpoolStatus status = SpoolStatus.Open) => new()
    {
        Id = id,
        FilamentTypeId = "T1",
        InitialNetGrams = initial,
        RemainingGrams = initial,
        Status = status,
    };

    // A spool with its full history, ready to feed PlanPrint.
    private static SpoolWithEvents Context(string id, SpoolStatus status = SpoolStatus.Open)
    {
        var events = new List<SpoolEvent> { Ev(1, id, SpoolEventKind.Created, at: T0) };
        if (status != SpoolStatus.Sealed) events.Add(Ev(2, id, SpoolEventKind.Opened, at: T0.AddHours(1)));
        if (status == SpoolStatus.Finished) events.Add(Ev(3, id, SpoolEventKind.Finished, at: T0.AddHours(2)));
        var spool = Spool(id, status: status);
        Apply(spool, events, (LifecyclePlan?)null);
        return new SpoolWithEvents(spool, events);
    }

    // Mimics the repository: apply a plan to the spool's event list, then re-evaluate its state.
    private static SpoolState Apply(Spool spool, List<SpoolEvent> events, LifecyclePlan? plan)
    {
        if (plan?.EventToAdd is { } add)
        {
            var nextId = (events.Count == 0 ? 0 : events.Max(e => e.Id)) + 1;
            events.Add(new SpoolEvent
            {
                Id = nextId,
                SpoolId = add.SpoolId,
                Kind = add.Kind,
                DeltaGrams = add.DeltaGrams,
                ProjectName = add.ProjectName,
                ProjectUrl = add.ProjectUrl,
                Notes = add.Notes,
                ProjectPrintId = add.ProjectPrintId,
                OccurredAt = add.OccurredAt,
            });
        }
        if (plan?.EventToEnable is { } en) events.First(e => e.Id == en).IsDisabled = false;
        if (plan?.EventToDisable is { } di) events.First(e => e.Id == di).IsDisabled = true;

        var state = SpoolLifecycle.Evaluate(spool.InitialNetGrams, events);
        spool.Status = state.Status;
        spool.RemainingGrams = state.RemainingGrams;
        spool.OpenedAt = state.OpenedAt;
        spool.FinishedAt = state.FinishedAt;
        spool.LastUsedAt = state.LastUsedAt;
        return state;
    }

    // Applies every event of a project print plan (Open events first) and re-evaluates the spool.
    private static SpoolState Apply(Spool spool, List<SpoolEvent> events, ProjectPrintPlan plan)
    {
        SpoolState state = default!;
        foreach (var add in plan.OpenEvents.Concat(plan.PrintEvents).Where(e => e.SpoolId == spool.Id))
            state = Apply(spool, events, new LifecyclePlan(EventToAdd: add));
        return state;
    }

    // ---------------- EffectiveDate ----------------

    [Fact]
    public void EffectiveDate_Archived_ReturnsArchivedAt()
    {
        var p = Project(archived: true, archivedAt: T0.AddDays(5), types: ("T1", 100));
        p.Prints.Add(Print("PR1", T0.AddDays(4)));
        Assert.Equal(T0.AddDays(5), PrintProjectRules.EffectiveDate(p));
    }

    [Fact]
    public void EffectiveDate_EnabledPrints_ReturnsNewest()
    {
        var p = Project();
        p.Prints.Add(Print("PR1", T0.AddDays(1)));
        p.Prints.Add(Print("PR2", T0.AddDays(3)));
        p.Prints.Add(Print("PR3", T0.AddDays(2)));
        Assert.Equal(T0.AddDays(3), PrintProjectRules.EffectiveDate(p));
    }

    [Fact]
    public void EffectiveDate_UndonePrints_DoNotCount()
    {
        var p = Project();
        p.Prints.Add(Print("PR1", T0.AddDays(1)));
        p.Prints.Add(Print("PR2", T0.AddDays(9), disabled: true));
        Assert.Equal(T0.AddDays(1), PrintProjectRules.EffectiveDate(p));
    }

    [Fact]
    public void EffectiveDate_NoEnabledPrints_ReturnsCreatedAt()
    {
        var p = Project();
        p.Prints.Add(Print("PR1", T0.AddDays(9), disabled: true));
        Assert.Equal(T0, PrintProjectRules.EffectiveDate(p));
    }

    // ---------------- Compare ----------------

    [Fact]
    public void Compare_NewerEffectiveDateFirst()
    {
        var older = Project(id: "A");
        var newer = Project(id: "B");
        newer.Prints.Add(Print("PR1", T0.AddDays(2)));
        Assert.True(PrintProjectRules.Compare(older, newer) > 0);
        Assert.True(PrintProjectRules.Compare(newer, older) < 0);
    }

    [Fact]
    public void Compare_Tie_TitleAscendingOrdinal()
    {
        var a = Project(id: "A", title: "apple");
        var b = Project(id: "B", title: "Banana");
        // Ordinal: uppercase 'B' (0x42) sorts before lowercase 'a' (0x61).
        Assert.True(PrintProjectRules.Compare(a, b) > 0);
        Assert.True(PrintProjectRules.Compare(b, a) < 0);
    }

    [Fact]
    public void Compare_TieAll_IdAscending()
    {
        var a = Project(id: "A", title: "x");
        var b = Project(id: "B", title: "x");
        Assert.True(PrintProjectRules.Compare(a, b) < 0);
    }

    private static string Repeated(string value, int count) => string.Concat(Enumerable.Repeat(value, count));

    // ---------------- ValidateProject / ValidateTypes ----------------

    private static PrintProjectType Line(string typeId, int grams) => new() { FilamentTypeId = typeId, Grams = grams };

    [Fact]
    public void ValidateProject_Valid_DoesNotThrow()
    {
        PrintProjectRules.ValidateProject(Repeated("x", 256), Repeated("d", 1024), Repeated("u", 1024));
    }

    [Fact]
    public void ValidateProject_MissingTitle_Throws()
    {
        foreach (var title in new[] { null, "", "   " })
        {
            var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ValidateProject(title, null, null));
            Assert.Equal("Title is required.", ex.Message);
        }
    }

    [Fact]
    public void ValidateProject_TitleTooLong_Throws()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => PrintProjectRules.ValidateProject(Repeated("x", 257), null, null));
        Assert.Contains("256", ex.Message);
    }

    [Fact]
    public void ValidateProject_DescriptionTooLong_Throws()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => PrintProjectRules.ValidateProject("T", Repeated("d", 1025), null));
        Assert.Contains("1024", ex.Message);
    }

    [Fact]
    public void ValidateProject_UrlTooLong_Throws()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => PrintProjectRules.ValidateProject("T", null, Repeated("u", 1025)));
        Assert.Contains("1024", ex.Message);
    }

    [Fact]
    public void ValidateTypes_Valid_DoesNotThrow()
    {
        PrintProjectRules.ValidateTypes([Line("T1", 1), Line("T2", 500)]);
    }

    [Fact]
    public void ValidateTypes_NoTypes_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ValidateTypes([]));
        Assert.Equal("A plate needs at least one filament type.", ex.Message);
    }

    [Fact]
    public void ValidateTypes_DuplicateType_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => PrintProjectRules.ValidateTypes([Line("T1", 1), Line("T1", 2)]));
        Assert.Contains("more than once", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void ValidateTypes_NonPositiveGrams_Throws(int grams)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ValidateTypes([Line("T1", grams)]));
        Assert.Contains("positive whole number", ex.Message);
    }

    [Fact]
    public void ValidateTypes_BlankFilamentTypeId_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ValidateTypes([Line(" ", 10)]));
    }

    [Fact]
    public void ValidateTypes_TheSameTypeInDifferentPlates_IsAllowed()
    {
        // Uniqueness is per plate: two plates of one project may list the same filament type.
        var p = Project(types: ("T1", 100));
        p.Plates.Add(Plate("P1-B", "P1", "Plate 2", 1, types: ("T1", 50)));
        foreach (var plate in p.Plates) PrintProjectRules.ValidateTypes(plate.Types);
    }

    // ---------------- Plate names ----------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidatePlateName_BlankOrMissing_Throws(string? name)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ValidatePlateName(name, []));
        Assert.Equal("Plate name is required.", ex.Message);
    }

    [Fact]
    public void ValidatePlateName_Trims()
    {
        Assert.Equal("Base", PrintProjectRules.ValidatePlateName("  Base  ", []));
    }

    [Fact]
    public void ValidatePlateName_LengthBoundary()
    {
        Assert.Equal(256, PrintProjectRules.ValidatePlateName(Repeated("n", 256), []).Length);
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => PrintProjectRules.ValidatePlateName(Repeated("n", 257), []));
        Assert.Contains("256", ex.Message);
    }

    [Fact]
    public void ValidatePlateName_DuplicateIgnoringCase_Throws()
    {
        var plates = new[] { Plate("A", "P1", "Base") };
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ValidatePlateName("bASE ", plates));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public void ValidatePlateName_DuplicateOfArchivedPlate_Throws()
    {
        var plates = new[] { Plate("A", "P1", "Base", archived: true) };
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ValidatePlateName("Base", plates));
    }

    [Fact]
    public void ValidatePlateName_RenameToOwnNameOrOwnCasing_IsAllowed()
    {
        var plates = new[] { Plate("A", "P1", "Base"), Plate("B", "P1", "Lid") };
        Assert.Equal("BASE", PrintProjectRules.ValidatePlateName("BASE", plates, exceptPlateId: "A"));
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ValidatePlateName("lid", plates, exceptPlateId: "A"));
    }

    [Fact]
    public void NextDefaultPlateName_NoPlates_IsPlate1()
    {
        Assert.Equal("Plate 1", PrintProjectRules.NextDefaultPlateName([]));
    }

    [Fact]
    public void NextDefaultPlateName_AfterPlate1_IsPlate2()
    {
        Assert.Equal("Plate 2", PrintProjectRules.NextDefaultPlateName(["Plate 1"]));
    }

    [Fact]
    public void NextDefaultPlateName_Plate1Renamed_ReusesPlate1()
    {
        Assert.Equal("Plate 1", PrintProjectRules.NextDefaultPlateName(["Base", "Plate 2"]));
    }

    [Fact]
    public void NextDefaultPlateName_UsesSmallestGap_CaseInsensitive()
    {
        Assert.Equal("Plate 2", PrintProjectRules.NextDefaultPlateName(["Plate 1", "PLATE 3", "Lid"]));
    }

    // ---------------- EnsureNotArchived / EnsureDeletable ----------------

    [Fact]
    public void EnsureNotArchived_Archived_ThrowsWithVerb()
    {
        var p = Project(archived: true, archivedAt: T0.AddDays(1));
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.EnsureNotArchived(p, "edited"));
        Assert.Contains("edited", ex.Message);
        Assert.Contains("unarchive", ex.Message);
    }

    [Fact]
    public void EnsureNotArchived_NotArchived_DoesNotThrow()
    {
        PrintProjectRules.EnsureNotArchived(Project(), "edited");
    }

    [Fact]
    public void EnsureDeletable_NotArchived_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => PrintProjectRules.EnsureDeletable(Project(), []));
        Assert.Equal("Only an archived project can be deleted.", ex.Message);
    }

    [Fact]
    public void EnsureDeletable_ArchivedWithEnabledPrint_Throws()
    {
        var p = Project(archived: true, archivedAt: T0.AddDays(1));
        var ex = Assert.Throws<InvalidOperationException>(
            () => PrintProjectRules.EnsureDeletable(p, [Print("PR1", T0)]));
        Assert.Equal("Undo every project print before deleting the project.", ex.Message);
    }

    [Fact]
    public void EnsureDeletable_ArchivedWithOnlyUndonePrints_DoesNotThrow()
    {
        PrintProjectRules.EnsureDeletable(
            Project(archived: true, archivedAt: T0.AddDays(1)),
            [Print("PR1", T0, disabled: true)]);
    }

    // ---------------- PlanPrint ----------------

    [Fact]
    public void PlanPrint_ArchivedProject_Throws()
    {
        var p = Project(archived: true, archivedAt: T0.AddDays(1), types: ("T1", 100));
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("S1", 100)], [Context("S1")], T0.AddDays(2)));
        Assert.Contains("printed", ex.Message);
    }

    [Fact]
    public void PlanPrint_SelectionCountMismatch_Throws()
    {
        var p = Project(types: [("T1", 100), ("T2", 50)]);
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("S1", 100)], [Context("S1")], T0));
        Assert.Contains("exactly one spool", ex.Message);
    }

    [Fact]
    public void PlanPrint_EmptySpoolId_Throws()
    {
        var p = Project(types: ("T1", 100));
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("  ", 100)], [Context("S1")], T0));
        Assert.Contains("every filament type", ex.Message);
    }

    [Fact]
    public void PlanPrint_GramsBelowOne_Throws()
    {
        var p = Project(types: ("T1", 100));
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("S1", 0)], [Context("S1")], T0));
        Assert.Contains("at least 1 g", ex.Message);
    }

    [Fact]
    public void PlanPrint_UnknownSpool_Throws()
    {
        var p = Project(types: ("T1", 100));
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("S9", 100)], [Context("S1")], T0));
        Assert.Contains("not found", ex.Message);
    }

    [Fact]
    public void PlanPrint_OpenSpool_RecordsConsumptionWithProjectName()
    {
        var p = Project(types: ("T1", 120));
        var context = Context("S1", SpoolStatus.Open);
        var plan = PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("S1", 120)], [context], T0.AddHours(5));

        Assert.Empty(plan.OpenEvents);
        var print = Assert.Single(plan.PrintEvents);
        Assert.Equal(SpoolEventKind.Print, print.Kind);
        Assert.Equal(-120, print.DeltaGrams);
        Assert.Equal("Benchy", print.ProjectName);
        Assert.Equal("https://example.com/benchy", print.ProjectUrl);
        Assert.Equal(T0.AddHours(5), print.OccurredAt);

        var state = Apply(context.Spool, context.Events.ToList(), plan);
        Assert.Equal(880, state.RemainingGrams);
        Assert.Equal(SpoolStatus.Open, state.Status);
    }

    [Fact]
    public void PlanPrint_SealedSpool_AddsAnIndependentOpenEventAtPrintTime()
    {
        var p = Project(types: ("T1", 120));
        var context = Context("S1", SpoolStatus.Sealed);
        var plan = PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("S1", 120)], [context], T0.AddHours(5));

        var open = Assert.Single(plan.OpenEvents);
        Assert.Equal(SpoolEventKind.Opened, open.Kind);
        Assert.Equal(0, open.DeltaGrams);
        Assert.Equal(T0.AddHours(5), open.OccurredAt);
        Assert.Null(open.ProjectPrintId);
        Assert.Equal(SpoolEventKind.Print, Assert.Single(plan.PrintEvents).Kind);

        var state = Apply(context.Spool, context.Events.ToList(), plan);
        Assert.Equal(SpoolStatus.Open, state.Status);
        Assert.Equal(T0.AddHours(5), state.OpenedAt);
        Assert.Equal(880, state.RemainingGrams);
    }

    [Fact]
    public void PlanPrint_SealedSpoolInTwoSlots_OpensOnlyOnce()
    {
        var p = Project(types: [("T1", 100), ("T2", 50)]);
        var plan = PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("S1", 100), new PrintSelection("S1", 50)],
            [Context("S1", SpoolStatus.Sealed)], T0.AddHours(5));

        Assert.Single(plan.OpenEvents);
        Assert.Equal(2, plan.PrintEvents.Count);
    }

    [Fact]
    public void PlanPrint_FinishedSpool_Throws()
    {
        var p = Project(types: ("T1", 120));
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("S1", 120)], [Context("S1", SpoolStatus.Finished)], T0));
        Assert.Contains("finished", ex.Message);
    }

    [Fact]
    public void PlanPrint_MoreThanRemaining_Throws()
    {
        var p = Project(types: ("T1", 120));
        // Pre-consume 950 g so only 50 g remain, then try to print 120 g.
        var events = new List<SpoolEvent>
        {
            Ev(1, "S1", SpoolEventKind.Created, at: T0),
            Ev(2, "S1", SpoolEventKind.Opened, at: T0.AddHours(1)),
            Ev(3, "S1", SpoolEventKind.Print, -950, at: T0.AddHours(2)),
        };
        var spool = Spool("S1");
        Apply(spool, events, (LifecyclePlan?)null);
        var context = new SpoolWithEvents(spool, events);

        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(p, p.Plates[0], [new PrintSelection("S1", 120)], [context], T0));
        Assert.Contains("only 50g remaining", ex.Message);
    }

    [Fact]
    public void PlanPrint_SameSpoolInTwoSlots_OneEventPerSlot()
    {
        var p = Project(types: [("T1", 100), ("T2", 50)]);
        var context = Context("S1");
        var plan = PrintProjectRules.PlanPrint(p, p.Plates[0],
            [new PrintSelection("S1", 100), new PrintSelection("S1", 50)],
            [context], T0);

        Assert.Equal([-100, -50], plan.PrintEvents.Select(e => e.DeltaGrams));
        Assert.All(plan.PrintEvents, e => Assert.Equal("S1", e.SpoolId));
        var state = Apply(context.Spool, context.Events.ToList(), plan);
        Assert.Equal(850, state.RemainingGrams);
    }

    [Fact]
    public void PlanPrint_SameSpoolInTwoSlots_SumOverBalance_Throws()
    {
        var p = Project(types: [("T1", 100), ("T2", 50)]);
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(p, p.Plates[0],
            [new PrintSelection("S1", 600), new PrintSelection("S1", 500)],
            [Context("S1")], T0));
        Assert.Contains("only 400g remaining", ex.Message);
    }

    [Fact]
    public void PlanPrint_MultipleSpools_PlansInFirstAppearanceOrder()
    {
        var p = Project(types: [("T1", 100), ("T2", 50), ("T3", 10)]);
        var s1 = Context("S1");
        var s2 = Context("S2");
        var s3 = Context("S3");

        var plan = PrintProjectRules.PlanPrint(p, p.Plates[0],
            [new PrintSelection("S3", 10), new PrintSelection("S1", 100), new PrintSelection("S2", 50)],
            [s3, s1, s2], T0);

        Assert.Equal(["S3", "S1", "S2"], plan.PrintEvents.Select(e => e.SpoolId));
    }

    // ---------------- Plate guards ----------------

    [Fact]
    public void EnsurePlateNotArchived_ArchivedPlate_ThrowsWithVerb()
    {
        var p = Project(types: ("T1", 100));
        p.Plates[0].IsArchived = true;
        var ex = Assert.Throws<InvalidOperationException>(
            () => PrintProjectRules.EnsurePlateNotArchived(p, p.Plates[0], "printed"));
        Assert.Contains("archived plate", ex.Message);
        Assert.Contains("printed", ex.Message);
    }

    [Fact]
    public void EnsurePlateNotArchived_ArchivedProject_Throws()
    {
        var p = Project(archived: true, archivedAt: T0, types: ("T1", 100));
        var ex = Assert.Throws<InvalidOperationException>(
            () => PrintProjectRules.EnsurePlateNotArchived(p, p.Plates[0], "undone"));
        Assert.Contains("archived project", ex.Message);
    }

    [Fact]
    public void EnsurePlateNotArchived_ActivePlateOfActiveProject_DoesNotThrow()
    {
        var p = Project(types: ("T1", 100));
        PrintProjectRules.EnsurePlateNotArchived(p, p.Plates[0], "edited");
    }

    [Fact]
    public void EnsurePlateRenamable_ArchivedPlateOfActiveProject_IsAllowed()
    {
        var p = Project(types: ("T1", 100));
        p.Plates[0].IsArchived = true;
        PrintProjectRules.EnsurePlateRenamable(p);
    }

    [Fact]
    public void EnsurePlateRenamable_ArchivedProject_Throws()
    {
        var p = Project(archived: true, archivedAt: T0, types: ("T1", 100));
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.EnsurePlateRenamable(p));
    }

    [Fact]
    public void EnsurePlateDeletable_ActivePlate_Throws()
    {
        var p = Project(types: ("T1", 100));
        var ex = Assert.Throws<InvalidOperationException>(
            () => PrintProjectRules.EnsurePlateDeletable(p, p.Plates[0], []));
        Assert.Equal("Only an archived plate can be deleted.", ex.Message);
    }

    [Fact]
    public void EnsurePlateDeletable_ArchivedWithEnabledPrint_Throws()
    {
        var p = Project(types: ("T1", 100));
        p.Plates[0].IsArchived = true;
        var ex = Assert.Throws<InvalidOperationException>(
            () => PrintProjectRules.EnsurePlateDeletable(p, p.Plates[0], [Print("PR1", T0)]));
        Assert.Contains("Undo every print", ex.Message);
    }

    [Fact]
    public void EnsurePlateDeletable_EnabledPrintOfAnotherPlate_DoesNotBlock()
    {
        var p = Project(types: ("T1", 100));
        p.Plates[0].IsArchived = true;
        PrintProjectRules.EnsurePlateDeletable(p, p.Plates[0], [Print("PR1", T0, plateId: "P1-OTHER")]);
    }

    [Fact]
    public void EnsurePlateDeletable_ArchivedWithOnlyUndonePrints_DoesNotThrow()
    {
        var p = Project(types: ("T1", 100));
        p.Plates[0].IsArchived = true;
        PrintProjectRules.EnsurePlateDeletable(p, p.Plates[0], [Print("PR1", T0, disabled: true)]);
    }

    [Fact]
    public void EnsurePlateDeletable_ArchivedProject_Throws()
    {
        var p = Project(archived: true, archivedAt: T0, types: ("T1", 100));
        p.Plates[0].IsArchived = true;
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.EnsurePlateDeletable(p, p.Plates[0], []));
    }

    [Fact]
    public void EnsureDeletable_EnabledPrintOnAnyPlate_Throws()
    {
        var p = Project(archived: true, archivedAt: T0.AddDays(1), types: ("T1", 100));
        p.Plates.Add(Plate("P1-B", "P1", "Plate 2", 1, types: ("T1", 50)));
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.EnsureDeletable(
            p, [Print("PR1", T0, disabled: true), Print("PR2", T0, plateId: "P1-B")]));
    }

    // ---------------- ReorderPlates ----------------

    private static List<ProjectPlate> Plates(params (string Id, int Position, bool Archived)[] plates) =>
        plates.Select(x => Plate(x.Id, "P1", x.Id, x.Position, x.Archived, ("T1", 10))).ToList();

    [Fact]
    public void ReorderPlates_FullReorder_ReturnsRequestedOrder()
    {
        var stored = Plates(("A", 0, false), ("B", 1, false), ("C", 2, false));
        Assert.Equal(["C", "A", "B"], PrintProjectRules.ReorderPlates(stored, ["C", "A", "B"]));
    }

    [Fact]
    public void ReorderPlates_HiddenArchivedPlatesKeepTheirPositions()
    {
        // Stored: A, H1(archived), B, H2(archived), C. The visible A, B, C are reordered to C, A, B.
        var stored = Plates(("A", 0, false), ("H1", 1, true), ("B", 2, false), ("H2", 3, true), ("C", 4, false));
        var result = PrintProjectRules.ReorderPlates(stored, ["C", "A", "B"]);
        Assert.Equal(["C", "H1", "A", "H2", "B"], result);
        // The hidden plates keep their positions and relative order.
        Assert.Equal(1, result.ToList().IndexOf("H1"));
        Assert.Equal(3, result.ToList().IndexOf("H2"));
    }

    [Fact]
    public void ReorderPlates_UsesStoredPositionNotListOrder()
    {
        var stored = Plates(("B", 1, false), ("A", 0, false));
        Assert.Equal(["B", "A"], PrintProjectRules.ReorderPlates(stored, ["B", "A"]));
    }

    [Fact]
    public void ReorderPlates_UnknownDuplicateOrEmpty_Throws()
    {
        var stored = Plates(("A", 0, false), ("B", 1, false));
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ReorderPlates(stored, ["A", "X"]));
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ReorderPlates(stored, ["A", "A"]));
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.ReorderPlates(stored, []));
    }

    // ---------------- Across plates ----------------

    [Fact]
    public void EffectiveDate_NewestEnabledPrintOnAnyPlateWins_AndUndoFallsBack()
    {
        var p = Project(types: ("T1", 100));
        p.Plates.Add(Plate("P1-B", "P1", "Plate 2", 1, types: ("T1", 50)));
        p.Prints.Add(Print("PR1", T0.AddDays(1)));
        var newest = Print("PR2", T0.AddDays(3), plateId: "P1-B");
        p.Prints.Add(newest);
        Assert.Equal(T0.AddDays(3), PrintProjectRules.EffectiveDate(p));
        newest.IsDisabled = true;
        Assert.Equal(T0.AddDays(1), PrintProjectRules.EffectiveDate(p));
    }

    [Fact]
    public void PlanPrint_ArchivedPlate_Throws()
    {
        var p = Project(types: ("T1", 100));
        p.Plates[0].IsArchived = true;
        var ex = Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(
            p, p.Plates[0], [new PrintSelection("S1", 100)], [Context("S1")], T0));
        Assert.Contains("archived plate", ex.Message);
    }

    [Fact]
    public void PlanPrint_PlatesOfOneProject_PlanAgainstTheirOwnTypes()
    {
        var p = Project(types: ("T1", 100));
        p.Plates.Add(Plate("P1-B", "P1", "Plate 2", 1, types: [("T1", 10), ("T2", 20)]));
        // The second plate has two slots: a single-slot selection is rejected, two are accepted.
        Assert.Throws<InvalidOperationException>(() => PrintProjectRules.PlanPrint(
            p, p.Plates[1], [new PrintSelection("S1", 10)], [Context("S1")], T0));
        var plan = PrintProjectRules.PlanPrint(
            p, p.Plates[1], [new PrintSelection("S1", 10), new PrintSelection("S2", 20)],
            [Context("S1"), Context("S2")], T0);
        Assert.Equal(2, plan.PrintEvents.Count);
        // The first plate still plans with one slot.
        Assert.Single(PrintProjectRules.PlanPrint(
            p, p.Plates[0], [new PrintSelection("S1", 100)], [Context("S1")], T0).PrintEvents);
    }
}
