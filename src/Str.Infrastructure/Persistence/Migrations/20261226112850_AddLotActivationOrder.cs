using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Str.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLotActivationOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "lot_activation_order");

            migrationBuilder.AddColumn<long>(
                name: "activation_order",
                table: "lots",
                type: "bigint",
                nullable: true);

            // Los lotes ya activados se numeran con lo único que hay, la hora de activación; los nuevos toman el número
            // de la secuencia al activarse. La secuencia sigue después del mayor, para que ningún lote nuevo quede antes.
            migrationBuilder.Sql("""
                UPDATE lots SET activation_order = s.n
                FROM (SELECT id, row_number() OVER (ORDER BY activated_at, id) AS n FROM lots WHERE activated_at IS NOT NULL) s
                WHERE lots.id = s.id;
                DO $$ BEGIN
                    PERFORM setval('lot_activation_order', COALESCE((SELECT MAX(activation_order) FROM lots), 0) + 1, false);
                END $$;
                """);
            // El setval va en su propio bloque: el script de planta (migrations script --idempotent) envuelve cada
            // sentencia en un bloque PL/pgSQL, donde un SELECT suelto falla («query has no destination for result data»).
            // Con PERFORM dentro de un DO vale ahí y aplicada directo, como en desarrollo (MigrationScriptTests).
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "activation_order",
                table: "lots");

            migrationBuilder.DropSequence(
                name: "lot_activation_order");
        }
    }
}
