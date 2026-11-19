using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ResolveOps.Simulator.Migrations
{
    /// <inheritdoc />
    public partial class RefundAndPaidLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "RefundedCents",
                table: "Orders",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "RefundedQuantity",
                table: "Orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "Revision",
                table: "Orders",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<long>(
                name: "AmountCents",
                table: "Operations",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Operations",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "replacement");

            migrationBuilder.AddColumn<string>(
                name: "LineReference",
                table: "Operations",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "primary");

            migrationBuilder.CreateTable(
                name: "OrderLines",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderReference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Sku = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    PurchasedQuantity = table.Column<int>(type: "integer", nullable: false),
                    UnitPriceCents = table.Column<int>(type: "integer", nullable: false),
                    ReplacedQuantity = table.Column<int>(type: "integer", nullable: false),
                    RefundedQuantity = table.Column<int>(type: "integer", nullable: false),
                    RefundedCents = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLines", x => new { x.TenantId, x.OrderReference, x.Reference });
                    table.CheckConstraint("CK_Line_Remedy", "\"RefundedQuantity\" >= 0 AND \"ReplacedQuantity\" >= 0 AND \"RefundedQuantity\"::bigint + \"ReplacedQuantity\" <= \"PurchasedQuantity\" AND \"PurchasedQuantity\" > 0 AND \"UnitPriceCents\" > 0 AND \"RefundedCents\" >= 0 AND \"RefundedCents\" <= \"RefundedQuantity\"::bigint * \"UnitPriceCents\" AND \"Reference\" <> 'primary' AND length(\"Reference\") > 0");
                    table.ForeignKey(
                        name: "FK_OrderLines_Inventory_TenantId_Sku",
                        columns: x => new { x.TenantId, x.Sku },
                        principalTable: "Inventory",
                        principalColumns: new[] { "TenantId", "Sku" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OrderLines_Orders_TenantId_OrderReference",
                        columns: x => new { x.TenantId, x.OrderReference },
                        principalTable: "Orders",
                        principalColumns: new[] { "TenantId", "Reference" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Order_Remedy",
                table: "Orders",
                sql: "\"RefundedQuantity\" >= 0 AND \"ReplacedQuantity\" >= 0 AND \"RefundedQuantity\"::bigint + \"ReplacedQuantity\" <= \"PurchasedQuantity\" AND \"PurchasedQuantity\" > 0 AND \"UnitPriceCents\" > 0 AND \"RefundedCents\" >= 0 AND \"RefundedCents\" <= \"RefundedQuantity\"::bigint * \"UnitPriceCents\" AND \"Revision\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Operation_Remedy",
                table: "Operations",
                sql: "(\"Kind\" = 'replacement' AND \"Status\" IN ('created', 'dispatched') AND \"AmountCents\" >= 0) OR (\"Kind\" = 'refund' AND \"Status\" = 'refunded' AND \"AmountCents\" > 0)");

            migrationBuilder.CreateIndex(
                name: "IX_OrderLines_TenantId_Sku",
                table: "OrderLines",
                columns: new[] { "TenantId", "Sku" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Order_Remedy",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Operation_Remedy",
                table: "Operations");

            migrationBuilder.DropColumn(
                name: "RefundedCents",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "RefundedQuantity",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "AmountCents",
                table: "Operations");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Operations");

            migrationBuilder.DropColumn(
                name: "LineReference",
                table: "Operations");
        }
    }
}
