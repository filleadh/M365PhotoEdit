using System.Globalization;

namespace M365PhotoEdit.Core;

public class PhotoBackupService
{
    private readonly string rootDirectory;

    public PhotoBackupService(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        this.rootDirectory = Path.GetFullPath(rootDirectory);
    }

    public async Task<string?> BackupAsync(DirectoryUser user, byte[]? originalPhoto, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (originalPhoto is null)
            return null;
        ArgumentException.ThrowIfNullOrWhiteSpace(user.Id);
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(rootDirectory);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(rootDirectory, $"{SafeName(user)}_{stamp}_{Guid.NewGuid().ToString("N")[..8]}.jpg");
        var temporary = path + ".partial";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                await file.WriteAsync(originalPhoto, cancellationToken).ConfigureAwait(false);
                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        return path;
    }

    // Directory data must never be able to change the destination folder or name a Windows device.
    private static string SafeName(DirectoryUser user)
    {
        var source = string.IsNullOrWhiteSpace(user.UserPrincipalName) ? user.Id : user.UserPrincipalName.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(source.Select(c => invalid.Contains(c) ? '-' : c).Take(100).ToArray());
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
        return reserved ? "_" + name : name;
    }
}
