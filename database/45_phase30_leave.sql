START TRANSACTION;
CREATE TABLE `LeaveTypes` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `Code` varchar(20) NOT NULL,
    `Name` varchar(100) NOT NULL,
    `DaysPerYear` decimal(6,1) NOT NULL,
    `HasBalance` tinyint(1) NOT NULL,
    `DaysByGrade` tinyint(1) NOT NULL,
    `Paid` tinyint(1) NOT NULL,
    `MaxCarryForwardDays` decimal(6,1) NOT NULL,
    `DocumentAfterDays` int NULL,
    `SortOrder` int NOT NULL,
    `IsActive` tinyint(1) NOT NULL,
    `Version` char(36) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `CreatedBy` varchar(256) NULL,
    `UpdatedAt` datetime(6) NULL,
    `UpdatedBy` varchar(256) NULL,
    `IsDeleted` tinyint(1) NOT NULL,
    `DeletedAt` datetime(6) NULL,
    `DeletedBy` varchar(256) NULL,
    PRIMARY KEY (`Id`)
);

CREATE TABLE `PublicHolidays` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `Date` date NOT NULL,
    `Name` varchar(100) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `CreatedBy` varchar(256) NULL,
    `UpdatedAt` datetime(6) NULL,
    `UpdatedBy` varchar(256) NULL,
    `IsDeleted` tinyint(1) NOT NULL,
    `DeletedAt` datetime(6) NULL,
    `DeletedBy` varchar(256) NULL,
    PRIMARY KEY (`Id`)
);

CREATE TABLE `LeaveBalances` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `EmployeeId` int NOT NULL,
    `LeaveTypeId` int NOT NULL,
    `Year` int NOT NULL,
    `Entitled` decimal(6,1) NOT NULL,
    `CarriedForward` decimal(6,1) NOT NULL,
    `Adjusted` decimal(6,1) NOT NULL,
    `AdjustmentNote` varchar(1000) NULL,
    `Version` char(36) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `CreatedBy` varchar(256) NULL,
    `UpdatedAt` datetime(6) NULL,
    `UpdatedBy` varchar(256) NULL,
    `IsDeleted` tinyint(1) NOT NULL,
    `DeletedAt` datetime(6) NULL,
    `DeletedBy` varchar(256) NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_LeaveBalances_Employees_EmployeeId` FOREIGN KEY (`EmployeeId`) REFERENCES `Employees` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_LeaveBalances_LeaveTypes_LeaveTypeId` FOREIGN KEY (`LeaveTypeId`) REFERENCES `LeaveTypes` (`Id`) ON DELETE RESTRICT
);

CREATE TABLE `LeaveGradeEntitlements` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `LeaveTypeId` int NOT NULL,
    `GradeId` int NOT NULL,
    `Days` decimal(6,1) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `CreatedBy` varchar(256) NULL,
    `UpdatedAt` datetime(6) NULL,
    `UpdatedBy` varchar(256) NULL,
    `IsDeleted` tinyint(1) NOT NULL,
    `DeletedAt` datetime(6) NULL,
    `DeletedBy` varchar(256) NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_LeaveGradeEntitlements_Grades_GradeId` FOREIGN KEY (`GradeId`) REFERENCES `Grades` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_LeaveGradeEntitlements_LeaveTypes_LeaveTypeId` FOREIGN KEY (`LeaveTypeId`) REFERENCES `LeaveTypes` (`Id`) ON DELETE RESTRICT
);

CREATE TABLE `LeaveRequests` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `Number` varchar(40) NOT NULL,
    `EmployeeId` int NOT NULL,
    `EmployeeUserId` varchar(255) NOT NULL,
    `EmployeeName` varchar(200) NOT NULL,
    `EmployeeNumber` varchar(30) NOT NULL,
    `DepartmentId` int NOT NULL,
    `LeaveTypeId` int NOT NULL,
    `StartDate` date NOT NULL,
    `EndDate` date NOT NULL,
    `Days` decimal(6,1) NOT NULL,
    `DaysBeforeRecall` decimal(6,1) NULL,
    `Reason` varchar(1000) NULL,
    `ReliefUserId` varchar(255) NULL,
    `AttachmentId` int NULL,
    `Status` varchar(20) NOT NULL,
    `StatusChangedAt` datetime(6) NOT NULL,
    `RaisedByUserId` varchar(255) NOT NULL,
    `ManagerUserId` varchar(255) NULL,
    `Version` char(36) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `CreatedBy` varchar(256) NULL,
    `UpdatedAt` datetime(6) NULL,
    `UpdatedBy` varchar(256) NULL,
    `IsDeleted` tinyint(1) NOT NULL,
    `DeletedAt` datetime(6) NULL,
    `DeletedBy` varchar(256) NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_LeaveRequests_Departments_DepartmentId` FOREIGN KEY (`DepartmentId`) REFERENCES `Departments` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_LeaveRequests_Employees_EmployeeId` FOREIGN KEY (`EmployeeId`) REFERENCES `Employees` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_LeaveRequests_LeaveTypes_LeaveTypeId` FOREIGN KEY (`LeaveTypeId`) REFERENCES `LeaveTypes` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_LeaveRequests_Users_EmployeeUserId` FOREIGN KEY (`EmployeeUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_LeaveRequests_Users_ManagerUserId` FOREIGN KEY (`ManagerUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_LeaveRequests_Users_RaisedByUserId` FOREIGN KEY (`RaisedByUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_LeaveRequests_Users_ReliefUserId` FOREIGN KEY (`ReliefUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT
);

CREATE TABLE `LeaveRequestActions` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `LeaveRequestId` int NOT NULL,
    `Action` varchar(20) NOT NULL,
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
    CONSTRAINT `FK_LeaveRequestActions_LeaveRequests_LeaveRequestId` FOREIGN KEY (`LeaveRequestId`) REFERENCES `LeaveRequests` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_LeaveRequestActions_Users_ActorUserId` FOREIGN KEY (`ActorUserId`) REFERENCES `Users` (`Id`) ON DELETE RESTRICT
);

INSERT INTO `LeaveTypes` (`Id`, `Code`, `CreatedAt`, `CreatedBy`, `DaysByGrade`, `DaysPerYear`, `DeletedAt`, `DeletedBy`, `DocumentAfterDays`, `HasBalance`, `IsActive`, `IsDeleted`, `MaxCarryForwardDays`, `Name`, `Paid`, `SortOrder`, `UpdatedAt`, `UpdatedBy`, `Version`)
VALUES (1, 'ANNUAL', '2026-11-03 00:00:00.000000', 'system', TRUE, 15.0, NULL, NULL, NULL, TRUE, TRUE, FALSE, 5.0, 'Annual leave', TRUE, 1, NULL, NULL, '00000000-0000-0000-0030-000000000001');
SELECT ROW_COUNT();

INSERT INTO `LeaveTypes` (`Id`, `Code`, `CreatedAt`, `CreatedBy`, `DaysByGrade`, `DaysPerYear`, `DeletedAt`, `DeletedBy`, `DocumentAfterDays`, `HasBalance`, `IsActive`, `IsDeleted`, `MaxCarryForwardDays`, `Name`, `Paid`, `SortOrder`, `UpdatedAt`, `UpdatedBy`, `Version`)
VALUES (2, 'CASUAL', '2026-11-03 00:00:00.000000', 'system', FALSE, 5.0, NULL, NULL, NULL, TRUE, TRUE, FALSE, 0.0, 'Casual leave', TRUE, 2, NULL, NULL, '00000000-0000-0000-0030-000000000002');
SELECT ROW_COUNT();

INSERT INTO `LeaveTypes` (`Id`, `Code`, `CreatedAt`, `CreatedBy`, `DaysByGrade`, `DaysPerYear`, `DeletedAt`, `DeletedBy`, `DocumentAfterDays`, `HasBalance`, `IsActive`, `IsDeleted`, `MaxCarryForwardDays`, `Name`, `Paid`, `SortOrder`, `UpdatedAt`, `UpdatedBy`, `Version`)
VALUES (3, 'SICK', '2026-11-03 00:00:00.000000', 'system', FALSE, 0.0, NULL, NULL, 2, FALSE, TRUE, FALSE, 0.0, 'Sick leave', TRUE, 3, NULL, NULL, '00000000-0000-0000-0030-000000000003');
SELECT ROW_COUNT();

INSERT INTO `LeaveTypes` (`Id`, `Code`, `CreatedAt`, `CreatedBy`, `DaysByGrade`, `DaysPerYear`, `DeletedAt`, `DeletedBy`, `DocumentAfterDays`, `HasBalance`, `IsActive`, `IsDeleted`, `MaxCarryForwardDays`, `Name`, `Paid`, `SortOrder`, `UpdatedAt`, `UpdatedBy`, `Version`)
VALUES (4, 'MATERNITY', '2026-11-03 00:00:00.000000', 'system', FALSE, 60.0, NULL, NULL, 0, TRUE, TRUE, FALSE, 0.0, 'Maternity leave', TRUE, 4, NULL, NULL, '00000000-0000-0000-0030-000000000004');
SELECT ROW_COUNT();

INSERT INTO `LeaveTypes` (`Id`, `Code`, `CreatedAt`, `CreatedBy`, `DaysByGrade`, `DaysPerYear`, `DeletedAt`, `DeletedBy`, `DocumentAfterDays`, `HasBalance`, `IsActive`, `IsDeleted`, `MaxCarryForwardDays`, `Name`, `Paid`, `SortOrder`, `UpdatedAt`, `UpdatedBy`, `Version`)
VALUES (5, 'PATERNITY', '2026-11-03 00:00:00.000000', 'system', FALSE, 5.0, NULL, NULL, NULL, TRUE, TRUE, FALSE, 0.0, 'Paternity leave', TRUE, 5, NULL, NULL, '00000000-0000-0000-0030-000000000005');
SELECT ROW_COUNT();

INSERT INTO `LeaveTypes` (`Id`, `Code`, `CreatedAt`, `CreatedBy`, `DaysByGrade`, `DaysPerYear`, `DeletedAt`, `DeletedBy`, `DocumentAfterDays`, `HasBalance`, `IsActive`, `IsDeleted`, `MaxCarryForwardDays`, `Name`, `Paid`, `SortOrder`, `UpdatedAt`, `UpdatedBy`, `Version`)
VALUES (6, 'COMPASSIONATE', '2026-11-03 00:00:00.000000', 'system', FALSE, 5.0, NULL, NULL, NULL, TRUE, TRUE, FALSE, 0.0, 'Compassionate leave', TRUE, 6, NULL, NULL, '00000000-0000-0000-0030-000000000006');
SELECT ROW_COUNT();

INSERT INTO `LeaveTypes` (`Id`, `Code`, `CreatedAt`, `CreatedBy`, `DaysByGrade`, `DaysPerYear`, `DeletedAt`, `DeletedBy`, `DocumentAfterDays`, `HasBalance`, `IsActive`, `IsDeleted`, `MaxCarryForwardDays`, `Name`, `Paid`, `SortOrder`, `UpdatedAt`, `UpdatedBy`, `Version`)
VALUES (7, 'STUDY', '2026-11-03 00:00:00.000000', 'system', FALSE, 0.0, NULL, NULL, 0, FALSE, TRUE, FALSE, 0.0, 'Study leave', TRUE, 7, NULL, NULL, '00000000-0000-0000-0030-000000000007');
SELECT ROW_COUNT();

INSERT INTO `LeaveTypes` (`Id`, `Code`, `CreatedAt`, `CreatedBy`, `DaysByGrade`, `DaysPerYear`, `DeletedAt`, `DeletedBy`, `DocumentAfterDays`, `HasBalance`, `IsActive`, `IsDeleted`, `MaxCarryForwardDays`, `Name`, `Paid`, `SortOrder`, `UpdatedAt`, `UpdatedBy`, `Version`)
VALUES (8, 'UNPAID', '2026-11-03 00:00:00.000000', 'system', FALSE, 0.0, NULL, NULL, NULL, FALSE, TRUE, FALSE, 0.0, 'Unpaid leave', FALSE, 8, NULL, NULL, '00000000-0000-0000-0030-000000000008');
SELECT ROW_COUNT();


CREATE UNIQUE INDEX `IX_LeaveBalances_EmployeeId_LeaveTypeId_Year` ON `LeaveBalances` (`EmployeeId`, `LeaveTypeId`, `Year`);

CREATE INDEX `IX_LeaveBalances_IsDeleted` ON `LeaveBalances` (`IsDeleted`);

CREATE INDEX `IX_LeaveBalances_LeaveTypeId` ON `LeaveBalances` (`LeaveTypeId`);

CREATE INDEX `IX_LeaveGradeEntitlements_GradeId` ON `LeaveGradeEntitlements` (`GradeId`);

CREATE INDEX `IX_LeaveGradeEntitlements_IsDeleted` ON `LeaveGradeEntitlements` (`IsDeleted`);

CREATE INDEX `IX_LeaveGradeEntitlements_LeaveTypeId_GradeId` ON `LeaveGradeEntitlements` (`LeaveTypeId`, `GradeId`);

CREATE INDEX `IX_LeaveRequestActions_ActorUserId` ON `LeaveRequestActions` (`ActorUserId`);

CREATE INDEX `IX_LeaveRequestActions_IsDeleted` ON `LeaveRequestActions` (`IsDeleted`);

CREATE INDEX `IX_LeaveRequestActions_LeaveRequestId_ActionAt` ON `LeaveRequestActions` (`LeaveRequestId`, `ActionAt`);

CREATE INDEX `IX_LeaveRequests_DepartmentId_StartDate` ON `LeaveRequests` (`DepartmentId`, `StartDate`);

CREATE INDEX `IX_LeaveRequests_EmployeeId_StartDate` ON `LeaveRequests` (`EmployeeId`, `StartDate`);

CREATE INDEX `IX_LeaveRequests_EmployeeUserId` ON `LeaveRequests` (`EmployeeUserId`);

CREATE INDEX `IX_LeaveRequests_IsDeleted` ON `LeaveRequests` (`IsDeleted`);

CREATE INDEX `IX_LeaveRequests_LeaveTypeId` ON `LeaveRequests` (`LeaveTypeId`);

CREATE INDEX `IX_LeaveRequests_ManagerUserId` ON `LeaveRequests` (`ManagerUserId`);

CREATE UNIQUE INDEX `IX_LeaveRequests_Number` ON `LeaveRequests` (`Number`);

CREATE INDEX `IX_LeaveRequests_RaisedByUserId` ON `LeaveRequests` (`RaisedByUserId`);

CREATE INDEX `IX_LeaveRequests_ReliefUserId` ON `LeaveRequests` (`ReliefUserId`);

CREATE INDEX `IX_LeaveRequests_Status_StartDate` ON `LeaveRequests` (`Status`, `StartDate`);

CREATE UNIQUE INDEX `IX_LeaveTypes_Code` ON `LeaveTypes` (`Code`);

CREATE INDEX `IX_LeaveTypes_IsDeleted` ON `LeaveTypes` (`IsDeleted`);

CREATE INDEX `IX_PublicHolidays_Date` ON `PublicHolidays` (`Date`);

CREATE INDEX `IX_PublicHolidays_IsDeleted` ON `PublicHolidays` (`IsDeleted`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261201095332_Phase30_Leave', '10.0.14');

COMMIT;

