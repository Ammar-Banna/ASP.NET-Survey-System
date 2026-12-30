-- Tells "suspended because its owner's account is disabled" (comes back with the account) from "suspended for abuse" (does not).
ALTER TABLE dbo.Surveys ADD SuspendedWithAccount BIT NOT NULL CONSTRAINT DF_Surveys_SuspendedWithAccount DEFAULT 0;
