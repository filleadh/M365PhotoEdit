using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace M365PhotoEdit.Core;

public class GraphPhotoService
{
    private const string GraphRoot = "https://graph.microsoft.com/v1.0/";
    private const string UserFields = "id,displayName,userPrincipalName,mail";
    private const int MaxResults = 200;
    private const int MaxRetries = 3;
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);
    private readonly HttpClient httpClient;
    private readonly IAccessTokenProvider tokenProvider;

    public GraphPhotoService(HttpClient httpClient, IAccessTokenProvider tokenProvider)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
    }

    public async Task<DirectoryUser> GetSignedInUserAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, new Uri(GraphRoot + "me?$select=" + UserFields), null, false, cancellationToken).ConfigureAwait(false);
        var user = await ReadJsonAsync<GraphUser>(response, cancellationToken).ConfigureAwait(false);
        return ToDirectoryUser(user);
    }

    public async Task<IReadOnlyList<DirectoryUser>> SearchUsersAsync(string query, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var value = EscapeFilterValue(query.Trim());
        var filter = $"startswith(displayName,'{value}') or startswith(userPrincipalName,'{value}') or startswith(mail,'{value}')";
        return await QueryUsersAsync(filter, MaxResults, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DirectoryUser> ResolveUserAsync(string emailOrUpn, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(emailOrUpn);
        var input = emailOrUpn.Trim();
        var value = EscapeFilterValue(input);
        var filter = $"userPrincipalName eq '{value}' or mail eq '{value}'";
        var users = await QueryUsersAsync(filter, MaxResults, cancellationToken).ConfigureAwait(false);
        var matches = users.Where(user =>
            string.Equals(user.UserPrincipalName, input, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(user.Mail, input, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new InvalidOperationException("No user exactly matches the specified email address or UPN."),
            _ => throw new InvalidOperationException("Multiple users exactly match the specified email address or UPN.")
        };
    }

    public async Task<byte[]?> GetPhotoAsync(string userId, CancellationToken cancellationToken)
    {
        var uri = UserPhotoUri(userId);
        using var response = await SendAsync(HttpMethod.Get, uri, null, true, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        byte[] photo = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return photo.Length == 0
            ? throw new InvalidDataException("Graph returned a successful but empty photo response. No replacement was attempted.")
            : photo;
    }

    public async Task SetPhotoAsync(string userId, byte[] jpeg, CancellationToken cancellationToken)
    {
        var uri = UserPhotoUri(userId);
        ArgumentNullException.ThrowIfNull(jpeg);
        if (jpeg.Length > 4 * 1024 * 1024 || !IsJpeg(jpeg))
            throw new ArgumentException("Photo must be a JPEG image no larger than 4 MiB.", nameof(jpeg));
        using var response = await SendAsync(HttpMethod.Put, uri, jpeg, false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<DirectoryUser>> QueryUsersAsync(string filter, int limit, CancellationToken cancellationToken)
    {
        var users = new List<DirectoryUser>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Uri? next = new(GraphRoot + "users?$select=" + UserFields + "&$top=100&$filter=" + Uri.EscapeDataString(filter));
        while (next is not null)
        {
            ValidateGraphUri(next);
            if (!seen.Add(next.AbsoluteUri))
                throw new InvalidOperationException("Graph returned a repeated pagination link.");
            using var response = await SendAsync(HttpMethod.Get, next, null, false, cancellationToken).ConfigureAwait(false);
            var page = await ReadJsonAsync<GraphUserPage>(response, cancellationToken).ConfigureAwait(false);
            if (page.Value is null)
                throw new InvalidOperationException("Graph returned a user page without a value array.");
            foreach (var item in page.Value)
            {
                if (users.Count == limit)
                    throw new InvalidOperationException("More than 200 users matched; narrow the query.");
                users.Add(ToDirectoryUser(item));
            }
            if (page.NextLink is null)
                next = null;
            else if (!Uri.TryCreate(page.NextLink, UriKind.Absolute, out next))
                throw new InvalidOperationException("Graph returned an invalid pagination link.");
        }
        return users;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, Uri uri, byte[]? jpeg, bool allowNotFound, CancellationToken cancellationToken)
    {
        ValidateGraphUri(uri);
        var token = await tokenProvider.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (jpeg is not null)
            {
                request.Content = new ByteArrayContent(jpeg);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            }
            var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode || (allowNotFound && response.StatusCode == HttpStatusCode.NotFound))
                return response;
            if (attempt < MaxRetries && IsRetryable(response.StatusCode) && RetryDelay(response, attempt) <= MaxDelay)
            {
                var delay = RetryDelay(response, attempt);
                response.Dispose();
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                continue;
            }
            try
            {
                throw await CreateExceptionAsync(response, token, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                response.Dispose();
            }
        }
    }

    private static async Task<GraphApiException> CreateExceptionAsync(HttpResponseMessage response, string token, CancellationToken cancellationToken)
    {
        string? code = null, message = null, requestId = null;
        if (response.Headers.TryGetValues("request-id", out var ids))
            requestId = ids.FirstOrDefault();
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                code = JsonString(error, "code");
                message = JsonString(error, "message");
                if (error.TryGetProperty("innerError", out var inner) && inner.ValueKind == JsonValueKind.Object)
                    requestId ??= JsonString(inner, "request-id");
            }
        }
        catch (JsonException)
        {
            // Some Graph errors have no JSON body.
        }

        static string? Redact(string? value, string secret) =>
            value is null || string.IsNullOrEmpty(secret) ? value : value.Replace(secret, "[redacted]", StringComparison.Ordinal);
        code = Redact(code, token);
        message = Redact(message, token);
        requestId = Redact(requestId, token);
        var remediation = response.StatusCode switch
        {
            HttpStatusCode.Forbidden when code == "ForbiddenByAdminEditPolicy" =>
                " Your tenant's photo update policy does not allow this account. Add the operator's role to photoUpdateSettings allowedRoles (see the About tab).",
            HttpStatusCode.Forbidden => " Check admin consent for User.ReadBasic.All and ProfilePhoto.ReadWrite.All and the signed-in administrator's role.",
            HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout =>
                " Graph is throttling or temporarily unavailable; retry later.",
            _ => ""
        };
        var details = $"Graph HTTP {(int)response.StatusCode} ({response.StatusCode})";
        if (!string.IsNullOrWhiteSpace(code)) details += $", code: {code}";
        if (!string.IsNullOrWhiteSpace(message)) details += $", message: {message}";
        if (!string.IsNullOrWhiteSpace(requestId)) details += $", request-id: {requestId}";
        return new GraphApiException(response.StatusCode, code, requestId, details + "." + remediation);
    }

    private static string? JsonString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsRetryable(HttpStatusCode code) =>
        code is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static TimeSpan RetryDelay(HttpResponseMessage response, int attempt)
    {
        var retry = response.Headers.RetryAfter;
        var delay = retry?.Delta ?? (retry?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(Math.Pow(2, attempt)));
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<T>(stream, cancellationToken: cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Graph returned an empty JSON response.");
    }

    private static DirectoryUser ToDirectoryUser(GraphUser user)
    {
        if (string.IsNullOrWhiteSpace(user.Id) || string.IsNullOrWhiteSpace(user.UserPrincipalName))
            throw new InvalidOperationException("Graph returned a user without an ID or UPN.");
        return new DirectoryUser(user.Id, user.DisplayName ?? "", user.UserPrincipalName, user.Mail);
    }

    private static string EscapeFilterValue(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static Uri UserPhotoUri(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (userId is "." or "..")
            throw new ArgumentException("A valid user ID is required.", nameof(userId));
        return new Uri(GraphRoot + "users/" + Uri.EscapeDataString(userId) + "/photo/$value");
    }

    private static void ValidateGraphUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("graph.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) ||
            !uri.AbsolutePath.StartsWith("/v1.0/", StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("Graph returned an unsafe or invalid request URL.");
    }

    private static bool IsJpeg(byte[] data)
    {
        if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8)
            return false;
        var position = 2;
        var hasFrame = false;
        var hasScan = false;
        while (position < data.Length)
        {
            if (data[position++] != 0xff)
                return false;
            while (position < data.Length && data[position] == 0xff) position++;
            if (position >= data.Length) return false;
            var marker = data[position++];
            if (marker == 0xd9) return hasFrame && hasScan && position == data.Length;
            if (marker is 0x00 or 0xd8 or >= 0xd0 and <= 0xd7) return false;
            if (marker == 0x01) continue;
            if (position + 2 > data.Length) return false;
            var length = (data[position] << 8) | data[position + 1];
            if (length < 2 || position + length > data.Length) return false;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                if (length < 8 || (data[position + 3] == 0 && data[position + 4] == 0) ||
                    (data[position + 5] == 0 && data[position + 6] == 0)) return false;
                hasFrame = true;
            }
            position += length;
            if (marker != 0xda) continue;
            hasScan = true;
            while (position < data.Length)
            {
                if (data[position++] != 0xff) continue;
                var markerStart = position - 1;
                while (position < data.Length && data[position] == 0xff) position++;
                if (position >= data.Length) return false;
                if (data[position] == 0x00 || data[position] is >= 0xd0 and <= 0xd7)
                {
                    position++;
                    continue;
                }
                position = markerStart;
                break;
            }
        }
        return false;
    }

    private sealed class GraphUser
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("displayName")] public string? DisplayName { get; set; }
        [JsonPropertyName("userPrincipalName")] public string? UserPrincipalName { get; set; }
        [JsonPropertyName("mail")] public string? Mail { get; set; }
    }

    private sealed class GraphUserPage
    {
        [JsonPropertyName("value")] public List<GraphUser>? Value { get; set; }
        [JsonPropertyName("@odata.nextLink")] public string? NextLink { get; set; }
    }
}
