using System.IO;
using M365PhotoEdit.Core;

namespace M365PhotoEdit.Tests;

public sealed class PhotoBackupAndMatcherTests
{
    [Theory]
    [InlineData("alex@contoso.com.jpg", "alex@contoso.com")]
    [InlineData("alex.smith@contoso.com.PNG", "alex.smith@contoso.com")]
    public void MatchesFullEmailNotNamePrefix(string file, string expected) =>
        Assert.Equal(expected, BulkPhotoMatcher.GetIdentifier(file));

    [Theory]
    [InlineData("alex.jpg")]
    [InlineData("alex@contoso.com.gif")]
    [InlineData("@contoso.com.png")]
    public void InvalidFileIdentifiersAreRejected(string file) =>
        Assert.ThrowsAny<ArgumentException>(() => BulkPhotoMatcher.GetIdentifier(file));

    [Fact]
    public async Task BackupsNeverOverwriteAndMissingPhotoCreatesNoBackup()
    {
        string directory = Path.Combine(Path.GetTempPath(), "M365PhotoEditTests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backup = new PhotoBackupService(directory);
            var user = new DirectoryUser("user-1", "Alex", "alex@contoso.com", null);
            byte[] original = [0xff, 0xd8, 1, 2, 0xff, 0xd9];
            Assert.Null(await backup.BackupAsync(user, null, CancellationToken.None));
            string first = Assert.IsType<string>(await backup.BackupAsync(user, original, CancellationToken.None));
            string second = Assert.IsType<string>(await backup.BackupAsync(user, original, CancellationToken.None));
            Assert.NotEqual(first, second);
            Assert.Equal(original, await File.ReadAllBytesAsync(first));
            Assert.Equal(original, await File.ReadAllBytesAsync(second));
            Assert.Matches(@"^alex@contoso\.com_\d{4}-\d{2}-\d{2}_\d{6}_[0-9a-f]{8}\.jpg$", Path.GetFileName(first));

            foreach (var upn in new[] { @"..\..\evil/name:x@contoso.com", "con.smith@contoso.com", new string('a', 300) })
            {
                string saved = Assert.IsType<string>(await backup.BackupAsync(
                    user with { UserPrincipalName = upn }, original, CancellationToken.None));
                Assert.Equal(Path.GetFullPath(directory), Path.GetDirectoryName(saved));
                Assert.False(Path.GetFileName(saved).StartsWith("con.", StringComparison.OrdinalIgnoreCase));
                Assert.InRange(Path.GetFileName(saved).Length, 1, 140);
            }
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task UnwritableBackupDestinationSurfacesFailure()
    {
        string file = Path.GetTempFileName();
        try
        {
            var backup = new PhotoBackupService(file);
            await Assert.ThrowsAnyAsync<IOException>(() => backup.BackupAsync(
                new DirectoryUser("user-1", "Alex", "alex@contoso.com", null), [1, 2, 3], CancellationToken.None));
        }
        finally { File.Delete(file); }
    }
}
