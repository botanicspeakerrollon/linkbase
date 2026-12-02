using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Linkbase.Data.Migrations
{
    /// <inheritdoc />
    public partial class AttachedFilesInDatabase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "record_id",
                table: "upload_log");

            migrationBuilder.AlterColumn<string>(
                name: "destination",
                table: "upload_log",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<bool>(
                name: "stored_in_database",
                table: "upload_log",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "upload_content",
                columns: table => new
                {
                    upload_id = table.Column<long>(type: "bigint", nullable: false),
                    content = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_upload_content", x => x.upload_id);
                    table.ForeignKey(
                        name: "fk_upload_content_upload_log_upload_id",
                        column: x => x.upload_id,
                        principalTable: "upload_log",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "upload_content");

            migrationBuilder.DropColumn(
                name: "stored_in_database",
                table: "upload_log");

            migrationBuilder.AlterColumn<string>(
                name: "destination",
                table: "upload_log",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "record_id",
                table: "upload_log",
                type: "text",
                nullable: true);
        }
    }
}
