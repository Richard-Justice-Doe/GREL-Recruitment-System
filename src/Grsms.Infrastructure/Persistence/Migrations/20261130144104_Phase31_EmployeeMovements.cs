using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Grsms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase31_EmployeeMovements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmployeeMovements",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    Number = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    EmployeeUserId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false),
                    EmployeeName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    EmployeeNumber = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    Type = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    DepartmentId = table.Column<int>(type: "int", nullable: false),
                    FromPositionTitle = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    FromDepartmentId = table.Column<int>(type: "int", nullable: false),
                    FromSiteId = table.Column<int>(type: "int", nullable: false),
                    FromGradeId = table.Column<int>(type: "int", nullable: true),
                    FromReportsToUserId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true),
                    FromEmploymentType = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    FromContractEndDate = table.Column<DateTime>(type: "date", nullable: true),
                    ToPositionTitle = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    ToDepartmentId = table.Column<int>(type: "int", nullable: false),
                    ToSiteId = table.Column<int>(type: "int", nullable: false),
                    ToGradeId = table.Column<int>(type: "int", nullable: true),
                    ToReportsToUserId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true),
                    ToEmploymentType = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    ToContractEndDate = table.Column<DateTime>(type: "date", nullable: true),
                    EffectiveDate = table.Column<DateTime>(type: "date", nullable: false),
                    EndDate = table.Column<DateTime>(type: "date", nullable: true),
                    Reason = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    LetterNote = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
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
                    table.PrimaryKey("PK_EmployeeMovements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmployeeMovements_Departments_DepartmentId",
                        column: x => x.DepartmentId,
                        principalTable: "Departments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeMovements_Departments_ToDepartmentId",
                        column: x => x.ToDepartmentId,
                        principalTable: "Departments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeMovements_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeMovements_Grades_ToGradeId",
                        column: x => x.ToGradeId,
                        principalTable: "Grades",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeMovements_PersonnelFileDocuments_PersonnelFileDocume~",
                        column: x => x.PersonnelFileDocumentId,
                        principalTable: "PersonnelFileDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeMovements_Sites_ToSiteId",
                        column: x => x.ToSiteId,
                        principalTable: "Sites",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeMovements_Users_EmployeeUserId",
                        column: x => x.EmployeeUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeMovements_Users_HodUserId",
                        column: x => x.HodUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeMovements_Users_RaisedByUserId",
                        column: x => x.RaisedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "EmployeeMovementActions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    EmployeeMovementId = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("PK_EmployeeMovementActions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmployeeMovementActions_EmployeeMovements_EmployeeMovementId",
                        column: x => x.EmployeeMovementId,
                        principalTable: "EmployeeMovements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeMovementActions_Users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovementActions_ActorUserId",
                table: "EmployeeMovementActions",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovementActions_EmployeeMovementId_ActionAt",
                table: "EmployeeMovementActions",
                columns: new[] { "EmployeeMovementId", "ActionAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovementActions_IsDeleted",
                table: "EmployeeMovementActions",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_DepartmentId_Status",
                table: "EmployeeMovements",
                columns: new[] { "DepartmentId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_EmployeeId_Status",
                table: "EmployeeMovements",
                columns: new[] { "EmployeeId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_EmployeeUserId",
                table: "EmployeeMovements",
                column: "EmployeeUserId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_HodUserId",
                table: "EmployeeMovements",
                column: "HodUserId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_IsDeleted",
                table: "EmployeeMovements",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_Number",
                table: "EmployeeMovements",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_PersonnelFileDocumentId",
                table: "EmployeeMovements",
                column: "PersonnelFileDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_RaisedByUserId",
                table: "EmployeeMovements",
                column: "RaisedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_Status_EffectiveDate",
                table: "EmployeeMovements",
                columns: new[] { "Status", "EffectiveDate" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_ToDepartmentId",
                table: "EmployeeMovements",
                column: "ToDepartmentId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_ToGradeId",
                table: "EmployeeMovements",
                column: "ToGradeId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeMovements_ToSiteId",
                table: "EmployeeMovements",
                column: "ToSiteId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmployeeMovementActions");

            migrationBuilder.DropTable(
                name: "EmployeeMovements");
        }
    }
}
