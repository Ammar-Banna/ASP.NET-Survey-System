-- Found by load testing at 131k rows: the admin list/search scanned the clustered index (all columns)
-- and built skills strings for every matching row. The newest-first index now carries the two search
-- columns, so paging and leading-wildcard search scan a narrow, already-ordered index instead.
CREATE INDEX IX_SurveyResponses_SubmissionDate
    ON dbo.SurveyResponses(SubmissionDate DESC, ResponseID DESC)
    INCLUDE (FullNameSearch, EmailNormalized)
    WITH (DROP_EXISTING = ON);
