using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BulkSharp.Data.EntityFramework.Migrations
{
    /// <inheritdoc />
    internal partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BulkFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OriginalFileName = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    StorageKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StorageProvider = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    UploadedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    UploadedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BulkFiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BulkOperations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    FileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    MetadataJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Source = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TotalRows = table.Column<int>(type: "int", nullable: false),
                    ProcessedRows = table.Column<int>(type: "int", nullable: false),
                    SuccessfulRows = table.Column<int>(type: "int", nullable: false),
                    FailedRows = table.Column<int>(type: "int", nullable: false),
                    RetryCount = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    ErrorMessage = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    FileSize = table.Column<long>(type: "bigint", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BulkOperations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BulkRowRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BulkOperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RowNumber = table.Column<int>(type: "int", nullable: false),
                    RowId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    StepName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    StepIndex = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    ErrorType = table.Column<int>(type: "int", nullable: true),
                    ErrorMessage = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    RowData = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SignalKey = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RetryAttempt = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    RetryFromStepIndex = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BulkRowRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BulkRowRetryHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BulkOperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RowNumber = table.Column<int>(type: "int", nullable: false),
                    StepIndex = table.Column<int>(type: "int", nullable: false),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    ErrorType = table.Column<int>(type: "int", nullable: true),
                    ErrorMessage = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    FailedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowData = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BulkRowRetryHistory", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BulkFiles_IsDeleted",
                table: "BulkFiles",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_BulkFiles_StorageProvider_StorageKey",
                table: "BulkFiles",
                columns: new[] { "StorageProvider", "StorageKey" });

            migrationBuilder.CreateIndex(
                name: "IX_BulkFiles_UploadedAt",
                table: "BulkFiles",
                column: "UploadedAt");

            migrationBuilder.CreateIndex(
                name: "IX_BulkOperations_CreatedAt",
                table: "BulkOperations",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_BulkOperations_CreatedBy",
                table: "BulkOperations",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_BulkOperations_OperationName",
                table: "BulkOperations",
                column: "OperationName");

            migrationBuilder.CreateIndex(
                name: "IX_BulkOperations_Status",
                table: "BulkOperations",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_BulkRowRecords_BulkOperationId",
                table: "BulkRowRecords",
                column: "BulkOperationId");

            migrationBuilder.CreateIndex(
                name: "IX_BulkRowRecords_BulkOperationId_ErrorType",
                table: "BulkRowRecords",
                columns: new[] { "BulkOperationId", "ErrorType" },
                filter: "[ErrorType] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BulkRowRecords_BulkOperationId_RowNumber_StepIndex",
                table: "BulkRowRecords",
                columns: new[] { "BulkOperationId", "RowNumber", "StepIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BulkRowRecords_SignalKey",
                table: "BulkRowRecords",
                column: "SignalKey",
                filter: "[SignalKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BulkRowRecords_State",
                table: "BulkRowRecords",
                column: "State");

            migrationBuilder.CreateIndex(
                name: "IX_BulkRowRetryHistory_BulkOperationId",
                table: "BulkRowRetryHistory",
                column: "BulkOperationId");

            migrationBuilder.CreateIndex(
                name: "IX_BulkRowRetryHistory_BulkOperationId_RowNumber",
                table: "BulkRowRetryHistory",
                columns: new[] { "BulkOperationId", "RowNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_BulkRowRetryHistory_BulkOperationId_RowNumber_StepIndex_Attempt",
                table: "BulkRowRetryHistory",
                columns: new[] { "BulkOperationId", "RowNumber", "StepIndex", "Attempt" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BulkFiles");

            migrationBuilder.DropTable(
                name: "BulkOperations");

            migrationBuilder.DropTable(
                name: "BulkRowRecords");

            migrationBuilder.DropTable(
                name: "BulkRowRetryHistory");
        }
    }
}
