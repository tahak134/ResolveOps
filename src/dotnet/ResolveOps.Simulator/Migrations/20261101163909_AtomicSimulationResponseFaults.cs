using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ResolveOps.Simulator.Migrations
{
    /// <inheritdoc />
    public partial class AtomicSimulationResponseFaults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ResponseFault",
                table: "Operations",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ResponseFaultOccurrence",
                table: "Operations",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Operation_ResponseFault",
                table: "Operations",
                sql: "(\"ResponseFault\" IS NULL OR \"ResponseFault\" = 'connection_drop') AND (\"ResponseFaultOccurrence\" IS NULL OR \"ResponseFaultOccurrence\" > 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Operation_ResponseFault",
                table: "Operations");

            migrationBuilder.DropColumn(
                name: "ResponseFault",
                table: "Operations");

            migrationBuilder.DropColumn(
                name: "ResponseFaultOccurrence",
                table: "Operations");
        }
    }
}
