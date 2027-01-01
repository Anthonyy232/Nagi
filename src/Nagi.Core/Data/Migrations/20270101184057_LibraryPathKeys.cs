using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <inheritdoc />
public partial class _20270101184057_LibraryPathKeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Songs_FilePath",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_FolderId_DirectoryPath",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Folders_Path",
            table: "Folders");

        migrationBuilder.AlterColumn<string>(
            name: "FilePath",
            table: "Songs",
            type: "TEXT",
            maxLength: 1000,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 1000,
            oldCollation: "NOCASE");

        migrationBuilder.AlterColumn<string>(
            name: "DirectoryPath",
            table: "Songs",
            type: "TEXT",
            maxLength: 1000,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 1000,
            oldCollation: "NOCASE");

        migrationBuilder.AlterColumn<string>(
            name: "Path",
            table: "Folders",
            type: "TEXT",
            maxLength: 1000,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 1000,
            oldCollation: "NOCASE");

        migrationBuilder.AddColumn<string>(
            name: "DirectoryPathKey",
            table: "Songs",
            type: "TEXT",
            nullable: false,
            computedColumnSql: "nagi_path_key(DirectoryPath)");

        migrationBuilder.AddColumn<string>(
            name: "FilePathKey",
            table: "Songs",
            type: "TEXT",
            nullable: false,
            computedColumnSql: "nagi_path_key(FilePath)");

        migrationBuilder.AddColumn<string>(
            name: "PathKey",
            table: "Folders",
            type: "TEXT",
            nullable: false,
            computedColumnSql: "nagi_path_key(Path)");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_FilePathKey",
            table: "Songs",
            column: "FilePathKey",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Songs_FolderId_DirectoryPathKey",
            table: "Songs",
            columns: new[] { "FolderId", "DirectoryPathKey" });

        migrationBuilder.CreateIndex(
            name: "IX_Folders_PathKey",
            table: "Folders",
            column: "PathKey",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Songs_FilePathKey",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_FolderId_DirectoryPathKey",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Folders_PathKey",
            table: "Folders");

        migrationBuilder.DropColumn(
            name: "DirectoryPathKey",
            table: "Songs");

        migrationBuilder.DropColumn(
            name: "FilePathKey",
            table: "Songs");

        migrationBuilder.DropColumn(
            name: "PathKey",
            table: "Folders");

        migrationBuilder.AlterColumn<string>(
            name: "FilePath",
            table: "Songs",
            type: "TEXT",
            maxLength: 1000,
            nullable: false,
            collation: "NOCASE",
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 1000);

        migrationBuilder.AlterColumn<string>(
            name: "DirectoryPath",
            table: "Songs",
            type: "TEXT",
            maxLength: 1000,
            nullable: false,
            collation: "NOCASE",
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 1000);

        migrationBuilder.AlterColumn<string>(
            name: "Path",
            table: "Folders",
            type: "TEXT",
            maxLength: 1000,
            nullable: false,
            collation: "NOCASE",
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 1000);

        migrationBuilder.CreateIndex(
            name: "IX_Songs_FilePath",
            table: "Songs",
            column: "FilePath",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Songs_FolderId_DirectoryPath",
            table: "Songs",
            columns: new[] { "FolderId", "DirectoryPath" });

        migrationBuilder.CreateIndex(
            name: "IX_Folders_Path",
            table: "Folders",
            column: "Path",
            unique: true);
    }
}
