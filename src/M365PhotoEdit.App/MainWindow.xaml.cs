using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using M365PhotoEdit.App.Services;
using M365PhotoEdit.Core;

namespace M365PhotoEdit.App;

public partial class MainWindow : Window
{
    private readonly HttpClient httpClient = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(90) };
    private readonly ObservableCollection<BulkPhotoRow> bulkRows = [];
    private AuthenticationService? authentication;
    private GraphPhotoService? graph;
    private PhotoBackupService? backups;
    private DirectoryUser? selectedUser;
    private BitmapSource? sourcePhoto;
    private byte[]? replacementJpeg;
    private CancellationTokenSource? operation;
    private bool updatingCrop;
    private bool bulkPreflightComplete;
    private string? connectedTenantId;
    private string? connectedClientId;

    public MainWindow()
    {
        InitializeComponent();
        BulkGrid.ItemsSource = bulkRows;
        ShowAbout();
        try
        {
            var settings = AppSettings.Load();
            TenantBox.Text = settings.TenantId;
            ClientBox.Text = settings.ClientId;
            BackupBox.Text = settings.BackupDirectory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            BackupBox.Text = Path.Combine(AppSettings.DataDirectory, "Backups");
            ReportError("Loading settings", ex);
        }
    }

    private void ShowAbout()
    {
        var assembly = typeof(MainWindow).Assembly;
        var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToDictionary(item => item.Key, item => item.Value);
        BuildLabel.Text = $"Version {assembly.GetName().Version?.ToString(3)} | Build {metadata["BuildNumber"]} | " +
            $"Build date {metadata["BuildDate"]} (UTC)";
        using var stream = assembly.GetManifestResourceStream("INSTRUCTIONS.md")
            ?? throw new InvalidOperationException("The embedded instructions are missing.");
        using var reader = new StreamReader(stream);
        InstructionsViewer.Document = MarkdownRenderer.Render(reader.ReadToEnd());
    }

    private void ShowLicense_Click(object sender, RoutedEventArgs e)
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("LICENSE")
            ?? throw new InvalidOperationException("The embedded license is missing.");
        using var reader = new StreamReader(stream);
        var licenseWindow = new Window
        {
            Title = "MIT License",
            Owner = this,
            Width = 700,
            Height = 500,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new System.Windows.Controls.TextBox
            {
                Text = reader.ReadToEnd(),
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                Margin = new Thickness(16)
            }
        };
        System.Windows.Automation.AutomationProperties.SetName(licenseWindow, "MIT License");
        licenseWindow.Show();
    }

    private AppSettings ReadSettings() => new(TenantBox.Text.Trim(), ClientBox.Text.Trim(), BackupBox.Text.Trim());

    private async Task RunAsync(string title, Func<CancellationToken, Task> action)
    {
        if (operation is not null) return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        WorkArea.IsEnabled = false;
        CancelButton.IsEnabled = true;
        StatusLabel.Text = title;
        try
        {
            await action(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            Log("Cancelled. An in-flight upload may have completed; refresh the user's photo before retrying.");
        }
        catch (Exception ex)
        {
            ReportError(title, ex);
        }
        finally
        {
            operation = null;
            WorkArea.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void Log(string message)
    {
        StatusLabel.Text = message;
        ActivityBox.AppendText($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {message}{Environment.NewLine}");
        ActivityBox.ScrollToEnd();
    }

    private void ReportError(string title, Exception ex)
    {
        Log($"{title}: {ex.Message}");
        MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private GraphPhotoService RequireGraph() => graph ??
        throw new InvalidOperationException("Sign in and check access on the Connection tab first.");

    private void ChooseBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a protected photo backup folder" };
        if (dialog.ShowDialog(this) == true) BackupBox.Text = dialog.FolderName;
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("Saving settings", _ =>
        {
            var settings = ReadSettings();
            if (graph is not null &&
                (!string.Equals(settings.TenantId, connectedTenantId, StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(settings.ClientId, connectedClientId, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Sign out before saving different tenant or client IDs.");
            settings.Save();
            backups = new PhotoBackupService(settings.BackupDirectory);
            connectedTenantId = settings.TenantId;
            connectedClientId = settings.ClientId;
            Log("Settings saved locally. Tenant/client IDs are not secrets; no credentials are saved.");
            return Task.CompletedTask;
        });

    private async void SignIn_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("Signing in and checking delegated access", async ct =>
        {
            var settings = ReadSettings();
            settings.Save();
            await ClearSessionAsync();
            authentication = new AuthenticationService(settings.TenantId, settings.ClientId);
            try
            {
                string account = await authentication.SignInAsync(ct);
                var candidate = new GraphPhotoService(httpClient, authentication);
                var me = await candidate.GetSignedInUserAsync(ct);
                await candidate.SearchUsersAsync(me.UserPrincipalName, ct);
                graph = candidate;
                backups = new PhotoBackupService(settings.BackupDirectory);
                AccountLabel.Text = account;
                Log("Signed in. Consent and directory reads checked. Administrator role and photo write policies are enforced on upload.");
            }
            catch
            {
                await ClearSessionAsync();
                throw;
            }
        });

    private async Task ClearSessionAsync()
    {
        graph = null;
        connectedTenantId = null;
        connectedClientId = null;
        bulkPreflightComplete = false;
        selectedUser = null;
        UsersGrid.ItemsSource = null;
        CurrentPhoto.Source = null;
        CurrentPhotoLabel.Text = "No user loaded";
        SelectedUserLabel.Text = "Select a result and load the user.";
        bulkRows.Clear();
        sourcePhoto = null;
        replacementJpeg = null;
        ReplacementPhoto.Source = null;
        ReplacementLabel.Text = "Choose a JPEG or PNG";
        AccountLabel.Text = "Not signed in";
        if (authentication is not null) await authentication.SignOutAsync();
        authentication = null;
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("Signing out", async _ =>
        {
            await ClearSessionAsync();
            Log("Signed out and cleared the in-memory token cache. The browser may retain its own Microsoft session.");
        });

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await SearchAsync(); }
    }

    private Task SearchAsync() => RunAsync("Searching directory", async ct =>
    {
        var service = RequireGraph();
        string query = SearchBox.Text.Trim();
        if (query.Length < 2) throw new ArgumentException("Enter at least two characters to search.");
        UsersGrid.ItemsSource = null;
        var users = await service.SearchUsersAsync(query, ct);
        UsersGrid.ItemsSource = users;
        Log($"Found {users.Count} users. Select and load the intended target.");
    });

    private async void LoadUser_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("Loading current photo", async ct =>
        {
            var service = RequireGraph();
            if (UsersGrid.SelectedItem is not DirectoryUser user)
                throw new InvalidOperationException("Select a user in the results first.");
            selectedUser = null;
            CurrentPhoto.Source = null;
            CurrentPhotoLabel.Text = "Loading...";
            SelectedUserLabel.Text = "No user loaded";
            byte[]? photo = await service.GetPhotoAsync(user.Id, ct);
            CurrentPhoto.Source = photo is null ? null : PhotoImageService.Decode(photo);
            selectedUser = user;
            SelectedUserLabel.Text = $"{user.DisplayName} | {user.UserPrincipalName}";
            CurrentPhotoLabel.Text = photo is null ? "No existing photo (Graph returned 404)." : "Current photo retrieved from Microsoft Graph.";
            Log($"Loaded {user.UserPrincipalName}.");
        });

    private async void ChoosePhoto_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose replacement photo", Filter = "Photos (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png" };
        if (dialog.ShowDialog(this) != true) return;
        await RunAsync("Preparing replacement", _ =>
        {
            sourcePhoto = null;
            replacementJpeg = null;
            ReplacementPhoto.Source = null;
            sourcePhoto = PhotoImageService.LoadFile(dialog.FileName);
            ResetCrop();
            Log($"Prepared {Path.GetFileName(dialog.FileName)}. Review the crop before uploading.");
            return Task.CompletedTask;
        });
    }

    private void ResetCrop()
    {
        updatingCrop = true;
        ZoomSlider.Value = 1;
        HorizontalSlider.Value = .5;
        VerticalSlider.Value = .5;
        updatingCrop = false;
        UpdateCrop();
    }

    private void UpdateCrop()
    {
        if (sourcePhoto is null || updatingCrop) return;
        replacementJpeg = null;
        ReplacementPhoto.Source = null;
        replacementJpeg = PhotoImageService.PrepareJpeg(sourcePhoto, ZoomSlider.Value, HorizontalSlider.Value, VerticalSlider.Value);
        ReplacementPhoto.Source = PhotoImageService.Decode(replacementJpeg);
        ReplacementLabel.Text = $"JPEG | {replacementJpeg.Length / 1024:N0} KB | 648 x 648";
    }

    private void Crop_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (sourcePhoto is null || updatingCrop) return;
        try { UpdateCrop(); }
        catch (Exception ex) { ReportError("Preparing crop", ex); }
    }

    private void ResetCrop_Click(object sender, RoutedEventArgs e)
    {
        try { ResetCrop(); }
        catch (Exception ex) { ReportError("Resetting crop", ex); }
    }

    private void Rotate_Click(object sender, RoutedEventArgs e)
    {
        if (sourcePhoto is null) { Log("Choose a replacement photo first."); return; }
        try { sourcePhoto = PhotoImageService.Rotate(sourcePhoto); ResetCrop(); }
        catch (Exception ex) { replacementJpeg = null; ReportError("Rotating photo", ex); }
    }

    private async Task<string> UploadPhotoAsync(DirectoryUser user, byte[] jpeg, bool backUp, CancellationToken ct)
    {
        var service = RequireGraph();
        if (!backUp)
        {
            await service.SetPhotoAsync(user.Id, jpeg, ct);
            return "Updated; backup not selected";
        }
        var backupService = backups ?? throw new InvalidOperationException("Save a backup folder first.");
        var original = await service.GetPhotoAsync(user.Id, ct);
        string? backup = await backupService.BackupAsync(user, original, ct);
        Log(backup is null ? $"{user.UserPrincipalName}: no previous photo to back up." : $"{user.UserPrincipalName}: backup saved at {backup}");
        ct.ThrowIfCancellationRequested();
        await service.SetPhotoAsync(user.Id, jpeg, ct);
        return backup is null ? "Updated; no previous photo" : $"Updated; backup: {backup}";
    }

    private async void UploadSingle_Click(object sender, RoutedEventArgs e)
    {
        if (selectedUser is null || replacementJpeg is null)
        {
            Log("Load a user and choose a replacement photo first.");
            return;
        }
        var user = selectedUser;
        var jpeg = replacementJpeg;
        bool backUp = BackupSingleCheck.IsChecked == true;
        string backupNote = backUp
            ? "The current photo will be backed up before uploading."
            : "The current photo will NOT be backed up and cannot be recovered by this app.";
        if (MessageBox.Show(this, $"Replace the photo for:\n{user.DisplayName}\n{user.UserPrincipalName}\n\n{backupNote}",
                "Confirm photo replacement", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await RunAsync("Updating photo", async ct =>
        {
            string result = await UploadPhotoAsync(user, jpeg, backUp, ct);
            Log($"{user.UserPrincipalName}: {result}. Microsoft 365 services may take time to show the new photo.");
            CurrentPhoto.Source = null;
            CurrentPhotoLabel.Text = "Upload accepted. Use refresh to retrieve the server photo.";
        });
    }

    private void AddBulk_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Choose photos named by email or UPN", Filter = "Photos (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png" };
        if (dialog.ShowDialog(this) != true) return;
        var additions = dialog.FileNames.Where(path => !bulkRows.Any(row =>
            string.Equals(row.FilePath, path, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (bulkRows.Count + additions.Length > 200) { Log("Batch exceeds 200 files. Split it into smaller batches."); return; }
        foreach (string file in additions) bulkRows.Add(new BulkPhotoRow(file));
        InvalidateBulk();
        Log($"Batch contains {bulkRows.Count} photos. Run preflight before applying.");
    }

    private void InvalidateBulk()
    {
        bulkPreflightComplete = false;
        foreach (var row in bulkRows)
        {
            row.User = null;
            row.Jpeg = null;
            row.Preview = null;
            row.Target = "";
            row.Status = "Not checked";
        }
        BulkGrid.Items.Refresh();
        bulkPreflightComplete = true;
    }

    private void RemoveBulk_Click(object sender, RoutedEventArgs e)
    {
        if (BulkGrid.SelectedItem is BulkPhotoRow row) { bulkRows.Remove(row); InvalidateBulk(); }
    }

    private void ClearBulk_Click(object sender, RoutedEventArgs e) => bulkRows.Clear();

    private async void Preflight_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("Preflighting batch (no uploads)", async ct =>
        {
            var service = RequireGraph();
            if (bulkRows.Count == 0) throw new InvalidOperationException("Add photos first.");
            InvalidateBulk();
            foreach (var row in bulkRows)
            {
                ct.ThrowIfCancellationRequested();
                row.Status = "Checking...";
                try
                {
                    string identifier = BulkPhotoMatcher.GetIdentifier(row.FilePath);
                    var image = PhotoImageService.LoadFile(row.FilePath);
                    row.Jpeg = PhotoImageService.PrepareJpeg(image);
                    row.User = await service.ResolveUserAsync(identifier, ct);
                    row.Target = row.User.UserPrincipalName;
                    row.Preview = PhotoImageService.Decode(row.Jpeg);
                    row.Status = "Ready";
                }
                catch (OperationCanceledException) { row.Status = "Cancelled"; throw; }
                catch (Exception ex) { row.Status = $"Blocked: {ex.Message}"; Log($"{row.FileName}: {row.Status}"); }
            }
            foreach (var group in bulkRows.Where(row => row.User is not null)
                         .GroupBy(row => row.User!.Id, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
                foreach (var row in group) row.Status = "Blocked: multiple files resolve to the same user.";
            BulkGrid.Items.Refresh();
            Log($"Preflight complete: {bulkRows.Count(row => row.IsReady)} ready, {bulkRows.Count(row => !row.IsReady)} blocked. Review targets and previews.");
        });

    private async void ApplyBulk_Click(object sender, RoutedEventArgs e)
    {
        if (!bulkPreflightComplete) { Log("Complete preflight before applying; a cancelled preflight cannot be used."); return; }
        var ready = bulkRows.Where(row => row.IsReady).ToArray();
        if (ready.Length == 0) { Log("No ready photos. Run preflight and review targets first."); return; }
        bool backUp = BackupBulkCheck.IsChecked == true;
        string backupNote = backUp
            ? "Each current photo is backed up first. This cannot be undone automatically."
            : "Current photos will NOT be backed up and cannot be recovered by this app.";
        if (MessageBox.Show(this, $"Replace photos for {ready.Length} ready users?\n{bulkRows.Count - ready.Length} other rows will be skipped.\n\n{backupNote}",
                "Confirm bulk replacement", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await RunAsync("Applying bulk photos", async ct =>
        {
            int succeeded = 0;
            foreach (var row in ready)
            {
                ct.ThrowIfCancellationRequested();
                row.Status = "Uploading...";
                try
                {
                    row.Status = await UploadPhotoAsync(row.User!, row.Jpeg!, backUp, ct);
                    succeeded++;
                    Log($"{row.Target}: {row.Status}");
                }
                catch (OperationCanceledException) { row.Status = "Cancelled; refresh to check if upload completed."; throw; }
                catch (Exception ex) { row.Status = $"Failed: {ex.Message}"; Log($"{row.Target}: {row.Status}"); }
            }
            Log($"Bulk finished: {succeeded} updated, {ready.Length - succeeded} failed. Export results for details.");
        });
    }

    private async void ExportBulk_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "CSV files (*.csv)|*.csv", FileName = $"photo-results-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
        if (dialog.ShowDialog(this) != true) return;
        await RunAsync("Exporting bulk results", async ct =>
        {
            static string Cell(string value)
            {
                if (value.TrimStart().StartsWith('=') || value.TrimStart().StartsWith('+') ||
                    value.TrimStart().StartsWith('-') || value.TrimStart().StartsWith('@'))
                    value = "'" + value;
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            }
            var lines = new[] { "\"File\",\"UserPrincipalName\",\"Result\"" }.Concat(bulkRows.Select(row =>
                $"{Cell(row.FileName)},{Cell(row.Target)},{Cell(row.Status)}"));
            await File.WriteAllLinesAsync(dialog.FileName, lines, Encoding.UTF8, ct);
            Log("Bulk results exported. Treat reports and backups as personal data.");
        });
    }

    private async void SaveActivity_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Text files (*.txt)|*.txt", FileName = $"photo-activity-{DateTime.Now:yyyyMMdd-HHmmss}.txt" };
        if (dialog.ShowDialog(this) != true) return;
        await RunAsync("Saving activity", async ct =>
        {
            await File.WriteAllTextAsync(dialog.FileName, ActivityBox.Text, Encoding.UTF8, ct);
            Log("Activity saved. No access tokens or passwords are included.");
        });
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => operation?.Cancel();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (operation is not null)
        {
            e.Cancel = true;
            operation.Cancel();
            StatusLabel.Text = "Cancelling. Close again once the operation finishes.";
            return;
        }
        httpClient.Dispose();
    }
}
