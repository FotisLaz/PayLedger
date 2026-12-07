-- Seeds the load-test database. Run it once, after the API has migrated and seeded the demo users, with:
--   sqlcmd -d PayLedgerLoad -v HistoryTransactions=1000000 -i seed.sql
-- Every load account belongs to alice and holds EUR. All money comes from Treasury as opening balances, every
-- transaction has entries that sum to zero, and each balance is set to the sum of its entries at the end, so
-- reconciliation is balanced before the first request.
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME() <> N'PayLedgerLoad'
    THROW 50000, 'seed.sql only runs against the PayLedgerLoad database.', 1;

IF EXISTS (SELECT 1 FROM dbo.Accounts WHERE Name LIKE N'load-%')
    THROW 50001, 'The load-test data is already seeded.', 1;

DECLARE @historyTransactions int = $(HistoryTransactions);
DECLARE @alice uniqueidentifier = (SELECT Id FROM dbo.Users WHERE UserName = N'alice');
DECLARE @treasury uniqueidentifier = (SELECT Id FROM dbo.Accounts WHERE SystemPurpose = 'Treasury' AND Currency = 'EUR');
DECLARE @now datetimeoffset(7) = TODATETIMEOFFSET(SYSUTCDATETIME(), 0);
DECLARE @opened datetimeoffset(7) = DATEADD(day, -366, @now);
DECLARE @systemOverdraft bigint = 100000000000;

IF @alice IS NULL OR @treasury IS NULL
    THROW 50002, 'Start the API with SeedDemoData first, so alice and the EUR treasury exist.', 1;

BEGIN TRANSACTION;

IF NOT EXISTS (SELECT 1 FROM dbo.Accounts WHERE SystemPurpose = 'ProviderSettlement' AND Currency = 'EUR')
    INSERT dbo.Accounts (Id, OwnerId, SystemPurpose, Name, Currency, Balance, OverdraftLimit, CreatedAt)
    VALUES (NEWID(), NULL, 'ProviderSettlement', N'Provider settlement EUR', 'EUR', 0, @systemOverdraft, @opened);

DECLARE @settlement uniqueidentifier = (SELECT Id FROM dbo.Accounts WHERE SystemPurpose = 'ProviderSettlement' AND Currency = 'EUR');

CREATE TABLE #accounts (Id uniqueidentifier NOT NULL, Kind varchar(10) NOT NULL, Idx int NOT NULL, Opening bigint NOT NULL);

WITH n AS (SELECT TOP (200) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS i FROM sys.all_objects)
INSERT #accounts (Id, Kind, Idx, Opening)
SELECT NEWID(), 'spread', i, 100000000 FROM n                -- 1,000,000.00 each
UNION ALL SELECT NEWID(), 'hot', 0, 1000000000                -- 10,000,000.00
UNION ALL SELECT NEWID(), 'sink', i, 0 FROM n WHERE i < 50
UNION ALL SELECT NEWID(), 'history', i, 100000000 FROM n WHERE i < 20;

INSERT dbo.Accounts (Id, OwnerId, SystemPurpose, Name, Currency, Balance, OverdraftLimit, CreatedAt)
SELECT Id,
       @alice,
       NULL,
       CASE Kind
           WHEN 'spread' THEN CONCAT(N'load-spread-', FORMAT(Idx, '000'))
           WHEN 'hot' THEN N'load-hot'
           WHEN 'sink' THEN CONCAT(N'load-sink-', FORMAT(Idx, '00'))
           ELSE CONCAT(N'load-history-', FORMAT(Idx, '00'))
       END,
       'EUR', 0, 0, @opened
FROM #accounts;

CREATE TABLE #opening (TransactionId uniqueidentifier NOT NULL, AccountId uniqueidentifier NOT NULL, Amount bigint NOT NULL);
INSERT #opening (TransactionId, AccountId, Amount)
SELECT NEWID(), Id, Opening FROM #accounts WHERE Opening > 0;

INSERT dbo.LedgerTransactions (Id, Type, CreatedAt)
SELECT TransactionId, 'OpeningBalance', @opened FROM #opening;

INSERT dbo.LedgerEntries (Id, TransactionId, AccountId, Amount, Currency, CreatedAt)
SELECT NEWID(), TransactionId, AccountId, Amount, 'EUR', @opened FROM #opening
UNION ALL
SELECT NEWID(), TransactionId, @treasury, -Amount, 'EUR', @opened FROM #opening;

-- History: about 90% transfers between two different history accounts and about 10% deposits from the provider
-- settlement account, at random times in the last 365 days, with random amounts from 0.01 to 1,000.00.
CREATE TABLE #history (
    TransactionId uniqueidentifier NOT NULL,
    Type varchar(32) NOT NULL,
    DebitIdx int NULL,
    CreditIdx int NOT NULL,
    Amount bigint NOT NULL,
    CreatedAt datetimeoffset(7) NOT NULL);

WITH n AS (
    SELECT TOP (@historyTransactions) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i
    FROM sys.all_objects a CROSS JOIN sys.all_objects b CROSS JOIN sys.all_objects c),
r AS (
    SELECT ABS(CHECKSUM(NEWID())) % 100 AS kind,
           ABS(CHECKSUM(NEWID())) % 20 AS a,
           1 + ABS(CHECKSUM(NEWID())) % 19 AS step,
           1 + ABS(CHECKSUM(NEWID())) % 100000 AS amount,
           ABS(CHECKSUM(NEWID())) % 31536000 AS seconds,
           ABS(CHECKSUM(NEWID())) % 1000 AS ms
    FROM n)
INSERT #history (TransactionId, Type, DebitIdx, CreditIdx, Amount, CreatedAt)
SELECT NEWID(),
       CASE WHEN kind < 10 THEN 'Deposit' ELSE 'Transfer' END,
       CASE WHEN kind < 10 THEN NULL ELSE a END,
       CASE WHEN kind < 10 THEN a ELSE (a + step) % 20 END,
       amount,
       DATEADD(millisecond, -ms, DATEADD(second, -seconds, @now))
FROM r;

INSERT dbo.LedgerTransactions (Id, Type, CreatedAt)
SELECT TransactionId, Type, CreatedAt FROM #history ORDER BY TransactionId;

INSERT dbo.LedgerEntries (Id, TransactionId, AccountId, Amount, Currency, CreatedAt)
SELECT NEWID(), e.TransactionId, e.AccountId, e.Amount, 'EUR', e.CreatedAt
FROM (
    SELECT h.TransactionId, COALESCE(d.Id, @settlement) AS AccountId, -h.Amount AS Amount, h.CreatedAt
    FROM #history h
    LEFT JOIN #accounts d ON d.Kind = 'history' AND d.Idx = h.DebitIdx
    UNION ALL
    SELECT h.TransactionId, c.Id, h.Amount, h.CreatedAt
    FROM #history h
    JOIN #accounts c ON c.Kind = 'history' AND c.Idx = h.CreditIdx
) e
ORDER BY e.AccountId, e.CreatedAt;

UPDATE a
SET Balance = s.Total
FROM dbo.Accounts a
JOIN (SELECT AccountId, SUM(Amount) AS Total FROM dbo.LedgerEntries GROUP BY AccountId) s ON s.AccountId = a.Id
WHERE a.Balance <> s.Total;

COMMIT TRANSACTION;

UPDATE STATISTICS dbo.Accounts WITH FULLSCAN;
UPDATE STATISTICS dbo.LedgerTransactions WITH FULLSCAN;
UPDATE STATISTICS dbo.LedgerEntries WITH FULLSCAN;

SELECT
    (SELECT COUNT_BIG(*) FROM dbo.Accounts) AS Accounts,
    (SELECT COUNT_BIG(*) FROM dbo.LedgerTransactions) AS LedgerTransactions,
    (SELECT COUNT_BIG(*) FROM dbo.LedgerEntries) AS LedgerEntries,
    (SELECT COUNT_BIG(*) FROM dbo.LedgerEntries e JOIN #accounts a ON a.Id = e.AccountId WHERE a.Kind = 'history') AS HistoryAccountEntries,
    (SELECT SUM(Amount) FROM dbo.LedgerEntries) AS SumOfAllEntries;
