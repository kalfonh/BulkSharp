using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BulkSharp.Data.EntityFramework.Migrations
{
    /// <inheritdoc />
    internal partial class AddOperationEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "NotificationOptionsJson",
                table: "BulkOperations",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BulkOperationEvents",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Type = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Severity = table.Column<int>(type: "int", nullable: false),
                    Message = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BulkOperationEvents", x => x.Sequence);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BulkOperationEvents_OperationId_Sequence",
                table: "BulkOperationEvents",
                columns: new[] { "OperationId", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_BulkOperationEvents_Timestamp",
                table: "BulkOperationEvents",
                column: "Timestamp");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BulkOperationEvents");

            migrationBuilder.DropColumn(
                name: "NotificationOptionsJson",
                table: "BulkOperations");
        }
    }
}
