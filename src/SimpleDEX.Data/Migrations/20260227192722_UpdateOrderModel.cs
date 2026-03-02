using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SimpleDEX.Data.Migrations
{
    /// <inheritdoc />
    public partial class UpdateOrderModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OfferAmount",
                schema: "cardanoindexer",
                table: "OrderBook");

            migrationBuilder.RenameColumn(
                name: "Price",
                schema: "cardanoindexer",
                table: "OrderBook",
                newName: "AskAmount");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "AskAmount",
                schema: "cardanoindexer",
                table: "OrderBook",
                newName: "Price");

            migrationBuilder.AddColumn<decimal>(
                name: "OfferAmount",
                schema: "cardanoindexer",
                table: "OrderBook",
                type: "numeric(20,0)",
                nullable: false,
                defaultValue: 0m);
        }
    }
}
