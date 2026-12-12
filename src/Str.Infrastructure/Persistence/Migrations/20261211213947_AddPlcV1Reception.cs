using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Str.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlcV1Reception : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "station",
                table: "inbound_bins",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(50)",
                oldMaxLength: 50);

            migrationBuilder.AddColumn<string>(
                name: "request_id",
                table: "inbound_bins",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "unlinked_weights",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    station = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    net_weight_kg = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    weighed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    source_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    read_request_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    linked_inbound_bin_id = table.Column<long>(type: "bigint", nullable: true),
                    linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_unlinked_weights", x => x.id);
                    table.ForeignKey(
                        name: "FK_unlinked_weights_inbound_bins_linked_inbound_bin_id",
                        column: x => x.linked_inbound_bin_id,
                        principalTable: "inbound_bins",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_inbound_bins_station_request_id",
                table: "inbound_bins",
                columns: new[] { "station", "request_id" },
                unique: true,
                filter: "request_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_unlinked_weights_linked_at",
                table: "unlinked_weights",
                column: "linked_at");

            migrationBuilder.CreateIndex(
                name: "IX_unlinked_weights_linked_inbound_bin_id",
                table: "unlinked_weights",
                column: "linked_inbound_bin_id");

            migrationBuilder.CreateIndex(
                name: "IX_unlinked_weights_source_key",
                table: "unlinked_weights",
                column: "source_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_unlinked_weights_station_read_request_id",
                table: "unlinked_weights",
                columns: new[] { "station", "read_request_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "unlinked_weights");

            migrationBuilder.DropIndex(
                name: "IX_inbound_bins_station_request_id",
                table: "inbound_bins");

            migrationBuilder.DropColumn(
                name: "request_id",
                table: "inbound_bins");

            migrationBuilder.AlterColumn<string>(
                name: "station",
                table: "inbound_bins",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64);
        }
    }
}
