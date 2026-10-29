using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ResolveOps.Simulator.Migrations
{
    /// <inheritdoc />
    public partial class InitialCommerce : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Inventory",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sku = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    AvailableQuantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Inventory", x => new { x.TenantId, x.Sku });
                    table.CheckConstraint("CK_Inventory_Nonnegative", "\"AvailableQuantity\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "Orders",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Sku = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    PurchasedQuantity = table.Column<int>(type: "integer", nullable: false),
                    ReplacedQuantity = table.Column<int>(type: "integer", nullable: false),
                    UnitPriceCents = table.Column<int>(type: "integer", nullable: false),
                    DeliveredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Orders", x => new { x.TenantId, x.Reference });
                    table.CheckConstraint("CK_Order_Quantities", "\"PurchasedQuantity\" > 0 AND \"ReplacedQuantity\" >= 0 AND \"ReplacedQuantity\" <= \"PurchasedQuantity\" AND \"UnitPriceCents\" > 0");
                    table.ForeignKey(
                        name: "FK_Orders_Inventory_TenantId_Sku",
                        columns: x => new { x.TenantId, x.Sku },
                        principalTable: "Inventory",
                        principalColumns: new[] { "TenantId", "Sku" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_TenantId_Sku",
                table: "Orders",
                columns: new[] { "TenantId", "Sku" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Orders");

            migrationBuilder.DropTable(
                name: "Inventory");
        }
    }
}
