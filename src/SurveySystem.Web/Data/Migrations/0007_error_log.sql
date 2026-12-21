-- 0007: errors the app logged, kept 14 days (D-14), so the owner can see problems without host log access.
CREATE TABLE dbo.ErrorLog (
    ErrorID      BIGINT         IDENTITY(1,1) NOT NULL CONSTRAINT PK_ErrorLog PRIMARY KEY,
    OccurredAt   DATETIME2(0)   NOT NULL CONSTRAINT DF_ErrorLog_At DEFAULT (SYSUTCDATETIME()),
    Fingerprint  CHAR(16)       NOT NULL,
    Category     NVARCHAR(200)  NOT NULL,
    Message      NVARCHAR(1000) NOT NULL,
    Exception    NVARCHAR(2000) NULL,
    TraceId      VARCHAR(32)    NULL,
    Operation    NVARCHAR(200)  NULL,
    AppVersion   VARCHAR(64)    NULL
);
CREATE INDEX IX_ErrorLog_At ON dbo.ErrorLog(OccurredAt) INCLUDE (Fingerprint);
