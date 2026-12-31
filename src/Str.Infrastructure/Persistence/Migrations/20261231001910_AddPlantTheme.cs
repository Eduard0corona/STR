using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Str.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlantTheme : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "plant_theme",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    theme = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    changed_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plant_theme", x => x.id);
                    table.CheckConstraint("CK_plant_theme_only_row", "id = 1");
                });

            migrationBuilder.InsertData(
                table: "plant_theme",
                columns: new[] { "id", "changed_at", "changed_by", "theme" },
                values: new object[] { 1, null, null, "petroleo" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plant_theme");
        }
    }
}
