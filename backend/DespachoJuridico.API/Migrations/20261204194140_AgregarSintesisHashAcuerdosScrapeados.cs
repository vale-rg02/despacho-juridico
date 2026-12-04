using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DespachoJuridico.API.Migrations
{
    /// <inheritdoc />
    public partial class AgregarSintesisHashAcuerdosScrapeados : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AcuerdosScrapeados_ExpedienteId_FechaAcuerdo_Sintesis",
                table: "AcuerdosScrapeados");

            migrationBuilder.AddColumn<string>(
                name: "SintesisHash",
                table: "AcuerdosScrapeados",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Backfill: las filas ya existentes quedarían todas con SintesisHash=""
            // (el valor por default de arriba) si no se corrige aquí -- el md5()
            // nativo de Postgres evita tener que re-leer cada Sintesis desde C#.
            migrationBuilder.Sql(
                """UPDATE "AcuerdosScrapeados" SET "SintesisHash" = md5("Sintesis");""");

            migrationBuilder.CreateIndex(
                name: "IX_AcuerdosScrapeados_ExpedienteId_FechaAcuerdo_SintesisHash",
                table: "AcuerdosScrapeados",
                columns: new[] { "ExpedienteId", "FechaAcuerdo", "SintesisHash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AcuerdosScrapeados_ExpedienteId_FechaAcuerdo_SintesisHash",
                table: "AcuerdosScrapeados");

            migrationBuilder.DropColumn(
                name: "SintesisHash",
                table: "AcuerdosScrapeados");

            migrationBuilder.CreateIndex(
                name: "IX_AcuerdosScrapeados_ExpedienteId_FechaAcuerdo_Sintesis",
                table: "AcuerdosScrapeados",
                columns: new[] { "ExpedienteId", "FechaAcuerdo", "Sintesis" },
                unique: true);
        }
    }
}
