using Fiscal.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fiscal.Persistence.Migrations
{
    /// <summary>
    /// NT 2026.005: tipo de regime de apuração do IBS/CBS do emitente
    /// (Emit/tpRegimeIBSCBS): 1 Simples com opção pelo regime regular ·
    /// 2 Regime Normal com opção pendente pelo Simples sem regime regular ·
    /// 3 idem CRT 2 · 4 Regime Normal com opção pendente pelo Simples e
    /// regime regular.
    /// </summary>
    [DbContext(typeof(FiscalDbContext))]
    [Migration("20261211000000_TipoRegimeIbsCbs")]
    public partial class TipoRegimeIbsCbs : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "tp_regime_ibscbs",
                table: "tenants",
                type: "smallint",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "tp_regime_ibscbs",
                table: "tenants");
        }
    }
}
