START TRANSACTION;
ALTER TABLE `Employees` ADD `LeftOn` date NULL;

CREATE TABLE `Separations` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `Number` varchar(40) NOT NULL,
    `EmployeeId` int NOT NULL,
    `EmployeeUserId` varchar(255) NOT NULL,
    `EmployeeName` varchar(200) NOT NULL,
    `EmployeeNumber` varchar(30) NOT NULL,
    `PositionTitle` varchar(150) NOT NULL,
    `DepartmentId` int NOT NULL,
    `Type` varchar(30) NOT NULL,
    `ResignationReason` varchar(30) NULL,
    `NoticeDate` date NOT NULL,
    `LastWorkingDay` date NOT NULL,
    `Reason` varchar(1000) NOT NULL,
    `LetterNote` varchar(2000) NULL,
    `EligibleForRehire` tinyint(1) NULL,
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
    CONSTRAINT `FK_Separations_Departments_DepartmentId` FOREIGN KEY (`DepartmentId`) REFERENCES `Departments` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Separations_Employees_EmployeeId` FOREIGN KEY (`EmployeeId`) REFERENCES `Employees` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Separations_PersonnelFileDocuments_PersonnelFileDocumentId` FOREIGN KEY (`PersonnelFileDocumentId`) REFERENCES `PersonnelFileDocuments` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Separations_Users_EmployeeUserId` FOREIGN KEY (`EmployeeUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Separations_Users_HodUserId` FOREIGN KEY (`HodUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Separations_Users_RaisedByUserId` FOREIGN KEY (`RaisedByUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT
);

CREATE TABLE `SeparationActions` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `SeparationId` int NOT NULL,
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
    CONSTRAINT `FK_SeparationActions_Separations_SeparationId` FOREIGN KEY (`SeparationId`) REFERENCES `Separations` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_SeparationActions_Users_ActorUserId` FOREIGN KEY (`ActorUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT
);

CREATE TABLE `SeparationChecklistItems` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `SeparationId` int NOT NULL,
    `SortOrder` int NOT NULL,
    `Title` varchar(200) NOT NULL,
    `DoneAt` datetime(6) NULL,
    `DoneByName` varchar(200) NULL,
    `Note` varchar(500) NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `CreatedBy` varchar(256) NULL,
    `UpdatedAt` datetime(6) NULL,
    `UpdatedBy` varchar(256) NULL,
    `IsDeleted` tinyint(1) NOT NULL,
    `DeletedAt` datetime(6) NULL,
    `DeletedBy` varchar(256) NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_SeparationChecklistItems_Separations_SeparationId` FOREIGN KEY (`SeparationId`) REFERENCES `Separations` (`Id`) ON DELETE RESTRICT
);

CREATE INDEX `IX_SeparationActions_ActorUserId` ON `SeparationActions` (`ActorUserId`);

CREATE INDEX `IX_SeparationActions_IsDeleted` ON `SeparationActions` (`IsDeleted`);

CREATE INDEX `IX_SeparationActions_SeparationId_ActionAt` ON `SeparationActions` (`SeparationId`, `ActionAt`);

CREATE INDEX `IX_SeparationChecklistItems_IsDeleted` ON `SeparationChecklistItems` (`IsDeleted`);

CREATE INDEX `IX_SeparationChecklistItems_SeparationId_SortOrder` ON `SeparationChecklistItems` (`SeparationId`, `SortOrder`);

CREATE INDEX `IX_Separations_DepartmentId_Status` ON `Separations` (`DepartmentId`, `Status`);

CREATE INDEX `IX_Separations_EmployeeId_Status` ON `Separations` (`EmployeeId`, `Status`);

CREATE INDEX `IX_Separations_EmployeeUserId` ON `Separations` (`EmployeeUserId`);

CREATE INDEX `IX_Separations_HodUserId` ON `Separations` (`HodUserId`);

CREATE INDEX `IX_Separations_IsDeleted` ON `Separations` (`IsDeleted`);

CREATE UNIQUE INDEX `IX_Separations_Number` ON `Separations` (`Number`);

CREATE INDEX `IX_Separations_PersonnelFileDocumentId` ON `Separations` (`PersonnelFileDocumentId`);

CREATE INDEX `IX_Separations_RaisedByUserId` ON `Separations` (`RaisedByUserId`);

CREATE INDEX `IX_Separations_Status_LastWorkingDay` ON `Separations` (`Status`, `LastWorkingDay`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261201093032_Phase33_Separations', '10.0.14');

COMMIT;

