using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Str.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddServiceRunsAndInboxActivityIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "service_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    stopped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_service_runs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_inbox_messages_source_received_at",
                table: "inbox_messages",
                columns: new[] { "source", "received_at" });

            migrationBuilder.CreateIndex(
                name: "IX_service_runs_started_at",
                table: "service_runs",
                column: "started_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "service_runs");

            migrationBuilder.DropIndex(
                name: "IX_inbox_messages_source_received_at",
                table: "inbox_messages");
        }
    }
}
