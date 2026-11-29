using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NileShop.Migrations
{
    /// <inheritdoc />
    public partial class ContentManagerMarkup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ContentManagerMarkupPercent",
                table: "StoreSettings",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 40m);

            migrationBuilder.AddColumn<bool>(
                name: "PriceIsContentManagerBase",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContentManagerMarkupPercent",
                table: "StoreSettings");

            migrationBuilder.DropColumn(
                name: "PriceIsContentManagerBase",
                table: "Products");
        }
    }
}
