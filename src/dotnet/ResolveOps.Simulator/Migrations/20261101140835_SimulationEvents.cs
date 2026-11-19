using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ResolveOps.Simulator.Migrations
{
    /// <inheritdoc />
    public partial class SimulationEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "NextSequence",
                table: "Scenarios",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CreatedBusinessAt",
                table: "Operations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DispatchDueAt",
                table: "Operations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SourceRevision",
                table: "Operations",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<long>(
                name: "Revision",
                table: "Inventory",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.CreateTable(
                name: "SourceEvents",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScenarioId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PayloadJson = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: false),
                    Signature = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AvailableAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Copies = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceEvents", x => new { x.TenantId, x.ScenarioId, x.Sequence });
                    table.CheckConstraint("CK_Event_Delivery", "\"Sequence\" > 0 AND \"Copies\" BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_SourceEvents_Scenarios_TenantId_ScenarioId",
                        columns: x => new { x.TenantId, x.ScenarioId },
                        principalTable: "Scenarios",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SourceEvents_Id",
                table: "SourceEvents",
                column: "Id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SourceEvents");

            migrationBuilder.DropColumn(
                name: "NextSequence",
                table: "Scenarios");

            migrationBuilder.DropColumn(
                name: "CreatedBusinessAt",
                table: "Operations");

            migrationBuilder.DropColumn(
                name: "DispatchDueAt",
                table: "Operations");

            migrationBuilder.DropColumn(
                name: "SourceRevision",
                table: "Operations");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "Inventory");
        }
    }
}
