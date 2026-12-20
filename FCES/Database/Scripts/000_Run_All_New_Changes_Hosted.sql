/* =====================================================================
   FCES - ALL NEW DATABASE CHANGES - HOSTED DATABASE VERSION (MonsterASP)
   ---------------------------------------------------------------------
   Contains, in order:
     PART 1  001_Add_IsActive_To_Users.sql      -> Users.IsActive (Active / Inactive users)
     PART 2  002_Certificate_Email_Module.sql   -> Certificates columns, ContactDetails.Subject,
                                                  new EmailLog table
     PART 3  Check                              -> lists the new columns / table so you can confirm

   How to run:
     1. Open SQL Server Management Studio, connect to the MonsterASP database server and select the hosted database
     2. File > Open > File... and select this script
     3. Press Execute (F5)
   Safe to run more than once: every change checks first whether it already exists.
   No existing data is deleted or changed (existing users stay Active).
   ===================================================================== */

/* =====================================================================
   PART 1 - Users.IsActive
   ===================================================================== */
/* =====================================================================
   FCES - Admin Dashboard: add Active / Inactive status to Users
   ---------------------------------------------------------------------
   NOT run automatically. Review and get approval before running it on
   the database (CLAUDE.md rule: no database structure change without approval).

   What it does:
     - Adds Users.IsActive (BIT, NOT NULL, default 1).
     - All existing users become Active, so nobody is locked out.
   After running it, the Admin Dashboard shows Active / Inactive user counts
   and the admin can activate / deactivate users. Inactive users cannot log in.
   Safe to run more than once.
   ===================================================================== */
-- (hosted database: no USE statement - select the hosted database in SSMS before running)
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

/* =====================================================================
   PART 2 - Certificate management, certificate generation & email module
   ===================================================================== */
/* =====================================================================
   FCES - Certificate Management, Certificate Generation & Email module
   ---------------------------------------------------------------------
   NOT run automatically. Review and run it on the hosted database in SSMS.
   Safe to run more than once (every change checks whether it already exists).

   Reuses the existing tables and only adds what is missing:

   1. dbo.Certificates  (existing)  + student link, course / certificate name,
                                      validity dates, activation info, template, PDF path
   2. dbo.ContactDetails (existing) + Subject
   3. dbo.EmailLog       (NEW)       one history table for every email the
                                      application sends (certificate activation,
                                      certificate generated, contact replies)

   Certificate status is calculated from the dates (not stored), so it is always correct:
       no dates at all                -> Inactive
       today <  ValidFrom             -> Pending
       ValidFrom <= today <= ValidTo  -> Active
       today >  ValidTo               -> Expired
   Existing certificates without ValidFrom/ValidTo keep using IssueDate + validity years.
   ===================================================================== */
-- (hosted database: no USE statement - select the hosted database in SSMS before running)
GO
SET XACT_ABORT ON;
GO

/* ---------- 0. Keys needed for the foreign keys ---------- */
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Certificates') AND (is_primary_key = 1 OR is_unique = 1)
               AND index_id IN (SELECT ic.index_id FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                                WHERE ic.object_id = OBJECT_ID('dbo.Certificates') AND c.name = 'Id'))
    CREATE UNIQUE INDEX UX_Certificates_Id ON dbo.Certificates (Id);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.ContactDetails') AND (is_primary_key = 1 OR is_unique = 1)
               AND index_id IN (SELECT ic.index_id FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                                WHERE ic.object_id = OBJECT_ID('dbo.ContactDetails') AND c.name = 'Id'))
    CREATE UNIQUE INDEX UX_ContactDetails_Id ON dbo.ContactDetails (Id);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Users') AND (is_primary_key = 1 OR is_unique = 1)
               AND index_id IN (SELECT ic.index_id FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                                WHERE ic.object_id = OBJECT_ID('dbo.Users') AND c.name = 'Id'))
    CREATE UNIQUE INDEX UX_Users_Id ON dbo.Users (Id);
GO

/* ---------- 1. Certificates: new columns ---------- */
IF COL_LENGTH('dbo.Certificates', 'UserId') IS NULL          ALTER TABLE dbo.Certificates ADD UserId INT NULL;
IF COL_LENGTH('dbo.Certificates', 'StudentEmail') IS NULL    ALTER TABLE dbo.Certificates ADD StudentEmail NVARCHAR(300) NULL;
IF COL_LENGTH('dbo.Certificates', 'StudentMobile') IS NULL   ALTER TABLE dbo.Certificates ADD StudentMobile NVARCHAR(30) NULL;
IF COL_LENGTH('dbo.Certificates', 'CourseName') IS NULL      ALTER TABLE dbo.Certificates ADD CourseName NVARCHAR(200) NULL;
IF COL_LENGTH('dbo.Certificates', 'CertificateName') IS NULL ALTER TABLE dbo.Certificates ADD CertificateName NVARCHAR(200) NULL;
IF COL_LENGTH('dbo.Certificates', 'Description') IS NULL     ALTER TABLE dbo.Certificates ADD Description NVARCHAR(1000) NULL;
IF COL_LENGTH('dbo.Certificates', 'ValidFrom') IS NULL       ALTER TABLE dbo.Certificates ADD ValidFrom DATE NULL;
IF COL_LENGTH('dbo.Certificates', 'ValidTo') IS NULL         ALTER TABLE dbo.Certificates ADD ValidTo DATE NULL;
IF COL_LENGTH('dbo.Certificates', 'ActivatedOn') IS NULL     ALTER TABLE dbo.Certificates ADD ActivatedOn DATETIME NULL;
IF COL_LENGTH('dbo.Certificates', 'ActivatedBy') IS NULL     ALTER TABLE dbo.Certificates ADD ActivatedBy NVARCHAR(200) NULL;
IF COL_LENGTH('dbo.Certificates', 'TemplateCode') IS NULL    ALTER TABLE dbo.Certificates ADD TemplateCode VARCHAR(30) NULL;
IF COL_LENGTH('dbo.Certificates', 'PdfPath') IS NULL         ALTER TABLE dbo.Certificates ADD PdfPath NVARCHAR(400) NULL;
IF COL_LENGTH('dbo.Certificates', 'CreatedDate') IS NULL     ALTER TABLE dbo.Certificates ADD CreatedDate DATETIME NULL CONSTRAINT DF_Certificates_CreatedDate DEFAULT (GETDATE());
IF COL_LENGTH('dbo.Certificates', 'CreatedBy') IS NULL       ALTER TABLE dbo.Certificates ADD CreatedBy NVARCHAR(200) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Certificates_Users')
    ALTER TABLE dbo.Certificates WITH CHECK ADD CONSTRAINT FK_Certificates_Users FOREIGN KEY (UserId) REFERENCES dbo.Users (Id);
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Certificates_ValidRange')
    ALTER TABLE dbo.Certificates WITH CHECK ADD CONSTRAINT CK_Certificates_ValidRange
        CHECK (ValidFrom IS NULL OR ValidTo IS NULL OR ValidTo >= ValidFrom);
GO

/* Certificate numbers must be unique. Stop with a clear message if duplicates already exist. */
IF EXISTS (SELECT CertificateNo FROM dbo.Certificates GROUP BY CertificateNo HAVING COUNT(*) > 1)
BEGIN
    SELECT CertificateNo, COUNT(*) AS Duplicates FROM dbo.Certificates GROUP BY CertificateNo HAVING COUNT(*) > 1;
    RAISERROR('Duplicate CertificateNo values exist (listed above). Fix them, then run this script again.', 16, 1);
END
ELSE IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Certificates_CertificateNo' AND object_id = OBJECT_ID('dbo.Certificates'))
    CREATE UNIQUE INDEX UX_Certificates_CertificateNo ON dbo.Certificates (CertificateNo);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Certificates_UserId' AND object_id = OBJECT_ID('dbo.Certificates'))
    CREATE INDEX IX_Certificates_UserId ON dbo.Certificates (UserId);
GO

/* ---------- 2. ContactDetails: subject of the enquiry ---------- */
IF COL_LENGTH('dbo.ContactDetails', 'Subject') IS NULL
    ALTER TABLE dbo.ContactDetails ADD Subject NVARCHAR(200) NULL;
GO

/* ---------- 3. EmailLog: history of every email sent by the application ---------- */
IF OBJECT_ID('dbo.EmailLog', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.EmailLog
    (
        Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_EmailLog PRIMARY KEY,
        EmailType       VARCHAR(40)    NOT NULL,      -- CertificateActivation | CertificateGenerated | ContactReply
        UserId          INT            NULL CONSTRAINT FK_EmailLog_Users          REFERENCES dbo.Users (Id),
        CertificateId   INT            NULL CONSTRAINT FK_EmailLog_Certificates   REFERENCES dbo.Certificates (Id),
        ContactId       INT            NULL CONSTRAINT FK_EmailLog_ContactDetails REFERENCES dbo.ContactDetails (Id),
        SenderEmail     NVARCHAR(300)  NULL,
        RecipientEmail  NVARCHAR(300)  NOT NULL,
        Subject         NVARCHAR(300)  NOT NULL,
        Body            NVARCHAR(MAX)  NOT NULL,      -- the message text written / generated (HTML)
        AttachmentName  NVARCHAR(260)  NULL,
        Status          VARCHAR(20)    NOT NULL CONSTRAINT DF_EmailLog_Status DEFAULT ('Pending')
                                       CONSTRAINT CK_EmailLog_Status CHECK (Status IN ('Pending', 'Sent', 'Failed')),
        ErrorMessage    NVARCHAR(1000) NULL,
        CreatedDate     DATETIME       NOT NULL CONSTRAINT DF_EmailLog_CreatedDate DEFAULT (GETDATE()),
        SentDate        DATETIME       NULL,
        CreatedBy       NVARCHAR(200)  NULL
    );

    CREATE INDEX IX_EmailLog_CertificateId ON dbo.EmailLog (CertificateId);
    CREATE INDEX IX_EmailLog_ContactId     ON dbo.EmailLog (ContactId);
    CREATE INDEX IX_EmailLog_CreatedDate   ON dbo.EmailLog (CreatedDate DESC);
END
GO

PRINT 'Certificate & email module database changes are in place.';
GO

/* ---------------------------------------------------------------------
   To undo (only if needed, and only before real data is stored):
   DROP TABLE dbo.EmailLog;
   ALTER TABLE dbo.ContactDetails DROP COLUMN Subject;
   ALTER TABLE dbo.Certificates DROP CONSTRAINT FK_Certificates_Users, CK_Certificates_ValidRange, DF_Certificates_CreatedDate;
   DROP INDEX UX_Certificates_CertificateNo ON dbo.Certificates;
   DROP INDEX IX_Certificates_UserId ON dbo.Certificates;
   ALTER TABLE dbo.Certificates DROP COLUMN UserId, StudentEmail, StudentMobile, CourseName, CertificateName, Description,
         ValidFrom, ValidTo, ActivatedOn, ActivatedBy, TemplateCode, PdfPath, CreatedDate, CreatedBy;
   --------------------------------------------------------------------- */

/* =====================================================================
   PART 3 - Check: every row below should say OK
   ===================================================================== */
-- (hosted database: no USE statement - select the hosted database in SSMS before running)
GO
SELECT 'Users.IsActive'                 AS [Change], CASE WHEN COL_LENGTH('dbo.Users', 'IsActive') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS [Status]
UNION ALL SELECT 'Certificates.UserId',          CASE WHEN COL_LENGTH('dbo.Certificates', 'UserId') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.StudentEmail',    CASE WHEN COL_LENGTH('dbo.Certificates', 'StudentEmail') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.StudentMobile',   CASE WHEN COL_LENGTH('dbo.Certificates', 'StudentMobile') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.CourseName',      CASE WHEN COL_LENGTH('dbo.Certificates', 'CourseName') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.CertificateName', CASE WHEN COL_LENGTH('dbo.Certificates', 'CertificateName') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.Description',     CASE WHEN COL_LENGTH('dbo.Certificates', 'Description') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.ValidFrom',       CASE WHEN COL_LENGTH('dbo.Certificates', 'ValidFrom') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.ValidTo',         CASE WHEN COL_LENGTH('dbo.Certificates', 'ValidTo') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.ActivatedOn',     CASE WHEN COL_LENGTH('dbo.Certificates', 'ActivatedOn') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.ActivatedBy',     CASE WHEN COL_LENGTH('dbo.Certificates', 'ActivatedBy') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.TemplateCode',    CASE WHEN COL_LENGTH('dbo.Certificates', 'TemplateCode') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.PdfPath',         CASE WHEN COL_LENGTH('dbo.Certificates', 'PdfPath') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.CreatedDate',     CASE WHEN COL_LENGTH('dbo.Certificates', 'CreatedDate') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Certificates.CreatedBy',       CASE WHEN COL_LENGTH('dbo.Certificates', 'CreatedBy') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'Unique CertificateNo',         CASE WHEN EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Certificates_CertificateNo') THEN 'OK' ELSE 'MISSING (duplicate numbers?)' END
UNION ALL SELECT 'ContactDetails.Subject',       CASE WHEN COL_LENGTH('dbo.ContactDetails', 'Subject') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'EmailLog table',               CASE WHEN OBJECT_ID('dbo.EmailLog', 'U') IS NOT NULL THEN 'OK' ELSE 'MISSING' END;
GO
