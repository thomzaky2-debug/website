BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129210041_ContentManagerMarkup'
)
BEGIN
    ALTER TABLE [StoreSettings] ADD [ContentManagerMarkupPercent] decimal(18,2) NOT NULL DEFAULT 40.0;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129210041_ContentManagerMarkup'
)
BEGIN
    ALTER TABLE [Products] ADD [PriceIsContentManagerBase] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129210041_ContentManagerMarkup'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261129210041_ContentManagerMarkup', N'10.0.15');
END;

COMMIT;
GO

