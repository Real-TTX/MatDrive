using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MatDrive.Data.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "matdrive");

            migrationBuilder.CreateTable(
                name: "Activity",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<long>(type: "bigint", nullable: true),
                    DriveId = table.Column<long>(type: "bigint", nullable: true),
                    NodeId = table.Column<long>(type: "bigint", nullable: true),
                    Action = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Target = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Detail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    OccurredDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Activity", x => x.Id);
                });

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

            migrationBuilder.CreateTable(
                name: "StorageLocation",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    RootPath = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Host = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Port = table.Column<int>(type: "integer", nullable: true),
                    Share = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Username = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    SecretProtected = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Domain = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UseTls = table.Column<bool>(type: "boolean", nullable: false),
                    AcceptAnyCertificate = table.Column<bool>(type: "boolean", nullable: false),
                    PrivateKeyProtected = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    IsReadOnly = table.Column<bool>(type: "boolean", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    ForEveryone = table.Column<bool>(type: "boolean", nullable: false),
                    EveryoneRole = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateState = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageLocation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UploadSession",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Token = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false),
                    DriveId = table.Column<long>(type: "bigint", nullable: false),
                    ParentId = table.Column<long>(type: "bigint", nullable: true),
                    RelativePath = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    Received = table.Column<long>(type: "bigint", nullable: false),
                    ExpiresDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UploadSession", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Drive",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: true),
                    QuotaBytes = table.Column<long>(type: "bigint", nullable: true),
                    UsedBytes = table.Column<long>(type: "bigint", nullable: false),
                    Colour = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateState = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Drive", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Drive_Person_OwnerId",
                        column: x => x.OwnerId,
                        principalSchema: "matdrive",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StorageLocationAccess",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageLocationAccess", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StorageLocationAccess_Person_UserId",
                        column: x => x.UserId,
                        principalSchema: "matdrive",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StorageLocationAccess_StorageLocation_LocationId",
                        column: x => x.LocationId,
                        principalSchema: "matdrive",
                        principalTable: "StorageLocation",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DriveMember",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DriveId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriveMember", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DriveMember_Drive_DriveId",
                        column: x => x.DriveId,
                        principalSchema: "matdrive",
                        principalTable: "Drive",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DriveMember_Person_UserId",
                        column: x => x.UserId,
                        principalSchema: "matdrive",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Node",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DriveId = table.Column<long>(type: "bigint", nullable: false),
                    ParentId = table.Column<long>(type: "bigint", nullable: true),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    Path = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    MimeType = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CurrentVersionId = table.Column<long>(type: "bigint", nullable: true),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ModifiedById = table.Column<long>(type: "bigint", nullable: true),
                    TrashedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TrashedById = table.Column<long>(type: "bigint", nullable: true),
                    InTrash = table.Column<bool>(type: "boolean", nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Colour = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    TextContent = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateState = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Node", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Node_Drive_DriveId",
                        column: x => x.DriveId,
                        principalSchema: "matdrive",
                        principalTable: "Drive",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Node_Node_ParentId",
                        column: x => x.ParentId,
                        principalSchema: "matdrive",
                        principalTable: "Node",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "NodeShare",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NodeId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NodeShare", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NodeShare_Node_NodeId",
                        column: x => x.NodeId,
                        principalSchema: "matdrive",
                        principalTable: "Node",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_NodeShare_Person_UserId",
                        column: x => x.UserId,
                        principalSchema: "matdrive",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NodeStar",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NodeId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NodeStar", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NodeStar_Node_NodeId",
                        column: x => x.NodeId,
                        principalSchema: "matdrive",
                        principalTable: "Node",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NodeVersion",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NodeId = table.Column<long>(type: "bigint", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    BlobId = table.Column<Guid>(type: "uuid", nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MimeType = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    KeepForever = table.Column<bool>(type: "boolean", nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NodeVersion", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NodeVersion_Node_NodeId",
                        column: x => x.NodeId,
                        principalSchema: "matdrive",
                        principalTable: "Node",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NodeVisit",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NodeId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false),
                    VisitDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NodeVisit", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NodeVisit_Node_NodeId",
                        column: x => x.NodeId,
                        principalSchema: "matdrive",
                        principalTable: "Node",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ShareLink",
                schema: "matdrive",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NodeId = table.Column<long>(type: "bigint", nullable: false),
                    Token = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false),
                    PasswordHash = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExpiresDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AllowDownload = table.Column<bool>(type: "boolean", nullable: false),
                    Visits = table.Column<int>(type: "integer", nullable: false),
                    Downloads = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShareLink", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShareLink_Node_NodeId",
                        column: x => x.NodeId,
                        principalSchema: "matdrive",
                        principalTable: "Node",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Activity_DriveId_OccurredDate",
                schema: "matdrive",
                table: "Activity",
                columns: new[] { "DriveId", "OccurredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Activity_NodeId_OccurredDate",
                schema: "matdrive",
                table: "Activity",
                columns: new[] { "NodeId", "OccurredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Activity_OccurredDate",
                schema: "matdrive",
                table: "Activity",
                column: "OccurredDate");

            migrationBuilder.CreateIndex(
                name: "IX_Drive_OwnerId",
                schema: "matdrive",
                table: "Drive",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_DriveMember_DriveId_UserId",
                schema: "matdrive",
                table: "DriveMember",
                columns: new[] { "DriveId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DriveMember_UserId",
                schema: "matdrive",
                table: "DriveMember",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Node_DriveId_InTrash",
                schema: "matdrive",
                table: "Node",
                columns: new[] { "DriveId", "InTrash" });

            migrationBuilder.CreateIndex(
                name: "IX_Node_DriveId_ParentId_Name",
                schema: "matdrive",
                table: "Node",
                columns: new[] { "DriveId", "ParentId", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_Node_OwnerId",
                schema: "matdrive",
                table: "Node",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Node_ParentId",
                schema: "matdrive",
                table: "Node",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_Node_Path",
                schema: "matdrive",
                table: "Node",
                column: "Path");

            migrationBuilder.CreateIndex(
                name: "IX_NodeShare_NodeId_UserId",
                schema: "matdrive",
                table: "NodeShare",
                columns: new[] { "NodeId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NodeShare_UserId",
                schema: "matdrive",
                table: "NodeShare",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_NodeStar_NodeId",
                schema: "matdrive",
                table: "NodeStar",
                column: "NodeId");

            migrationBuilder.CreateIndex(
                name: "IX_NodeStar_UserId_NodeId",
                schema: "matdrive",
                table: "NodeStar",
                columns: new[] { "UserId", "NodeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NodeVersion_BlobId",
                schema: "matdrive",
                table: "NodeVersion",
                column: "BlobId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NodeVersion_NodeId_Number",
                schema: "matdrive",
                table: "NodeVersion",
                columns: new[] { "NodeId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NodeVisit_NodeId",
                schema: "matdrive",
                table: "NodeVisit",
                column: "NodeId");

            migrationBuilder.CreateIndex(
                name: "IX_NodeVisit_UserId_NodeId",
                schema: "matdrive",
                table: "NodeVisit",
                columns: new[] { "UserId", "NodeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NodeVisit_UserId_VisitDate",
                schema: "matdrive",
                table: "NodeVisit",
                columns: new[] { "UserId", "VisitDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Person_Email",
                schema: "matdrive",
                table: "Person",
                column: "Email");

            migrationBuilder.CreateIndex(
                name: "IX_ShareLink_NodeId",
                schema: "matdrive",
                table: "ShareLink",
                column: "NodeId");

            migrationBuilder.CreateIndex(
                name: "IX_ShareLink_Token",
                schema: "matdrive",
                table: "ShareLink",
                column: "Token",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageLocationAccess_LocationId_UserId",
                schema: "matdrive",
                table: "StorageLocationAccess",
                columns: new[] { "LocationId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageLocationAccess_UserId",
                schema: "matdrive",
                table: "StorageLocationAccess",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_UploadSession_Token",
                schema: "matdrive",
                table: "UploadSession",
                column: "Token",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Activity",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "DriveMember",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "NodeShare",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "NodeStar",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "NodeVersion",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "NodeVisit",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "Setting",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "ShareLink",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "StorageLocationAccess",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "UploadSession",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "Node",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "StorageLocation",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "Drive",
                schema: "matdrive");

            migrationBuilder.DropTable(
                name: "Person",
                schema: "matdrive");
        }
    }
}
