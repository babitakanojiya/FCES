/* =====================================================================
   FCES - Admin Dashboard: add Active / Inactive status to Users
   ---------------------------------------------------------------------
   NOT run automatically. Review and get approval before running it on
   FCESDataBase (CLAUDE.md rule: no database structure change without approval).

   What it does:
     - Adds Users.IsActive (BIT, NOT NULL, default 1).
     - All existing users become Active, so nobody is locked out.
   After running it, the Admin Dashboard shows Active / Inactive user counts
   and the admin can activate / deactivate users. Inactive users cannot log in.
   Safe to run more than once.
   ===================================================================== */
USE FCESDataBase;
GO

IF COL_LENGTH('dbo.Users', 'IsActive') IS NULL
BEGIN
    ALTER TABLE dbo.Users
        ADD IsActive BIT NOT NULL
            CONSTRAINT DF_Users_IsActive DEFAULT (1);
    PRINT 'Users.IsActive added (all existing users are active).';
END
ELSE
    PRINT 'Users.IsActive already exists - nothing changed.';
GO

/* Optional: speeds up the dashboard counts when the Users table grows */
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Users_IsActive' AND object_id = OBJECT_ID('dbo.Users'))
    CREATE NONCLUSTERED INDEX IX_Users_IsActive ON dbo.Users (IsActive);
GO

/* --- To undo (only if needed) ---
DROP INDEX IX_Users_IsActive ON dbo.Users;
ALTER TABLE dbo.Users DROP CONSTRAINT DF_Users_IsActive;
ALTER TABLE dbo.Users DROP COLUMN IsActive;
*/
