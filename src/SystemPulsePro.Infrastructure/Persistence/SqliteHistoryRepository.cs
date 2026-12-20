using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Persistence;

public sealed class SqliteHistoryRepository : IHistoryRepository, IDisposable
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private SqliteConnection? _sharedConnection;
    private int _samplesSinceCheckpoint;
    private bool _disposed;

    public string DatabasePath { get; }

    public SqliteHistoryRepository(string? customDatabasePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customDatabasePath))
        {
            DatabasePath = customDatabasePath;
        }
        else
        {
            string portableMarker = Path.Combine(AppContext.BaseDirectory, "portable.mode");
            DatabasePath = File.Exists(portableMarker)
                ? Path.Combine(AppContext.BaseDirectory, "data", "history.db")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro", "history.db");
        }

        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 5,
            Pooling = true
        }.ToString();
    }

    private async Task<SqliteConnection> GetOpenConnectionAsync(CancellationToken cancellationToken)
    {
        if (_sharedConnection is not null && _sharedConnection.State == global::System.Data.ConnectionState.Open)
            return _sharedConnection;

        if (_sharedConnection is not null)
        {
            try { await _sharedConnection.DisposeAsync(); } catch { }
            _sharedConnection = null;
        }

        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);
        _sharedConnection = conn;
        return conn;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA busy_timeout = 5000;
                PRAGMA cache_size = -2000;
                PRAGMA wal_autocheckpoint = 200;

                CREATE TABLE IF NOT EXISTS telemetry_samples (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp_utc TEXT NOT NULL,
                    cpu_load REAL,
                    cpu_temp REAL,
                    cpu_power REAL,
                    gpu_load REAL,
                    gpu_temp REAL,
                    gpu_power REAL,
                    ram_usage REAL,
                    max_storage_temp REAL,
                    system_power REAL,
                    system_power_estimated INTEGER NOT NULL DEFAULT 0,
                    health_score INTEGER
                );
                CREATE INDEX IF NOT EXISTS idx_telemetry_ts ON telemetry_samples(timestamp_utc);

                CREATE TABLE IF NOT EXISTS alert_events (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp_utc TEXT NOT NULL,
                    rule_id TEXT NOT NULL,
                    rule_name TEXT NOT NULL,
                    metric INTEGER NOT NULL,
                    severity INTEGER NOT NULL,
                    component_name TEXT NOT NULL,
                    measured_value REAL NOT NULL,
                    threshold_value REAL NOT NULL,
                    unit TEXT NOT NULL,
                    message TEXT NOT NULL,
                    acknowledged INTEGER NOT NULL DEFAULT 0
                );
                CREATE INDEX IF NOT EXISTS idx_alerts_ts ON alert_events(timestamp_utc);

                CREATE TABLE IF NOT EXISTS benchmark_runs (
                    id TEXT PRIMARY KEY,
                    executed_at_utc TEXT NOT NULL,
                    target_drive TEXT NOT NULL,
                    drive_model TEXT NOT NULL,
                    engine_used TEXT NOT NULL,
                    test_size_mb INTEGER NOT NULL,
                    duration_sec INTEGER NOT NULL,
                    read_only INTEGER NOT NULL,
                    seq_read_mbs REAL,
                    seq_write_mbs REAL,
                    rand4k_read_mbs REAL,
                    rand4k_write_mbs REAL,
                    rand4k_read_iops REAL,
                    rand4k_write_iops REAL,
                    rand4k_read_lat REAL,
                    rand4k_write_lat REAL,
                    phases_json TEXT,
                    notes TEXT,
                    succeeded INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS energy_daily (
                    date_local TEXT PRIMARY KEY,
                    measured_wh REAL NOT NULL DEFAULT 0,
                    estimated_wh REAL NOT NULL DEFAULT 0,
                    wall_wh REAL NOT NULL DEFAULT 0,
                    peak_watts REAL NOT NULL DEFAULT 0,
                    sum_watts REAL NOT NULL DEFAULT 0,
                    sample_count INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS diagnostic_runs (
                    id TEXT PRIMARY KEY,
                    tool_kind TEXT NOT NULL,
                    executed_at_utc TEXT NOT NULL,
                    payload_json TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_diag_runs_tool_ts ON diagnostic_runs(tool_kind, executed_at_utc DESC);

                CREATE TABLE IF NOT EXISTS schema_meta (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS storage_health_history (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    drive_uid TEXT NOT NULL,
                    display_model TEXT NOT NULL,
                    interface_bus TEXT NOT NULL,
                    media_kind TEXT NOT NULL,
                    captured_utc TEXT NOT NULL,
                    health_state TEXT NOT NULL,
                    payload_json TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_storage_hist_drive_ts ON storage_health_history(drive_uid, captured_utc DESC);

                CREATE TABLE IF NOT EXISTS blackbox_checkpoints (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    session_id TEXT NOT NULL,
                    captured_utc TEXT NOT NULL,
                    payload_json TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_blackbox_ts ON blackbox_checkpoints(captured_utc DESC);

                CREATE TABLE IF NOT EXISTS crash_incidents (
                    id TEXT PRIMARY KEY,
                    occurred_utc TEXT NOT NULL,
                    provider TEXT NOT NULL,
                    event_id INTEGER NOT NULL,
                    payload_json TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_crash_ts ON crash_incidents(occurred_utc DESC);

                INSERT OR REPLACE INTO schema_meta(key, value) VALUES ('schema_version', '2');
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task InsertSampleAsync(TelemetryHistorySample sample, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO telemetry_samples (
                    timestamp_utc, cpu_load, cpu_temp, cpu_power,
                    gpu_load, gpu_temp, gpu_power, ram_usage,
                    max_storage_temp, system_power, system_power_estimated, health_score)
                VALUES (
                    $ts, $cpuLoad, $cpuTemp, $cpuPower,
                    $gpuLoad, $gpuTemp, $gpuPower, $ram,
                    $diskTemp, $sysPower, $isEst, $health);
                """;
            cmd.Parameters.AddWithValue("$ts", sample.TimestampUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$cpuLoad", DbVal(sample.CpuLoadPercent));
            cmd.Parameters.AddWithValue("$cpuTemp", DbVal(sample.CpuTempC));
            cmd.Parameters.AddWithValue("$cpuPower", DbVal(sample.CpuPowerWatts));
            cmd.Parameters.AddWithValue("$gpuLoad", DbVal(sample.GpuLoadPercent));
            cmd.Parameters.AddWithValue("$gpuTemp", DbVal(sample.GpuTempC));
            cmd.Parameters.AddWithValue("$gpuPower", DbVal(sample.GpuPowerWatts));
            cmd.Parameters.AddWithValue("$ram", DbVal(sample.RamUsagePercent));
            cmd.Parameters.AddWithValue("$diskTemp", DbVal(sample.MaxStorageTempC));
            cmd.Parameters.AddWithValue("$sysPower", DbVal(sample.SystemPowerWatts));
            cmd.Parameters.AddWithValue("$isEst", sample.IsSystemPowerEstimated ? 1 : 0);
            cmd.Parameters.AddWithValue("$health", DbVal(sample.HealthScore));

            await cmd.ExecuteNonQueryAsync(cancellationToken);

            // Periodic passive WAL checkpoint (~every 5 minutes) keeps history.db-wal bounded during long passive runs
            if (++_samplesSinceCheckpoint >= 60)
            {
                _samplesSinceCheckpoint = 0;
                try
                {
                    await using var cp = conn.CreateCommand();
                    cp.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
                    await cp.ExecuteNonQueryAsync(cancellationToken);
                }
                catch { }
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<TelemetryHistorySample>> QuerySamplesAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int maxPoints = 600,
        CancellationToken cancellationToken = default)
    {
        var raw = new List<TelemetryHistorySample>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, cpu_load, cpu_temp, cpu_power,
                   gpu_load, gpu_temp, gpu_power, ram_usage,
                   max_storage_temp, system_power, system_power_estimated, health_score
            FROM telemetry_samples
            WHERE timestamp_utc >= $from AND timestamp_utc <= $to
            ORDER BY timestamp_utc ASC;
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$to", toUtc.ToString("O", CultureInfo.InvariantCulture));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            raw.Add(new TelemetryHistorySample(
                reader.GetInt64(0),
                DateTime.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                ReadNullableDouble(reader, 2),
                ReadNullableDouble(reader, 3),
                ReadNullableDouble(reader, 4),
                ReadNullableDouble(reader, 5),
                ReadNullableDouble(reader, 6),
                ReadNullableDouble(reader, 7),
                ReadNullableDouble(reader, 8),
                ReadNullableDouble(reader, 9),
                ReadNullableDouble(reader, 10),
                reader.GetInt32(11) == 1,
                ReadNullableInt(reader, 12)));
        }

        if (maxPoints <= 0 || raw.Count <= maxPoints)
            return raw;

        var step = (double)raw.Count / maxPoints;
        var sampled = new List<TelemetryHistorySample>(maxPoints);
        for (int i = 0; i < maxPoints; i++)
        {
            int idx = Math.Min(raw.Count - 1, (int)(i * step));
            sampled.Add(raw[idx]);
        }

        return sampled;
    }

    public async Task<long> InsertAlertEventAsync(AlertEvent alertEvent, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO alert_events (
                    timestamp_utc, rule_id, rule_name, metric, severity,
                    component_name, measured_value, threshold_value, unit, message, acknowledged)
                VALUES (
                    $ts, $rid, $rname, $metric, $sev,
                    $comp, $val, $thresh, $unit, $msg, $ack);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$ts", alertEvent.TimestampUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$rid", alertEvent.RuleId);
            cmd.Parameters.AddWithValue("$rname", alertEvent.RuleName);
            cmd.Parameters.AddWithValue("$metric", (int)alertEvent.Metric);
            cmd.Parameters.AddWithValue("$sev", (int)alertEvent.Severity);
            cmd.Parameters.AddWithValue("$comp", alertEvent.ComponentName);
            cmd.Parameters.AddWithValue("$val", alertEvent.MeasuredValue);
            cmd.Parameters.AddWithValue("$thresh", alertEvent.ThresholdValue);
            cmd.Parameters.AddWithValue("$unit", alertEvent.Unit);
            cmd.Parameters.AddWithValue("$msg", alertEvent.Message);
            cmd.Parameters.AddWithValue("$ack", alertEvent.IsAcknowledged ? 1 : 0);

            var id = (long)(await cmd.ExecuteScalarAsync(cancellationToken) ?? 0L);
            return id;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<AlertEvent>> GetAlertEventsAsync(int limit = 200, CancellationToken cancellationToken = default)
    {
        var list = new List<AlertEvent>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, rule_id, rule_name, metric, severity,
                   component_name, measured_value, threshold_value, unit, message, acknowledged
            FROM alert_events
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 2000));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new AlertEvent(
                reader.GetInt64(0),
                DateTime.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(2),
                reader.GetString(3),
                (AlertMetricType)reader.GetInt32(4),
                (AlertSeverity)reader.GetInt32(5),
                reader.GetString(6),
                reader.GetDouble(7),
                reader.GetDouble(8),
                reader.GetString(9),
                reader.GetString(10),
                reader.GetInt32(11) == 1));
        }

        return list;
    }

    public async Task AcknowledgeAlertAsync(long alertId, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE alert_events SET acknowledged = 1 WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", alertId);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task AcknowledgeAllAlertsAsync(CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE alert_events SET acknowledged = 1;";
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ClearAlertsAsync(CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM alert_events;";
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task InsertBenchmarkResultAsync(BenchmarkRunResult result, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO benchmark_runs (
                    id, executed_at_utc, target_drive, drive_model, engine_used,
                    test_size_mb, duration_sec, read_only,
                    seq_read_mbs, seq_write_mbs, rand4k_read_mbs, rand4k_write_mbs,
                    rand4k_read_iops, rand4k_write_iops, rand4k_read_lat, rand4k_write_lat,
                    phases_json, notes, succeeded)
                VALUES (
                    $id, $dt, $drv, $model, $eng,
                    $sz, $dur, $ro,
                    $sr, $sw, $rr, $rw,
                    $rri, $rwi, $rrl, $rwl,
                    $pjson, $notes, $ok);
                """;
            cmd.Parameters.AddWithValue("$id", result.Id);
            cmd.Parameters.AddWithValue("$dt", result.ExecutedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$drv", result.TargetDrive);
            cmd.Parameters.AddWithValue("$model", result.DriveModel);
            cmd.Parameters.AddWithValue("$eng", result.EngineUsed);
            cmd.Parameters.AddWithValue("$sz", result.TestFileSizeMb);
            cmd.Parameters.AddWithValue("$dur", result.DurationSecondsPerPhase);
            cmd.Parameters.AddWithValue("$ro", result.ReadOnlyMode ? 1 : 0);
            cmd.Parameters.AddWithValue("$sr", DbVal(result.SequentialReadMbPerSec));
            cmd.Parameters.AddWithValue("$sw", DbVal(result.SequentialWriteMbPerSec));
            cmd.Parameters.AddWithValue("$rr", DbVal(result.Random4KReadMbPerSec));
            cmd.Parameters.AddWithValue("$rw", DbVal(result.Random4KWriteMbPerSec));
            cmd.Parameters.AddWithValue("$rri", DbVal(result.Random4KReadIops));
            cmd.Parameters.AddWithValue("$rwi", DbVal(result.Random4KWriteIops));
            cmd.Parameters.AddWithValue("$rrl", DbVal(result.Random4KReadLatencyMs));
            cmd.Parameters.AddWithValue("$rwl", DbVal(result.Random4KWriteLatencyMs));
            cmd.Parameters.AddWithValue("$pjson", JsonSerializer.Serialize(result.Phases));
            cmd.Parameters.AddWithValue("$notes", DbVal(result.Notes));
            cmd.Parameters.AddWithValue("$ok", result.Succeeded ? 1 : 0);

            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<BenchmarkRunResult>> GetBenchmarkHistoryAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        var list = new List<BenchmarkRunResult>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, executed_at_utc, target_drive, drive_model, engine_used,
                   test_size_mb, duration_sec, read_only,
                   seq_read_mbs, seq_write_mbs, rand4k_read_mbs, rand4k_write_mbs,
                   rand4k_read_iops, rand4k_write_iops, rand4k_read_lat, rand4k_write_lat,
                   phases_json, notes, succeeded
            FROM benchmark_runs
            ORDER BY executed_at_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            IReadOnlyList<BenchmarkPhaseResult> phases = [];
            if (!reader.IsDBNull(16))
            {
                try
                {
                    phases = JsonSerializer.Deserialize<List<BenchmarkPhaseResult>>(reader.GetString(16)) ?? [];
                }
                catch { }
            }

            list.Add(new BenchmarkRunResult
            {
                Id = reader.GetString(0),
                ExecutedAtUtc = DateTime.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                TargetDrive = reader.GetString(2),
                DriveModel = reader.GetString(3),
                EngineUsed = reader.GetString(4),
                TestFileSizeMb = reader.GetInt32(5),
                DurationSecondsPerPhase = reader.GetInt32(6),
                ReadOnlyMode = reader.GetInt32(7) == 1,
                SequentialReadMbPerSec = ReadNullableDouble(reader, 8),
                SequentialWriteMbPerSec = ReadNullableDouble(reader, 9),
                Random4KReadMbPerSec = ReadNullableDouble(reader, 10),
                Random4KWriteMbPerSec = ReadNullableDouble(reader, 11),
                Random4KReadIops = ReadNullableDouble(reader, 12),
                Random4KWriteIops = ReadNullableDouble(reader, 13),
                Random4KReadLatencyMs = ReadNullableDouble(reader, 14),
                Random4KWriteLatencyMs = ReadNullableDouble(reader, 15),
                Phases = phases,
                Notes = reader.IsDBNull(17) ? null : reader.GetString(17),
                Succeeded = reader.GetInt32(18) == 1
            });
        }

        return list;
    }

    public async Task PruneOldSamplesAsync(int retentionDays, CancellationToken cancellationToken = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-Math.Clamp(retentionDays, 1, 365));
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM telemetry_samples WHERE timestamp_utc < $cutoff;";
            cmd.Parameters.AddWithValue("$cutoff", cutoff.ToString("O", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task PruneExcessRowsAsync(int maxRows, CancellationToken cancellationToken = default)
    {
        int cap = Math.Clamp(maxRows, 1, 5_000_000);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM telemetry_samples
                WHERE id NOT IN (
                    SELECT id FROM telemetry_samples ORDER BY id DESC LIMIT $cap
                );
                """;
            cmd.Parameters.AddWithValue("$cap", cap);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RecordEnergyDeltaAsync(
        DateTime localTimestamp,
        double measuredWhDelta,
        double estimatedWhDelta,
        double wallWhDelta,
        double currentWatts,
        CancellationToken cancellationToken = default)
    {
        if (measuredWhDelta <= 0 && estimatedWhDelta <= 0 && wallWhDelta <= 0 && currentWatts <= 0)
            return;

        string dateKey = localTimestamp.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO energy_daily (date_local, measured_wh, estimated_wh, wall_wh, peak_watts, sum_watts, sample_count)
                VALUES ($d, $m, $e, $w, $p, $s, 1)
                ON CONFLICT(date_local) DO UPDATE SET
                    measured_wh = measured_wh + excluded.measured_wh,
                    estimated_wh = estimated_wh + excluded.estimated_wh,
                    wall_wh = wall_wh + excluded.wall_wh,
                    peak_watts = MAX(peak_watts, excluded.peak_watts),
                    sum_watts = sum_watts + excluded.sum_watts,
                    sample_count = sample_count + 1;
                """;
            cmd.Parameters.AddWithValue("$d", dateKey);
            cmd.Parameters.AddWithValue("$m", Math.Max(0, measuredWhDelta));
            cmd.Parameters.AddWithValue("$e", Math.Max(0, estimatedWhDelta));
            cmd.Parameters.AddWithValue("$w", Math.Max(0, wallWhDelta));
            cmd.Parameters.AddWithValue("$p", Math.Max(0, currentWatts));
            cmd.Parameters.AddWithValue("$s", Math.Max(0, currentWatts));
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<DailyEnergySummary>> GetDailyEnergyHistoryAsync(int days = 30, CancellationToken cancellationToken = default)
    {
        var list = new List<DailyEnergySummary>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT date_local, measured_wh, estimated_wh, wall_wh, peak_watts, sum_watts, sample_count
            FROM energy_daily
            ORDER BY date_local DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(days, 1, 365));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            int count = Math.Max(1, reader.GetInt32(6));
            double sumW = reader.GetDouble(5);
            list.Add(new DailyEnergySummary(
                reader.GetString(0),
                Math.Round(reader.GetDouble(1), 3),
                Math.Round(reader.GetDouble(2), 3),
                Math.Round(reader.GetDouble(3), 3),
                Math.Round(reader.GetDouble(4), 1),
                Math.Round(sumW / count, 1),
                count));
        }

        return list;
    }

    public Task<long> GetDatabaseSizeBytesAsync(CancellationToken cancellationToken = default)
    {
        long size = 0;
        if (File.Exists(DatabasePath))
            size += new FileInfo(DatabasePath).Length;
        var wal = DatabasePath + "-wal";
        if (File.Exists(wal))
            size += new FileInfo(wal).Length;
        return Task.FromResult(size);
    }

    public async Task InsertDiagnosticRunAsync(DiagnosticRunRecord record, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO diagnostic_runs (id, tool_kind, executed_at_utc, payload_json)
                VALUES ($id, $tool, $ts, $json);
                """;
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$tool", record.ToolKind.ToString());
            cmd.Parameters.AddWithValue("$ts", record.ExecutedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(record));
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<DiagnosticRunRecord>> GetDiagnosticRunsAsync(
        DiagnosticToolKind? toolKind = null,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var list = new List<DiagnosticRunRecord>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        if (toolKind.HasValue)
        {
            cmd.CommandText = """
                SELECT payload_json FROM diagnostic_runs
                WHERE tool_kind = $tool
                ORDER BY executed_at_utc DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$tool", toolKind.Value.ToString());
        }
        else
        {
            cmd.CommandText = """
                SELECT payload_json FROM diagnostic_runs
                ORDER BY executed_at_utc DESC
                LIMIT $limit;
                """;
        }
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            try
            {
                var rec = JsonSerializer.Deserialize<DiagnosticRunRecord>(reader.GetString(0));
                if (rec is not null) list.Add(rec);
            }
            catch { }
        }
        return list;
    }

    public async Task<int> GetSchemaVersionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM schema_meta WHERE key = 'schema_version' LIMIT 1;";
            var val = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return int.TryParse(val?.ToString(), out int v) ? v : 1;
        }
        catch
        {
            return 1;
        }
    }

    public async Task InsertStorageHealthSnapshotAsync(StorageHealthSnapshotRecord snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO storage_health_history
                    (drive_uid, display_model, interface_bus, media_kind, captured_utc, health_state, payload_json)
                VALUES
                    ($uid, $model, $bus, $kind, $ts, $health, $json);
                """;
            cmd.Parameters.AddWithValue("$uid", snapshot.DriveUid);
            cmd.Parameters.AddWithValue("$model", snapshot.DisplayModel);
            cmd.Parameters.AddWithValue("$bus", snapshot.InterfaceBus);
            cmd.Parameters.AddWithValue("$kind", snapshot.MediaKind.ToString());
            cmd.Parameters.AddWithValue("$ts", snapshot.CapturedUtc.ToUniversalTime().ToString("O"));
            cmd.Parameters.AddWithValue("$health", snapshot.HealthState.ToString());
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(snapshot));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<StorageHealthSnapshotRecord>> GetStorageHealthHistoryAsync(
        string driveUid,
        DateTime fromUtc,
        DateTime toUtc,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        var list = new List<StorageHealthSnapshotRecord>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, payload_json
            FROM storage_health_history
            WHERE drive_uid = $uid AND captured_utc >= $from AND captured_utc <= $to
            ORDER BY captured_utc ASC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$uid", driveUid);
        cmd.Parameters.AddWithValue("$from", fromUtc.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 5000));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                long rowId = reader.GetInt64(0);
                var parsed = JsonSerializer.Deserialize<StorageHealthSnapshotRecord>(reader.GetString(1));
                if (parsed is not null)
                    list.Add(parsed with { Id = rowId });
            }
            catch { }
        }
        return list;
    }

    public async Task<IReadOnlyList<TrackedStorageDriveSummary>> GetTrackedStorageDrivesAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<TrackedStorageDriveSummary>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                h.drive_uid,
                h.display_model,
                h.interface_bus,
                h.media_kind,
                MIN(h.captured_utc) AS first_seen,
                MAX(h.captured_utc) AS last_seen,
                COUNT(*) AS cnt,
                (SELECT s.health_state FROM storage_health_history s
                 WHERE s.drive_uid = h.drive_uid ORDER BY s.captured_utc DESC LIMIT 1) AS latest_health
            FROM storage_health_history h
            GROUP BY h.drive_uid
            ORDER BY last_seen DESC;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var kind = Enum.TryParse<StorageMediaKind>(reader.GetString(3), out var mk) ? mk : StorageMediaKind.Unknown;
                var first = DateTime.TryParse(reader.GetString(4), out var f) ? f.ToUniversalTime() : DateTime.UtcNow;
                var last = DateTime.TryParse(reader.GetString(5), out var l) ? l.ToUniversalTime() : DateTime.UtcNow;
                var health = Enum.TryParse<HealthState>(reader.IsDBNull(7) ? "" : reader.GetString(7), out var hs) ? hs : HealthState.Unknown;
                list.Add(new TrackedStorageDriveSummary(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    kind,
                    first,
                    last,
                    reader.GetInt32(6),
                    health));
            }
            catch { }
        }
        return list;
    }

    public async Task PruneStorageHealthHistoryAsync(int retentionDays, CancellationToken cancellationToken = default)
    {
        int days = Math.Clamp(retentionDays, 1, 3650);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM storage_health_history WHERE captured_utc < $cutoff;";
            cmd.Parameters.AddWithValue("$cutoff", DateTime.UtcNow.AddDays(-days).ToString("O"));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static object DbVal(object? val) => val ?? DBNull.Value;
    private static double? ReadNullableDouble(SqliteDataReader r, int idx) => r.IsDBNull(idx) ? null : r.GetDouble(idx);
    private static int? ReadNullableInt(SqliteDataReader r, int idx) => r.IsDBNull(idx) ? null : r.GetInt32(idx);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_sharedConnection is not null && _sharedConnection.State == global::System.Data.ConnectionState.Open)
            {
                using var ck = _sharedConnection.CreateCommand();
                ck.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                ck.ExecuteNonQuery();
            }
            _sharedConnection?.Dispose();
            _sharedConnection = null;
            SqliteConnection.ClearAllPools();
        }
        catch { }
        _writeLock.Dispose();
    }
}
