-- Account holders confirm they are 13 or older and accept the terms (D-18). Nullable: accounts created before
-- this release accepted the earlier wording when they signed up.
ALTER TABLE dbo.Accounts ADD TermsVersion VARCHAR(16) NULL, TermsAcceptedAt DATETIME2(0) NULL;
