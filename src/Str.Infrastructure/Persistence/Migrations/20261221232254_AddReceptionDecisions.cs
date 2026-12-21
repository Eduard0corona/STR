using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Str.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReceptionDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reception_decisions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    station = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    read_request_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    released = table.Column<bool>(type: "boolean", nullable: false),
                    @operator = table.Column<string>(name: "operator", type: "character varying(100)", maxLength: 100, nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    source_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    inbound_bin_id = table.Column<long>(type: "bigint", nullable: true),
                    applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reception_decisions", x => x.id);
                    table.ForeignKey(
                        name: "FK_reception_decisions_inbound_bins_inbound_bin_id",
                        column: x => x.inbound_bin_id,
                        principalTable: "inbound_bins",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_reception_decisions_inbound_bin_id",
                table: "reception_decisions",
                column: "inbound_bin_id");

            migrationBuilder.CreateIndex(
                name: "IX_reception_decisions_source_key",
                table: "reception_decisions",
                column: "source_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_reception_decisions_station_read_request_id",
                table: "reception_decisions",
                columns: new[] { "station", "read_request_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reception_decisions");
        }
    }
}
