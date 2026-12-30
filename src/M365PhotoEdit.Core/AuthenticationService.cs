using Microsoft.Identity.Client;

namespace M365PhotoEdit.Core;

public class AuthenticationService : IAccessTokenProvider
{
    private static readonly string[] Scopes = ["User.Read", "User.ReadBasic.All", "ProfilePhoto.ReadWrite.All"];
    private readonly IPublicClientApplication application;
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile IAccount? account;

    public AuthenticationService(string tenantId, string clientId)
    {
        if (!Guid.TryParse(tenantId, out var tenant) || tenant == Guid.Empty)
            throw new ArgumentException("A valid tenant ID is required.", nameof(tenantId));
        if (!Guid.TryParse(clientId, out var client) || client == Guid.Empty)
            throw new ArgumentException("A valid client ID is required.", nameof(clientId));

        application = PublicClientApplicationBuilder.Create(client.ToString())
            .WithAuthority(AzureCloudInstance.AzurePublic, tenant.ToString())
            .WithRedirectUri("http://localhost")
            .Build();
    }

    public bool IsSignedIn => account is not null;

    public async Task<string> SignInAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await AcquireAsync(cancellationToken).ConfigureAwait(false);
            ValidatePermissions(result.Scopes);
            return result.Account.Username;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await AcquireAsync(cancellationToken).ConfigureAwait(false);
            ValidatePermissions(result.Scopes);
            return result.AccessToken;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SignOutAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (account is not null)
            {
                await application.RemoveAsync(account).ConfigureAwait(false);
                account = null;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<AuthenticationResult> AcquireAsync(CancellationToken cancellationToken)
    {
        AuthenticationResult result;
        try
        {
            if (account is null)
                return await AcquireInteractiveAsync(cancellationToken).ConfigureAwait(false);
            result = await application.AcquireTokenSilent(Scopes, account)
                .ExecuteAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (MsalUiRequiredException)
        {
            return await AcquireInteractiveAsync(cancellationToken).ConfigureAwait(false);
        }

        account = result.Account;
        return result;
    }

    private async Task<AuthenticationResult> AcquireInteractiveAsync(CancellationToken cancellationToken)
    {
        var result = await application.AcquireTokenInteractive(Scopes)
            .WithUseEmbeddedWebView(false)
            .ExecuteAsync(cancellationToken).ConfigureAwait(false);
        account = result.Account;
        return result;
    }

    private static void ValidatePermissions(IEnumerable<string> grantedScopes)
    {
        const string graphPrefix = "https://graph.microsoft.com/";
        var granted = grantedScopes.Select(scope => scope.StartsWith(graphPrefix, StringComparison.OrdinalIgnoreCase)
            ? scope[graphPrefix.Length..]
            : scope).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = Scopes.Where(scope => !granted.Contains(scope)).ToArray();
        if (missing.Length != 0)
            throw new InvalidOperationException($"Missing delegated Graph permissions: {string.Join(", ", missing)}. Grant administrator consent and sign in again.");
    }
}
