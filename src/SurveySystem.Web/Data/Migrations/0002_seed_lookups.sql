INSERT INTO dbo.Ages (AgeID, AgeRange, AgeRangeAr, SortOrder, IsMinor) VALUES
 (1, N'Under 18', N'أقل من 18', 1, 1),
 (2, N'18–24',    N'18–24',     2, 0),
 (3, N'25–34',    N'25–34',     3, 0),
 (4, N'35–44',    N'35–44',     4, 0),
 (5, N'45–54',    N'45–54',     5, 0),
 (6, N'55 or older', N'55 فأكثر', 6, 0);

INSERT INTO dbo.Genders (GenderID, GenderName, GenderNameAr, SortOrder) VALUES
 (1, N'Male', N'ذكر', 1),
 (2, N'Female', N'أنثى', 2),
 (3, N'Prefer not to say', N'أفضّل عدم الإفصاح', 3);

INSERT INTO dbo.Countries (CountryID, IsoCode, CountryName, CountryNameAr, SortOrder) VALUES
 (1,  'SA', N'Saudi Arabia', N'السعودية', 1),
 (2,  'AE', N'United Arab Emirates', N'الإمارات', 2),
 (3,  'KW', N'Kuwait', N'الكويت', 3),
 (4,  'QA', N'Qatar', N'قطر', 4),
 (5,  'BH', N'Bahrain', N'البحرين', 5),
 (6,  'OM', N'Oman', N'عُمان', 6),
 (7,  'YE', N'Yemen', N'اليمن', 7),
 (8,  'EG', N'Egypt', N'مصر', 8),
 (9,  'JO', N'Jordan', N'الأردن', 9),
 (10, 'LB', N'Lebanon', N'لبنان', 10),
 (11, 'SY', N'Syria', N'سوريا', 11),
 (12, 'IQ', N'Iraq', N'العراق', 12),
 (13, 'PS', N'Palestine', N'فلسطين', 13),
 (14, 'SD', N'Sudan', N'السودان', 14),
 (15, 'LY', N'Libya', N'ليبيا', 15),
 (16, 'TN', N'Tunisia', N'تونس', 16),
 (17, 'DZ', N'Algeria', N'الجزائر', 17),
 (18, 'MA', N'Morocco', N'المغرب', 18),
 (19, 'TR', N'Türkiye', N'تركيا', 19),
 (20, 'PK', N'Pakistan', N'باكستان', 20),
 (21, 'IN', N'India', N'الهند', 21),
 (22, 'GB', N'United Kingdom', N'المملكة المتحدة', 22),
 (23, 'US', N'United States', N'الولايات المتحدة', 23),
 (99, NULL, N'Other', N'أخرى', 99);

INSERT INTO dbo.Skills (SkillID, SkillName, SkillNameAr, SortOrder) VALUES
 (1, N'Programming', N'البرمجة', 1),
 (2, N'Web design', N'تصميم الويب', 2),
 (3, N'Databases', N'قواعد البيانات', 3),
 (4, N'Data analysis', N'تحليل البيانات', 4),
 (5, N'Networking', N'الشبكات', 5),
 (6, N'Cybersecurity', N'الأمن السيبراني', 6),
 (7, N'Project management', N'إدارة المشاريع', 7),
 (8, N'Graphic design', N'التصميم الجرافيكي', 8);
