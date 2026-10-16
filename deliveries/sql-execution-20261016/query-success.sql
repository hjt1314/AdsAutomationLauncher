USE [EDY_DEV];
GO
SELECT SCHEMA_NAME(schema_id) AS SchemaName, name AS TableName, create_date AS CreatedAt
FROM sys.tables
WHERE name = N'LauncherSqlSelfCheck_20261016_A5D8196F';

SELECT MigrationId, Sha256, ReleaseId, AppliedUtc
FROM dbo.__AdsLauncherMigrations
WHERE MigrationId = N'launcher_sql_selfcheck_20261016_a5d8196f';
