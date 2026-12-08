using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Linkbase.Data.Migrations
{
    /// <inheritdoc />
    public partial class CountChangesInChangeSet : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "change_count",
                table: "change_set",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Change sets already there are counted here. The migration runs as the owner, so it sees every change.
            migrationBuilder.Sql("""
                UPDATE change_set s SET change_count = c.n
                FROM (SELECT change_set_id, count(*)::int AS n FROM change GROUP BY change_set_id) c
                WHERE c.change_set_id = s.id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "change_count",
                table: "change_set");
        }
    }
}
