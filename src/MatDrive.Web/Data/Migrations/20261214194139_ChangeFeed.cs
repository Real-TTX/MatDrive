using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MatDrive.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChangeFeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "NodeChangeSeq",
                schema: "matdrive");

            migrationBuilder.AddColumn<long>(
                name: "ChangeHorizon",
                schema: "matdrive",
                table: "Setting",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTime>(
                name: "ChangeDate",
                schema: "matdrive",
                table: "Node",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "clock_timestamp()");

            migrationBuilder.AddColumn<long>(
                name: "ChangeSeq",
                schema: "matdrive",
                table: "Node",
                type: "bigint",
                nullable: false,
                defaultValueSql: "nextval('matdrive.\"NodeChangeSeq\"')");

            migrationBuilder.CreateTable(
                name: "NodeTombstone",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NodeId = table.Column<long>(type: "bigint", nullable: false),
                    DriveId = table.Column<long>(type: "bigint", nullable: false),
                    ChangeSeq = table.Column<long>(type: "bigint", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NodeTombstone", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Node_DriveId_ChangeSeq",
                schema: "matdrive",
                table: "Node",
                columns: new[] { "DriveId", "ChangeSeq" });

            migrationBuilder.CreateIndex(
                name: "IX_NodeTombstone_CreateDate",
                schema: "matdrive",
                table: "NodeTombstone",
                column: "CreateDate");

            migrationBuilder.CreateIndex(
                name: "IX_NodeTombstone_DriveId_ChangeSeq",
                schema: "matdrive",
                table: "NodeTombstone",
                columns: new[] { "DriveId", "ChangeSeq" });

            // The change numbers of the feed of the API for apps (AppChanges): every insert and update of a node takes the next number (also bulk updates and
            // WebDAV), a node that leaves its drive (moved into another drive, deleted for good: the API, the housekeeping, the erasure of a person, the delete
            // of a shared drive) leaves a tombstone with a number of the same sequence. The dates are the database's clock at the moment the number was taken.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION matdrive."NodeChanged"() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' OR (TG_OP = 'UPDATE' AND NEW."DriveId" IS DISTINCT FROM OLD."DriveId") THEN
                        INSERT INTO matdrive."NodeTombstone" ("NodeId", "DriveId", "ChangeSeq", "CreateDate", "UpdateDate")
                        VALUES (OLD."Id", OLD."DriveId", nextval('matdrive."NodeChangeSeq"'), clock_timestamp(), clock_timestamp());
                    END IF;

                    IF TG_OP = 'DELETE' THEN
                        RETURN OLD;
                    END IF;

                    NEW."ChangeSeq" := nextval('matdrive."NodeChangeSeq"');
                    NEW."ChangeDate" := clock_timestamp();
                    RETURN NEW;
                END
                $$;

                CREATE TRIGGER "Node_Change" BEFORE INSERT OR UPDATE ON matdrive."Node" FOR EACH ROW EXECUTE FUNCTION matdrive."NodeChanged"();
                CREATE TRIGGER "Node_Tombstone" AFTER DELETE ON matdrive."Node" FOR EACH ROW EXECUTE FUNCTION matdrive."NodeChanged"();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "Node_Tombstone" ON matdrive."Node";
                DROP TRIGGER IF EXISTS "Node_Change" ON matdrive."Node";
                DROP FUNCTION IF EXISTS matdrive."NodeChanged"();
                """);

            migrationBuilder.DropTable(
                name: "NodeTombstone",
                schema: "matdrive");

            migrationBuilder.DropIndex(
                name: "IX_Node_DriveId_ChangeSeq",
                schema: "matdrive",
                table: "Node");

            migrationBuilder.DropColumn(
                name: "ChangeHorizon",
                schema: "matdrive",
                table: "Setting");

            migrationBuilder.DropColumn(
                name: "ChangeDate",
                schema: "matdrive",
                table: "Node");

            migrationBuilder.DropColumn(
                name: "ChangeSeq",
                schema: "matdrive",
                table: "Node");

            migrationBuilder.DropSequence(
                name: "NodeChangeSeq",
                schema: "matdrive");
        }
    }
}
