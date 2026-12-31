using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Str.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDayIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_packs_received_at",
                table: "packs",
                column: "received_at");

            migrationBuilder.CreateIndex(
                name: "IX_outbound_bins_read_at",
                table: "outbound_bins",
                column: "read_at");

            migrationBuilder.CreateIndex(
                name: "IX_inbound_bins_read_at",
                table: "inbound_bins",
                column: "read_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_packs_received_at",
                table: "packs");

            migrationBuilder.DropIndex(
                name: "IX_outbound_bins_read_at",
                table: "outbound_bins");

            migrationBuilder.DropIndex(
                name: "IX_inbound_bins_read_at",
                table: "inbound_bins");
        }
    }
}
