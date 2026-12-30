-- Set when an unconfirmed address is registered again with a different password. Whoever proves they own the
-- mailbox then chooses the password, so nobody can prepare an account for somebody else.
ALTER TABLE dbo.Accounts ADD PasswordContested BIT NOT NULL CONSTRAINT DF_Accounts_PasswordContested DEFAULT 0;
