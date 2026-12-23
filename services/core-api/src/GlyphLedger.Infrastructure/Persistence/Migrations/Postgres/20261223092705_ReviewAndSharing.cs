using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GlyphLedger.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class ReviewAndSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Folders_CreatedByUserId",
                table: "Folders");

            migrationBuilder.DropIndex(
                name: "IX_Folders_Slug",
                table: "Folders");

            migrationBuilder.AddColumn<bool>(
                name: "IsReviewed",
                table: "OcrLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "OriginalText",
                table: "OcrLines",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SearchText",
                table: "OcrLines",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "FieldCorrectionsJson",
                table: "Documents",
                type: "text",
                nullable: false,
                defaultValue: "{}");

            // Rows read before this version were never compared, so their current text is the best original there is.
            migrationBuilder.Sql("""UPDATE "OcrLines" SET "OriginalText" = "Text";""");

            migrationBuilder.CreateTable(
                name: "FolderMembers",
                columns: table => new
                {
                    FolderId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FolderMembers", x => new { x.FolderId, x.UserId });
                    table.ForeignKey(
                        name: "FK_FolderMembers_Folders_FolderId",
                        column: x => x.FolderId,
                        principalTable: "Folders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FolderMembers_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OcrLines_IsReviewed_Confidence",
                table: "OcrLines",
                columns: new[] { "IsReviewed", "Confidence" });

            migrationBuilder.CreateIndex(
                name: "IX_Folders_CreatedByUserId_Slug",
                table: "Folders",
                columns: new[] { "CreatedByUserId", "Slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FolderMembers_UserId",
                table: "FolderMembers",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FolderMembers");

            migrationBuilder.DropIndex(
                name: "IX_OcrLines_IsReviewed_Confidence",
                table: "OcrLines");

            migrationBuilder.DropIndex(
                name: "IX_Folders_CreatedByUserId_Slug",
                table: "Folders");

            migrationBuilder.DropColumn(
                name: "IsReviewed",
                table: "OcrLines");

            migrationBuilder.DropColumn(
                name: "OriginalText",
                table: "OcrLines");

            migrationBuilder.DropColumn(
                name: "SearchText",
                table: "OcrLines");

            migrationBuilder.DropColumn(
                name: "FieldCorrectionsJson",
                table: "Documents");

            migrationBuilder.CreateIndex(
                name: "IX_Folders_CreatedByUserId",
                table: "Folders",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Folders_Slug",
                table: "Folders",
                column: "Slug",
                unique: true);
        }
    }
}
