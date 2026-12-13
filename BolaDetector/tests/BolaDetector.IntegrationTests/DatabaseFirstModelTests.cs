using BolaDetector.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using MySqlConnector;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class DatabaseFirstModelTests
{
    private static readonly string[] ExpectedTables =
    [
        "AspNetUsers",
        "AspNetRoles",
        "AspNetUserClaims",
        "AspNetRoleClaims",
        "AspNetUserLogins",
        "AspNetUserRoles",
        "AspNetUserTokens",
        "projects",
        "openapi_specification_versions",
        "authorization_model_versions",
        "detection_configuration_versions",
        "detection_runs",
        "scenario_executions",
        "findings",
        "run_lifecycles",
        "detection_reports",
        "report_assessments",
        "replay_artifacts",
        "report_replay_results"
    ];

    [Test]
    public void ManagedRunReferencesPreserveProjectAndRunScopeThroughTheGraph()
    {
        using var context = CreateContext("Server=127.0.0.1;Database=bola;GuidFormat=None");
        var tables = context.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables.ToDictionary(table => table.Name);
        void AssertReference(string source, string columns, string target)
        {
            var link = tables[source].ForeignKeyConstraints.Single(key => key.PrincipalTable == tables[target]);
            Assert.That(ColumnNames(link.Columns), Is.EqualTo(columns), source);
            Assert.That(ColumnNames(link.PrincipalColumns), Is.EqualTo(ColumnNames(tables[target].PrimaryKey!.Columns)), target);
            Assert.That(link.OnDeleteAction, Is.EqualTo(ReferentialAction.Restrict), source);
        }

        Assert.That(ColumnNames(tables["detection_runs"].PrimaryKey!.Columns), Is.EqualTo("project_id,run_id"));
        AssertReference("detection_runs", "project_id", "projects");
        AssertReference("detection_runs", "project_id,configuration_version_no", "detection_configuration_versions");
        AssertReference("detection_configuration_versions", "project_id,authorization_version_no", "authorization_model_versions");
        AssertReference("detection_configuration_versions", "project_id,openapi_version_no", "openapi_specification_versions");
        AssertReference("scenario_executions", "project_id,run_id", "detection_runs");
        AssertReference("findings", "project_id,run_id,execution_id", "scenario_executions");
        AssertReference("detection_reports", "project_id,run_id", "detection_runs");
    }

    [Test]
    public void ModelPreservesPhysicalKeysAndStoreTypes()
    {
        using var context = CreateContext("Server=127.0.0.1;Database=bola;GuidFormat=None");
        var model = context.GetService<IDesignTimeModel>().Model;
        var tables = model.GetRelationalModel().Tables.ToDictionary(table => table.Name);
        var project = tables["projects"];
        var artifact = tables["replay_artifacts"];
        var assessment = tables["report_assessments"];
        var replay = tables["report_replay_results"];
        var ownerLink = project.ForeignKeyConstraints.Single();
        var originalLink = replay.ForeignKeyConstraints.Single(key => key.Name == "fk_replay_results_original");
        var replayType = model.GetEntityTypes().Single(type => type.GetTableName() == replay.Name);

        Assert.Multiple(() =>
        {
            Assert.That(tables.Keys, Is.EquivalentTo(ExpectedTables));
            Assert.That(model.GetCollation(), Is.EqualTo("utf8mb4_0900_ai_ci"));
            Assert.That(ColumnNames(artifact.PrimaryKey!.Columns), Is.EqualTo("project_id,artifact_id"));
            Assert.That(ColumnNames(replay.PrimaryKey!.Columns), Is.EqualTo("project_id,run_id,report_id,result_no"));
            Assert.That(ColumnNames(ownerLink.Columns), Is.EqualTo("owner_user_id"));
            Assert.That(ownerLink.PrincipalTable.Name, Is.EqualTo("AspNetUsers"));
            Assert.That(ColumnNames(ownerLink.PrincipalColumns), Is.EqualTo("Id"));
            Assert.That(ownerLink.OnDeleteAction, Is.EqualTo(ReferentialAction.Restrict));
            Assert.That(originalLink.PrincipalTable, Is.SameAs(assessment));
            Assert.That(ColumnNames(originalLink.Columns), Is.EqualTo("project_id,run_id,report_id,original_entry_kind,original_entry_no"));
            Assert.That(ColumnNames(originalLink.PrincipalColumns), Is.EqualTo("project_id,run_id,report_id,entry_kind,entry_no"));
            Assert.That(replayType.GetForeignKeys().Count(key => key.IsRequired), Is.EqualTo(1));
            Assert.That(replayType.GetForeignKeys().All(key => key.DeleteBehavior == DeleteBehavior.Restrict), Is.True);
            Assert.That(replayType.FindProperty("ProjectId")!.ClrType, Is.EqualTo(typeof(byte[])));
            Assert.That(artifact.FindColumn("canonical_bytes")!.StoreType, Is.EqualTo("mediumblob"));
            Assert.That(artifact.FindColumn("payload_sha256")!.StoreType, Is.EqualTo("binary(32)"));
            Assert.That(artifact.FindColumn("created_at")!.StoreType, Is.EqualTo("datetime(6)"));
            Assert.That(replay.FindColumn("result_no")!.StoreType, Is.EqualTo("int unsigned"));
            Assert.That(replay.FindColumn("details")!.StoreType, Is.EqualTo("json"));
            Assert.That(replay.FindColumn("original_entry_no")!.IsNullable, Is.True);
            Assert.That(replayType.FindProperty("Outcome")!.GetCollation(), Is.EqualTo("ascii_bin"));
            Assert.That(replay.CheckConstraints.Select(check => check.Name), Does.Contain("ck_replay_results_outcome"));
            Assert.That(tables["detection_reports"].Indexes.Single(index => index.Name == "uq_reports_project_ingestion_key").IsUnique, Is.True);
            Assert.That(tables["AspNetUsers"].FindColumn("Id")!.StoreType, Is.EqualTo("varchar(255)"));
            Assert.That(tables["AspNetUserTokens"].FindColumn("LoginProvider")!.StoreType, Is.EqualTo("varchar(255)"));
            Assert.That(tables["AspNetUserRoles"].ForeignKeyConstraints.All(key => key.OnDeleteAction == ReferentialAction.Cascade), Is.True);
        });
    }

    [Test]
    public void ProjectUuidUsesRfc4122ByteOrder()
    {
        var bytes = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");
        var id = new Guid(bytes, bigEndian: true);

        Assert.That(id, Is.EqualTo(Guid.Parse("00112233-4455-6677-8899-aabbccddeeff")));
        Assert.That(id.ToByteArray(bigEndian: true), Is.EqualTo(bytes));
    }

    [Test]
    public async Task LiveSchemaMatchesModelAndProjectQueryExecutes()
    {
        var connectionString = Environment.GetEnvironmentVariable("BOLA_SCHEMA_READ_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Ignore("Set BOLA_SCHEMA_READ_CONNECTION to opt in to local read-only MySQL verification.");
        }

        var settings = new MySqlConnectionStringBuilder(connectionString) { GuidFormat = MySqlGuidFormat.None };
        Assert.That(settings.Server, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.Port, Is.EqualTo(3310));
        Assert.That(settings.Database, Is.EqualTo("bola"));

        await using var context = CreateContext(settings.ConnectionString);
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        var model = context.GetService<IDesignTimeModel>().Model;
        var tables = model.GetRelationalModel().Tables.ToArray();
        var cols = tables.SelectMany(table => table.Columns.Select(column =>
        {
            var property = column.PropertyMappings.First().Property;
            var isText = property.ClrType == typeof(string) && column.StoreType != "json";
            var characterSet = isText ? property.GetCharSet() ?? model.GetCharSet() : "";
            var collation = isText ? property.GetCollation() ?? model.GetCollation() : "";
            return $"{table.Name}|{column.Name}|{column.StoreType}|{(column.IsNullable ? "YES" : "NO")}|{characterSet}|{collation}";
        }));
        Assert.That(await ReadMetadataAsync(connection, """
            SELECT TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, CHARACTER_SET_NAME, COLLATION_NAME
            FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE()
            """), Is.EquivalentTo(cols));

        Assert.That(await ReadMetadataAsync(connection, """
            SELECT TABLE_NAME, ENGINE, TABLE_COLLATION
            FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE = 'BASE TABLE'
            """), Is.EquivalentTo(tables.Select(table => $"{table.Name}|InnoDB|{model.GetCollation()}")));

        var indexes = tables.SelectMany(table => table.Indexes.Select(index =>
            $"{table.Name}|{index.Name}|{(index.IsUnique ? 0 : 1)}|{ColumnNames(index.Columns)}")
            .Append($"{table.Name}|PRIMARY|0|{ColumnNames(table.PrimaryKey!.Columns)}"));
        Assert.That(await ReadMetadataAsync(connection, """
            SELECT TABLE_NAME, INDEX_NAME, NON_UNIQUE, GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX)
            FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE()
            GROUP BY TABLE_NAME, INDEX_NAME, NON_UNIQUE
            """), Is.EquivalentTo(indexes));

        var foreignKeys = tables.SelectMany(table => table.ForeignKeyConstraints.Select(key =>
            $"{table.Name}|{key.Name}|{key.PrincipalTable.Name}|{ColumnNames(key.Columns)}|{ColumnNames(key.PrincipalColumns)}|{key.OnDeleteAction.ToString().ToUpperInvariant()}"));
        Assert.That(await ReadMetadataAsync(connection, """
            SELECT k.TABLE_NAME, k.CONSTRAINT_NAME, k.REFERENCED_TABLE_NAME,
                   GROUP_CONCAT(k.COLUMN_NAME ORDER BY k.ORDINAL_POSITION),
                   GROUP_CONCAT(k.REFERENCED_COLUMN_NAME ORDER BY k.ORDINAL_POSITION), r.DELETE_RULE
            FROM information_schema.KEY_COLUMN_USAGE AS k
            JOIN information_schema.REFERENTIAL_CONSTRAINTS AS r
              ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.TABLE_NAME = k.TABLE_NAME
             AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME
            WHERE k.TABLE_SCHEMA = DATABASE()
            GROUP BY k.TABLE_NAME, k.CONSTRAINT_NAME, k.REFERENCED_TABLE_NAME, r.DELETE_RULE
            """), Is.EquivalentTo(foreignKeys));

        Assert.That(await ReadMetadataAsync(connection, """
            SELECT CONSTRAINT_NAME FROM information_schema.REFERENTIAL_CONSTRAINTS
            WHERE CONSTRAINT_SCHEMA = DATABASE() AND UPDATE_RULE = 'RESTRICT'
            """), Does.Contain("fk_replay_results_original").And.Contain("fk_projects_owner"));

        var checks = tables.SelectMany(table => table.CheckConstraints.Select(check => $"{table.Name}|{check.Name}|YES"));
        Assert.That(await ReadMetadataAsync(connection, """
            SELECT TABLE_NAME, CONSTRAINT_NAME, ENFORCED FROM information_schema.TABLE_CONSTRAINTS
            WHERE TABLE_SCHEMA = DATABASE() AND CONSTRAINT_TYPE = 'CHECK'
            """), Is.EquivalentTo(checks));

        var projects = await new EfApiProjectReader(context).ReadAsync(Guid.NewGuid().ToString(), CancellationToken.None);
        TestContext.Progress.WriteLine($"MySQL {connection.ServerVersion}: compared {tables.Length} tables. Project query returned {projects.Count} rows.");
    }

    private static BolaDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<BolaDbContext>()
            .UseMySql(connectionString, new MySqlServerVersion(new Version(8, 4, 13)))
            .Options);

    private static string ColumnNames(IEnumerable<IColumn> columns) =>
        string.Join(",", columns.Select(column => column.Name));

    private static async Task<List<string>> ReadMetadataAsync(MySqlConnection connection, string query)
    {
        await using var command = new MySqlCommand(query, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount)
                .Select(index => reader.IsDBNull(index) ? "" : reader.GetValue(index))));
        }

        return rows;
    }
}
