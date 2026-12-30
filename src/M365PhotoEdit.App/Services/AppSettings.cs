using System.IO;
using System.Text.Json;

namespace M365PhotoEdit.App.Services;

public sealed record AppSettings(string TenantId, string ClientId, string BackupDirectory)
{
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "M365PhotoEdit");

    public static AppSettings Load()
    {
        string path = Path.Combine(DataDirectory, "settings.json");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path))
                ?? throw new InvalidDataException("The settings file is empty or invalid.")
            : new("", "", Path.Combine(DataDirectory, "Backups"));
    }

    public void Save()
    {
        if (!Guid.TryParse(TenantId, out var tenant) || tenant == Guid.Empty ||
            !Guid.TryParse(ClientId, out var client) || client == Guid.Empty)
            throw new ArgumentException("Enter valid, nonempty tenant and application (client) GUIDs.");
        if (!Path.IsPathFullyQualified(BackupDirectory))
            throw new ArgumentException("Choose an absolute local backup folder.");
        Directory.CreateDirectory(BackupDirectory);
        Directory.CreateDirectory(DataDirectory);
        string path = Path.Combine(DataDirectory, "settings.json");
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, true);
    }
}
