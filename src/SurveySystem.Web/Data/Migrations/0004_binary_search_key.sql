-- Found by load testing at 131k rows: an accent-insensitive (Arabic_100_CI_AI) LIKE '%term%' costs ~0.9 s of
-- SQL CPU per search; the same LIKE in a binary collation on a pre-folded key costs ~35 ms.
-- SearchKey is folded once, at write time: lower case, Latin accents removed, Arabic harakat (U+064B–U+0652,
-- U+0670) and tatweel removed, alef/teh-marbuta/alef-maksura variants unified. InputRules.SearchKey() folds
-- the typed term the same way, so the comparison can be binary (exact, fast) and still tolerant.
ALTER TABLE dbo.SurveyResponses ADD SearchKey AS CAST(TRANSLATE(LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(FullName COLLATE Latin1_General_100_BIN2, N'أ', N'ا'), N'إ', N'ا'), N'آ', N'ا'), N'ة', N'ه'), N'ى', N'ي'), N'ـ', N''), N'ً', N''), N'ٌ', N''), N'ٍ', N''), N'َ', N''), N'ُ', N''), N'ِ', N''), N'ّ', N''), N'ْ', N''), N'ٰ', N'')), N'àáâãäåçèéêëìíîïñòóôõöùúûüýÿ', N'aaaaaaceeeeiiiinooooouuuuyy') AS NVARCHAR(100)) PERSISTED;
GO
CREATE INDEX IX_SurveyResponses_SubmissionDate
    ON dbo.SurveyResponses(SubmissionDate DESC, ResponseID DESC)
    INCLUDE (SearchKey, EmailNormalized)
    WITH (DROP_EXISTING = ON);
