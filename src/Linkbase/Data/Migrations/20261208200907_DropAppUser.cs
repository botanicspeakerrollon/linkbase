using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Linkbase.Data.Migrations
{
    // Every record, import batch and justification pointed at the one app_user row, so the column said nothing. A person is
    // known by their signed-in id where it matters (saved views, watches, keys, who made a change or ran an import).
    /// <inheritdoc />
    public partial class DropAppUser : Migration
    {
        // graph_nodes reads node.user_id, so it is made again around the change. A new view starts as its owner's, so where row
        // security is on it is made the viewer's again here, and model migrate grants it back to the app's role.
        private const string KeepViewerSecurity = """
            DO $$
            BEGIN
              IF (SELECT relrowsecurity FROM pg_class WHERE oid = 'public.node'::regclass) THEN
                ALTER VIEW graph_nodes SET (security_invoker = true);
              END IF;
            END $$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP VIEW graph_nodes;");

            migrationBuilder.DropForeignKey(
                name: "fk_import_batch_app_user_user_id",
                table: "import_batch");

            migrationBuilder.DropForeignKey(
                name: "fk_justification_app_user_user_id",
                table: "justification");

            migrationBuilder.DropForeignKey(
                name: "fk_node_app_user_user_id",
                table: "node");

            migrationBuilder.DropTable(
                name: "app_user");

            migrationBuilder.DropIndex(
                name: "ix_node_user_id",
                table: "node");

            migrationBuilder.DropIndex(
                name: "ix_justification_user_id",
                table: "justification");

            migrationBuilder.DropIndex(
                name: "ix_import_batch_user_id",
                table: "import_batch");

            migrationBuilder.DropColumn(
                name: "user_id",
                table: "node");

            migrationBuilder.DropColumn(
                name: "user_id",
                table: "justification");

            migrationBuilder.DropColumn(
                name: "user_id",
                table: "import_batch");

            // What graph queries read. They name each column, so nothing added to a table reaches them by itself.
            migrationBuilder.Sql("""
                CREATE VIEW graph_nodes AS
                    SELECT id AS node_id, type AS label, name, props, search_text FROM node;
                """);
            migrationBuilder.Sql(KeepViewerSecurity);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP VIEW graph_nodes;");

            migrationBuilder.CreateTable(
                name: "app_user",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    display_name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_app_user", x => x.id);
                });

            // The one owner every row points at, as the first migration made it.
            migrationBuilder.Sql("INSERT INTO app_user (display_name) VALUES ('Me');");

            migrationBuilder.AddColumn<long>(
                name: "user_id",
                table: "node",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<long>(
                name: "user_id",
                table: "justification",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<long>(
                name: "user_id",
                table: "import_batch",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.CreateIndex(
                name: "ix_node_user_id",
                table: "node",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_justification_user_id",
                table: "justification",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_import_batch_user_id",
                table: "import_batch",
                column: "user_id");

            migrationBuilder.AddForeignKey(
                name: "fk_import_batch_app_user_user_id",
                table: "import_batch",
                column: "user_id",
                principalTable: "app_user",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_justification_app_user_user_id",
                table: "justification",
                column: "user_id",
                principalTable: "app_user",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_node_app_user_user_id",
                table: "node",
                column: "user_id",
                principalTable: "app_user",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE VIEW graph_nodes AS
                    SELECT id AS node_id, user_id, type AS label, name, props, search_text FROM node;
                """);
            migrationBuilder.Sql(KeepViewerSecurity);
        }
    }
}
