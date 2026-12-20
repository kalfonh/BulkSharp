-- BulkSharp.Data.EntityFramework: upgrade a 0.1.0 schema to 0.2.0 (SQL Server).
--
-- Safe to run more than once: each change is skipped when it already exists. Works whether
-- the 0.1.0 schema was created by EnsureCreated (no migration history) or by an earlier
-- script. It also records both shipped migrations in [__EFMigrationsHistory], creating that
-- table if needed, so MigrateBulkSharpDatabaseAsync and 'dotnet ef database update' treat the
-- database as current afterwards.
--
-- Run against the database that holds the BulkSharp tables, with the same default schema
-- the tables were created under (normally dbo). The changes are additive: no data is
-- rewritten, and the new column is nullable.

SET QUOTED_IDENTIFIER ON;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'BulkOperations', N'U') IS NULL
    THROW 50000, 'BulkOperations not found. This script upgrades an existing 0.1.0 schema; use bulksharp-schema.sql for a new database.', 1;

-- 1. Per-operation notification settings, added in 0.2.0.
IF COL_LENGTH(N'BulkOperations', N'NotificationOptionsJson') IS NULL
    ALTER TABLE [BulkOperations] ADD [NotificationOptionsJson] nvarchar(max) NULL;

-- 2. Durable operation event feed, added in 0.2.0. Sequence is an identity column so every
--    instance of a scaled-out service shares one ordering.
IF OBJECT_ID(N'BulkOperationEvents', N'U') IS NULL
BEGIN
    CREATE TABLE [BulkOperationEvents] (
        [Sequence] bigint NOT NULL IDENTITY,
        [OperationId] uniqueidentifier NOT NULL,
        [OperationName] nvarchar(200) NOT NULL,
        [Type] nvarchar(50) NOT NULL,
        [Severity] int NOT NULL,
        [Message] nvarchar(2000) NOT NULL,
        [Timestamp] datetime2 NOT NULL,
        CONSTRAINT [PK_BulkOperationEvents] PRIMARY KEY ([Sequence])
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BulkOperationEvents_OperationId_Sequence' AND object_id = OBJECT_ID(N'BulkOperationEvents'))
    CREATE INDEX [IX_BulkOperationEvents_OperationId_Sequence] ON [BulkOperationEvents] ([OperationId], [Sequence]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BulkOperationEvents_Timestamp' AND object_id = OBJECT_ID(N'BulkOperationEvents'))
    CREATE INDEX [IX_BulkOperationEvents_Timestamp] ON [BulkOperationEvents] ([Timestamp]);

-- 3. Migration history, so EF Core migrations take over from here.
IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;

IF NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20260318000000_InitialCreate')
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES (N'20260318000000_InitialCreate', N'8.0.0');

IF NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20260809000000_AddOperationEvents')
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES (N'20260809000000_AddOperationEvents', N'8.0.0');

COMMIT TRANSACTION;
GO
