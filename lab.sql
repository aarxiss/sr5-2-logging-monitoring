/* СР 5.2. Демонстраційна база та контрольні запити для SQL Server 2022. */
USE master;
GO

IF DB_ID(N'SR52Lab') IS NULL
    CREATE DATABASE SR52Lab;
GO
ALTER DATABASE SR52Lab SET QUERY_STORE = ON
    (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL,
     DATA_FLUSH_INTERVAL_SECONDS = 60);
GO
USE SR52Lab;
GO
IF OBJECT_ID(N'dbo.MonitoredRow', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.MonitoredRow
    (
        Id int NOT NULL CONSTRAINT PK_MonitoredRow PRIMARY KEY,
        Value int NOT NULL,
        Note nvarchar(100) NOT NULL
    );
    INSERT dbo.MonitoredRow(Id, Value, Note)
    VALUES (1, 10, N'Контрольований рядок'),
           (2, 20, N'Тестовий рядок');
END;
GO

USE master;
GO
IF EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = N'SR52_Demo')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.dm_xe_sessions WHERE name = N'SR52_Demo')
        ALTER EVENT SESSION SR52_Demo ON SERVER STATE = STOP;
    DROP EVENT SESSION SR52_Demo ON SERVER;
END;
GO
CREATE EVENT SESSION SR52_Demo ON SERVER
ADD EVENT sqlserver.sql_statement_completed
(
    ACTION(sqlserver.sql_text, sqlserver.database_name, sqlserver.client_app_name)
),
ADD EVENT sqlserver.error_reported
(
    ACTION(sqlserver.sql_text, sqlserver.database_name, sqlserver.client_app_name)
    WHERE ([severity] >= 11)
)
ADD TARGET package0.ring_buffer
WITH (MAX_MEMORY = 1024 KB, EVENT_RETENTION_MODE = ALLOW_SINGLE_EVENT_LOSS,
      MAX_DISPATCH_LATENCY = 1 SECONDS, STARTUP_STATE = OFF);
GO
ALTER EVENT SESSION SR52_Demo ON SERVER STATE = START;
GO

/* Перевірка активного сеансу XE. */
SELECT s.name AS session_name, s.create_time, t.target_name
FROM sys.dm_xe_sessions AS s
JOIN sys.dm_xe_session_targets AS t ON t.event_session_address = s.address
WHERE s.name = N'SR52_Demo';
GO

/* Знімок поточного використання журналу транзакцій бази SR52Lab. */
SELECT DB_NAME(database_id) AS database_name,
       total_log_size_in_bytes / 1024.0 AS total_log_kb,
       used_log_space_in_bytes / 1024.0 AS used_log_kb,
       used_log_space_in_percent
FROM SR52Lab.sys.dm_db_log_space_usage;
GO

/* Історія виконання у Query Store. */
SELECT TOP (20)
       rs.last_execution_time,
       rs.count_executions,
       CAST(rs.avg_duration / 1000.0 AS decimal(12,2)) AS avg_duration_ms,
       qt.query_sql_text
FROM SR52Lab.sys.query_store_runtime_stats AS rs
JOIN SR52Lab.sys.query_store_plan AS p ON p.plan_id = rs.plan_id
JOIN SR52Lab.sys.query_store_query AS q ON q.query_id = p.query_id
JOIN SR52Lab.sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
ORDER BY rs.last_execution_time DESC;
GO

/* Події з ring_buffer XE: текст SQL, база, час, назва події. */
;WITH rb AS
(
    SELECT TRY_CAST(t.target_data AS xml) AS payload
    FROM sys.dm_xe_sessions AS s
    JOIN sys.dm_xe_session_targets AS t ON t.event_session_address = s.address
    WHERE s.name = N'SR52_Demo' AND t.target_name = N'ring_buffer'
)
SELECT TOP (30)
       e.event_xml.value('(@name)[1]', 'nvarchar(100)') AS event_name,
       e.event_xml.value('(@timestamp)[1]', 'nvarchar(40)') AS event_time_utc,
       e.event_xml.value('(action[@name="database_name"]/value/text())[1]', 'nvarchar(128)') AS database_name,
       e.event_xml.value('(action[@name="sql_text"]/value/text())[1]', 'nvarchar(2000)') AS sql_text
FROM rb
CROSS APPLY rb.payload.nodes('/RingBufferTarget/event') AS e(event_xml)
ORDER BY event_time_utc DESC;
GO

/* Текучі очікування та блокування (працює під час активного блокування). */
SELECT r.session_id, r.blocking_session_id, r.status, r.wait_type,
       r.wait_time, DB_NAME(r.database_id) AS database_name,
       SUBSTRING(txt.text, (r.statement_start_offset / 2) + 1,
         ((CASE r.statement_end_offset WHEN -1 THEN DATALENGTH(txt.text)
                 ELSE r.statement_end_offset END - r.statement_start_offset) / 2) + 1) AS statement_text
FROM sys.dm_exec_requests AS r
CROSS APPLY sys.dm_exec_sql_text(r.sql_handle) AS txt
WHERE r.session_id <> @@SPID AND r.blocking_session_id <> 0;
GO

/* Системний error log: останні записи без зміни конфігурації. */
EXEC master.dbo.sp_readerrorlog 0, 1;
GO
