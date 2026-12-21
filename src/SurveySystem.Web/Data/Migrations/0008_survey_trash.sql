-- 0008: deleting a survey moves it to a 7-day trash (D-19). The retention job purges it afterwards.
ALTER TABLE dbo.Surveys ADD DeletedAt DATETIME2(0) NULL;
GO
CREATE INDEX IX_Surveys_Deleted ON dbo.Surveys(DeletedAt) WHERE DeletedAt IS NOT NULL;
