using MailDog.Contracts.Messages;
using Microsoft.Data.Sqlite;

namespace MailDog.Mail.Storage;

public sealed partial class SqliteStore
{
    private sealed record ContactRow(
        string EmailDisplay,
        string Name,
        string Note,
        bool HasAvatar,
        bool Hidden,
        DateTimeOffset UpdatedUtc);

    public void SaveContact(SaveContactRequest request)
    {
        var email = request.Email?.Trim() ?? string.Empty;
        var normalized = NormalizeContactEmail(email);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("邮箱地址不能为空。", nameof(request));
        }

        if (request.Avatar is { Length: > 512 * 1024 })
        {
            throw new ArgumentException("联系人头像不能超过 512 KB。", nameof(request));
        }

        lock (_gate)
        {
            var avatar = request.Avatar
                ?? (request.RemoveAvatar ? null : LoadContactAvatar(normalized));
            var now = ToDb(DateTimeOffset.UtcNow);

            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO contacts (
                    email_norm, email_display, display_name, note, avatar, hidden, created_utc, updated_utc
                )
                VALUES ($emailNorm, $emailDisplay, $name, $note, $avatar, 0, $created, $updated)
                ON CONFLICT(email_norm) DO UPDATE SET
                    email_display = excluded.email_display,
                    display_name = excluded.display_name,
                    note = excluded.note,
                    avatar = excluded.avatar,
                    hidden = 0,
                    updated_utc = excluded.updated_utc;
                """;
            command.Parameters.AddWithValue("$emailNorm", normalized);
            command.Parameters.AddWithValue("$emailDisplay", email);
            command.Parameters.AddWithValue("$name", request.Name?.Trim() ?? string.Empty);
            command.Parameters.AddWithValue("$note", request.Note?.Trim() ?? string.Empty);
            command.Parameters.AddWithValue("$avatar", (object?)avatar ?? DBNull.Value);
            command.Parameters.AddWithValue("$created", now);
            command.Parameters.AddWithValue("$updated", now);
            command.ExecuteNonQuery();
        }
    }

    public void DeleteContact(string email)
    {
        var normalized = NormalizeContactEmail(email);
        if (normalized.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            var existing = LoadContactRow(normalized);
            var display = existing?.EmailDisplay ?? email.Trim();
            var now = ToDb(DateTimeOffset.UtcNow);

            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO contacts (
                    email_norm, email_display, display_name, note, avatar, hidden, created_utc, updated_utc
                )
                VALUES ($emailNorm, $emailDisplay, '', '', NULL, 1, $now, $now)
                ON CONFLICT(email_norm) DO UPDATE SET
                    display_name = '',
                    note = '',
                    avatar = NULL,
                    hidden = 1,
                    updated_utc = excluded.updated_utc;
                """;
            command.Parameters.AddWithValue("$emailNorm", normalized);
            command.Parameters.AddWithValue("$emailDisplay", display);
            command.Parameters.AddWithValue("$now", now);
            command.ExecuteNonQuery();
        }
    }

    public byte[]? GetContactAvatar(string email)
    {
        lock (_gate)
        {
            return LoadContactAvatar(NormalizeContactEmail(email));
        }
    }

    private ContactRow? LoadContactRow(string normalizedEmail)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT email_display, display_name, note,
                   CASE WHEN avatar IS NOT NULL AND LENGTH(avatar) > 0 THEN 1 ELSE 0 END,
                   hidden, updated_utc
            FROM contacts
            WHERE email_norm = $email;
            """;
        command.Parameters.AddWithValue("$email", normalizedEmail);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new ContactRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt64(3) != 0,
            reader.GetInt64(4) != 0,
            FromDb(reader.GetString(5)));
    }

    private byte[]? LoadContactAvatar(string normalizedEmail)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT avatar FROM contacts WHERE email_norm = $email;";
        command.Parameters.AddWithValue("$email", normalizedEmail);
        var value = command.ExecuteScalar();
        return value is byte[] bytes && bytes.Length > 0 ? bytes : null;
    }

    private Dictionary<string, ContactRow> LoadContactRows()
    {
        var rows = new Dictionary<string, ContactRow>(StringComparer.OrdinalIgnoreCase);
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT email_norm, email_display, display_name, note,
                   CASE WHEN avatar IS NOT NULL AND LENGTH(avatar) > 0 THEN 1 ELSE 0 END,
                   hidden, updated_utc
            FROM contacts;
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows[reader.GetString(0)] = new ContactRow(
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt64(4) != 0,
                reader.GetInt64(5) != 0,
                FromDb(reader.GetString(6)));
        }

        return rows;
    }

    private static string NormalizeContactEmail(string? email)
        => (email ?? string.Empty).Trim().ToLowerInvariant();
}