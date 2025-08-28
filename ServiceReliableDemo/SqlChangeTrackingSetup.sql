-- Run this once (with appropriate permissions) to enable SQL Server Change Tracking

-- 1) Enable at database level
ALTER DATABASE [ServiceReliableDemo]
SET CHANGE_TRACKING = ON
(CHANGE_RETENTION = 7 DAYS, AUTO_CLEANUP = ON);
GO

-- 2) Enable for the table you want to project
ALTER TABLE [dbo].[ServiceRequests]
ENABLE CHANGE_TRACKING
WITH (TRACK_COLUMNS_UPDATED = OFF);
GO

-- Optional sanity checks
SELECT CHANGE_TRACKING_CURRENT_VERSION() AS CurrentVersion;
SELECT CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID('dbo.ServiceRequests')) AS MinValidVersion;