START TRANSACTION;
CREATE TABLE `EmployeeMovements` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `Number` varchar(40) NOT NULL,
    `EmployeeId` int NOT NULL,
    `EmployeeUserId` varchar(255) NOT NULL,
    `EmployeeName` varchar(200) NOT NULL,
    `EmployeeNumber` varchar(30) NOT NULL,
    `Type` varchar(30) NOT NULL,
    `DepartmentId` int NOT NULL,
    `FromPositionTitle` varchar(150) NOT NULL,
    `FromDepartmentId` int NOT NULL,
    `FromSiteId` int NOT NULL,
    `FromGradeId` int NULL,
    `FromReportsToUserId` varchar(255) NULL,
    `FromEmploymentType` varchar(30) NOT NULL,
    `FromContractEndDate` date NULL,
    `ToPositionTitle` varchar(150) NOT NULL,
    `ToDepartmentId` int NOT NULL,
    `ToSiteId` int NOT NULL,
    `ToGradeId` int NULL,
    `ToReportsToUserId` varchar(255) NULL,
    `ToEmploymentType` varchar(30) NOT NULL,
    `ToContractEndDate` date NULL,
    `EffectiveDate` date NOT NULL,
    `EndDate` date NULL,
    `Reason` varchar(1000) NOT NULL,
    `LetterNote` varchar(2000) NULL,
    `Status` varchar(20) NOT NULL,
    `StatusChangedAt` datetime(6) NOT NULL,
    `RaisedByUserId` varchar(255) NOT NULL,
    `HodUserId` varchar(255) NULL,
    `PersonnelFileDocumentId` int NULL,
    `Version` char(36) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `CreatedBy` varchar(256) NULL,
    `UpdatedAt` datetime(6) NULL,
    `UpdatedBy` varchar(256) NULL,
    `IsDeleted` tinyint(1) NOT NULL,
    `DeletedAt` datetime(6) NULL,
    `DeletedBy` varchar(256) NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_EmployeeMovements_Departments_DepartmentId` FOREIGN KEY (`DepartmentId`) REFERENCES `Departments` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_EmployeeMovements_Departments_ToDepartmentId` FOREIGN KEY (`ToDepartmentId`) REFERENCES `Departments` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_EmployeeMovements_Employees_EmployeeId` FOREIGN KEY (`EmployeeId`) REFERENCES `Employees` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_EmployeeMovements_Grades_ToGradeId` FOREIGN KEY (`ToGradeId`) REFERENCES `Grades` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_EmployeeMovements_PersonnelFileDocuments_PersonnelFileDocume~` FOREIGN KEY (`PersonnelFileDocumentId`) REFERENCES `PersonnelFileDocuments` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_EmployeeMovements_Sites_ToSiteId` FOREIGN KEY (`ToSiteId`) REFERENCES `Sites` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_EmployeeMovements_Users_EmployeeUserId` FOREIGN KEY (`EmployeeUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_EmployeeMovements_Users_HodUserId` FOREIGN KEY (`HodUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_EmployeeMovements_Users_RaisedByUserId` FOREIGN KEY (`RaisedByUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT
);

CREATE TABLE `EmployeeMovementActions` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `EmployeeMovementId` int NOT NULL,
    `Action` varchar(30) NOT NULL,
    `FromStatus` varchar(20) NOT NULL,
    `ToStatus` varchar(20) NOT NULL,
    `ActorUserId` varchar(255) NULL,
    `ActorName` varchar(200) NOT NULL,
    `Comments` text NULL,
    `ActionAt` datetime(6) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `CreatedBy` varchar(256) NULL,
    `UpdatedAt` datetime(6) NULL,
    `UpdatedBy` varchar(256) NULL,
    `IsDeleted` tinyint(1) NOT NULL,
    `DeletedAt` datetime(6) NULL,
    `DeletedBy` varchar(256) NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_EmployeeMovementActions_EmployeeMovements_EmployeeMovementId` FOREIGN KEY (`EmployeeMovementId`) REFERENCES `EmployeeMovements` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_EmployeeMovementActions_Users_ActorUserId` FOREIGN KEY (`ActorUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT
);

CREATE INDEX `IX_EmployeeMovementActions_ActorUserId` ON `EmployeeMovementActions` (`ActorUserId`);

CREATE INDEX `IX_EmployeeMovementActions_EmployeeMovementId_ActionAt` ON `EmployeeMovementActions` (`EmployeeMovementId`, `ActionAt`);

CREATE INDEX `IX_EmployeeMovementActions_IsDeleted` ON `EmployeeMovementActions` (`IsDeleted`);

CREATE INDEX `IX_EmployeeMovements_DepartmentId_Status` ON `EmployeeMovements` (`DepartmentId`, `Status`);

CREATE INDEX `IX_EmployeeMovements_EmployeeId_Status` ON `EmployeeMovements` (`EmployeeId`, `Status`);

CREATE INDEX `IX_EmployeeMovements_EmployeeUserId` ON `EmployeeMovements` (`EmployeeUserId`);

CREATE INDEX `IX_EmployeeMovements_HodUserId` ON `EmployeeMovements` (`HodUserId`);

CREATE INDEX `IX_EmployeeMovements_IsDeleted` ON `EmployeeMovements` (`IsDeleted`);

CREATE UNIQUE INDEX `IX_EmployeeMovements_Number` ON `EmployeeMovements` (`Number`);

CREATE INDEX `IX_EmployeeMovements_PersonnelFileDocumentId` ON `EmployeeMovements` (`PersonnelFileDocumentId`);

CREATE INDEX `IX_EmployeeMovements_RaisedByUserId` ON `EmployeeMovements` (`RaisedByUserId`);

CREATE INDEX `IX_EmployeeMovements_Status_EffectiveDate` ON `EmployeeMovements` (`Status`, `EffectiveDate`);

CREATE INDEX `IX_EmployeeMovements_ToDepartmentId` ON `EmployeeMovements` (`ToDepartmentId`);

CREATE INDEX `IX_EmployeeMovements_ToGradeId` ON `EmployeeMovements` (`ToGradeId`);

CREATE INDEX `IX_EmployeeMovements_ToSiteId` ON `EmployeeMovements` (`ToSiteId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261130144104_Phase31_EmployeeMovements', '10.0.14');

COMMIT;

