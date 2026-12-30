using System.Net.Mail;

namespace M365PhotoEdit.Core;

public static class BulkPhotoMatcher
{
    public static string GetIdentifier(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var extension = Path.GetExtension(filePath);
        if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The file must have a .jpg, .jpeg, or .png extension.", nameof(filePath));

        var identifier = Path.GetFileNameWithoutExtension(filePath);
        if (identifier.Length == 0 || identifier != identifier.Trim() ||
            identifier.IndexOfAny(['<', '>', '"', '(', ')', '[', ']', ',', ';', ':', '\\', '/', ' ']) >= 0 ||
            !MailAddress.TryCreate(identifier, out var address) ||
            !string.Equals(address.Address, identifier, StringComparison.OrdinalIgnoreCase) ||
            identifier.Count(c => c == '@') != 1)
            throw new ArgumentException("The filename must be exactly one email address or UPN followed by an image extension.", nameof(filePath));

        return identifier;
    }
}
