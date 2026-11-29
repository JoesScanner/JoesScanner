using Microsoft.Data.Sqlite;
using JoesScanner.Services;
using System.Text.Json;

internal static class PublishedWindowsPreferencesTests
{
    internal static void Run()
    {
        using var folder = Directory.CreateTempSubdirectory().AsDisposable();
        var file = Path.Combine(folder.Path, "preferences.dat");
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        DbBootstrapper.EnsureInitialized(db);
        using var sql = db.CreateCommand();
        string? Read(string key)
        {
            sql.CommandText = "SELECT setting_value FROM app_settings WHERE setting_key=$key";
            sql.Parameters.Clear();
            sql.Parameters.AddWithValue("$key", key);
            return sql.ExecuteScalar() as string;
        }
        void Execute(string statement)
        {
            sql.Parameters.Clear();
            sql.CommandText = statement;
            sql.ExecuteNonQuery();
        }
        void Expect(string key, string? expected)
        {
            if (Read(key) != expected)
                throw new Exception($"Unexpected migration result for {key}.");
        }

        PublishedWindowsPreferences.Import(db, file);
        Expect("theme_mode", null);
        Expect("autoplay_enabled", null);
        Execute("DELETE FROM app_settings");
        File.WriteAllText(file, "{");
        PublishedWindowsPreferences.Import(db, file);
        Expect("published_windows_preferences_v1", null);
        var legacy = new Dictionary<string, string>
        {
            ["ServerUrl"] = "https://recorder.example", ["ThemeMode"] = "Dark", ["AutoPlay"] = "False",
            ["AudioEnabled"] = "False", ["PlaybackSpeedStep"] = "1", ["WindowX"] = "-240",
            ["WindowWidth"] = "NaN", ["WindowHeight"] = "-2", ["MaxCalls"] = "35"
        };
        void WriteProfile() => File.WriteAllText(file, JsonSerializer.Serialize(new Dictionary<string, object> { [""] = legacy }));
        WriteProfile();
        var original = File.ReadAllBytes(file);
        Execute("CREATE TRIGGER interrupt BEFORE INSERT ON app_settings WHEN NEW.setting_key='audio_enabled' BEGIN SELECT RAISE(ABORT,'test'); END");
        try { PublishedWindowsPreferences.Import(db, file); throw new Exception("Expected interruption"); }
        catch (SqliteException error) when (error.SqliteErrorCode == 19) { }
        Expect("theme_mode", null);
        Expect("published_windows_preferences_v1", null);
        Execute("DROP TRIGGER interrupt");
        PublishedWindowsPreferences.Import(db, file);
        Expect("theme_mode", "Dark");
        Expect("server_url", "https://recorder.example");
        Expect("autoplay_enabled", "false");
        Expect("audio_enabled", "0");
        Expect("playback_speed_step", "2");
        Expect("window_x", "-240");
        Expect("window_width", null);
        Expect("window_height", null);
        if (!original.SequenceEqual(File.ReadAllBytes(file))) throw new Exception("Source preferences changed");
        Execute("DELETE FROM app_settings WHERE setting_key='theme_mode'");
        PublishedWindowsPreferences.Import(db, file);
        Expect("theme_mode", null);

        Execute("DELETE FROM app_settings");
        Execute("INSERT INTO app_settings VALUES ('theme_mode','System','old')");
        PublishedWindowsPreferences.Import(db, file);
        Expect("theme_mode", "System");
        Expect("server_url", null);

        Execute("DELETE FROM app_settings");
        legacy["ServerUrl"] = "https://recorder.example/?key=example";
        legacy["PlaybackSpeedStep"] = "0";
        legacy["AutoPlay"] = "invalid";
        WriteProfile();
        PublishedWindowsPreferences.Import(db, file);
        Expect("server_url", null);
        Expect("playback_speed_step", "0");
        Expect("autoplay_enabled", null);
        Execute("DELETE FROM app_settings");
        File.WriteAllText(file, """
            {"":{"ServerUrl":"\uD800","ThemeMode":"Dark","AutoPlay":"\uDC00","AudioEnabled":"False",
            "WindowX":"\uD800","PlaybackSpeedStep":"2","\uD800":"ignored"},"\uDC00":{}}
            """);
        var malformedProfile = File.ReadAllBytes(file);
        PublishedWindowsPreferences.Import(db, file);
        Expect("server_url", null);
        Expect("autoplay_enabled", null);
        Expect("window_x", null);
        Expect("theme_mode", "Dark");
        Expect("audio_enabled", "0");
        Expect("playback_speed_step", "4");
        Expect("published_windows_preferences_v1", "1");
        if (!malformedProfile.SequenceEqual(File.ReadAllBytes(file))) throw new Exception("Malformed source changed");
        Console.WriteLine("PASS Undecodable names and values leave valid siblings and the original profile intact");

        foreach (var (address, expected) in new (string, string?)[] {
            ("HTTP://Recorder.Example:80/", "http://recorder.example"),
            ("https://Recorder.Example:443", "https://recorder.example"),
            ("https://recorder.example:8443/", "https://recorder.example:8443"),
            ("http://[::1]:8080", "http://[::1]:8080"),
            ("https://user:example@recorder.example/", null), ("http://@recorder.example", null),
            ("https://recorder.example/a", null), ("https://recorder.example/a/..", null),
            ("https://recorder.example/%2e/", null), ("https://recorder.example//", null),
            (@"https://recorder.example\.", null), ("http://recorder.example?", null),
            ("https://recorder.example/?a=b", null), ("http://recorder.example#", null),
            ("https://recorder.example/#a", null), ("https://recorder.example\t/", null),
            ("ftp://recorder.example", null) })
        {
            Execute("DELETE FROM app_settings");
            legacy["ServerUrl"] = address;
            WriteProfile();
            PublishedWindowsPreferences.Import(db, file);
            Expect("server_url", expected);
            Expect("published_windows_preferences_v1", "1");
        }
        Console.WriteLine("PASS Default and custom recorder ports, prohibited components and normalized-away paths");
        Console.WriteLine("PASS Published Windows preference import, precedence, rollback, retry, defaults and origin isolation");
    }

    private sealed record TemporaryDirectory(string Path) : IDisposable
    {
        public void Dispose() => Directory.Delete(Path, true);
    }

    private static TemporaryDirectory AsDisposable(this DirectoryInfo directory) => new(directory.FullName);
}
