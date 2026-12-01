-- Negosuite V2 / MySQL 8. ALL COMPANIES in the explicitly selected database.
-- Uses DOCUMENT TRANSACTION DATE, not CreatedDate. October 1 is retained in full.
-- Includes QT, SO, DR, SI (Charge Invoice), SR (Cash Invoice/POS), PR (Payment
-- Receipt), SRT (Sales Return), their details, journals and workflow links.
-- Inventory movements are views over those documents: do NOT DELETE the views.
-- Purchase/general-journal/independent inventory documents and master data stay.
--
-- 1. Take/verify a backup and stop ALL V1/V2/API/import writers before rehearsal
--    or deletion. Use a dedicated SQL connection with no pending transaction.
-- 2. Select the intended database in your SQL client. Check the name below.
-- 3. Run PREVIEW. Review candidates, stock effects, restored balances, blockers.
-- 4. Run REHEARSE to execute all DML and ROLLBACK. Resolve any failure first.
-- 5. Only then select DELETE and type the confirmation below to COMMIT.
-- Never disable FOREIGN_KEY_CHECKS or drop the application's protection triggers.
-- The script does not reset reference sequences or auto-increment identities.

SET @sales_cleanup_database = 'negosuitedb';
SET @sales_cleanup_cutoff = DATE('2026-10-01');
SET @sales_cleanup_mode = 'PREVIEW'; -- PREVIEW / REHEARSE / DELETE
SET @sales_cleanup_confirmation = ''; -- DELETE SALES ALL COMPANIES

DELIMITER $$
DROP PROCEDURE IF EXISTS MaintenancePurgeSalesAfter$$
CREATE PROCEDURE MaintenancePurgeSalesAfter(
 IN expected_database VARCHAR(64), IN cutoff_date DATE,
 IN run_mode VARCHAR(12), IN confirmation VARCHAR(80)
)
SQL SECURITY INVOKER
main: BEGIN
 DECLARE first_removed_date DATE;
 DECLARE old_safe_updates INT DEFAULT @@SQL_SAFE_UPDATES;
 DECLARE blocker_count INT DEFAULT 0;
 DECLARE EXIT HANDLER FOR SQLEXCEPTION
 BEGIN
  ROLLBACK;
  SET SESSION SQL_SAFE_UPDATES = old_safe_updates;
  RESIGNAL;
 END;

 IF DATABASE() IS NULL OR expected_database IS NULL OR BINARY DATABASE() <> BINARY expected_database THEN
  SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Select the intended database and set sales_cleanup_database explicitly.';
 END IF;
 IF cutoff_date IS NULL OR cutoff_date < '1900-01-01' OR cutoff_date >= '9999-12-31' THEN
  SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Supply a valid cutoff date.';
 END IF;
 IF run_mode IS NULL OR run_mode NOT IN ('PREVIEW','REHEARSE','DELETE') THEN
  SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Mode must be PREVIEW, REHEARSE or DELETE.';
 END IF;
 IF run_mode='DELETE' AND NOT (confirmation <=> 'DELETE SALES ALL COMPANIES') THEN
  SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Permanent deletion requires the exact confirmation phrase.';
 END IF;
 IF @@FOREIGN_KEY_CHECKS <> 1 THEN
  SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Enable FOREIGN_KEY_CHECKS before running this script.';
 END IF;
 IF (SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE()
     AND TABLE_TYPE='BASE TABLE' AND ENGINE='InnoDB' AND TABLE_NAME IN
     ('config','bill','salesinvoice','salesinvoicedetail','salesreceipt','salesreceiptdetail',
      'salesinvoicepayment','salesreturn','salesreturndetail','salesworkflowdocument',
      'salesworkflowline','salesworkflowinvoice','salespostingrecord','documentrelationship',
      'documentlinerelationship','journalentry')) <> 16 THEN
  SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Expected V2 sales tables must exist and use InnoDB; do not run on a partial/legacy schema.';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM information_schema.VIEWS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='inventorytransaction') THEN
  SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Expected inventorytransaction view is missing; inspect the installed schema.';
 END IF;
 SET first_removed_date=DATE_ADD(cutoff_date,INTERVAL 1 DAY);
 DROP TEMPORARY TABLE IF EXISTS cleanup_docs,cleanup_docs_copy,cleanup_journals,
  cleanup_journals_copy,cleanup_links,cleanup_restore,cleanup_invoice_restore,
  cleanup_bill_restore,cleanup_blockers,cleanup_stock;
 CREATE TEMPORARY TABLE cleanup_docs (
  Kind VARCHAR(8) NOT NULL,Id INT NOT NULL,UserConfigId INT NOT NULL,
  ReferenceNo VARCHAR(50),TransactionDate DATETIME(6),Status SMALLINT,
  PRIMARY KEY(Kind,Id)
 ) ENGINE=InnoDB;
 CREATE TEMPORARY TABLE cleanup_blockers (Reason VARCHAR(250),ObjectType VARCHAR(64),ObjectId INT) ENGINE=InnoDB;

 START TRANSACTION;
 -- Same company-row lock used by V2 posting. Stop V1 and other writers too.
 BEGIN
  DECLARE finished BOOL DEFAULT FALSE;
  DECLARE company_id INT;
  DECLARE companies CURSOR FOR SELECT Id FROM config ORDER BY Id FOR UPDATE;
  DECLARE CONTINUE HANDLER FOR NOT FOUND SET finished=TRUE;
  OPEN companies;
  lock_companies: LOOP
   FETCH companies INTO company_id;
   IF finished THEN LEAVE lock_companies; END IF;
  END LOOP;
  CLOSE companies;
 END;

 INSERT INTO cleanup_docs SELECT 'SI',Id,UserConfigId,InvoiceNo,InvoiceDate,Status FROM salesinvoice WHERE InvoiceDate>=first_removed_date;
 INSERT INTO cleanup_docs SELECT 'SR',Id,UserConfigId,ReceiptNo,ReceiptDate,Status FROM salesreceipt WHERE ReceiptDate>=first_removed_date;
 INSERT INTO cleanup_docs SELECT 'PR',Id,UserConfigId,ReferenceNo,ReferenceDate,Status FROM salesinvoicepayment WHERE ReferenceDate>=first_removed_date;
 INSERT INTO cleanup_docs SELECT 'SRT',Id,UserConfigId,ReferenceNo,ReferenceDate,Status FROM salesreturn WHERE ReferenceDate>=first_removed_date;
 INSERT INTO cleanup_docs SELECT Kind,Id,UserConfigId,ReferenceNo,ReferenceDate,Status FROM salesworkflowdocument WHERE Kind IN ('QT','SO','DR') AND ReferenceDate>=first_removed_date;
 -- Separate copies avoid MySQL's "Can't reopen table" temporary-table restriction.
 CREATE TEMPORARY TABLE cleanup_docs_copy LIKE cleanup_docs;
 INSERT INTO cleanup_docs_copy SELECT * FROM cleanup_docs;
 CREATE TEMPORARY TABLE cleanup_journals (Id INT PRIMARY KEY) ENGINE=InnoDB;
 INSERT IGNORE INTO cleanup_journals
 SELECT j.Id FROM journalentry j JOIN cleanup_docs d ON
  (d.Kind='SI' AND d.Id=j.SalesInvoiceId) OR (d.Kind='SR' AND d.Id=j.SalesReceiptId)
  OR (d.Kind='PR' AND d.Id=j.SalesInvoicePaymentId) OR (d.Kind='SRT' AND d.Id=j.SalesReturnId);
 INSERT IGNORE INTO cleanup_journals
 SELECT p.JournalEntryId FROM salespostingrecord p JOIN cleanup_docs d ON d.Kind=p.DocumentType AND d.Id=p.DocumentId AND d.UserConfigId=p.UserConfigId;
 CREATE TEMPORARY TABLE cleanup_journals_copy LIKE cleanup_journals;
 INSERT INTO cleanup_journals_copy SELECT * FROM cleanup_journals;
 CREATE TEMPORARY TABLE cleanup_links (Id INT PRIMARY KEY) ENGINE=InnoDB;
 INSERT IGNORE INTO cleanup_links
 SELECT h.Id FROM documentrelationship h JOIN cleanup_docs d ON h.UserConfigId=d.UserConfigId AND
  ((h.SourceDocumentType=d.Kind AND h.SourceDocumentId=d.Id) OR (h.TargetDocumentType=d.Kind AND h.TargetDocumentId=d.Id));

 -- Never widen the requested date range or delete an unrelated document to clear a dependency.
 INSERT INTO cleanup_blockers
 SELECT 'Retained downstream document depends on a selected source',h.TargetDocumentType,h.TargetDocumentId
 FROM documentrelationship h JOIN cleanup_docs s ON s.Kind=h.SourceDocumentType AND s.Id=h.SourceDocumentId AND s.UserConfigId=h.UserConfigId
 LEFT JOIN cleanup_docs_copy t ON t.Kind=h.TargetDocumentType AND t.Id=h.TargetDocumentId AND t.UserConfigId=h.UserConfigId
 WHERE t.Id IS NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Retained return references a selected invoice','SRT',r.Id
 FROM salesreturn r JOIN cleanup_docs s ON (s.Kind='SI' AND s.Id=r.SalesInvoiceId) OR (s.Kind='SR' AND s.Id=r.SalesReceiptId)
 LEFT JOIN cleanup_docs_copy t ON t.Kind='SRT' AND t.Id=r.Id WHERE t.Id IS NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Retained return detail references a selected invoice detail','SRT',r.SalesReturnId
 FROM salesreturndetail r LEFT JOIN salesinvoicedetail si ON si.Id=r.SalesInvoiceDetailId
 LEFT JOIN salesreceiptdetail sr ON sr.Id=r.SalesReceiptDetailId
 JOIN cleanup_docs s ON (s.Kind='SI' AND s.Id=si.SalesInvoiceId) OR (s.Kind='SR' AND s.Id=sr.SalesReceiptId)
 LEFT JOIN cleanup_docs_copy t ON t.Kind='SRT' AND t.Id=r.SalesReturnId WHERE t.Id IS NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Retained journal applies to a selected journal','journalentry',j.Id
 FROM journalentry j JOIN cleanup_journals target ON target.Id=j.PaymentToJournalEntryId
 LEFT JOIN cleanup_journals_copy own ON own.Id=j.Id WHERE own.Id IS NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Retained return has a draft/saved allocation to a selected journal','SRT',r.Id
 FROM salesreturn r JOIN JSON_TABLE(COALESCE(r.ApplicationsJson,JSON_ARRAY()),'$[*]' COLUMNS(JournalId INT PATH '$.JournalEntryId',CamelId INT PATH '$.journalEntryId')) a
 JOIN cleanup_journals j ON j.Id=COALESCE(a.JournalId,a.CamelId)
 LEFT JOIN cleanup_docs d ON d.Kind='SRT' AND d.Id=r.Id WHERE d.Id IS NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Purchase allocation references a selected journal; inspect manually','appaymentdetail',a.Id
 FROM appaymentdetail a JOIN cleanup_journals j ON j.Id=a.PayableJournalEntryId OR j.Id=a.PaymentJournalEntryId;
 INSERT INTO cleanup_blockers
 SELECT 'Selected journal also belongs to a non-sales document','journalentry',j.Id
 FROM journalentry j JOIN cleanup_journals c ON c.Id=j.Id
 WHERE j.BillId IS NOT NULL OR j.PaymentId IS NOT NULL OR j.GeneralJournalId IS NOT NULL
 OR j.InventoryAdjustmentId IS NOT NULL OR j.BillPaymentId IS NOT NULL OR j.ExpensePaymentId IS NOT NULL OR j.StockIssuanceId IS NOT NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Selected journal also belongs to a retained Charge Invoice','journalentry',j.Id
 FROM journalentry j JOIN cleanup_journals c ON c.Id=j.Id LEFT JOIN cleanup_docs d ON d.Kind='SI' AND d.Id=j.SalesInvoiceId
 WHERE j.SalesInvoiceId IS NOT NULL AND d.Id IS NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Selected journal also belongs to a retained Cash Invoice','journalentry',j.Id
 FROM journalentry j JOIN cleanup_journals c ON c.Id=j.Id LEFT JOIN cleanup_docs d ON d.Kind='SR' AND d.Id=j.SalesReceiptId
 WHERE j.SalesReceiptId IS NOT NULL AND d.Id IS NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Selected journal also belongs to a retained Payment Receipt','journalentry',j.Id
 FROM journalentry j JOIN cleanup_journals c ON c.Id=j.Id LEFT JOIN cleanup_docs d ON d.Kind='PR' AND d.Id=j.SalesInvoicePaymentId
 WHERE j.SalesInvoicePaymentId IS NOT NULL AND d.Id IS NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Selected journal also belongs to a retained Sales Return','journalentry',j.Id
 FROM journalentry j JOIN cleanup_journals c ON c.Id=j.Id LEFT JOIN cleanup_docs d ON d.Kind='SRT' AND d.Id=j.SalesReturnId
 WHERE j.SalesReturnId IS NOT NULL AND d.Id IS NULL;
 INSERT INTO cleanup_blockers
 SELECT 'Retained posting record references a selected journal',p.DocumentType,p.DocumentId
 FROM salespostingrecord p JOIN cleanup_journals j ON j.Id=p.JournalEntryId
 LEFT JOIN cleanup_docs d ON d.Kind=p.DocumentType AND d.Id=p.DocumentId AND d.UserConfigId=p.UserConfigId WHERE d.Id IS NULL;
 -- accounttotal contains legacy stored totals without a verified rebuild contract.
 -- Fail rather than silently leave stale totals or delete unrelated periods.
 INSERT INTO cleanup_blockers
 SELECT DISTINCT 'Legacy accounttotal rows affected; totals rebuild must be reviewed before deleting','accounttotal',a.Id
 FROM accounttotal a JOIN journalentry j ON j.AccountId=a.AccountId JOIN cleanup_journals c ON c.Id=j.Id;

 -- Restore only the actual posted applications removed from retained journals.
 -- Do not globally recalculate balances from incomplete historical allocation data.
 CREATE TEMPORARY TABLE cleanup_restore (Id INT PRIMARY KEY,Amount DECIMAL(20,4) NOT NULL) ENGINE=InnoDB;
 INSERT INTO cleanup_restore
 SELECT j.PaymentToJournalEntryId,SUM(j.Amount)
 FROM journalentry j JOIN cleanup_journals c ON c.Id=j.Id
 LEFT JOIN cleanup_journals_copy target ON target.Id=j.PaymentToJournalEntryId
 WHERE j.Status=1 AND j.PaymentToJournalEntryId IS NOT NULL AND target.Id IS NULL
 GROUP BY j.PaymentToJournalEntryId;
 INSERT INTO cleanup_blockers
 SELECT 'Restoring a removed application would produce an invalid target balance','journalentry',r.Id
 FROM cleanup_restore r LEFT JOIN journalentry j ON j.Id=r.Id
 WHERE j.Id IS NULL OR j.Status<>1 OR j.Balance+r.Amount>j.Amount OR j.Balance+r.Amount<0;
 CREATE TEMPORARY TABLE cleanup_invoice_restore (Id INT PRIMARY KEY,Amount DECIMAL(20,4) NOT NULL) ENGINE=InnoDB;
 INSERT INTO cleanup_invoice_restore SELECT j.SalesInvoiceId,SUM(r.Amount) FROM cleanup_restore r JOIN journalentry j ON j.Id=r.Id WHERE j.SalesInvoiceId IS NOT NULL GROUP BY j.SalesInvoiceId;
 CREATE TEMPORARY TABLE cleanup_bill_restore (Id INT PRIMARY KEY,Amount DECIMAL(20,4) NOT NULL) ENGINE=InnoDB;
 INSERT INTO cleanup_bill_restore SELECT j.BillId,SUM(r.Amount) FROM cleanup_restore r JOIN journalentry j ON j.Id=r.Id WHERE j.BillId IS NOT NULL GROUP BY j.BillId;
 INSERT INTO cleanup_blockers SELECT 'Retained invoice balance would be invalid','SI',i.Id FROM salesinvoice i JOIN cleanup_invoice_restore r ON r.Id=i.Id WHERE i.Balance+r.Amount>i.Amount OR i.Balance+r.Amount<0;
 INSERT INTO cleanup_blockers SELECT 'Retained bill balance would be invalid','BILL',b.Id FROM bill b JOIN cleanup_bill_restore r ON r.Id=b.Id WHERE b.Balance+r.Amount>b.Amount OR b.Balance+r.Amount<0;

 CREATE TEMPORARY TABLE cleanup_stock ENGINE=InnoDB AS
 SELECT v.UserConfigId,v.ItemId,v.InventoryLocationId,SUM(v.QuantityIn-v.QuantityOut) AS MovementToRemove
 FROM inventorytransaction v
 LEFT JOIN salesinvoicedetail si ON v.Source='SI' AND si.Id=v.DetailId
 LEFT JOIN salesreceiptdetail sr ON v.Source='SR' AND sr.Id=v.DetailId
 LEFT JOIN salesreturndetail rt ON v.Source='SRT' AND rt.Id=v.DetailId
 LEFT JOIN salesworkflowline wl ON v.Source='DR' AND wl.Id=v.DetailId
 JOIN cleanup_docs d ON d.UserConfigId=v.UserConfigId AND d.Kind=v.Source AND d.Id=CASE v.Source WHEN 'SI' THEN si.SalesInvoiceId WHEN 'SR' THEN sr.SalesReceiptId WHEN 'SRT' THEN rt.SalesReturnId WHEN 'DR' THEN wl.DocumentId END
 WHERE v.Status=1 GROUP BY v.UserConfigId,v.ItemId,v.InventoryLocationId;

 SELECT DATABASE() AS DatabaseName,run_mode AS Mode,cutoff_date AS RetainedThrough,first_removed_date AS FirstRemovedDate,'ALL COMPANIES' AS Scope;
 SELECT UserConfigId,Kind,COUNT(*) AS Documents,MIN(TransactionDate) AS FirstDate,MAX(TransactionDate) AS LastDate FROM cleanup_docs GROUP BY UserConfigId,Kind ORDER BY UserConfigId,Kind;
 SELECT * FROM cleanup_docs ORDER BY UserConfigId,TransactionDate,Kind,Id;
 SELECT COUNT(*) AS JournalRowsToDelete,COALESCE(SUM(IF(j.Status=1 AND j.Nature='D',j.Amount,0)),0) AS PostedDebitsToRemove,COALESCE(SUM(IF(j.Status=1 AND j.Nature='C',j.Amount,0)),0) AS PostedCreditsToRemove FROM journalentry j JOIN cleanup_journals c ON c.Id=j.Id;
 SELECT j.UserConfigId,j.Id,j.ReferenceNo,j.Balance AS OldBalance,r.Amount AS AmountRestored,j.Balance+r.Amount AS NewBalance FROM cleanup_restore r JOIN journalentry j ON j.Id=r.Id;
 SELECT *, -MovementToRemove AS NetStockChange FROM cleanup_stock ORDER BY UserConfigId,ItemId,InventoryLocationId;
 SELECT DISTINCT * FROM cleanup_blockers ORDER BY ObjectType,ObjectId,Reason;
 SELECT COUNT(*) INTO blocker_count FROM cleanup_blockers;
 IF run_mode='PREVIEW' THEN
  ROLLBACK;
  SELECT 'PREVIEW ONLY: no business rows changed' AS Result,blocker_count AS Blockers;
  LEAVE main;
 END IF;
 IF blocker_count>0 THEN
  SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Cleanup blocked by retained dependencies or inconsistent balances. Review the blocker result set.';
 END IF;

 SET SESSION SQL_SAFE_UPDATES=0;
 -- Guard-compliant transitions within this same rollback-capable transaction.
 -- Remove registrations only for invoices/documents that are actually selected.
 UPDATE salesreturn r JOIN cleanup_docs d ON d.Kind='SRT' AND d.Id=r.Id SET r.Status=-1;
 DELETE p FROM salespostingrecord p JOIN cleanup_docs d ON d.Kind=p.DocumentType AND d.Id=p.DocumentId AND d.UserConfigId=p.UserConfigId;
 DELETE w FROM salesworkflowinvoice w JOIN cleanup_docs d ON d.Kind=w.Kind AND d.Id=w.InvoiceId AND d.UserConfigId=w.UserConfigId;

 UPDATE journalentry j JOIN cleanup_restore r ON r.Id=j.Id SET j.Balance=j.Balance+r.Amount,j.LastUpdatedDate=UTC_TIMESTAMP(6);
 UPDATE salesinvoice i JOIN cleanup_invoice_restore r ON r.Id=i.Id SET i.Balance=i.Balance+r.Amount,i.LastUpdatedDate=UTC_TIMESTAMP(6);
 UPDATE bill b JOIN cleanup_bill_restore r ON r.Id=b.Id SET b.Balance=b.Balance+r.Amount,b.LastUpdatedDate=UTC_TIMESTAMP(6);

 -- Remove self-FK links only within journals about to be deleted. External links
 -- were checked above. Financial rows remain balanced until the atomic commit.
 UPDATE journalentry j JOIN cleanup_journals c ON c.Id=j.Id SET j.PaymentToJournalEntryId=NULL;
 DELETE j FROM journalentry j JOIN cleanup_journals c ON c.Id=j.Id;
 DELETE rd FROM salesreturndetail rd JOIN cleanup_docs d ON d.Kind='SRT' AND d.Id=rd.SalesReturnId;
 DELETE r FROM salesreturn r JOIN cleanup_docs d ON d.Kind='SRT' AND d.Id=r.Id;
 DELETE p FROM salesinvoicepayment p JOIN cleanup_docs d ON d.Kind='PR' AND d.Id=p.Id;

 DELETE l FROM documentlinerelationship l JOIN cleanup_links c ON c.Id=l.RelationshipId;
 DELETE h FROM documentrelationship h JOIN cleanup_links c ON c.Id=h.Id;
 DELETE l FROM salesworkflowline l JOIN cleanup_docs d ON d.Kind IN ('QT','SO','DR') AND d.Id=l.DocumentId;
 DELETE w FROM salesworkflowdocument w JOIN cleanup_docs d ON d.Kind=w.Kind AND d.Id=w.Id;

 DELETE l FROM salesinvoicedetail l JOIN cleanup_docs d ON d.Kind='SI' AND d.Id=l.SalesInvoiceId;
 DELETE l FROM salesreceiptdetail l JOIN cleanup_docs d ON d.Kind='SR' AND d.Id=l.SalesReceiptId;
 -- Posted-header delete guards require draft status once all protected children
 -- and registrations have been removed. No trigger is disabled or dropped.
 UPDATE salesinvoice i JOIN cleanup_docs d ON d.Kind='SI' AND d.Id=i.Id SET i.Status=0;
 UPDATE salesreceipt r JOIN cleanup_docs d ON d.Kind='SR' AND d.Id=r.Id SET r.Status=0;
 DELETE i FROM salesinvoice i JOIN cleanup_docs d ON d.Kind='SI' AND d.Id=i.Id;
 DELETE r FROM salesreceipt r JOIN cleanup_docs d ON d.Kind='SR' AND d.Id=r.Id;

 IF EXISTS(SELECT 1 FROM journalentry j JOIN cleanup_journals c ON c.Id=j.Id) THEN
  SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Postcheck failed: selected accounting entries remain.';
 END IF;
 IF run_mode='REHEARSE' THEN
  ROLLBACK;
  SELECT 'REHEARSAL PASSED: all business changes rolled back' AS Result;
 ELSE
  COMMIT;
  SELECT 'COMMITTED: selected sales documents and their accounting/inventory effects removed' AS Result;
 END IF;
 SET SESSION SQL_SAFE_UPDATES=old_safe_updates;
END$$

CALL MaintenancePurgeSalesAfter(@sales_cleanup_database,@sales_cleanup_cutoff,@sales_cleanup_mode,@sales_cleanup_confirmation)$$
DROP PROCEDURE MaintenancePurgeSalesAfter$$
DELIMITER ;
