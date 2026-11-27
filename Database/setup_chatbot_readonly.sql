-- =====================================================================
-- PHAN QUYEN CHI DOC (READ-ONLY) CHO KITTYBOT AI MICROSERVICE
-- Chay script nay 1 lan tren SQL Server (SSMS / sqlcmd)
-- =====================================================================

IF NOT EXISTS (SELECT * FROM sys.server_principals WHERE name = 'kittybot_reader')
BEGIN
    CREATE LOGIN [kittybot_reader] WITH PASSWORD = N'KittyBot@ReadOnly2026!', CHECK_POLICY = OFF;
END
GO

USE PhoneStoreDB;
GO

IF NOT EXISTS (SELECT * FROM sys.database_principals WHERE name = 'kittybot_reader')
BEGIN
    CREATE USER [kittybot_reader] FOR LOGIN [kittybot_reader];
END
GO

-- Chi cap quyen doc (SELECT) tren cac bang cong khai
GRANT SELECT ON dbo.Category  TO [kittybot_reader];
GRANT SELECT ON dbo.Brand     TO [kittybot_reader];
GRANT SELECT ON dbo.Promotion TO [kittybot_reader];
GRANT SELECT ON dbo.Review    TO [kittybot_reader];
GRANT SELECT ON dbo.Product   TO [kittybot_reader];

-- Chan tuyet doi cot gia nhap (import_price)
DENY SELECT ON dbo.Product (import_price) TO [kittybot_reader];
GO
