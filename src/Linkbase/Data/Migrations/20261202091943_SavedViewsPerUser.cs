using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Linkbase.Data.Migrations
{
    /// <inheritdoc />
    public partial class SavedViewsPerUser : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_saved_view_app_user_user_id",
                table: "saved_view");

            migrationBuilder.AlterColumn<string>(
                name: "user_id",
                table: "saved_view",
                type: "text",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint");

            // Until now every view was the one owner's. They go to the shared list, which is what a deployment with no sign-in uses.
            migrationBuilder.Sql("UPDATE saved_view SET user_id = ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Views are the one owner's again. Names can clash once they are, so those of other people are dropped.
            migrationBuilder.Sql("DELETE FROM saved_view WHERE user_id <> ''");
            migrationBuilder.Sql("UPDATE saved_view SET user_id = '1'");

            migrationBuilder.AlterColumn<long>(
                name: "user_id",
                table: "saved_view",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddForeignKey(
                name: "fk_saved_view_app_user_user_id",
                table: "saved_view",
                column: "user_id",
                principalTable: "app_user",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
