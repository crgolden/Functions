namespace Functions.Curator.Psn;

using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

public sealed class PsnSession : IAsyncDisposable
{
    public const int RateLimitMaxRequests = 300;
    public const int RateLimitWindowSeconds = 15 * 60;
    public const string HttpClientName = "psn";
    internal const string BearerScheme = "Bearer";
    internal const string NonPsnUrlRefusal = "Refusing a PSN request to a non-PSN URL";
    internal const string TraversalSegment = "..";
    internal const string TraversalSegmentRefusal =
        "Refusing a PSN request whose path contains a traversal segment.";

    internal const string TokenExchangeFailure = "PSN token exchange failed";
    internal const string NpssoExpiredRefusal =
        "Your npsso code has expired or is incorrect. Please generate a new one.";

    internal const string AuthorizationCodeMissingRefusal = "PSN authorization did not return a code";
    internal const string AuthorizationNoRedirectRefusal = "PSN authorization did not redirect";
    internal const string MissingExpiresInRefusal = "PSN token exchange response is missing expires_in.";
    internal const string UnauthorizedOrForbiddenRefusal = "PSN request unauthorized/forbidden";
    internal const string CountryHeaderName = "Country";
    internal const string CountryHeaderValue = "US";
    internal const string UserAgentHeaderName = "User-Agent";
    internal const string AcceptLanguageHeaderName = "Accept-Language";
    internal const string PrimaryLanguage = "en-US";
    internal const string FallbackLanguage = "en";
    internal const int TimeoutSeconds = 15;
    internal const string AuthorizationCodeQueryKey = "code";
    internal const string AuthorizationErrorQueryKey = "error";
    internal const string LocationHeaderName = "Location";
    internal const string AuthorizePath = "/api/authz/v3/oauth/authorize";
    internal const string TokenPath = "/api/authz/v3/oauth/token";
    internal const string NoNpssoRefusal = "No npsso cookie available to bootstrap a new session.";
    internal const string NoRefreshTokenRefusal = "No refresh token available.";
    internal const string TokenBodyNotJsonRefusal = "PSN token exchange returned a body that is not JSON.";
    internal const string MissingAccessTokenRefusal = "PSN token exchange response is missing access_token.";
    internal const string CookieHeaderName = "Cookie";
    internal const string NpssoCookieName = "npsso";
    internal const int MaxRejectionBodyLength = 200;

    internal static readonly FrozenSet<string> AllowedHosts = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        AuthHost,
        "m.np.playstation.com",
        "web.np.playstation.com",
        "accounts.api.playstation.com",
        "dms.api.playstation.com",
        "us-prof.np.community.playstation.net",
        "commerce.api.np.km.playstation.net");

    internal static readonly string RedirectUri = RedirectScheme + Uri.SchemeDelimiter + RedirectHost;

    private const string AuthHost = "ca.account.sony.com";
    private const string RedirectScheme = "com.scee.psxandroid.scecompcall";
    private const string RedirectHost = "redirect";
    private const string FallbackLanguageQuality = "0.9";
    private const string AcceptLanguageHeaderValue =
        $"{PrimaryLanguage},{FallbackLanguage};q={FallbackLanguageQuality}";

    private const string ClientId = "09515159-7237-4370-9b40-3806e67c0891";
    private const string Scope = "psn:mobile.v2.core psn:clientapp";
    private const string BasicAuth = "Basic MDk1MTUxNTktNzIzNy00MzcwLTliNDAtMzgwNmU2N2MwODkxOnVjUGprYTV0bnRCMktxc1A=";
    private const string TokenUserAgent = "com.sony.snei.np.android.sso.share.oauth.versa.USER_AGENT";

    private const string DefaultUserAgent =
        "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/135.0.0.0 Mobile Safari/537.36";

    private const string RefusalWithStatusFormat = "{0} (status {1}).";
    private const string RequestedWithHeaderName = "X-Requested-With";
    private const string AndroidPackageName = "com.scee.psxandroid";
    private const int KeyAndValue = 2;

    private static readonly string AuthorizeUrl = Uri.UriSchemeHttps + Uri.SchemeDelimiter + AuthHost + AuthorizePath;

    private static readonly string TokenUrl = Uri.UriSchemeHttps + Uri.SchemeDelimiter + AuthHost + TokenPath;

    private static readonly int[] TokenRejectionStatusCodes = [400, 401, 403];

    private static readonly char[] PathSeparators = ['/', '\\'];

    private static readonly IReadOnlyDictionary<string, string> EmptyHeaders =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, string?> EmptyQuery =
        new Dictionary<string, string?>(StringComparer.Ordinal);

    private readonly string? _npsso;
    private readonly IPsnTokenStore? _tokenStore;
    private readonly IPsnRateLimiter _rateLimiter;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly string _cid;

    public PsnSession(
        string? npsso,
        IPsnTokenStore? tokenStore,
        IPsnRateLimiter rateLimiter,
        HttpClient? httpClient = null)
    {
        _npsso = npsso;
        _tokenStore = tokenStore;
        _rateLimiter = rateLimiter;
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? CreateDefaultHttpClient();
        _cid = Guid.NewGuid().ToString();
    }

    public PsnTokenResponse? TokenResponse { get; private set; }

    public PsnCredentialKind CredentialKind =>
        _tokenStore is null ? PsnCredentialKind.AppNpsso : PsnCredentialKind.UserLink;

    public static HttpClientHandler CreateDefaultHandler() => new() { AllowAutoRedirect = false };

    public static void ConfigureDefaults(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(TimeoutSeconds);
        client.DefaultRequestHeaders.TryAddWithoutValidation(UserAgentHeaderName, DefaultUserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            AcceptLanguageHeaderName, AcceptLanguageHeaderValue);
        client.DefaultRequestHeaders.TryAddWithoutValidation(CountryHeaderName, CountryHeaderValue);
    }

    public static async Task<PsnSession> RestoreAsync(
        string? npsso,
        IPsnTokenStore tokenStore,
        IPsnRateLimiter rateLimiter,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        var session = new PsnSession(npsso, tokenStore, rateLimiter, httpClient);
        var saved = await tokenStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (saved is not null)
        {
            session.TokenResponse = saved;
        }
        else if (string.IsNullOrWhiteSpace(npsso))
        {
            throw new InvalidOperationException(
                "No cached token and no npsso provided. Supply an npsso to authenticate for the first time.");
        }

        return session;
    }

    public async Task<T> RunWithReauthAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken = default)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (PsnAuthException)
        {
            if (TokenResponse?.RefreshToken is { Length: > 0 })
            {
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
                return await operation().ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(_npsso))
            {
                TokenResponse = null;
                return await operation().ConfigureAwait(false);
            }

            throw;
        }
    }

    public Task<HttpResponseMessage> GetAsync(Uri url, CancellationToken cancellationToken = default) =>
        RequestAsync(HttpMethod.Get, url, EmptyQuery, EmptyHeaders, cancellationToken);

    public Task<HttpResponseMessage> GetAsync(
        Uri url,
        IReadOnlyDictionary<string, string?> query,
        CancellationToken cancellationToken = default) =>
        RequestAsync(HttpMethod.Get, url, query, EmptyHeaders, cancellationToken);

    public Task<HttpResponseMessage> GetAsync(
        Uri url,
        IReadOnlyDictionary<string, string?> query,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken = default) =>
        RequestAsync(HttpMethod.Get, url, query, headers, cancellationToken);

    public ValueTask DisposeAsync()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    internal static Uri VerifiedUrl(Uri url)
    {
        if (!url.IsAbsoluteUri
            || !string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
            || !AllowedHosts.Contains(url.Host))
        {
            throw new ArgumentException(
                $"{NonPsnUrlRefusal}: {url.Scheme}://{url.Host}",
                nameof(url));
        }

        if (RawPath(url).Split(PathSeparators).Any(IsTraversalSegment))
        {
            throw new ArgumentException(TraversalSegmentRefusal, nameof(url));
        }

        return url;
    }

    private static bool IsTraversalSegment(string rawSegment) =>
        string.Equals(Uri.UnescapeDataString(rawSegment), TraversalSegment, StringComparison.Ordinal);

    private static string RawPath(Uri url)
    {
        var original = url.OriginalString;
        var authorityIndex = original.IndexOf(url.Authority, StringComparison.OrdinalIgnoreCase);
        if (authorityIndex < 0)
        {
            return url.AbsolutePath;
        }

        var pathStart = authorityIndex + url.Authority.Length;
        var afterAuthority = original[pathStart..];
        var queryIndex = afterAuthority.IndexOfAny(['?', '#']);
        return queryIndex >= 0 ? afterAuthority[..queryIndex] : afterAuthority;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient(CreateDefaultHandler());
        ConfigureDefaults(client);
        return client;
    }

    private static Uri BuildUrl(Uri url, IReadOnlyDictionary<string, string?> query)
    {
        if (query.Count == 0)
        {
            return url;
        }

        var original = url.OriginalString;
        var builder = new StringBuilder(original);
        builder.Append(original.Contains('?', StringComparison.Ordinal) ? '&' : '?');
        var first = true;
        foreach (var (key, value) in query)
        {
            if (!first)
            {
                builder.Append('&');
            }

            first = false;
            builder.Append(Uri.EscapeDataString(key)).Append('=');
            if (value is { } presentValue)
            {
                builder.Append(Uri.EscapeDataString(presentValue));
            }
        }

        return new Uri(builder.ToString(), UriKind.Absolute);
    }

    private static string WithStatus(string refusal, HttpStatusCode statusCode) =>
        string.Format(CultureInfo.InvariantCulture, RefusalWithStatusFormat, refusal, (int)statusCode);

    private static string? RawHeaderValue(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static Dictionary<string, string> ParseQueryString(string locationHeader)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var queryIndex = locationHeader.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex < 0 || queryIndex == locationHeader.Length - 1)
        {
            return result;
        }

        var queryStart = queryIndex + 1;
        foreach (var pair in locationHeader[queryStart..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', KeyAndValue);
            var key = Uri.UnescapeDataString(parts[0]);
            var value = Uri.UnescapeDataString(string.Concat(parts.Skip(1)));
            result[key] = value;
        }

        return result;
    }

    private PsnAuthException Rejection(string message, Exception? innerException = null) =>
        innerException is null
            ? new PsnAuthException(message) { CredentialKind = CredentialKind }
            : new PsnAuthException(message, innerException) { CredentialKind = CredentialKind };

    private async Task EnsureFreshAsync(CancellationToken cancellationToken)
    {
        if (TokenResponse is null)
        {
            await BootstrapAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (TokenResponse.AccessTokenExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            return;
        }

        await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task BootstrapAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_npsso))
        {
            throw Rejection(NoNpssoRefusal);
        }

        var code = await AuthorizationCodeAsync(cancellationToken).ConfigureAwait(false);
        await ExchangeAsync(PsnOAuth.AuthorizationCodeGrant, code, refreshToken: null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> AuthorizationCodeAsync(CancellationToken cancellationToken)
    {
        var query = new Dictionary<string, string?>
        {
            [PsnOAuth.AccessTypeField] = PsnOAuth.OfflineAccess,
            [PsnOAuth.ClientIdField] = ClientId,
            [PsnOAuth.RedirectUriField] = RedirectUri,
            [PsnOAuth.ScopeField] = Scope,
            [PsnOAuth.ResponseTypeField] = PsnOAuth.CodeResponse,
            [PsnOAuth.CorrelationIdField] = _cid,
        };

        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUrl(new Uri(AuthorizeUrl, UriKind.Absolute), query));
        request.Headers.TryAddWithoutValidation(CookieHeaderName, $"{NpssoCookieName}={_npsso}");
        request.Headers.TryAddWithoutValidation(RequestedWithHeaderName, AndroidPackageName);

        using var response = await ThrottledSendAsync(request, cancellationToken).ConfigureAwait(false);
        if (RawHeaderValue(response, LocationHeaderName) is not { } location)
        {
            throw Rejection(WithStatus(AuthorizationNoRedirectRefusal, response.StatusCode));
        }

        var query2 = ParseQueryString(location);

        if (query2.ContainsKey(AuthorizationErrorQueryKey))
        {
            throw Rejection(NpssoExpiredRefusal);
        }

        if (!query2.TryGetValue(AuthorizationCodeQueryKey, out var code))
        {
            throw Rejection(WithStatus(AuthorizationCodeMissingRefusal, response.StatusCode));
        }

        return code;
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (TokenResponse?.RefreshToken is not { Length: > 0 } refreshToken)
        {
            throw Rejection(NoRefreshTokenRefusal);
        }

        await ExchangeAsync(PsnOAuth.RefreshTokenGrant, code: null, refreshToken, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExchangeAsync(string grantType, string? code, string? refreshToken, CancellationToken cancellationToken)
    {
        var data = new Dictionary<string, string>
        {
            [PsnOAuth.GrantTypeField] = grantType,
            [PsnOAuth.ScopeField] = Scope,
            [PsnOAuth.TokenFormatField] = PsnOAuth.JwtTokenFormat,
        };
        if (code is not null)
        {
            data[PsnOAuth.CodeField] = code;
            data[PsnOAuth.RedirectUriField] = RedirectUri;
            data[PsnOAuth.CorrelationIdField] = _cid;
        }

        if (refreshToken is not null)
        {
            data[PsnOAuth.RefreshTokenField] = refreshToken;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl);
        request.Content = new FormUrlEncodedContent(data);
        request.Headers.TryAddWithoutValidation("Authorization", BasicAuth);
        request.Headers.TryAddWithoutValidation(UserAgentHeaderName, TokenUserAgent);

        using var response = await ThrottledSendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var statusCode = (int)response.StatusCode;
        if (TokenRejectionStatusCodes.Contains(statusCode))
        {
            var snippet = body.Length > MaxRejectionBodyLength ? body[..MaxRejectionBodyLength] : body;
            throw Rejection($"{TokenExchangeFailure} ({statusCode}): {snippet}");
        }

        response.EnsureSuccessStatusCode();

        PsnTokenEndpointResponse? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<PsnTokenEndpointResponse>(body);
        }
        catch (JsonException exception)
        {
            throw Rejection(TokenBodyNotJsonRefusal, exception);
        }

        if (parsed?.AccessToken is not { Length: > 0 } accessToken)
        {
            throw Rejection(MissingAccessTokenRefusal);
        }

        if (parsed.ExpiresIn is not { } expiresIn)
        {
            throw Rejection(MissingExpiresInRefusal);
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var refreshTokenExpiresIn = parsed.RefreshTokenExpiresIn;
        var token = new PsnTokenResponse
        {
            AccessToken = accessToken,
            RefreshToken = parsed.RefreshToken,
            ExpiresIn = expiresIn,
            RefreshTokenExpiresIn = refreshTokenExpiresIn,
            AccessTokenExpiresAt = expiresIn + now,
            RefreshTokenExpiresAt = refreshTokenExpiresIn is { } refreshExpires ? refreshExpires + now : null,
        };

        TokenResponse = token;
        if (_tokenStore is not null)
        {
            await _tokenStore.SaveAsync(token, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HttpResponseMessage> RequestAsync(
        HttpMethod method,
        Uri url,
        IReadOnlyDictionary<string, string?> query,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        await EnsureFreshAsync(cancellationToken).ConfigureAwait(false);
        var tokenResponse = TokenResponse
            ?? throw new InvalidOperationException("EnsureFreshAsync did not populate a token.");
        var accessToken = tokenResponse.AccessToken
            ?? throw new InvalidOperationException("EnsureFreshAsync populated a token with no access_token.");

        using var request = new HttpRequestMessage(method, BuildUrl(url, query));
        foreach (var (key, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(key, value);
        }

        request.Headers.Authorization = new AuthenticationHeaderValue(BearerScheme, accessToken);

        var response = await ThrottledSendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            var statusCode = (int)response.StatusCode;
            response.Dispose();
            throw Rejection($"{UnauthorizedOrForbiddenRefusal} ({statusCode}).");
        }

        if (!response.IsSuccessStatusCode)
        {
            try
            {
                response.EnsureSuccessStatusCode();
            }
            finally
            {
                response.Dispose();
            }
        }

        return response;
    }

    private async Task<HttpResponseMessage> ThrottledSendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.RequestUri = request.RequestUri is null
            ? throw new InvalidOperationException("Request has no URI.")
            : VerifiedUrl(request.RequestUri);
        await _rateLimiter.AcquireAsync(cancellationToken).ConfigureAwait(false);
        return await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
