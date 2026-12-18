-- 0001: core schema. Lookups are bilingual; responses are protected by
-- unique constraints that make duplicate submissions impossible at the DB level.

CREATE TABLE dbo.Ages (
    AgeID      INT           NOT NULL CONSTRAINT PK_Ages PRIMARY KEY,
    AgeRange   NVARCHAR(50)  NOT NULL,
    AgeRangeAr NVARCHAR(50)  NOT NULL,
    SortOrder  INT           NOT NULL,
    IsMinor    BIT           NOT NULL CONSTRAINT DF_Ages_IsMinor DEFAULT (0)
);

CREATE TABLE dbo.Genders (
    GenderID     INT          NOT NULL CONSTRAINT PK_Genders PRIMARY KEY,
    GenderName   NVARCHAR(50) NOT NULL,
    GenderNameAr NVARCHAR(50) NOT NULL,
    SortOrder    INT          NOT NULL
);

CREATE TABLE dbo.Countries (
    CountryID     INT           NOT NULL CONSTRAINT PK_Countries PRIMARY KEY,
    IsoCode       CHAR(2)       NULL,
    CountryName   NVARCHAR(100) NOT NULL,
    CountryNameAr NVARCHAR(100) NOT NULL,
    SortOrder     INT           NOT NULL
);

CREATE TABLE dbo.Skills (
    SkillID     INT           NOT NULL CONSTRAINT PK_Skills PRIMARY KEY,
    SkillName   NVARCHAR(100) NOT NULL,
    SkillNameAr NVARCHAR(100) NOT NULL,
    SortOrder   INT           NOT NULL
);

CREATE TABLE dbo.SurveyResponses (
    ResponseID      INT              IDENTITY(1,1) NOT NULL CONSTRAINT PK_SurveyResponses PRIMARY KEY,
    Email           NVARCHAR(254)    NOT NULL,
    EmailNormalized NVARCHAR(254)    NOT NULL,
    FullName        NVARCHAR(100)    COLLATE Arabic_100_CI_AI NOT NULL,
    AgeID           INT              NOT NULL CONSTRAINT FK_Responses_Ages REFERENCES dbo.Ages(AgeID),
    GenderID        INT              NOT NULL CONSTRAINT FK_Responses_Genders REFERENCES dbo.Genders(GenderID),
    CountryID       INT              NOT NULL CONSTRAINT FK_Responses_Countries REFERENCES dbo.Countries(CountryID),
    SubmissionToken UNIQUEIDENTIFIER NOT NULL,
    ConsentVersion  VARCHAR(20)      NOT NULL,
    ConsentAt       DATETIME2(0)     NOT NULL,
    Culture         VARCHAR(10)      NOT NULL CONSTRAINT DF_Responses_Culture DEFAULT ('en'),
    SubmissionDate  DATETIME2(0)     NOT NULL CONSTRAINT DF_Responses_SubmissionDate DEFAULT (SYSUTCDATETIME()),
    UpdatedAt       DATETIME2(0)     NULL,
    RowVer          ROWVERSION       NOT NULL,
    -- Typo/variant-tolerant search key: folds Arabic letter variants (أ إ آ → ا, ة → ه, ى → ي),
    -- strips tatweel, and uses an accent/case-insensitive collation (ignores harakat and Latin accents).
    FullNameSearch AS (CAST(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(FullName,
        N'أ', N'ا'), N'إ', N'ا'), N'آ', N'ا'), N'ة', N'ه'), N'ى', N'ي'), N'ـ', N'') AS NVARCHAR(100))) PERSISTED
);

-- One response per e-mail address: the DB, not the application, picks the single winner of a race.
CREATE UNIQUE INDEX UX_SurveyResponses_EmailNormalized ON dbo.SurveyResponses(EmailNormalized);
-- Idempotency key: a re-posted form (double click, refresh, retry) maps to the same row.
CREATE UNIQUE INDEX UX_SurveyResponses_SubmissionToken ON dbo.SurveyResponses(SubmissionToken);
-- Dashboard: newest-first paging and date-window statistics.
CREATE INDEX IX_SurveyResponses_SubmissionDate ON dbo.SurveyResponses(SubmissionDate DESC, ResponseID DESC);
-- "Top country" statistic and FK lookups.
CREATE INDEX IX_SurveyResponses_CountryID ON dbo.SurveyResponses(CountryID);

CREATE TABLE dbo.ResponseSkills (
    ResponseID INT NOT NULL CONSTRAINT FK_ResponseSkills_Responses REFERENCES dbo.SurveyResponses(ResponseID) ON DELETE CASCADE,
    SkillID    INT NOT NULL CONSTRAINT FK_ResponseSkills_Skills REFERENCES dbo.Skills(SkillID),
    CONSTRAINT PK_ResponseSkills PRIMARY KEY (ResponseID, SkillID)
);
CREATE INDEX IX_ResponseSkills_SkillID ON dbo.ResponseSkills(SkillID);

CREATE TABLE dbo.AdminUsers (
    UserID               INT            IDENTITY(1,1) NOT NULL CONSTRAINT PK_AdminUsers PRIMARY KEY,
    UserName             NVARCHAR(64)   NOT NULL,
    NormalizedUserName   NVARCHAR(64)   NOT NULL,
    PasswordHash         NVARCHAR(512)  NOT NULL,
    SecurityStamp        UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_AdminUsers_Stamp DEFAULT (NEWID()),
    TwoFactorEnabled     BIT            NOT NULL CONSTRAINT DF_AdminUsers_2fa DEFAULT (0),
    TotpSecretProtected  NVARCHAR(1024) NULL,
    LastTotpStep         BIGINT         NULL,
    FailedAccessCount    INT            NOT NULL CONSTRAINT DF_AdminUsers_Failed DEFAULT (0),
    LockoutEndUtc        DATETIME2(0)   NULL,
    CreatedAt            DATETIME2(0)   NOT NULL CONSTRAINT DF_AdminUsers_Created DEFAULT (SYSUTCDATETIME()),
    LastLoginAt          DATETIME2(0)   NULL
);
CREATE UNIQUE INDEX UX_AdminUsers_NormalizedUserName ON dbo.AdminUsers(NormalizedUserName);

-- Transactional outbox: written in the same transaction as the response,
-- drained by a background worker (at-least-once, with retries and a dead state).
CREATE TABLE dbo.OutboxMessages (
    MessageID     BIGINT          IDENTITY(1,1) NOT NULL CONSTRAINT PK_OutboxMessages PRIMARY KEY,
    MessageType   VARCHAR(50)     NOT NULL,
    Payload       NVARCHAR(MAX)   NOT NULL,
    DedupKey      VARCHAR(100)    NOT NULL,
    Status        TINYINT         NOT NULL CONSTRAINT DF_Outbox_Status DEFAULT (0), -- 0 pending, 1 sent, 2 dead
    Attempts      INT             NOT NULL CONSTRAINT DF_Outbox_Attempts DEFAULT (0),
    NextAttemptAt DATETIME2(3)    NOT NULL CONSTRAINT DF_Outbox_Next DEFAULT (SYSUTCDATETIME()),
    LockedUntil   DATETIME2(3)    NULL,
    LastError     NVARCHAR(1000)  NULL,
    CreatedAt     DATETIME2(3)    NOT NULL CONSTRAINT DF_Outbox_Created DEFAULT (SYSUTCDATETIME()),
    ProcessedAt   DATETIME2(3)    NULL
);
CREATE UNIQUE INDEX UX_Outbox_DedupKey ON dbo.OutboxMessages(DedupKey);
CREATE INDEX IX_Outbox_Pending ON dbo.OutboxMessages(NextAttemptAt) INCLUDE (LockedUntil) WHERE Status = 0;
CREATE INDEX IX_Outbox_Status_Processed ON dbo.OutboxMessages(Status, ProcessedAt);

-- Shared ASP.NET Core Data Protection key ring, so every app instance can read
-- cookies/antiforgery tokens issued by any other instance (stateless scale-out).
CREATE TABLE dbo.DataProtectionKeys (
    KeyID        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DataProtectionKeys PRIMARY KEY,
    FriendlyName NVARCHAR(200) NOT NULL,
    Xml          NVARCHAR(MAX) NOT NULL,
    CreatedAt    DATETIME2(0)  NOT NULL CONSTRAINT DF_DPKeys_Created DEFAULT (SYSUTCDATETIME())
);

-- Admin audit trail (no survey-respondent PII is written here).
CREATE TABLE dbo.AuditEvents (
    EventID    BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AuditEvents PRIMARY KEY,
    OccurredAt DATETIME2(0)  NOT NULL CONSTRAINT DF_Audit_At DEFAULT (SYSUTCDATETIME()),
    UserName   NVARCHAR(64)  NULL,
    Action     VARCHAR(50)   NOT NULL,
    TargetID   INT           NULL,
    Detail     NVARCHAR(400) NULL
);
CREATE INDEX IX_AuditEvents_OccurredAt ON dbo.AuditEvents(OccurredAt DESC);
GO

-- Back-compat reporting view (the legacy app read from v_SurveyResults).
-- Skills are aggregated in one set-based query: no N+1 per row.
CREATE VIEW dbo.v_SurveyResults AS
SELECT r.ResponseID, r.FullName, r.Email, g.GenderName AS Gender, a.AgeRange AS Age,
       c.CountryName AS Country, r.SubmissionDate,
       (SELECT STRING_AGG(s.SkillName, ', ') WITHIN GROUP (ORDER BY s.SortOrder)
          FROM dbo.ResponseSkills rs JOIN dbo.Skills s ON s.SkillID = rs.SkillID
         WHERE rs.ResponseID = r.ResponseID) AS Skills
FROM dbo.SurveyResponses r
JOIN dbo.Genders g   ON g.GenderID = r.GenderID
JOIN dbo.Ages a      ON a.AgeID = r.AgeID
JOIN dbo.Countries c ON c.CountryID = r.CountryID;
