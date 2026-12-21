using System.Data.Common;
using System.Text.Json;
using MySqlConnector;
using Precedent.Core.Jobs;

namespace Precedent.Infrastructure.MySql;

/// <summary>
/// Job store on Amazon Aurora MySQL (MySQL 8 compatible). Schema: db/schema.sql.
/// Every state change also writes a job_event row, giving an audit trail of who-generated-what-when,
/// which matters for documents that end up in front of clients and courts.
/// </summary>
public sealed class MySqlJobStore(string connectionString) : IJobStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task CreateAsync(GenerationJob job, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);

        await ExecuteAsync(connection, tx,
            """
            INSERT INTO generation_job (id, template_id, status, input_key, delivery_options, attempts, created_at, updated_at)
            VALUES (@id, @template, 'Pending', @input, @delivery, 0, UTC_TIMESTAMP(3), UTC_TIMESTAMP(3))
            """,
            ct,
            ("@id", job.Id.ToString()),
            ("@template", job.TemplateId),
            ("@input", job.InputKey),
            ("@delivery", job.Delivery is null ? null : JsonSerializer.Serialize(job.Delivery, Json)));
        await AddEventAsync(connection, tx, job.Id, "created", null, ct);

        await tx.CommitAsync(ct);
    }

    public async Task<GenerationJob?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        return await LoadAsync(connection, null, id, ct);
    }

    public async Task<GenerationJob?> TryBeginProcessingAsync(Guid id, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);

        // Conditional update = optimistic claim. Completed/Failed jobs are never reprocessed.
        var claimed = await ExecuteAsync(connection, tx,
            """
            UPDATE generation_job
               SET status = 'Processing', attempts = attempts + 1, updated_at = UTC_TIMESTAMP(3)
             WHERE id = @id AND status IN ('Pending', 'Processing')
            """,
            ct, ("@id", id.ToString()));

        if (claimed == 0)
        {
            await tx.RollbackAsync(ct);
            return null;
        }

        await AddEventAsync(connection, tx, id, "processing", null, ct);
        var job = await LoadAsync(connection, tx, id, ct);
        await tx.CommitAsync(ct);
        return job;
    }

    public async Task AddDeliveryAsync(Guid id, DeliveryReceipt receipt, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await ExecuteAsync(connection, null,
            "INSERT INTO job_delivery (job_id, channel, reference, created_at) VALUES (@id, @channel, @ref, UTC_TIMESTAMP(3))",
            ct, ("@id", id.ToString()), ("@channel", receipt.Channel), ("@ref", receipt.Reference));
    }

    public Task CompleteAsync(Guid id, string outputKey, string fileName, CancellationToken ct = default) =>
        TransitionAsync(id,
            "UPDATE generation_job SET status = 'Completed', output_key = @key, output_file_name = @file, updated_at = UTC_TIMESTAMP(3) WHERE id = @id",
            "completed", outputKey, ct, ("@key", outputKey), ("@file", fileName));

    public Task FailAsync(Guid id, IReadOnlyList<string> errors, CancellationToken ct = default) =>
        TransitionAsync(id,
            "UPDATE generation_job SET status = 'Failed', updated_at = UTC_TIMESTAMP(3) WHERE id = @id",
            "failed", string.Join("\n", errors), ct);

    public Task RecordTransientErrorAsync(Guid id, string error, CancellationToken ct = default) =>
        TransitionAsync(id,
            "UPDATE generation_job SET status = 'Pending', updated_at = UTC_TIMESTAMP(3) WHERE id = @id",
            "transient_error", error, ct);

    // ------------------------------------------------------------------ helpers

    private async Task TransitionAsync(Guid id, string sql, string eventType, string? detail, CancellationToken ct,
        params (string Name, object? Value)[] parameters)
    {
        await using var connection = await OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await ExecuteAsync(connection, tx, sql, ct, [("@id", id.ToString()), .. parameters]);
        await AddEventAsync(connection, tx, id, eventType, detail, ct);
        await tx.CommitAsync(ct);
    }

    private async Task<MySqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    private static async Task<int> ExecuteAsync(MySqlConnection connection, MySqlTransaction? tx, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = tx;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static Task AddEventAsync(MySqlConnection connection, MySqlTransaction? tx, Guid id, string type, string? detail,
        CancellationToken ct) =>
        ExecuteAsync(connection, tx,
            "INSERT INTO job_event (job_id, event_type, detail, created_at) VALUES (@id, @type, @detail, UTC_TIMESTAMP(3))",
            ct, ("@id", id.ToString()), ("@type", type), ("@detail", detail));

    private static async Task<GenerationJob?> LoadAsync(MySqlConnection connection, MySqlTransaction? tx, Guid id, CancellationToken ct)
    {
        GenerationJob job;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText =
                """
                SELECT id, template_id, status, input_key, output_key, output_file_name, delivery_options,
                       attempts, created_at, updated_at
                  FROM generation_job WHERE id = @id
                """;
            command.Parameters.AddWithValue("@id", id.ToString());
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;

            job = new GenerationJob
            {
                Id = Guid.Parse(reader.GetString(0)),
                TemplateId = reader.GetString(1),
                Status = Enum.Parse<JobStatus>(reader.GetString(2)),
                InputKey = reader.GetString(3),
                OutputKey = NullableString(reader, 4),
                OutputFileName = NullableString(reader, 5),
                Delivery = NullableString(reader, 6) is { } json ? JsonSerializer.Deserialize<DeliveryOptions>(json, Json) : null,
                Attempts = reader.GetInt32(7),
                CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc)),
                UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(9), DateTimeKind.Utc)),
            };
        }

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText =
                "SELECT detail FROM job_event WHERE job_id = @id AND event_type IN ('failed', 'transient_error') ORDER BY id";
            command.Parameters.AddWithValue("@id", id.ToString());
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                if (NullableString(reader, 0) is { } detail) job.Errors.AddRange(detail.Split('\n'));
        }

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = "SELECT channel, reference FROM job_delivery WHERE job_id = @id ORDER BY id";
            command.Parameters.AddWithValue("@id", id.ToString());
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                job.Deliveries.Add(new DeliveryReceipt(reader.GetString(0), reader.GetString(1)));
        }

        return job;
    }

    private static string? NullableString(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
