-- Development-only: realistic & edge-case data for design review and load tests.
-- Includes long multi-part names, Arabic names with hamza/ta-marbuta variants, a traffic spike, and
-- respondents without skills. Never run in production.
SET NOCOUNT ON; SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;
DECLARE @first TABLE (i INT IDENTITY(0,1), n NVARCHAR(40));
INSERT @first (n) VALUES (N'Ahmed'),(N'Fatimah'),(N'Mohammed'),(N'Sara'),(N'Abdulrahman'),(N'Noura'),(N'أحمد'),(N'فاطمة'),(N'إبراهيم'),(N'آمنة'),(N'Omar'),(N'Lina'),(N'Ali'),(N'Reem'),(N'Khalid'),(N'Maha');
DECLARE @last TABLE (i INT IDENTITY(0,1), n NVARCHAR(80));
INSERT @last (n) VALUES (N'Al-Qahtani'),(N'Al-Ghamdi'),(N'bin Abdullah bin Saleh Al-Otaibi'),(N'Haddad'),(N'Al-Zahrani'),(N'الشهري'),(N'الحربي'),(N'العتيبة'),(N'Smith'),(N'Abdulaziz Mohammed Al-Dosari'),(N'Al-Mutairi'),(N'Khan');
DECLARE @n INT = 0;
WHILE @n < 320
BEGIN
    DECLARE @f NVARCHAR(40) = (SELECT n FROM @first WHERE i = @n % 16);
    DECLARE @l NVARCHAR(80) = (SELECT n FROM @last WHERE i = (@n * 7) % 12);
    -- spike 3 days ago; quieter elsewhere
    DECLARE @daysAgo INT = CASE WHEN @n % 5 = 0 THEN 3 ELSE (@n * 13) % 40 END;
    DECLARE @email NVARCHAR(254) = CONCAT(N'user', @n, N'@example.com');
    INSERT INTO dbo.SurveyResponses (Email, EmailNormalized, FullName, AgeID, GenderID, CountryID, SubmissionToken, ConsentVersion, ConsentAt, Culture, SubmissionDate)
    VALUES (@email, @email, CONCAT(@f, N' ', @l), 2 + (@n % 5), 1 + (@n % 3),
            CASE WHEN @n % 3 = 0 THEN 1 WHEN @n % 7 = 0 THEN 7 ELSE 1 + (@n % 23) END,
            NEWID(), '2026-12', SYSUTCDATETIME(), CASE WHEN @n % 2 = 0 THEN 'ar' ELSE 'en' END,
            DATEADD(MINUTE, -(@n * 37 % 1440), DATEADD(DAY, -@daysAgo, SYSUTCDATETIME())));
    DECLARE @id INT = SCOPE_IDENTITY();
    IF @n % 4 <> 0
        INSERT INTO dbo.ResponseSkills (ResponseID, SkillID)
        SELECT @id, s.SkillID FROM dbo.Skills s WHERE (s.SkillID + @n) % 3 = 0;
    SET @n += 1;
END
