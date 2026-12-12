using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatDrive.Data.Migrations
{
    /// <summary>
    /// MatDrive's own data moves into the schema <c>matdrive</c> of the product (MatDrive.Web's <see cref="MatDriveDb"/>, MatDesign docs/PRODUCT-MODULES.md section 2):
    /// the twelve tables of the drives, shares, links, storage locations and uploads change their schema (their rows, keys, indexes and sequences stay as they are),
    /// what MatDrive keeps about a person moves out of <c>User</c> into <c>matdrive.Person</c> (same ids), its settings out of <c>SystemSetting</c> into
    /// <c>matdrive.Setting</c>, the keys that pointed to <c>User</c> point to <c>Person</c>, and the history of the product's migrations starts in the schema with
    /// its migration <c>Initial</c> marked as done: the result is exactly the schema that <c>Initial</c> makes on an empty database (the test MoveToMatdriveTests).
    /// Down puts everything back (going back to a version before this one: run Down first, then start the old version).
    /// </summary>
    public partial class MoveToMatdrive : Migration
    {
        /// <summary>The tables of the product that move.</summary>
        private static readonly string[] Tables =
        [
            "Activity", "Drive", "DriveMember", "Node", "NodeShare", "NodeStar", "NodeVersion", "NodeVisit", "ShareLink", "StorageLocation",
            "StorageLocationAccess", "UploadSession",
        ];

        /// <summary>The keys that pointed to an account and point to a person now: table, column, old name, new name.</summary>
        private static readonly (string Table, string Column, string Old, string New)[] PersonKeys =
        [
            ("Drive", "OwnerId", "FK_Drive_User_OwnerId", "FK_Drive_Person_OwnerId"),
            ("DriveMember", "UserId", "FK_DriveMember_User_UserId", "FK_DriveMember_Person_UserId"),
            ("NodeShare", "UserId", "FK_NodeShare_User_UserId", "FK_NodeShare_Person_UserId"),
            ("StorageLocationAccess", "UserId", "FK_StorageLocationAccess_User_UserId", "FK_StorageLocationAccess_Person_UserId"),
        ];

        /// <summary>The first migration of the product (MatDrive.Web/Data/Migrations): marked as done, because this migration made its schema.</summary>
        public const string ProductInitial = "20261212164246_Initial";

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "matdrive");
            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"ALTER TABLE public.\"{table}\" SET SCHEMA matdrive;");
            }

            // two columns that a later migration added with a default (the product's Initial makes them without one)
            migrationBuilder.Sql("ALTER TABLE matdrive.\"StorageLocation\" ALTER COLUMN \"UseTls\" DROP DEFAULT, ALTER COLUMN \"AcceptAnyCertificate\" DROP DEFAULT;");

            migrationBuilder.CreateTable(
                name: "Person",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    IsAdmin = table.Column<bool>(type: "boolean", nullable: false),
                    Language = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    View = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    QuotaBytes = table.Column<long>(type: "bigint", nullable: true),
                    FixedQuotaSet = table.Column<bool>(type: "boolean", nullable: false),
                    FixedQuotaBytes = table.Column<long>(type: "bigint", nullable: true),
                    MailOnShare = table.Column<bool>(type: "boolean", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Person", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Setting",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    DefaultQuotaBytes = table.Column<long>(type: "bigint", nullable: false),
                    MaxUploadBytes = table.Column<long>(type: "bigint", nullable: false),
                    TrashDays = table.Column<int>(type: "integer", nullable: false),
                    VersionDays = table.Column<int>(type: "integer", nullable: false),
                    OfficeFormats = table.Column<string>(type: "jsonb", nullable: true),
                    OfficeCheckedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OfficeFormatsBinding = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    OfficeProblem = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Setting", x => x.Id);
                });

            migrationBuilder.CreateIndex(name: "IX_Person_Email", schema: "matdrive", table: "Person", column: "Email");

            // every account is a person of MatDrive with the same id (a deleted one too: its drives and shares may still point to it)
            migrationBuilder.Sql("""
                INSERT INTO matdrive."Person" ("Id", "DisplayName", "Email", "IsActive", "IsAdmin", "Language", "View", "QuotaBytes", "FixedQuotaSet", "FixedQuotaBytes",
                    "MailOnShare", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId")
                SELECT u."Id", u."DisplayName", u."Email", u."IsActive" AND u."UpdateState" <> 0, u."Role" = 1, u."Language", u."View", u."QuotaBytes",
                    u."IdentityQuotaSet", u."IdentityQuotaBytes", u."MailOnShare", u."CreateDate", u."CreateUserId", u."UpdateDate", u."UpdateUserId"
                FROM public."User" u;
                """);
            migrationBuilder.Sql("""
                INSERT INTO matdrive."Setting" ("Id", "DefaultQuotaBytes", "MaxUploadBytes", "TrashDays", "VersionDays", "OfficeFormats", "OfficeCheckedDate",
                    "OfficeFormatsBinding", "OfficeProblem", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId")
                SELECT s."Id", s."DefaultQuotaBytes", s."MaxUploadBytes", s."TrashDays", s."VersionDays", s."OfficeFormats", s."OfficeCheckedDate",
                    s."OfficeFormatsBinding", s."OfficeProblem", s."CreateDate", s."CreateUserId", s."UpdateDate", s."UpdateUserId"
                FROM public."SystemSetting" s;
                """);

            foreach (var (table, column, old, now) in PersonKeys)
            {
                migrationBuilder.Sql($"""
                    ALTER TABLE matdrive."{table}" DROP CONSTRAINT "{old}";
                    ALTER TABLE matdrive."{table}" ADD CONSTRAINT "{now}" FOREIGN KEY ("{column}") REFERENCES matdrive."Person" ("Id") ON DELETE CASCADE;
                    """);
            }

            foreach (var column in new[] { "View", "QuotaBytes", "IdentityQuotaSet", "IdentityQuotaBytes", "MailOnShare" })
            {
                migrationBuilder.DropColumn(name: column, table: "User");
            }

            foreach (var column in new[] { "DefaultQuotaBytes", "MaxUploadBytes", "TrashDays", "VersionDays", "OfficeFormats", "OfficeCheckedDate", "OfficeFormatsBinding", "OfficeProblem" })
            {
                migrationBuilder.DropColumn(name: column, table: "SystemSetting");
            }

            // the history of the product's own migrations, in its schema, with the migration this one replaced
            migrationBuilder.Sql($"""
                CREATE TABLE matdrive."__EFMigrationsHistory" ("MigrationId" character varying(150) NOT NULL, "ProductVersion" character varying(32) NOT NULL,
                    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId"));
                INSERT INTO matdrive."__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('{ProductInitial}', '10.0.16');
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "View", table: "User", type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: "list");
            migrationBuilder.AddColumn<long>(name: "QuotaBytes", table: "User", type: "bigint", nullable: true);
            migrationBuilder.AddColumn<bool>(name: "IdentityQuotaSet", table: "User", type: "boolean", nullable: false, defaultValue: false);
            migrationBuilder.AddColumn<long>(name: "IdentityQuotaBytes", table: "User", type: "bigint", nullable: true);
            migrationBuilder.AddColumn<bool>(name: "MailOnShare", table: "User", type: "boolean", nullable: false, defaultValue: true);
            migrationBuilder.AddColumn<long>(name: "DefaultQuotaBytes", table: "SystemSetting", type: "bigint", nullable: false, defaultValue: 10737418240L);
            migrationBuilder.AddColumn<long>(name: "MaxUploadBytes", table: "SystemSetting", type: "bigint", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<int>(name: "TrashDays", table: "SystemSetting", type: "integer", nullable: false, defaultValue: 30);
            migrationBuilder.AddColumn<int>(name: "VersionDays", table: "SystemSetting", type: "integer", nullable: false, defaultValue: 90);
            migrationBuilder.AddColumn<string>(name: "OfficeFormats", table: "SystemSetting", type: "jsonb", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "OfficeCheckedDate", table: "SystemSetting", type: "timestamp with time zone", nullable: true);
            migrationBuilder.AddColumn<string>(name: "OfficeFormatsBinding", table: "SystemSetting", type: "character varying(64)", maxLength: 64, nullable: true);
            migrationBuilder.AddColumn<string>(name: "OfficeProblem", table: "SystemSetting", type: "character varying(200)", maxLength: 200, nullable: true);

            migrationBuilder.Sql("""
                UPDATE public."User" u SET "View" = p."View", "QuotaBytes" = p."QuotaBytes", "IdentityQuotaSet" = p."FixedQuotaSet",
                    "IdentityQuotaBytes" = p."FixedQuotaBytes", "MailOnShare" = p."MailOnShare"
                FROM matdrive."Person" p WHERE p."Id" = u."Id";
                UPDATE public."SystemSetting" s SET "DefaultQuotaBytes" = m."DefaultQuotaBytes", "MaxUploadBytes" = m."MaxUploadBytes", "TrashDays" = m."TrashDays",
                    "VersionDays" = m."VersionDays", "OfficeFormats" = m."OfficeFormats", "OfficeCheckedDate" = m."OfficeCheckedDate",
                    "OfficeFormatsBinding" = m."OfficeFormatsBinding", "OfficeProblem" = m."OfficeProblem"
                FROM matdrive."Setting" m WHERE m."Id" = s."Id";
                """);

            // people the product met that are no account of this shell (none here) would lose their rows: the keys point to the accounts again
            foreach (var (table, column, old, now) in PersonKeys)
            {
                migrationBuilder.Sql($"""
                    DELETE FROM matdrive."{table}" t WHERE t."{column}" IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public."User" u WHERE u."Id" = t."{column}");
                    ALTER TABLE matdrive."{table}" DROP CONSTRAINT "{now}";
                    ALTER TABLE matdrive."{table}" ADD CONSTRAINT "{old}" FOREIGN KEY ("{column}") REFERENCES public."User" ("Id") ON DELETE CASCADE;
                    """);
            }

            migrationBuilder.DropTable(name: "Person", schema: "matdrive");
            migrationBuilder.DropTable(name: "Setting", schema: "matdrive");
            migrationBuilder.Sql("DROP TABLE IF EXISTS matdrive.\"__EFMigrationsHistory\";");
            migrationBuilder.Sql("ALTER TABLE matdrive.\"StorageLocation\" ALTER COLUMN \"UseTls\" SET DEFAULT false, ALTER COLUMN \"AcceptAnyCertificate\" SET DEFAULT false;");
            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"ALTER TABLE matdrive.\"{table}\" SET SCHEMA public;");
            }

            migrationBuilder.Sql("DROP SCHEMA IF EXISTS matdrive;");
        }
    }
}
