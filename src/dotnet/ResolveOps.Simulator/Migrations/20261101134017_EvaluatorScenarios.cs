using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ResolveOps.Simulator.Migrations
{
    /// <inheritdoc />
    public partial class EvaluatorScenarios : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ScenarioId",
                table: "Orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Scenarios",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Seed = table.Column<int>(type: "integer", nullable: false),
                    Checksum = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DefinitionJson = table.Column<string>(type: "character varying(32768)", maxLength: 32768, nullable: false),
                    VisitsJson = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: false),
                    BusinessTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClockVersion = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Scenarios", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_Scenario_Clock", "\"ClockVersion\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "ClockCommands",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScenarioId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ResultJson = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClockCommands", x => new { x.TenantId, x.ScenarioId, x.Key });
                    table.ForeignKey(
                        name: "FK_ClockCommands_Scenarios_TenantId_ScenarioId",
                        columns: x => new { x.TenantId, x.ScenarioId },
                        principalTable: "Scenarios",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_TenantId_ScenarioId",
                table: "Orders",
                columns: new[] { "TenantId", "ScenarioId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Orders_Scenarios_TenantId_ScenarioId",
                table: "Orders",
                columns: new[] { "TenantId", "ScenarioId" },
                principalTable: "Scenarios",
                principalColumns: new[] { "TenantId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Orders_Scenarios_TenantId_ScenarioId",
                table: "Orders");

            migrationBuilder.DropTable(
                name: "ClockCommands");

            migrationBuilder.DropTable(
                name: "Scenarios");

            migrationBuilder.DropIndex(
                name: "IX_Orders_TenantId_ScenarioId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "ScenarioId",
                table: "Orders");
        }
    }
}
