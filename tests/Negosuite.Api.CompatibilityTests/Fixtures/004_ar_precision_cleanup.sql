-- V1 additive audit storage only. Apply once to the intended database after 001-003.
-- This migration does NOT change invoices, journals, payments or balances.
CREATE TABLE arprecisionbatch (
    Id int NOT NULL AUTO_INCREMENT,
    UserConfigId int NOT NULL,
    RequestKey varchar(48) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    RequestHash varchar(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    AppliedByUserId int NOT NULL,
    AppliedAt datetime(6) NOT NULL,
    ResultsJson longtext NOT NULL,
    PRIMARY KEY (Id),
    UNIQUE KEY UX_arprecisionbatch_request (UserConfigId, RequestKey),
    CONSTRAINT FK_arprecisionbatch_config FOREIGN KEY (UserConfigId) REFERENCES config(Id) ON DELETE RESTRICT
) ENGINE=InnoDB;
