using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Grsms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase33_Separations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LeftOn",
                table: "Employees",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Separations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    Number = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    EmployeeUserId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false),
                    EmployeeName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    EmployeeNumber = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    PositionTitle = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    DepartmentId = table.Column<int>(type: "int", nullable: false),
                    Type = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    ResignationReason = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true),
                    NoticeDate = table.Column<DateTime>(type: "date", nullable: false),
                    LastWorkingDay = table.Column<DateTime>(type: "date", nullable: false),
                    Reason = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    LetterNote = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
                    EligibleForRehire = table.Column<bool>(type: "tinyint(1)", nullable: true),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    StatusChangedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RaisedByUserId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false),
                    HodUserId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true),
                    PersonnelFileDocumentId = table.Column<int>(type: "int", nullable: true),
                    Version = table.Column<Guid>(type: "char(36)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    UpdatedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    IsDeleted = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DeletedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Separations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Separations_Departments_DepartmentId",
                        column: x => x.DepartmentId,
                        principalTable: "Departments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Separations_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Separations_PersonnelFileDocuments_PersonnelFileDocumentId",
                        column: x => x.PersonnelFileDocumentId,
                        principalTable: "PersonnelFileDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Separations_Users_EmployeeUserId",
                        column: x => x.EmployeeUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Separations_Users_HodUserId",
                        column: x => x.HodUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Separations_Users_RaisedByUserId",
                        column: x => x.RaisedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SeparationActions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    SeparationId = table.Column<int>(type: "int", nullable: false),
                    Action = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    FromStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    ToStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    ActorUserId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true),
                    ActorName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    Comments = table.Column<string>(type: "text", nullable: true),
                    ActionAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    UpdatedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    IsDeleted = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DeletedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeparationActions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SeparationActions_Separations_SeparationId",
                        column: x => x.SeparationId,
                        principalTable: "Separations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SeparationActions_Users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SeparationChecklistItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    SeparationId = table.Column<int>(type: "int", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    DoneAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DoneByName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    Note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    UpdatedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    IsDeleted = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DeletedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeparationChecklistItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SeparationChecklistItems_Separations_SeparationId",
                        column: x => x.SeparationId,
                        principalTable: "Separations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_SeparationActions_ActorUserId",
                table: "SeparationActions",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SeparationActions_IsDeleted",
                table: "SeparationActions",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_SeparationActions_SeparationId_ActionAt",
                table: "SeparationActions",
                columns: new[] { "SeparationId", "ActionAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SeparationChecklistItems_IsDeleted",
                table: "SeparationChecklistItems",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_SeparationChecklistItems_SeparationId_SortOrder",
                table: "SeparationChecklistItems",
                columns: new[] { "SeparationId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_Separations_DepartmentId_Status",
                table: "Separations",
                columns: new[] { "DepartmentId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Separations_EmployeeId_Status",
                table: "Separations",
                columns: new[] { "EmployeeId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Separations_EmployeeUserId",
                table: "Separations",
                column: "EmployeeUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Separations_HodUserId",
                table: "Separations",
                column: "HodUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Separations_IsDeleted",
                table: "Separations",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_Separations_Number",
                table: "Separations",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Separations_PersonnelFileDocumentId",
                table: "Separations",
                column: "PersonnelFileDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_Separations_RaisedByUserId",
                table: "Separations",
                column: "RaisedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Separations_Status_LastWorkingDay",
                table: "Separations",
                columns: new[] { "Status", "LastWorkingDay" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SeparationActions");

            migrationBuilder.DropTable(
                name: "SeparationChecklistItems");

            migrationBuilder.DropTable(
                name: "Separations");

            migrationBuilder.DropColumn(
                name: "LeftOn",
                table: "Employees");
        }
    }
}
