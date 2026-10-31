using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class BrowserFacingLoginTests(AspireFixture fixture)
{
    private const string CallbackUri = "http://localhost:18084/callback";
    private const string ApiAudience = "core-banking-api";
    private const string BrowserClientId = "core-banking-browser";

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task PublicAuthorizationCodeLoginValidatesCallbackAndApiToken(string realm)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var expectedIssuer = $"http://localhost:18080/realms/{realm}";
        var expectedOrigin = new Uri("http://localhost:18080/");
        var discoveryUri = new Uri(expectedIssuer + "/.well-known/openid-configuration");

        using var discoveryResponse = await SendWithoutSensitiveDiagnosticsAsync(
            fixture.Keycloak, new HttpRequestMessage(HttpMethod.Get, discoveryUri), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, discoveryResponse.StatusCode);
        using var discovery = await JsonDocument.ParseAsync(
            await discoveryResponse.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var metadata = discovery.RootElement;
        var issuer = metadata.GetProperty("issuer").GetString();
        Assert.Equal(expectedIssuer, issuer);

        var authorizationEndpoint = ReadPublicEndpoint(metadata, "authorization_endpoint", expectedOrigin);
        var tokenEndpoint = ReadPublicEndpoint(metadata, "token_endpoint", expectedOrigin);
        var state = RandomBase64Url(32);
        var nonce = RandomBase64Url(32);
        var verifier = RandomBase64Url(32);
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var redirectUri = new Uri(CallbackUri);

        using var callbackListener = new HttpListener();
        callbackListener.Prefixes.Add("http://localhost:18084/");
        callbackListener.Start();
        using var callbackCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var callbackTask = CaptureCallbackAsync(callbackListener, callbackCancellation.Token);

        var cookieContainer = new CookieContainer();
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            CookieContainer = cookieContainer
        };
        using var browser = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };

        try
        {
            var authorizationUri = WithQuery(authorizationEndpoint, new Dictionary<string, string>
            {
                ["client_id"] = BrowserClientId,
                ["response_type"] = "code",
                ["scope"] = "openid profile",
                ["redirect_uri"] = CallbackUri,
                ["state"] = state,
                ["nonce"] = nonce,
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
                ["prompt"] = "login"
            });

            using var loginPage = await SendKeycloakGetFollowingRedirectsAsync(
                browser, authorizationUri, expectedOrigin, cookieContainer, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, loginPage.StatusCode);
            var pageUri = loginPage.RequestMessage?.RequestUri
                ?? throw new InvalidOperationException("The identity provider did not return a login page.");
            AssertPublicKeycloakOrigin(pageUri, expectedOrigin);
            var html = await loginPage.Content.ReadAsStringAsync(cancellationToken);
            var actionMatch = Regex.Match(html,
                "<form\\b[^>]*\\baction\\s*=\\s*(['\"])(?<action>.*?)\\1",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            Assert.True(actionMatch.Success, "The identity provider login form was not available.");
            var action = WebUtility.HtmlDecode(actionMatch.Groups["action"].Value)!;
            var actionUri = new Uri(pageUri, action);
            AssertPublicKeycloakOrigin(actionUri, expectedOrigin);

            var (username, password) = DemoCredentials(realm);
            var formValues = ReadHiddenInputs(html);
            formValues["username"] = username;
            formValues["password"] = password;
            using var loginForm = new FormUrlEncodedContent(formValues);
            using var authorizationResponse = await SendWithoutSensitiveDiagnosticsAsync(
                browser, new HttpRequestMessage(HttpMethod.Post, actionUri) { Content = loginForm },
                cancellationToken, cookieContainer);
            if (!IsRedirect(authorizationResponse.StatusCode) ||
                authorizationResponse.Headers.Location is not { } callbackLocation)
            {
                throw new InvalidOperationException(
                    $"The login form did not return an authorization redirect (HTTP {(int)authorizationResponse.StatusCode}).");
            }

            var callbackUri = callbackLocation.IsAbsoluteUri ? callbackLocation : new Uri(actionUri, callbackLocation);
            AssertCallbackAddress(callbackUri, redirectUri);
            using var loginResponse = await SendWithoutSensitiveDiagnosticsAsync(
                browser, new HttpRequestMessage(HttpMethod.Get, callbackUri), cancellationToken);
            var finalUri = loginResponse.RequestMessage?.RequestUri
                ?? throw new InvalidOperationException("The authorization response did not reach the callback.");
            AssertCallbackAddress(finalUri, redirectUri);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
            var callback = await callbackTask.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            AssertCallbackAddress(callback.Uri, redirectUri);
            Assert.True(IsSameSecret(state, callback.State), "Authorization callback state did not match.");
            Assert.Equal(expectedIssuer, callback.Issuer);
            Assert.False(string.IsNullOrWhiteSpace(callback.Code), "Authorization callback omitted the code.");

            using var tokenResponse = await SendWithoutSensitiveDiagnosticsAsync(
                browser,
                new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = BrowserClientId,
                        ["grant_type"] = "authorization_code",
                        ["redirect_uri"] = CallbackUri,
                        ["code"] = callback.Code!,
                        ["code_verifier"] = verifier
                    })
                },
                cancellationToken, cookieContainer);
            Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
            using var tokenDocument = await JsonDocument.ParseAsync(
                await tokenResponse.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var tokens = tokenDocument.RootElement;
            var accessToken = tokens.GetProperty("access_token").GetString();
            var idToken = tokens.GetProperty("id_token").GetString();
            Assert.False(string.IsNullOrWhiteSpace(accessToken), "The token response omitted the access token.");
            Assert.False(string.IsNullOrWhiteSpace(idToken), "The token response omitted the ID token.");

            using var accessClaims = ReadJwtPayload(accessToken!);
            Assert.Equal(expectedIssuer, accessClaims.RootElement.GetProperty("iss").GetString());
            Assert.True(HasAudience(accessClaims.RootElement.GetProperty("aud"), ApiAudience),
                "The access token did not contain the configured API audience.");

            using var idClaims = ReadJwtPayload(idToken!);
            Assert.Equal(expectedIssuer, idClaims.RootElement.GetProperty("iss").GetString());
            Assert.True(HasAudience(idClaims.RootElement.GetProperty("aud"), BrowserClientId),
                "The ID token did not target the browser client.");
            Assert.True(IsSameSecret(nonce, idClaims.RootElement.GetProperty("nonce").GetString()),
                "The ID token nonce did not match the authorization request.");

            using var ping = new HttpRequestMessage(HttpMethod.Get, "/ping");
            ping.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var pingResponse = await fixture.Accounts.SendAsync(ping, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, pingResponse.StatusCode);
            using var pingDocument = await JsonDocument.ParseAsync(
                await pingResponse.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            Assert.Equal(realm, pingDocument.RootElement.GetProperty("tenant").GetString());
        }
        finally
        {
            callbackCancellation.Cancel();
            callbackListener.Stop();
            try
            {
                await callbackTask;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private static async Task<HttpResponseMessage> SendWithoutSensitiveDiagnosticsAsync(
        HttpClient client,
        HttpRequestMessage request,
        CancellationToken cancellationToken,
        CookieContainer? localhostCookies = null)
    {
        using (request)
        {
            try
            {
                var response = await client.SendAsync(request, cancellationToken);
                if (localhostCookies is not null &&
                    request.RequestUri is { Scheme: "http", Host: "localhost", Port: 18080 } requestUri &&
                    response.Headers.TryGetValues("Set-Cookie", out var setCookies))
                {
                    foreach (var setCookie in setCookies)
                    {
                        // Browsers allow Secure cookies on loopback HTTP; CookieContainer does not.
                        var loopbackCookie = Regex.Replace(setCookie, @";\s*Secure(?=\s*(?:;|$))", "",
                            RegexOptions.IgnoreCase);
                        localhostCookies.SetCookies(requestUri, loopbackCookie);
                    }
                }

                return response;
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException("The local identity flow failed; request diagnostics are redacted.");
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException("The local identity flow timed out; request diagnostics are redacted.");
            }
            catch (CookieException)
            {
                throw new InvalidOperationException("The local identity flow failed; request diagnostics are redacted.");
            }
        }
    }

    private static async Task<HttpResponseMessage> SendKeycloakGetFollowingRedirectsAsync(
        HttpClient client,
        Uri uri,
        Uri expectedOrigin,
        CookieContainer cookieContainer,
        CancellationToken cancellationToken)
    {
        var current = uri;
        for (var redirects = 0; redirects < 10; redirects++)
        {
            var response = await SendWithoutSensitiveDiagnosticsAsync(
                client, new HttpRequestMessage(HttpMethod.Get, current), cancellationToken, cookieContainer);
            if (!IsRedirect(response.StatusCode) || response.Headers.Location is not { } location)
                return response;

            current = location.IsAbsoluteUri ? location : new Uri(current, location);
            response.Dispose();
            AssertPublicKeycloakOrigin(current, expectedOrigin);
        }

        throw new InvalidOperationException("The identity provider exceeded the allowed redirect count.");
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
            HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static Uri ReadPublicEndpoint(JsonElement discovery, string property, Uri expectedOrigin)
    {
        var value = discovery.GetProperty(property).GetString();
        Assert.False(string.IsNullOrWhiteSpace(value), $"Discovery omitted {property}.");
        var endpoint = new Uri(value!);
        AssertPublicKeycloakOrigin(endpoint, expectedOrigin);
        return endpoint;
    }

    private static void AssertPublicKeycloakOrigin(Uri actual, Uri expected)
    {
        Assert.Equal(expected.Scheme, actual.Scheme);
        Assert.Equal(expected.Host, actual.Host);
        Assert.Equal(expected.Port, actual.Port);
    }

    private static void AssertCallbackAddress(Uri actual, Uri expected)
    {
        Assert.Equal(expected.Scheme, actual.Scheme);
        Assert.Equal(expected.Host, actual.Host);
        Assert.Equal(expected.Port, actual.Port);
        Assert.Equal(expected.AbsolutePath, actual.AbsolutePath);
    }

    private static Uri WithQuery(Uri endpoint, IReadOnlyDictionary<string, string> parameters)
    {
        var query = string.Join("&", parameters.Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        return new UriBuilder(endpoint) { Query = query }.Uri;
    }

    private static Dictionary<string, string> ReadHiddenInputs(string html)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match input in Regex.Matches(html, "<input\\b[^>]*>", RegexOptions.IgnoreCase))
        {
            var attributes = ReadAttributes(input.Value);
            if (attributes.TryGetValue("name", out var name) &&
                attributes.TryGetValue("value", out var value) &&
                attributes.TryGetValue("type", out var type) &&
                type.Equals("hidden", StringComparison.OrdinalIgnoreCase))
                values[name] = value;
        }

        return values;
    }

    private static Dictionary<string, string> ReadAttributes(string tag)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var index = tag.IndexOf("input", StringComparison.OrdinalIgnoreCase) + "input".Length;
        while (index > 0 && index < tag.Length)
        {
            while (index < tag.Length && char.IsWhiteSpace(tag[index])) index++;
            var nameStart = index;
            while (index < tag.Length && !char.IsWhiteSpace(tag[index]) && tag[index] is not ('=' or '>')) index++;
            if (index == nameStart)
            {
                index++;
                continue;
            }

            var name = tag[nameStart..index];
            while (index < tag.Length && char.IsWhiteSpace(tag[index])) index++;
            if (index == tag.Length || tag[index] != '=')
            {
                attributes[name] = "";
                continue;
            }

            index++;
            while (index < tag.Length && char.IsWhiteSpace(tag[index])) index++;
            if (index == tag.Length) break;

            string value;
            if (tag[index] is '\'' or '"')
            {
                var quote = tag[index++];
                var valueStart = index;
                while (index < tag.Length && tag[index] != quote) index++;
                value = tag[valueStart..index];
                if (index < tag.Length) index++;
            }
            else
            {
                var valueStart = index;
                while (index < tag.Length && !char.IsWhiteSpace(tag[index]) && tag[index] != '>') index++;
                value = tag[valueStart..index];
            }

            attributes[name] = WebUtility.HtmlDecode(value) ?? "";
        }

        return attributes;
    }

    private static async Task<CallbackResult> CaptureCallbackAsync(
        HttpListener listener,
        CancellationToken cancellationToken)
    {
        HttpListenerContext context;
        try
        {
            context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(45), cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("The authorization response did not reach the local callback.");
        }

        var callbackUri = context.Request.Url
            ?? throw new InvalidOperationException("The local callback did not receive a valid request URI.");
        var query = HttpUtility.ParseQueryString(callbackUri.Query);
        var result = new CallbackResult(callbackUri, query["code"], query["state"], query["iss"]);
        context.Response.StatusCode = 200;
        context.Response.ContentType = "text/plain; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-store";
        var body = Encoding.UTF8.GetBytes("Authorization response received.");
        await context.Response.OutputStream.WriteAsync(body, cancellationToken);
        context.Response.Close();
        return result;
    }

    private static (string Username, string Password) DemoCredentials(string realm) => realm switch
    {
        "demobank" => ("teller1", "teller1-local-only"),
        "harborcu" => ("teller2", "teller2-local-only"),
        _ => throw new ArgumentOutOfRangeException(nameof(realm))
    };

    private static string RandomBase64Url(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool IsSameSecret(string expected, string? actual) =>
        actual is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));

    private static bool HasAudience(JsonElement audience, string expected) =>
        audience.ValueKind == JsonValueKind.String
            ? audience.GetString() == expected
            : audience.ValueKind == JsonValueKind.Array &&
              audience.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.GetString() == expected);

    private static JsonDocument ReadJwtPayload(string token)
    {
        var segments = token.Split('.');
        Assert.Equal(3, segments.Length);
        var payload = segments[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        return JsonDocument.Parse(Convert.FromBase64String(payload));
    }

    private sealed record CallbackResult(Uri Uri, string? Code, string? State, string? Issuer);
}
