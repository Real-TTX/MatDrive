using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatDrive.Data.Migrations
{
    /// <inheritdoc />
    public partial class AppApi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "App",
                schema: "matdrive",
                table: "UploadSession",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Device",
                schema: "matdrive",
                table: "UploadSession",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IfMatch",
                schema: "matdrive",
                table: "UploadSession",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "NodeId",
                schema: "matdrive",
                table: "UploadSession",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OnConflict",
                schema: "matdrive",
                table: "UploadSession",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "App",
                schema: "matdrive",
                table: "NodeVisit",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "App",
                schema: "matdrive",
                table: "NodeVersion",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Device",
                schema: "matdrive",
                table: "NodeVersion",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "App",
                schema: "matdrive",
                table: "UploadSession");

            migrationBuilder.DropColumn(
                name: "Device",
                schema: "matdrive",
                table: "UploadSession");

            migrationBuilder.DropColumn(
                name: "IfMatch",
                schema: "matdrive",
                table: "UploadSession");

            migrationBuilder.DropColumn(
                name: "NodeId",
                schema: "matdrive",
                table: "UploadSession");

            migrationBuilder.DropColumn(
                name: "OnConflict",
                schema: "matdrive",
                table: "UploadSession");

            migrationBuilder.DropColumn(
                name: "App",
                schema: "matdrive",
                table: "NodeVisit");

            migrationBuilder.DropColumn(
                name: "App",
                schema: "matdrive",
                table: "NodeVersion");

            migrationBuilder.DropColumn(
                name: "Device",
                schema: "matdrive",
                table: "NodeVersion");
        }
    }
}
