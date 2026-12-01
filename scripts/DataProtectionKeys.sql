IF OBJECT_ID(N'dbo.DataProtectionKeys', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DataProtectionKeys (
        [Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DataProtectionKeys PRIMARY KEY,
        [FriendlyName] NVARCHAR(200) NOT NULL,
        [Xml] NVARCHAR(MAX) NOT NULL
    );
END
