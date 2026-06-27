-- Исправление/добавление живых курсоров для совместной работы MindAI.
-- Выполнить в SQL Server/Azure SQL, если база уже была создана раньше.

IF OBJECT_ID('MapPresence','U') IS NULL
CREATE TABLE MapPresence(
 MapId INT NOT NULL,
 UserId INT NOT NULL,
 X FLOAT NULL,
 Y FLOAT NULL,
 NodeId NVARCHAR(80) NULL,
 Action NVARCHAR(80) NULL,
 UpdatedAt DATETIME2 NOT NULL,
 CONSTRAINT PK_MapPresence PRIMARY KEY(MapId,UserId),
 CONSTRAINT FK_MapPresence_Map FOREIGN KEY(MapId) REFERENCES MindMaps(Id) ON DELETE NO ACTION,
 CONSTRAINT FK_MapPresence_User FOREIGN KEY(UserId) REFERENCES Users(Id) ON DELETE NO ACTION
);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_MapPresence_Map_UpdatedAt' AND object_id=OBJECT_ID('MapPresence'))
    CREATE INDEX IX_MapPresence_Map_UpdatedAt ON MapPresence(MapId,UpdatedAt);
