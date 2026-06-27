-- Исправление ошибки SQL Server: multiple cascade paths / FK_MapShares_User.
-- Выполнять в своей базе MindAI через SSMS/Azure Data Studio, если ошибка уже появилась раньше.

IF OBJECT_ID('MapShares','U') IS NOT NULL
BEGIN
    DECLARE @sql NVARCHAR(MAX) = N'';

    SELECT @sql = @sql + N'ALTER TABLE MapShares DROP CONSTRAINT [' + fk.name + N'];' + CHAR(13)
    FROM sys.foreign_keys fk
    WHERE fk.parent_object_id = OBJECT_ID('MapShares')
      AND fk.referenced_object_id IN (OBJECT_ID('Users'), OBJECT_ID('MindMaps'));

    IF LEN(@sql) > 0 EXEC sp_executesql @sql;
END
GO

IF OBJECT_ID('MapShares','U') IS NULL
BEGIN
    CREATE TABLE MapShares(
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MapId INT NOT NULL,
        UserId INT NOT NULL,
        AccessRole NVARCHAR(20) NOT NULL CHECK (AccessRole IN ('Editor','Viewer')),
        CreatedByUserId INT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_MapShares_Map_User UNIQUE(MapId,UserId)
    );
END
GO

IF COL_LENGTH('MapShares','CreatedByUserId') IS NULL
    ALTER TABLE MapShares ADD CreatedByUserId INT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_MapShares_Map' AND parent_object_id=OBJECT_ID('MapShares'))
    ALTER TABLE MapShares ADD CONSTRAINT FK_MapShares_Map FOREIGN KEY(MapId) REFERENCES MindMaps(Id) ON DELETE NO ACTION;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_MapShares_User' AND parent_object_id=OBJECT_ID('MapShares'))
    ALTER TABLE MapShares ADD CONSTRAINT FK_MapShares_User FOREIGN KEY(UserId) REFERENCES Users(Id) ON DELETE NO ACTION;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_MapShares_CreatedByUser' AND parent_object_id=OBJECT_ID('MapShares'))
    ALTER TABLE MapShares ADD CONSTRAINT FK_MapShares_CreatedByUser FOREIGN KEY(CreatedByUserId) REFERENCES Users(Id) ON DELETE NO ACTION;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_MapShares_UserId' AND object_id=OBJECT_ID('MapShares'))
    CREATE INDEX IX_MapShares_UserId ON MapShares(UserId);
GO
