-- 0005: self-service accounts, user-built surveys (versioned JSON definitions), normalized answers.
-- Deleting an account cascades to its surveys, their versions, responses and answers.

CREATE TABLE dbo.Accounts (
    AccountID           INT              IDENTITY(1,1) NOT NULL CONSTRAINT PK_Accounts PRIMARY KEY,
    Email               NVARCHAR(254)    NOT NULL,
    EmailNormalized     NVARCHAR(254)    NOT NULL,
    DisplayName         NVARCHAR(80)     NOT NULL,
    PasswordHash        NVARCHAR(512)    NOT NULL,
    SecurityStamp       UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_Accounts_Stamp DEFAULT (NEWID()),
    EmailVerifiedAt     DATETIME2(0)     NULL,
    TwoFactorEnabled    BIT              NOT NULL CONSTRAINT DF_Accounts_2fa DEFAULT (0),
    TotpSecretProtected NVARCHAR(1024)   NULL,
    LastTotpStep        BIGINT           NULL,
    FailedAccessCount   INT              NOT NULL CONSTRAINT DF_Accounts_Failed DEFAULT (0),
    LockoutEndUtc       DATETIME2(0)     NULL,
    IsDisabled          BIT              NOT NULL CONSTRAINT DF_Accounts_Disabled DEFAULT (0),
    Culture             VARCHAR(10)      NOT NULL CONSTRAINT DF_Accounts_Culture DEFAULT ('en'),
    CreatedAt           DATETIME2(0)     NOT NULL CONSTRAINT DF_Accounts_Created DEFAULT (SYSUTCDATETIME()),
    LastLoginAt         DATETIME2(0)     NULL
);
CREATE UNIQUE INDEX UX_Accounts_EmailNormalized ON dbo.Accounts(EmailNormalized);
CREATE INDEX IX_Accounts_Unverified ON dbo.Accounts(CreatedAt) WHERE EmailVerifiedAt IS NULL;

-- Only the SHA-256 of a token is stored; the raw token exists only in the e-mailed link.
CREATE TABLE dbo.AccountTokens (
    TokenHash  BINARY(32)    NOT NULL CONSTRAINT PK_AccountTokens PRIMARY KEY,
    AccountID  INT           NOT NULL CONSTRAINT FK_AccountTokens_Accounts REFERENCES dbo.Accounts(AccountID) ON DELETE CASCADE,
    Purpose    VARCHAR(20)   NOT NULL, -- verify | reset
    CreatedAt  DATETIME2(0)  NOT NULL CONSTRAINT DF_AccountTokens_Created DEFAULT (SYSUTCDATETIME()),
    ExpiresAt  DATETIME2(0)  NOT NULL,
    UsedAt     DATETIME2(0)  NULL
);
CREATE INDEX IX_AccountTokens_Account ON dbo.AccountTokens(AccountID, Purpose, CreatedAt DESC);

CREATE TABLE dbo.Surveys (
    SurveyID         INT              IDENTITY(1,1) NOT NULL CONSTRAINT PK_Surveys PRIMARY KEY,
    PublicId         CHAR(10)         NOT NULL,
    OwnerID          INT              NOT NULL CONSTRAINT FK_Surveys_Accounts REFERENCES dbo.Accounts(AccountID) ON DELETE CASCADE,
    Title            NVARCHAR(200)    NOT NULL,
    Status           TINYINT          NOT NULL CONSTRAINT DF_Surveys_Status DEFAULT (0), -- 0 draft, 1 open, 2 closed, 3 suspended
    DraftJson        NVARCHAR(MAX)    NOT NULL,
    PublishedVersion INT              NULL,
    ResponseCount    INT              NOT NULL CONSTRAINT DF_Surveys_Count DEFAULT (0),
    MaxResponses     INT              NULL,
    CloseAt          DATETIME2(0)     NULL,
    PublicResults    BIT              NOT NULL CONSTRAINT DF_Surveys_PublicResults DEFAULT (0),
    CreatedAt        DATETIME2(0)     NOT NULL CONSTRAINT DF_Surveys_Created DEFAULT (SYSUTCDATETIME()),
    UpdatedAt        DATETIME2(0)     NOT NULL CONSTRAINT DF_Surveys_Updated DEFAULT (SYSUTCDATETIME()),
    LastResponseAt   DATETIME2(0)     NULL,
    RowVer           ROWVERSION       NOT NULL
);
CREATE UNIQUE INDEX UX_Surveys_PublicId ON dbo.Surveys(PublicId);
CREATE INDEX IX_Surveys_Owner ON dbo.Surveys(OwnerID, UpdatedAt DESC);

CREATE TABLE dbo.SurveyVersions (
    SurveyID       INT           NOT NULL CONSTRAINT FK_SurveyVersions_Surveys REFERENCES dbo.Surveys(SurveyID) ON DELETE CASCADE,
    Version        INT           NOT NULL,
    DefinitionJson NVARCHAR(MAX) NOT NULL,
    PublishedAt    DATETIME2(0)  NOT NULL CONSTRAINT DF_SurveyVersions_At DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT PK_SurveyVersions PRIMARY KEY (SurveyID, Version)
);

CREATE TABLE dbo.FormResponses (
    ResponseID      BIGINT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_FormResponses PRIMARY KEY,
    SurveyID        INT              NOT NULL CONSTRAINT FK_FormResponses_Surveys REFERENCES dbo.Surveys(SurveyID) ON DELETE CASCADE,
    Version         INT              NOT NULL,
    SubmissionToken UNIQUEIDENTIFIER NOT NULL,
    DedupKey        BINARY(32)       NULL,     -- salted hash of the browser id or e-mail, per survey
    RespondentEmail NVARCHAR(254)    NULL,     -- only when the survey asks for e-mail
    Culture         VARCHAR(10)      NOT NULL,
    Score           INT              NULL,
    MaxScore        INT              NULL,
    DurationSeconds INT              NULL,
    SubmittedAt     DATETIME2(0)     NOT NULL CONSTRAINT DF_FormResponses_At DEFAULT (SYSUTCDATETIME())
);
CREATE UNIQUE INDEX UX_FormResponses_Token ON dbo.FormResponses(SubmissionToken);
CREATE UNIQUE INDEX UX_FormResponses_Dedup ON dbo.FormResponses(SurveyID, DedupKey) WHERE DedupKey IS NOT NULL;
CREATE INDEX IX_FormResponses_Survey ON dbo.FormResponses(SurveyID, SubmittedAt DESC);

CREATE TABLE dbo.FormAnswers (
    ResponseID  BIGINT         NOT NULL CONSTRAINT FK_FormAnswers_Responses REFERENCES dbo.FormResponses(ResponseID) ON DELETE CASCADE,
    Seq         SMALLINT       NOT NULL,
    SurveyID    INT            NOT NULL,
    QuestionKey VARCHAR(16)    NOT NULL,
    OptionKey   VARCHAR(16)    NULL,
    RowKey      VARCHAR(16)    NULL,
    NumberValue DECIMAL(18,4)  NULL,
    TextValue   NVARCHAR(2000) NULL,
    CONSTRAINT PK_FormAnswers PRIMARY KEY (ResponseID, Seq)
);
CREATE INDEX IX_FormAnswers_Question ON dbo.FormAnswers(SurveyID, QuestionKey) INCLUDE (OptionKey, RowKey, NumberValue, ResponseID);

CREATE TABLE dbo.SurveyReports (
    ReportID   INT            IDENTITY(1,1) NOT NULL CONSTRAINT PK_SurveyReports PRIMARY KEY,
    SurveyID   INT            NOT NULL CONSTRAINT FK_SurveyReports_Surveys REFERENCES dbo.Surveys(SurveyID) ON DELETE CASCADE,
    Reason     VARCHAR(30)    NOT NULL,
    Details    NVARCHAR(1000) NULL,
    CreatedAt  DATETIME2(0)   NOT NULL CONSTRAINT DF_SurveyReports_At DEFAULT (SYSUTCDATETIME()),
    ResolvedAt DATETIME2(0)   NULL
);
CREATE INDEX IX_SurveyReports_Open ON dbo.SurveyReports(CreatedAt DESC) WHERE ResolvedAt IS NULL;
