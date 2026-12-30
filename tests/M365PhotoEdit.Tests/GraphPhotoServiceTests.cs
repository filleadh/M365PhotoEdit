using System.Net;
using System.Net.Http;
using System.Text;
using M365PhotoEdit.Core;

namespace M365PhotoEdit.Tests;

public sealed class GraphPhotoServiceTests
{
    private const string UserJson = """{"id":"user-1","displayName":"Alex","userPrincipalName":"alex@contoso.com","mail":"alex@contoso.com"}""";

    [Fact]
    public async Task SearchEscapesApostrophesAndReadsEveryPage()
    {
        int calls = 0;
        using var http = Client(request =>
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            if (++calls == 1)
            {
                Assert.Contains("O''Brien", Uri.UnescapeDataString(request.RequestUri!.Query));
                return Json($"{{\"value\":[{UserJson}],\"@odata.nextLink\":\"https://graph.microsoft.com/v1.0/users?$skiptoken=next\"}}");
            }
            return Json("""{"value":[{"id":"user-2","displayName":"Other","userPrincipalName":"other@contoso.com","mail":null}]}""");
        });
        var service = new GraphPhotoService(http, new TokenProvider());
        var users = await service.SearchUsersAsync("O'Brien", CancellationToken.None);
        Assert.Equal(2, calls);
        Assert.Equal(2, users.Count);
    }

    [Fact]
    public async Task PaginationCannotSendTokensToAnotherHost()
    {
        int calls = 0;
        using var http = Client(_ =>
        {
            calls++;
            return Json("""{"value":[],"@odata.nextLink":"https://example.org/users"}""");
        });
        await Assert.ThrowsAnyAsync<Exception>(() =>
            new GraphPhotoService(http, new TokenProvider()).SearchUsersAsync("Alex", CancellationToken.None));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(500)]
    public async Task PhotoErrorsAreNotTreatedAsMissingPhotos(int status)
    {
        using var http = Client(_ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent("""{"error":{"code":"Denied","message":"Cannot read photo"}}""")
        });
        await Assert.ThrowsAsync<GraphApiException>(() =>
            new GraphPhotoService(http, new TokenProvider()).GetPhotoAsync("user-1", CancellationToken.None));
    }

    [Fact]
    public async Task PolicyRejectionPointsToPhotoUpdateSettings()
    {
        using var http = Client(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("""{"error":{"code":"ForbiddenByAdminEditPolicy","message":"Denied"}}""")
        });
        var error = await Assert.ThrowsAsync<GraphApiException>(() =>
            new GraphPhotoService(http, new TokenProvider()).GetPhotoAsync("user-1", CancellationToken.None));
        Assert.Contains("photoUpdateSettings", error.Message);
        Assert.DoesNotContain("admin consent", error.Message);
    }

    [Fact]
    public async Task Only404ReturnsNoPhoto()
    {
        using var http = Client(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Null(await new GraphPhotoService(http, new TokenProvider()).GetPhotoAsync("user-1", CancellationToken.None));
    }

    [Fact]
    public async Task DuplicateExactMatchesBlockResolution()
    {
        using var http = Client(_ => Json($"{{\"value\":[{UserJson},{UserJson.Replace("user-1", "user-2")}]}}"));
        await Assert.ThrowsAnyAsync<Exception>(() =>
            new GraphPhotoService(http, new TokenProvider()).ResolveUserAsync("alex@contoso.com", CancellationToken.None));
    }

    [Fact]
    public async Task UploadUsesBinaryJpegAndEncodedUserPath()
    {
        byte[] jpeg = [];
        PhotoImageServiceTests.RunSta(() =>
        {
            var source = System.Windows.Media.Imaging.BitmapSource.Create(8, 8, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new byte[8 * 8 * 4], 8 * 4);
            jpeg = M365PhotoEdit.App.Services.PhotoImageService.PrepareJpeg(source);
        });
        using var handler = new AsyncHandler(async request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Contains("/users/", request.RequestUri!.AbsolutePath);
            Assert.EndsWith("/photo/$value", Uri.UnescapeDataString(request.RequestUri.AbsolutePath));
            Assert.Equal("image/jpeg", request.Content!.Headers.ContentType!.MediaType);
            Assert.Equal(jpeg, await request.Content.ReadAsByteArrayAsync());
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var http = new HttpClient(handler);
        await new GraphPhotoService(http, new TokenProvider()).SetPhotoAsync("alex@contoso.com", jpeg, CancellationToken.None);
    }

    [Fact]
    public async Task OversizedOrNonJpegIsRejectedBeforeNetworkCall()
    {
        using var http = Client(_ => throw new Xunit.Sdk.XunitException("Should not send invalid photos."));
        var service = new GraphPhotoService(http, new TokenProvider());
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            service.SetPhotoAsync("user-1", [1, 2, 3], CancellationToken.None));
        byte[] large = new byte[4 * 1024 * 1024 + 1];
        large[0] = 0xff; large[1] = 0xd8;
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            service.SetPhotoAsync("user-1", large, CancellationToken.None));
    }

    [Fact]
    public async Task ThrottledReadsHonorRetryAndThenSucceed()
    {
        int calls = 0;
        using var http = Client(_ =>
        {
            if (++calls > 1) return Json(UserJson);
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
            response.Content = new StringContent("""{"error":{"code":"TooManyRequests","message":"Retry"}}""");
            return response;
        });
        var user = await new GraphPhotoService(http, new TokenProvider()).GetSignedInUserAsync(CancellationToken.None);
        Assert.Equal("user-1", user.Id);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task LongRetryAfterIsNotRetriedPrematurely()
    {
        int calls = 0;
        using var http = Client(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
            response.Content = new StringContent("""{"error":{"code":"TooManyRequests","message":"Retry later"}}""");
            return response;
        });
        await Assert.ThrowsAsync<GraphApiException>(() =>
            new GraphPhotoService(http, new TokenProvider()).GetSignedInUserAsync(CancellationToken.None));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task EmptySuccessfulPhotoResponseIsNotBackedUpAsARealPhoto()
    {
        using var http = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) });
        await Assert.ThrowsAsync<System.IO.InvalidDataException>(() =>
            new GraphPhotoService(http, new TokenProvider()).GetPhotoAsync("user-1", CancellationToken.None));
    }

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> handler) =>
        new(new AsyncHandler(request => Task.FromResult(handler(request))));

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class TokenProvider : IAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult("test-token");
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }
}
