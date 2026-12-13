using System.Data;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace SR52Demo;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

internal sealed class MainForm : Form
{
    private const string Server = "localhost";
    private const string LabDb = "SR52Lab";
    private const string XeName = "SR52_Demo";
    private readonly string connectionString = $"Server={Server};Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;Application Name=SR52-Monitoring-Demo;Connect Timeout=5";
    private readonly RichTextBox output = new();
    private readonly FlowLayoutPanel buttons = new();

    public MainForm()
    {
        Text = "СР 5.2 | SQL Server 2022 — логування та моніторинг";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(920, 620);
        Size = new Size(1120, 760);
        BackColor = Color.FromArgb(246, 248, 251);

        var title = new Label
        {
            Text = "СР 5.2  |  ЛОГУВАННЯ ТА МОНІТОРИНГ SQL SERVER 2022",
            Font = new Font("Segoe UI Semibold", 16), ForeColor = Color.FromArgb(24, 42, 66),
            Location = new Point(22, 16), Size = new Size(1050, 40)
        };
        var subtitle = new Label
        {
            Text = $"Екземпляр: {Server}    |    База лабораторної: {LabDb}    |    Підключення: Windows Integrated Security",
            Font = new Font("Segoe UI", 10), ForeColor = Color.FromArgb(70, 82, 96),
            Location = new Point(24, 58), Size = new Size(1050, 26)
        };
        buttons.Location = new Point(22, 96);
        buttons.Size = new Size(1060, 46);
        buttons.WrapContents = false;
        buttons.AutoScroll = true;

        output.Location = new Point(22, 154);
        output.Size = new Size(1060, 540);
        output.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        output.ReadOnly = true;
        output.BackColor = Color.White;
        output.ForeColor = Color.FromArgb(28, 38, 50);
        output.Font = new Font("Consolas", 10);
        output.BorderStyle = BorderStyle.FixedSingle;
        output.Text = "Мета демонстрації\n  На SQL Server 2022 показати дані Extended Events, Query Store,\n  DMV журналу транзакцій і спостереження за блокуваннями.\n\nПослідовність\n  1. Підготувати ізольовану БД SR52Lab та XEvent-сеанс.\n  2. Зібрати події виконаних операторів і помилку.\n  3. Переглянути Query Store і використання журналу.\n  4. Відтворити блокування двома сесіями та побачити блокувальника.\n\nПідключення використовує Windows Integrated Security; пароль не зберігається.";

        Controls.AddRange([title, subtitle, buttons, output]);
        AddButton("1. Підготувати БД та XEvent", Setup);
        AddButton("2. Зібрати XEvent", CaptureEvents);
        AddButton("3. Query Store та журнал", QueryStoreAndLog);
        AddButton("4. Показати блокування", BlockingDemo);
        AddButton("Очистити вивід", () => { output.Clear(); return Task.CompletedTask; });
    }

    private void AddButton(string text, Func<Task> action)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, Height = 36,
            Margin = new Padding(0, 0, 8, 0), FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(32, 89, 145), ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 9), Padding = new Padding(8, 2, 8, 2)
        };
        button.Click += async (_, _) =>
        {
            buttons.Enabled = false;
            try { await action(); }
            catch (Exception error) { Section("ПОМИЛКА ВИКОНАННЯ", error.GetBaseException().Message); }
            finally { buttons.Enabled = true; }
        };
        buttons.Controls.Add(button);
    }

    private void Section(string title, string body)
    {
        output.AppendText($"\r\n{title}\r\n{new string('=', Math.Min(76, title.Length))}\r\n{body}\r\n");
        output.SelectionStart = output.TextLength;
        output.ScrollToCaret();
        Application.DoEvents();
    }

    private SqlConnection Connect(string database = "master", string appName = "SR52-Monitoring-Demo")
    {
        var builder = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = database, ApplicationName = appName };
        var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        return connection;
    }

    private void Execute(string sql, string database = "master")
    {
        using var connection = Connect(database);
        using var command = new SqlCommand(sql, connection) { CommandTimeout = 30 };
        command.ExecuteNonQuery();
    }

    private DataTable Query(string sql, string database = "master")
    {
        using var connection = Connect(database);
        using var command = new SqlCommand(sql, connection) { CommandTimeout = 20 };
        using var adapter = new SqlDataAdapter(command);
        var result = new DataTable();
        adapter.Fill(result);
        return result;
    }

    private static string Table(DataTable table, int limit = 10)
    {
        if (table.Rows.Count == 0) return "(рядків немає)";
        var cols = table.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToArray();
        var widths = cols.ToDictionary(c => c, c => Math.Clamp(Math.Max(8, Math.Max(c.Length,
            table.Rows.Cast<DataRow>().Take(limit).Select(r => Convert.ToString(r[c])?.Length ?? 0).Max())), 8, 48));
        var lines = new List<string>
        {
            string.Join(" | ", cols.Select(c => c.PadRight(widths[c]))),
            string.Join("-+-", cols.Select(c => new string('-', widths[c])))
        };
        foreach (DataRow row in table.Rows.Cast<DataRow>().Take(limit))
        {
            lines.Add(string.Join(" | ", cols.Select(c =>
            {
                var value = Convert.ToString(row[c]) ?? "NULL";
                if (value.Length > widths[c]) value = value[..Math.Max(1, widths[c] - 3)] + "...";
                return value.PadRight(widths[c]);
            })));
        }
        if (table.Rows.Count > limit) lines.Add($"... ще {table.Rows.Count - limit} рядків");
        return string.Join(Environment.NewLine, lines);
    }

    private async Task Setup()
    {
        Section("ПІДГОТОВКА", "Створюю ізольовану базу SR52Lab, тестову таблицю, вмикаю Query Store та запускаю XEvent-сеанс із ціллю ring_buffer.");
        var sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "lab.sql"), Encoding.UTF8);
        using (var connection = Connect())
        {
            foreach (var batch in Regex.Split(sql, @"(?im)^\s*GO\s*;?\s*$"))
            {
                if (string.IsNullOrWhiteSpace(batch)) continue;
                using var command = new SqlCommand(batch, connection) { CommandTimeout = 30 };
                command.ExecuteNonQuery();
            }
        }
        var result = Query("SELECT @@SERVERNAME AS instance_name, SERVERPROPERTY('ProductVersion') AS version, SERVERPROPERTY('Edition') AS edition, IS_SRVROLEMEMBER('sysadmin') AS is_sysadmin;");
        Section("СТАН ЕКЗЕМПЛЯРА", Table(result));
        Section("РЕЗУЛЬТАТ", "Лабораторну базу налаштовано. Далі можна зібрати події, історію запитів і приклад блокування.");
        await Task.CompletedTask;
    }

    private async Task CaptureEvents()
    {
        Section("EXTENDED EVENTS", "Виконую контрольні SQL-оператори та оброблену помилку ділення на нуль. Сеанс записує sql_statement_completed та error_reported до ring_buffer.");
        Execute(@"
SELECT COUNT(*) AS monitored_rows FROM dbo.MonitoredRow;
SELECT Id, Value FROM dbo.MonitoredRow WHERE Id = 1;
BEGIN TRY SELECT 10 / 0 AS expected_error; END TRY
BEGIN CATCH SELECT ERROR_NUMBER() AS caught_error_number, ERROR_MESSAGE() AS caught_error_message; END CATCH;", LabDb);
        await Task.Delay(1300);
        var events = Query(@"
;WITH rb AS
(
 SELECT TRY_CAST(t.target_data AS xml) AS payload
 FROM sys.dm_xe_sessions AS s JOIN sys.dm_xe_session_targets AS t ON t.event_session_address=s.address
 WHERE s.name=N'SR52_Demo' AND t.target_name=N'ring_buffer'
)
SELECT TOP(14)
 e.event_xml.value('(@name)[1]','nvarchar(50)') AS event_name,
 e.event_xml.value('(@timestamp)[1]','nvarchar(40)') AS event_utc,
 e.event_xml.value('(action[@name=""database_name""]/value/text())[1]','nvarchar(40)') AS database_name,
 e.event_xml.value('(action[@name=""sql_text""]/value/text())[1]','nvarchar(180)') AS sql_text
FROM rb CROSS APPLY rb.payload.nodes('/RingBufferTarget/event') AS e(event_xml)
ORDER BY event_utc DESC;");
        Section("ПОДІЇ З XEVENT RING_BUFFER", Table(events, 8));
        await Task.CompletedTask;
    }

    private async Task QueryStoreAndLog()
    {
        Section("QUERY STORE", "Генерую контрольні запити, щоб Query Store зберіг їхні тексти, плани та агреговану статистику виконання.");
        for (var i = 1; i <= 8; i++)
            Execute($"/* SR52_sample_{i} */ SELECT COUNT_BIG(*) AS row_count FROM dbo.MonitoredRow WHERE Value >= {i};", LabDb);
        await Task.Delay(2000);
        var qs = Query(@"
SELECT TOP(8) rs.last_execution_time, rs.count_executions,
       CAST(rs.avg_duration/1000.0 AS decimal(10,2)) AS avg_duration_ms,
       REPLACE(qt.query_sql_text, CHAR(10), ' ') AS query_text
FROM SR52Lab.sys.query_store_runtime_stats AS rs
JOIN SR52Lab.sys.query_store_plan AS p ON p.plan_id=rs.plan_id
JOIN SR52Lab.sys.query_store_query AS q ON q.query_id=p.query_id
JOIN SR52Lab.sys.query_store_query_text AS qt ON qt.query_text_id=q.query_text_id
ORDER BY rs.last_execution_time DESC;");
        Section("ІСТОРІЯ ВИКОНАННЯ З QUERY STORE", Table(qs, 8));
        var log = Query(@"
SELECT DB_NAME(database_id) AS database_name,
       CAST(total_log_size_in_bytes/1024.0 AS decimal(12,2)) AS total_log_kb,
       CAST(used_log_space_in_bytes/1024.0 AS decimal(12,2)) AS used_log_kb,
       CAST(used_log_space_in_percent AS decimal(6,2)) AS used_percent
FROM SR52Lab.sys.dm_db_log_space_usage;");
        Section("ВИКОРИСТАННЯ ЖУРНАЛУ ТРАНЗАКЦІЙ", Table(log));
        Section("ІНТЕРПРЕТАЦІЯ", "Query Store зберігає історію операторів і планів. DMV показує зайнятий обсяг журналу; це не текстовий аудит кожного SELECT.");
    }

    private async Task BlockingDemo()
    {
        Section("БЛОКУВАННЯ: КРОК 1", "Сесія A відкриває транзакцію та утримує X-lock на тестовому рядку.");
        using var a = Connect(LabDb, "SR52_Lock_A");
        using var b = Connect(LabDb, "SR52_Lock_B");
        using var observer = Connect("master", "SR52_Lock_Observer");
        var txStarted = false;
        Task<object?>? blockedRead = null;
        try
        {
            using var lockCommand = new SqlCommand("BEGIN TRAN; UPDATE dbo.MonitoredRow WITH (ROWLOCK) SET Value=Value+1 WHERE Id=1; SELECT @@SPID;", a);
            var spidA = Convert.ToInt32(lockCommand.ExecuteScalar());
            txStarted = true;
            using var sidCommand = new SqlCommand("SELECT @@SPID;", b);
            var spidB = Convert.ToInt32(sidCommand.ExecuteScalar());
            using var readCommand = new SqlCommand("SELECT Value FROM dbo.MonitoredRow WITH (ROWLOCK) WHERE Id=1;", b) { CommandTimeout = 15 };
            blockedRead = readCommand.ExecuteScalarAsync();
            Section("БЛОКУВАННЯ: КРОК 2", $"Сесія B ({spidB}) очікує X-lock від сесії A ({spidA}). Перевіряю sys.dm_exec_requests.");
            await Task.Delay(800);
            using var command = new SqlCommand(@"
SELECT session_id, blocking_session_id, status, wait_type, wait_time AS wait_time_ms,
       DB_NAME(database_id) AS database_name
FROM sys.dm_exec_requests WHERE session_id=@sid;", observer);
            command.Parameters.Add("@sid", SqlDbType.Int).Value = spidB;
            var blocked = new DataTable();
            using (var adapter = new SqlDataAdapter(command)) adapter.Fill(blocked);
            Section("БЛОКУВАННЯ: СПОСТЕРЕЖЕННЯ DMV", Table(blocked));
            using var rollback = new SqlCommand("ROLLBACK TRAN;", a);
            rollback.ExecuteNonQuery();
            txStarted = false;
            var value = await blockedRead;
            Section("БЛОКУВАННЯ: ВІДНОВЛЕННЯ", $"Транзакцію сесії A відкочено. Після звільнення блокування запит B завершився; значення рядка: {value}.");
        }
        finally
        {
            if (txStarted)
            {
                try { using var rollback = new SqlCommand("IF @@TRANCOUNT > 0 ROLLBACK TRAN;", a); rollback.ExecuteNonQuery(); } catch { }
            }
        }
    }
}
