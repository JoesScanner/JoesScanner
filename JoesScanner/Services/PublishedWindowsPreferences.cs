using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace JoesScanner.Services;

// The published unpackaged Windows app stored strings in the unnamed MAUI preference container.
internal static class PublishedWindowsPreferences
{
    internal static void Import(SqliteConnection db, string file)
    {
        const string marker = "published_windows_preferences_v1";
        using var transaction = db.BeginTransaction();
        using var query = db.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = "SELECT 1 FROM app_settings WHERE setting_key = $key";
        query.Parameters.AddWithValue("$key", marker);
        if (query.ExecuteScalar() != null)
            return;

        using var insert = db.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO app_settings(setting_key, setting_value, updated_utc) VALUES ($key, $value, $now)
            ON CONFLICT(setting_key) DO NOTHING
            """;
        var key = insert.Parameters.Add("$key", SqliteType.Text);
        var value = insert.Parameters.Add("$value", SqliteType.Text);
        insert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        void Save(string destination, string text)
        {
            key.Value = destination;
            value.Value = text;
            insert.ExecuteNonQuery();
        }

        try
        {
            using var stream = File.OpenRead(file);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                FindProperty(document.RootElement, "") is not { ValueKind: JsonValueKind.Object } prefs)
                return;

            string? Read(string name)
            {
                var item = FindProperty(prefs, name);
                if (item.ValueKind != JsonValueKind.String)
                    return null;

                // JsonDocument defers UTF-8 and surrogate decoding until GetString.
                try { return item.GetString(); }
                catch (InvalidOperationException) { return null; }
            }

            // Only seed a selection on a direct Preferences-to-SQLite upgrade. Existing
            // SQLite credential and recorder state must keep its own origin.
            query.CommandText = "SELECT 1 FROM app_settings LIMIT 1";
            if (query.ExecuteScalar() == null && RecorderOrigin(Read("ServerUrl")) is { } origin)
                Save("server_url", origin);

            if (Read("ThemeMode") is { } theme && theme is "Dark" or "Light" or "System")
                Save("theme_mode", theme);
            if (bool.TryParse(Read("AutoPlay"), out var autoplay))
                Save("autoplay_enabled", autoplay ? "true" : "false");
            if (bool.TryParse(Read("AudioEnabled"), out var audio))
                Save("audio_enabled", audio ? "1" : "0");
            if (Number("PlaybackSpeedStep") is { } speed && speed is 0 or 1 or 2)
                Save("playback_speed_step", (speed * 2).ToString(CultureInfo.InvariantCulture));

            double? Number(string name) => double.TryParse(Read(name), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed) ? parsed : null;

            foreach (var (source, destination, dimension) in new[] {
                ("WindowWidth", "window_width", true), ("WindowHeight", "window_height", true),
                ("WindowX", "window_x", false), ("WindowY", "window_y", false) })
            {
                if (Number(source) is { } coordinate && (!dimension || coordinate > 0) &&
                    coordinate is >= int.MinValue and <= int.MaxValue)
                    Save(destination, coordinate.ToString("R", CultureInfo.InvariantCulture));
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (JsonException) { return; }
        catch (IOException) { return; } // Leave the marker unset for a later start.
        catch (UnauthorizedAccessException) { return; }

        Save(marker, "1");
        transaction.Commit();
    }

    private static JsonElement FindProperty(JsonElement container, string name)
    {
        // Preserve last-key-wins behavior even if a sibling name cannot be decoded.
        JsonElement match = default;
        foreach (var property in container.EnumerateObject())
        {
            try
            {
                if (property.NameEquals(name))
                    match = property.Value;
            }
            catch (InvalidOperationException) { continue; }
        }
        return match;
    }

    private static string? RecorderOrigin(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !uri.IsWellFormedOriginalString() || uri.Host.Length == 0 || uri.UserInfo.Length != 0 ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;

        // Uri may elide empty userinfo or reduce a path such as /sub/.. to root.
        // Require an authority with at most one trailing slash in the original input.
        var prefix = uri.Scheme + "://";
        if (!address!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var authority = address.AsSpan(prefix.Length);
        if (authority.EndsWith("/"))
            authority = authority[..^1];
        if (authority.IsEmpty || authority.ContainsAny("/\\@?#%") || address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            return null;

        return uri.GetLeftPart(UriPartial.Authority);
    }
}
