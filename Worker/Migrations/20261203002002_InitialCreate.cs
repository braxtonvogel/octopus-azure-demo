using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Worker.Migrations;

/// <inheritdoc />
public partial class _20261203002002_InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ProcessedMessages",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MessageId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                Body = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                EnqueuedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                ProcessedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProcessedMessages", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ProcessedMessages_MessageId",
            table: "ProcessedMessages",
            column: "MessageId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ProcessedMessages");
    }
}
