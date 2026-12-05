using System.Globalization;
using Filament.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Filament.Infrastructure.Tests;

/// <summary>
/// Real-SQL evidence for the data migration of the <c>AddProjectPlates</c> migration: a database
/// at the previous schema holds legacy-shaped projects, type lines and prints; migrating to the
/// latest schema must give every project one plate "Plate 1" holding its type lines and carrying
/// all its prints, without touching the spool events.
/// </summary>
[Collection("MariaDb")]
public class PlateMigrationTests
{
    private const string PreviousMigration = "20261127093836_RestrictPrintProjectTypeFilamentTypeDelete";
    private const string Database = "filament_migration_test";

    private readonly MariaDbFixture _fixture;
    public PlateMigrationTests(MariaDbFixture fixture) => _fixture = fixture;

    private static async Task<List<Dictionary<string, object?>>> Query(FilamentDbContext db, string sql)
    {
        var rows = new List<Dictionary<string, object?>>();
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    [Fact]
    public async Task Migration_creates_Plate1_with_types_and_links_prints()
    {
        // A scratch database (root) so the shared "filament" database used by the other tests is untouched.
        using (var admin = MariaDbFixture.CreateRootContext("mysql"))
        {
            await admin.Database.ExecuteSqlRawAsync($"DROP DATABASE IF EXISTS {Database}");
            await admin.Database.ExecuteSqlRawAsync($"CREATE DATABASE {Database}");
        }
        using var db = MariaDbFixture.CreateRootContext(Database);

        // 1. Previous schema, legacy-shaped data.
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        await db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO filament_types (Id, Brand, Material, Type, Color, DefaultNetWeightGrams, EmptySpoolWeightGrams, CreatedAt)
            VALUES ('T1','B','PLA','Basic','Red',1000,200,'2026-01-01'), ('T2','B','PETG','Basic','Blue',1000,200,'2026-01-01');");
        await db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO spools (Id, FilamentTypeId, InitialNetGrams, RemainingGrams, Status, CreatedAt)
            VALUES ('S1','T1',1000,850,1,'2026-01-01');");
        await db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO print_projects (Id, Title, Description, Url, IsArchived, ArchivedAt, CreatedAt) VALUES
              ('PA','Benchy',NULL,NULL,0,NULL,'2026-02-01'),
              ('PB','Archived one',NULL,NULL,1,'2026-03-01','2026-02-15');");
        await db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO print_project_types (ProjectId, FilamentTypeId, Grams) VALUES
              ('PA','T1',100), ('PA','T2',50), ('PB','T1',30);");
        await db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO project_prints (Id, ProjectId, OccurredAt, IsDisabled) VALUES
              ('PR1','PA','2026-02-02',0), ('PR2','PA','2026-02-03',1);");
        await db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO spool_events (SpoolId, Kind, DeltaGrams, IsDisabled, OccurredAt, ProjectName, ProjectPrintId) VALUES
              ('S1', 2, -100, 0, '2026-02-02', 'Benchy', 'PR1'),
              ('S1', 2, -50,  1, '2026-02-03', 'Benchy', 'PR2');");

        // 2. Migrate to the latest schema.
        await db.Database.MigrateAsync();

        // 3. Each project has exactly one plate "Plate 1", position 0, not archived.
        var plates = await Query(db, "SELECT Id, ProjectId, Name, Position, IsArchived FROM project_plates ORDER BY ProjectId");
        Assert.Equal(2, plates.Count);
        Assert.All(plates, p =>
        {
            Assert.Equal("Plate 1", p["Name"]);
            Assert.Equal(0, Convert.ToInt32(p["Position"], CultureInfo.InvariantCulture));
            Assert.Equal(0, Convert.ToInt32(p["IsArchived"], CultureInfo.InvariantCulture));
        });
        Assert.Equal(new[] { "PA", "PB" }, plates.Select(p => (string)p["ProjectId"]!).ToArray());

        // 4. The type lines moved to the plate unchanged.
        var types = await Query(db,
            "SELECT t.PlateId, pl.ProjectId, t.FilamentTypeId, t.Grams FROM print_project_types t JOIN project_plates pl ON pl.Id = t.PlateId ORDER BY pl.ProjectId, t.FilamentTypeId");
        Assert.Equal(
            new[] { "PA/T1/100", "PA/T2/50", "PB/T1/30" },
            types.Select(t => $"{t["ProjectId"]}/{t["FilamentTypeId"]}/{Convert.ToInt32(t["Grams"], CultureInfo.InvariantCulture)}").ToArray());

        // 5. Every print (enabled or undone) is linked to its project's plate.
        var prints = await Query(db,
            "SELECT pr.Id, pr.IsDisabled, pl.Name, pl.ProjectId, pr.ProjectId AS PrintProjectId FROM project_prints pr JOIN project_plates pl ON pl.Id = pr.PlateId ORDER BY pr.Id");
        Assert.Equal(2, prints.Count);
        Assert.All(prints, p =>
        {
            Assert.Equal("Plate 1", p["Name"]);
            Assert.Equal("PA", p["ProjectId"]);
            Assert.Equal("PA", p["PrintProjectId"]);
        });
        Assert.Equal(new[] { 0, 1 }, prints.Select(p => Convert.ToInt32(p["IsDisabled"], CultureInfo.InvariantCulture)).ToArray());

        // 6. Spool events and their print links are untouched.
        var events = await Query(db, "SELECT ProjectPrintId, DeltaGrams, IsDisabled FROM spool_events ORDER BY ProjectPrintId");
        Assert.Equal(new[] { "PR1", "PR2" }, events.Select(e => (string)e["ProjectPrintId"]!).ToArray());
        Assert.Equal(new[] { -100, -50 }, events.Select(e => Convert.ToInt32(e["DeltaGrams"], CultureInfo.InvariantCulture)).ToArray());

        // 7. The new schema is usable: deleting a plate cascades to its type lines and prints
        //    once its events are gone (the same order the repository uses).
        await db.Database.ExecuteSqlRawAsync("DELETE FROM spool_events");
        await db.Database.ExecuteSqlRawAsync("DELETE FROM project_plates WHERE Id = 'PA'");
        Assert.Empty(await Query(db, "SELECT 1 FROM project_prints"));
        Assert.Single(await Query(db, "SELECT 1 FROM print_project_types"));

        using var admin2 = MariaDbFixture.CreateRootContext("mysql");
        await admin2.Database.ExecuteSqlRawAsync($"DROP DATABASE IF EXISTS {Database}");
    }
}
