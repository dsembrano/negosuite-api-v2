DELIMITER $$
CREATE TRIGGER protect_srt_salesinvoice BEFORE UPDATE ON salesinvoice FOR EACH ROW
BEGIN
 IF (NOT (NEW.IsTaxExclusive <=> OLD.IsTaxExclusive) OR NOT (NEW.DiscountAmount <=> OLD.DiscountAmount) OR NOT (NEW.CustomerId <=> OLD.CustomerId) OR NOT (NEW.InvoiceDate <=> OLD.InvoiceDate) OR NOT (NEW.Amount <=> OLD.Amount) OR NOT (NEW.Status <=> OLD.Status) OR NOT (NEW.InventoryLocationId <=> OLD.InventoryLocationId) OR NOT (NEW.Taxes <=> OLD.Taxes) OR NOT (NEW.ResponsibilityCenterEntry <=> OLD.ResponsibilityCenterEntry)) AND EXISTS(SELECT 1 FROM salesreturn WHERE SalesInvoiceId=OLD.Id AND Status=1) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Posted Sales Returns protect the original invoice financial values'; END IF;
END$$
CREATE TRIGGER protect_srt_journalentry BEFORE UPDATE ON journalentry FOR EACH ROW
BEGIN
 IF (NOT (NEW.AccountId <=> OLD.AccountId) OR NOT (NEW.Nature <=> OLD.Nature) OR NOT (NEW.Amount <=> OLD.Amount) OR NOT (NEW.Status <=> OLD.Status) OR NOT (NEW.CustomerId <=> OLD.CustomerId) OR NOT (NEW.SupplierId <=> OLD.SupplierId) OR NOT (NEW.ResponsibilityCenterEntry <=> OLD.ResponsibilityCenterEntry)) AND EXISTS(SELECT 1 FROM salesreturn WHERE Status=1 AND (SalesInvoiceId=OLD.SalesInvoiceId OR SalesReceiptId=OLD.SalesReceiptId)) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Posted Sales Returns protect the original invoice journals'; END IF;
END$$
CREATE TRIGGER protect_srt_journalentry_delete BEFORE DELETE ON journalentry FOR EACH ROW
BEGIN
 IF EXISTS(SELECT 1 FROM salesreturn WHERE Status=1 AND (SalesInvoiceId=OLD.SalesInvoiceId OR SalesReceiptId=OLD.SalesReceiptId OR Id=OLD.SalesReturnId)) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Posted Sales Return journals cannot be deleted'; END IF;
END$$
CREATE TRIGGER sw_SI_header_update BEFORE UPDATE ON salesinvoice FOR EACH ROW
BEGIN
 IF EXISTS(SELECT 1 FROM salesworkflowinvoice w WHERE w.Kind='SI' AND w.InvoiceId=OLD.Id AND w.UserConfigId=OLD.UserConfigId) AND (NOT(OLD.UserConfigId<=>NEW.UserConfigId) OR NOT(OLD.CustomerId<=>NEW.CustomerId) OR NOT(OLD.InvoiceNo<=>NEW.InvoiceNo) OR NOT(OLD.InvoiceDate<=>NEW.InvoiceDate) OR NOT(OLD.Amount<=>NEW.Amount) OR NOT(OLD.DiscountAmount<=>NEW.DiscountAmount) OR NOT(OLD.DiscountPercent<=>NEW.DiscountPercent) OR NOT(OLD.Taxes<=>NEW.Taxes) OR NOT(OLD.IsTaxExclusive<=>NEW.IsTaxExclusive) OR NOT(OLD.InventoryLocationId<=>NEW.InventoryLocationId) OR NOT(OLD.ResponsibilityCenterEntry<=>NEW.ResponsibilityCenterEntry) OR NOT(OLD.SupplierId<=>NEW.SupplierId) OR NOT(OLD.DueDate<=>NEW.DueDate) OR NOT(OLD.PaymentTermId<=>NEW.PaymentTermId) OR (NOT(OLD.Status<=>NEW.Status) AND NOT(NEW.Status=-1 AND EXISTS(SELECT 1 FROM salesworkflowinvoice w WHERE w.Kind='SI' AND w.InvoiceId=OLD.Id AND w.UserConfigId=OLD.UserConfigId AND w.Status=-1)))) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Delivery-based invoice financial values are immutable'; END IF;
END$$
CREATE TRIGGER sw_SI_header_delete BEFORE DELETE ON salesinvoice FOR EACH ROW
BEGIN
 IF EXISTS(SELECT 1 FROM salesworkflowinvoice w WHERE w.Kind='SI' AND w.InvoiceId=OLD.Id AND w.UserConfigId=OLD.UserConfigId) OR (OLD.Status<>0 AND EXISTS(SELECT 1 FROM salesconfiguration c WHERE c.UserConfigId=OLD.UserConfigId)) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Cancel posted invoices; retain their audit records'; END IF;
END$$
CREATE TRIGGER sw_journal_update BEFORE UPDATE ON journalentry FOR EACH ROW
BEGIN
 IF EXISTS(SELECT 1 FROM salespostingrecord p WHERE p.JournalEntryId=OLD.Id) AND (NOT(OLD.UserConfigId<=>NEW.UserConfigId) OR NOT(OLD.AccountId<=>NEW.AccountId) OR NOT(OLD.Nature<=>NEW.Nature) OR NOT(OLD.Amount<=>NEW.Amount) OR NOT(OLD.CustomerId<=>NEW.CustomerId) OR NOT(OLD.SupplierId<=>NEW.SupplierId) OR NOT(OLD.Source<=>NEW.Source) OR NOT(OLD.ReferenceNo<=>NEW.ReferenceNo) OR NOT(OLD.JournalDate<=>NEW.JournalDate) OR NOT(OLD.SalesInvoiceId<=>NEW.SalesInvoiceId) OR NOT(OLD.SalesReceiptId<=>NEW.SalesReceiptId) OR NOT(OLD.PaymentToJournalEntryId<=>NEW.PaymentToJournalEntryId) OR NOT(OLD.ResponsibilityCenterEntry<=>NEW.ResponsibilityCenterEntry) OR (NOT(OLD.Status<=>NEW.Status) AND NOT(NEW.Status=-1 AND EXISTS(SELECT 1 FROM salespostingrecord p LEFT JOIN salesworkflowdocument d ON p.DocumentType='DR' AND d.Id=p.DocumentId AND d.UserConfigId=p.UserConfigId LEFT JOIN salesworkflowinvoice w ON w.Kind=p.DocumentType AND w.InvoiceId=p.DocumentId AND w.UserConfigId=p.UserConfigId WHERE p.JournalEntryId=OLD.Id AND (d.Status=-1 OR w.Status=-1))))) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Sales workflow journal components are immutable'; END IF;
END$$
CREATE TRIGGER sw_journal_insert BEFORE INSERT ON journalentry FOR EACH ROW
BEGIN
 IF EXISTS(SELECT 1 FROM salesworkflowinvoice w WHERE w.UserConfigId=NEW.UserConfigId AND ((w.Kind='SI' AND w.InvoiceId=NEW.SalesInvoiceId) OR (w.Kind='SR' AND w.InvoiceId=NEW.SalesReceiptId))) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Cannot append journals to a delivery-based invoice'; END IF;
END$$
DELIMITER ;
