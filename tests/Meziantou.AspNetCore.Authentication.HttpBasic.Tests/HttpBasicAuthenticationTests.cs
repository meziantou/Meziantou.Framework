using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Meziantou.AspNetCore.Authentication.HttpBasic.Tests;

public sealed class HttpBasicAuthenticationTests
{
    [Fact]
    public async Task ReadmeExample_IdentityAuthenticationType()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IUserStore<IdentityUser>>(_ => new InMemoryIdentityUserStore([CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword")]));
        builder.Services.AddIdentityCore<IdentityUser>()
                        .AddSignInManager();
        builder.Services
            .AddAuthentication(HttpBasicAuthenticationDefaults.AuthenticationScheme)
            .AddHttpBasicIdentity<IdentityUser>(options => options.Realm = "My application");

        await using var app = builder.Build();
        app.UseAuthentication();

        #region HttpBasicIdentity_AuthenticationType
        app.MapGet("/", (ClaimsPrincipal user) => user.Identity?.AuthenticationType);
        // => "Identity.Application"
        #endregion

        await app.StartAsync(XunitCancellationToken);
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Authorization = new AuthenticationHeaderValue(HttpBasicAuthenticationDefaults.AuthenticationScheme, Convert.ToBase64String(Encoding.UTF8.GetBytes("myName:myPassword")));
        using var response = await client.SendAsync(request, XunitCancellationToken);
        Assert.Equal("Identity.Application", await response.Content.ReadAsStringAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task PlainTextPassword_IsAccepted()
    {
        await using var application = await TestApplication.CreateAsync("myName", "myPassword");
        await application.SendAndAssert("/", "myName", "myPassword", async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("myName", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Fact]
    public async Task CustomCredentialValidator_IsUsed()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.ValidateCredentials = (_, username, password) => ValidateCredentials("custom", "secret", username, password);
        });

        await application.SendAndAssert("/", "custom", "secret", response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AsynchronousCredentialValidator_IsAwaited(bool valid)
    {
        var result = await AuthenticateWithoutServerAsync(
            async (_, username, password) =>
            {
                await Task.Yield();
                return valid ? CreatePrincipal(username) : null;
            },
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("custom:secret")));

        Assert.Equal(valid, result.Succeeded);
        Assert.Equal(valid ? "custom" : null, result.Principal?.Identity?.Name);
        Assert.Equal(valid ? null : "Invalid username or password", result.Failure?.Message);
    }

    [Fact]
    public async Task CredentialValidatorThrowingSynchronously_FaultsTheAuthentication()
    {
        var calls = 0;
        await using var services = CreateServicesWithoutServer((_, _, _) =>
        {
            calls++;
            throw new InvalidOperationException("validator failure");
        });

        await using var scope = services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("custom:secret"));

        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => context.AuthenticateAsync(HttpBasicAuthenticationDefaults.AuthenticationScheme));
        var second = await Assert.ThrowsAsync<InvalidOperationException>(() => context.AuthenticateAsync(HttpBasicAuthenticationDefaults.AuthenticationScheme));

        Assert.Equal("validator failure", first.Message);
        Assert.Same(first, second);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task InvalidPassword_ReturnsUnauthorizedAndChallengeHeader()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.Realm = "My API";
            options.ValidateCredentials = (_, username, password) => ValidateCredentials("myName", "myPassword", username, password);
        });

        await application.SendAndAssert("/", "myName", "invalid", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Contains(response.Headers.WwwAuthenticate, value =>
                string.Equals(value.Scheme, HttpBasicAuthenticationDefaults.AuthenticationScheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(value.Parameter, "realm=\"My API\", charset=\"UTF-8\"", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task InvalidPassword_ReturnsUnauthorizedAndChallengeHeader_NoRealm()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.Realm = null;
            options.ValidateCredentials = (_, username, password) => ValidateCredentials("myName", "myPassword", username, password);
        });

        await application.SendAndAssert("/", "myName", "invalid", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Contains(response.Headers.WwwAuthenticate, value =>
                string.Equals(value.Scheme, HttpBasicAuthenticationDefaults.AuthenticationScheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(value.Parameter, "charset=\"UTF-8\"", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task CredentialPayloadAtLimit_IsAccepted()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.MaxCredentialLength = 4; // "a:b" => "YTpi"
            options.ValidateCredentials = (_, username, password) => ValidateCredentials("a", "b", username, password);
        });

        await application.SendAndAssert("/", "a", "b", async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("a", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Fact]
    public async Task CredentialPayloadAboveLimit_IsRejected()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.MaxCredentialLength = 4;
            options.ValidateCredentials = (_, _, _) => throw new InvalidOperationException("The validator must not run once the length limit is exceeded");
        });

        await application.SendAndAssert("/", "myName", "myPassword", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Fact]
    public async Task AspNetCoreIdentity_IsUsedToValidateCredentials_AndCreatePrincipal()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { });

        await application.SendAndAssert("/", "myName", "myPassword", async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("myName|user-id", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Fact]
    public async Task AspNetCoreIdentity_InvalidPassword_IsRejected()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { });

        await application.SendAndAssert("/", "myName", "invalid", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Fact]
    public async Task MalformedUtf8Credentials_AreRejected()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.ValidateCredentials = (_, username, password) => ValidateCredentials("victim", "\uFFFD\uFFFD\uFFFD", username, password);
        });

        byte[] credentials = [.. "victim:"u8, 0xFF, 0xFE, 0xC0];
        await application.SendRawAndAssert("/", credentials, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Fact]
    public async Task MissingAuthorizationHeader_IsChallenged()
    {
        await using var application = await TestApplication.CreateAsync("myName", "myPassword");
        await application.SendRawHeaderAndAssert("/", authorizationHeader: null, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Contains(response.Headers.WwwAuthenticate, value =>
                string.Equals(value.Scheme, HttpBasicAuthenticationDefaults.AuthenticationScheme, StringComparison.OrdinalIgnoreCase));
        });
    }

    [Theory]
    [InlineData("Bearer some-token")]
    [InlineData("Negotiate some-token")]
    [InlineData("not-a-valid-header-value")]
    public async Task NonBasicAuthorizationHeader_IsIgnoredAndChallenged(string authorizationHeader)
    {
        await using var application = await TestApplication.CreateAsync("myName", "myPassword");
        await application.SendRawHeaderAndAssert("/", authorizationHeader, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Theory]
    [InlineData("Basic")]
    [InlineData("Basic ")]
    [InlineData("Basic !!!not-base64!!!")]
    [InlineData("Basic YWJj=====")]
    public async Task MalformedCredentialPayload_IsRejected(string authorizationHeader)
    {
        await using var application = await TestApplication.CreateAsync("myName", "myPassword");
        await application.SendRawHeaderAndAssert("/", authorizationHeader, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Fact]
    public async Task CredentialsWithoutSeparator_AreRejected()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.ValidateCredentials = (_, _, _) => throw new InvalidOperationException("The validator must not run for malformed credentials");
        });

        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("no-separator-here"));
        await application.SendRawHeaderAndAssert("/", "Basic " + payload, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Fact]
    public async Task MalformedUtf8Credentials_DoNotCollideOnReplacementCharacter()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.ValidateCredentials = (_, username, password) => ValidateCredentials("victim", "\uFFFD\uFFFD\uFFFD", username, password);
        });

        byte[] credentials = [.. "victim:"u8, 0x80, 0x81, 0x82];
        await application.SendRawAndAssert("/", credentials, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Fact]
    public async Task NonAsciiUtf8Credentials_AreAccepted()
    {
        await using var application = await TestApplication.CreateAsync("\u00DCn\u00EFc\u00F8de", "p\u00E4ssw\u00F6rd");
        await application.SendAndAssert("/", "\u00DCn\u00EFc\u00F8de", "p\u00E4ssw\u00F6rd", async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("\u00DCn\u00EFc\u00F8de", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Theory]
    [InlineData("user\u0000", "pass")]
    [InlineData("user\t", "pass")]
    [InlineData("user\r", "pass")]
    [InlineData("user\n", "pass")]
    [InlineData("user\u001F", "pass")]
    [InlineData("user\u007F", "pass")]
    [InlineData("\u0001", "")]
    [InlineData("user", "pass\u0000")]
    [InlineData("user", "pass\t")]
    [InlineData("user", "pass\r")]
    [InlineData("user", "pass\n")]
    [InlineData("user", "pass\u001F")]
    [InlineData("user", "pass\u007F")]
    [InlineData("user", "pa:ss\r\n")]
    public async Task ControlCharactersInCredentials_AreRejectedBeforeTheCredentialValidator(string username, string password)
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.ValidateCredentials = (_, _, _) => throw new InvalidOperationException("The validator must not run for credentials containing control characters");
        });

        await application.SendAndAssert("/", username, password, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Theory]
    [InlineData(" user ", "~pass~")]
    [InlineData("user\u0080", "pass\u009F")]
    [InlineData("user\u0085", "pass\u2028")]
    [InlineData("\u00DCn\u00EFc\u00F8de", "\uD83D\uDD11")]
    public async Task NonControlCharactersInCredentials_ArePassedToTheCredentialValidator(string username, string password)
    {
        await using var application = await TestApplication.CreateAsync(username, password);
        await application.SendAndAssert("/", username, password, response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        });
    }

    [Fact]
    public async Task PasswordContainingColons_IsPassedToTheCredentialValidator()
    {
        await using var application = await TestApplication.CreateAsync("myName", ":pa:ss:");
        await application.SendAndAssert("/", "myName", ":pa:ss:", async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("myName", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Fact]
    public async Task LargeCredentials_UseThePooledBuffer()
    {
        var username = new string('u', 500);
        var password = new string('p', 500);
        await using var application = await TestApplication.CreateAsync(username, password);

        await application.SendAndAssert("/", username, password, async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(username, await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Fact]
    public async Task Challenge_PreservesChallengeWrittenByAnotherScheme()
    {
        await using var application = await TestApplication.CreateWithSecondSchemeAsync(options =>
        {
            options.Realm = "My API";
            options.ValidateCredentials = (_, username, password) => ValidateCredentials("myName", "myPassword", username, password);
        });

        await application.SendAndAssert("/", username: null, password: null, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var challenges = response.Headers.WwwAuthenticate.Select(value => $"{value.Scheme} {value.Parameter}").ToArray();
            Assert.Equal(["Bearer realm=\"api\"", "Basic realm=\"My API\", charset=\"UTF-8\""], challenges);
        });
    }

    [Theory]
    [InlineData("bad\r\nX-Injected: 1")]
    [InlineData("bad\ttab")]
    [InlineData("caf\u00E9")]
    [InlineData("nul\0")]
    public void Realm_RejectsCharactersThatCannotBeWrittenToAHeader(string realm)
    {
        var options = new HttpBasicAuthenticationOptions();
        var exception = Assert.Throws<ArgumentException>(() => options.Realm = realm);
        Assert.Equal("value", exception.ParamName);
    }

    [Fact]
    public async Task CustomAuthenticationSchemeName_StillReadsTheBasicHeader()
    {
        await using var application = await TestApplication.CreateAsync(
            options => options.ValidateCredentials = (_, username, password) => ValidateCredentials("myName", "myPassword", username, password),
            authenticationScheme: "MyBasicScheme");

        await application.SendAndAssert("/", "myName", "myPassword", async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("myName", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void MaxCredentialLength_RejectsNonPositiveValues(int value)
    {
        var options = new HttpBasicAuthenticationOptions();
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxCredentialLength = value);
        Assert.Equal("value", exception.ParamName);
    }

    [Fact]
    public void Realm_AcceptsNullAndPrintableAscii()
    {
        var options = new HttpBasicAuthenticationOptions
        {
            Realm = null,
        };
        Assert.Null(options.Realm);

        options.Realm = "we\"ird\\realm";
        Assert.Equal("we\"ird\\realm", options.Realm);
    }

    [Fact]
    public async Task Challenge_EscapesQuotesAndBackslashesInRealm()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.Realm = "we\"ird\\realm";
            options.ValidateCredentials = (_, username, password) => ValidateCredentials("myName", "myPassword", username, password);
        });

        await application.SendAndAssert("/", username: null, password: null, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Contains(response.Headers.WwwAuthenticate, value =>
                string.Equals(value.Scheme, HttpBasicAuthenticationDefaults.AuthenticationScheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(value.Parameter, "realm=\"we\\\"ird\\\\realm\", charset=\"UTF-8\"", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task EmptyUsername_IsPassedToTheCredentialValidator()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.ValidateCredentials = (_, username, password) => ValidateCredentials("", "api-token", username, password);
        });

        await application.SendAndAssert("/", "", "api-token", response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        });
    }

    [Fact]
    public async Task EmptyUsernameAndPassword_IsPassedToTheCredentialValidator()
    {
        string? observedUsername = null;
        string? observedPassword = null;
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.ValidateCredentials = (_, username, password) =>
            {
                observedUsername = username;
                observedPassword = password;
                return ValueTask.FromResult<ClaimsPrincipal?>(null);
            };
        });

        await application.SendAndAssert("/", "", "", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });

        Assert.Equal("", observedUsername);
        Assert.Equal("", observedPassword);
    }

    [Fact]
    public async Task CredentialsWithoutSeparator_AreStillRejected()
    {
        await using var application = await TestApplication.CreateAsync(options =>
        {
            options.ValidateCredentials = (_, _, _) => throw new InvalidOperationException("The validator must not run for malformed credentials");
        });

        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("no-separator-here"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.TryAddWithoutValidation("Authorization", "Basic " + payload);
        using var response = await application.Client.SendAsync(request, XunitCancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void MaxCredentialLength_DefaultsToTheDocumentedValue()
    {
        var options = new HttpBasicAuthenticationOptions();
        Assert.Equal(HttpBasicAuthenticationOptions.DefaultMaxCredentialLength, options.MaxCredentialLength);
    }

    [Fact]
    public void AllowTwoFactorEnabledAccounts_IsDisabledByDefault()
    {
        var options = new HttpBasicAuthenticationOptions();
        Assert.False(options.AllowTwoFactorEnabledAccounts);
    }

    [Fact]
    public async Task AspNetCoreIdentity_LockoutOnFailure_RecordsFailedAttempts()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.LockoutEnabled = true;
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { }, lockoutOnFailure: true);

        await application.SendAndAssert("/", "myName", "invalid", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });

        Assert.Equal(1, user.AccessFailedCount);
    }

    [Fact]
    public async Task AspNetCoreIdentity_WithoutLockoutOnFailure_DoesNotRecordFailedAttempts()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.LockoutEnabled = true;
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { }, lockoutOnFailure: false);

        await application.SendAndAssert("/", "myName", "invalid", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });

        Assert.Equal(0, user.AccessFailedCount);
    }

    [Fact]
    public async Task AspNetCoreIdentity_CustomSchemeWithoutLockoutArgument()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        await using var application = await TestApplication.CreateWithIdentityAsync([user], options => options.Realm = "My API", authenticationScheme: "MyBasicScheme");

        await application.SendAndAssert("/", "myName", "myPassword", async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("myName|user-id", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Fact]
    public async Task AspNetCoreIdentity_CredentialValidatorSetInCallback_FailsAtStartup()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => TestApplication.CreateWithIdentityAsync([user], options =>
        {
            options.ValidateCredentials = (_, _, _) => ValueTask.FromResult<ClaimsPrincipal?>(null);
        }));

        Assert.Equal(HttpBasicAuthenticationDefaults.AuthenticationScheme, exception.OptionsName);
        Assert.Contains(nameof(HttpBasicAuthenticationOptions.ValidateCredentials), exception.Message);
    }

    [Fact]
    public async Task AspNetCoreIdentity_CredentialValidatorReplacedByLaterConfiguration_FailsAtStartup()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => TestApplication.CreateWithIdentityAsync([user], _ => { }, configureServices: services =>
        {
            services.PostConfigure<HttpBasicAuthenticationOptions>(HttpBasicAuthenticationDefaults.AuthenticationScheme, options =>
            {
                options.ValidateCredentials = (_, username, _) => ValueTask.FromResult<ClaimsPrincipal?>(CreatePrincipal(username));
            });
        }));

        Assert.Equal(HttpBasicAuthenticationDefaults.AuthenticationScheme, exception.OptionsName);
    }

    [Fact]
    public void AspNetCoreIdentity_CredentialValidatorSetInCallback_FailsWhenOptionsAreResolvedWithoutHost()
    {
        var services = new ServiceCollection();
        services.AddAuthentication()
                .AddHttpBasicIdentity<IdentityUser>("IdentityScheme", options => options.ValidateCredentials = (_, _, _) => ValueTask.FromResult<ClaimsPrincipal?>(null));
        using var serviceProvider = services.BuildServiceProvider();

        var optionsMonitor = serviceProvider.GetRequiredService<IOptionsMonitor<HttpBasicAuthenticationOptions>>();
        var exception = Assert.Throws<OptionsValidationException>(() => optionsMonitor.Get("IdentityScheme"));
        Assert.Equal("IdentityScheme", exception.OptionsName);
    }

    [Fact]
    public void AspNetCoreIdentity_ValidationDoesNotApplyToOtherSchemes()
    {
        HttpBasicCredentialValidator customValidator = (_, _, _) => ValueTask.FromResult<ClaimsPrincipal?>(null);
        var services = new ServiceCollection();
        services.AddAuthentication()
                .AddHttpBasicIdentity<IdentityUser>("IdentityScheme", options => options.Realm = "Identity")
                .AddHttpBasic("CustomScheme", options => options.ValidateCredentials = customValidator);
        using var serviceProvider = services.BuildServiceProvider();

        var optionsMonitor = serviceProvider.GetRequiredService<IOptionsMonitor<HttpBasicAuthenticationOptions>>();
        Assert.Equal("Identity", optionsMonitor.Get("IdentityScheme").Realm);
        Assert.Same(customValidator, optionsMonitor.Get("CustomScheme").ValidateCredentials);
    }

    [Fact]
    public async Task AspNetCoreIdentity_TwoFactorEnabled_PasswordAloneIsRejected()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.TwoFactorEnabled = true;
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { });

        await application.SendAndAssert("/", "myName", "myPassword", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Fact]
    public async Task AspNetCoreIdentity_TwoFactorEnabled_PasswordAloneIsRejected_WithLockoutOnFailure()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.TwoFactorEnabled = true;
        user.LockoutEnabled = true;
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { }, lockoutOnFailure: true);

        await application.SendAndAssert("/", "myName", "myPassword", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });

        // The password was right, so the rejection must not count towards locking the account out.
        Assert.Equal(0, user.AccessFailedCount);
    }

    [Fact]
    public async Task AspNetCoreIdentity_TwoFactorEnabled_IsAcceptedWhenAllowed()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.TwoFactorEnabled = true;
        await using var application = await TestApplication.CreateWithIdentityAsync([user], options => options.AllowTwoFactorEnabledAccounts = true);

        await application.SendAndAssert("/", "myName", "myPassword", async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("myName|user-id", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Fact]
    public async Task AspNetCoreIdentity_TwoFactorEnabled_IsAcceptedWhenAllowedByALaterConfigureCall()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.TwoFactorEnabled = true;
        await using var application = await TestApplication.CreateWithIdentityAsync(
            [user],
            _ => { },
            configureServices: services => services.Configure<HttpBasicAuthenticationOptions>(HttpBasicAuthenticationDefaults.AuthenticationScheme, options => options.AllowTwoFactorEnabledAccounts = true));

        await application.SendAndAssert("/", "myName", "myPassword", response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        });
    }

    [Fact]
    public async Task AspNetCoreIdentity_TwoFactorEnabled_WrongPasswordIsRejectedWhenAllowed()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.TwoFactorEnabled = true;
        await using var application = await TestApplication.CreateWithIdentityAsync([user], options => options.AllowTwoFactorEnabledAccounts = true);

        await application.SendAndAssert("/", "myName", "invalid", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Fact]
    public async Task AspNetCoreIdentity_TwoFactorEnabledWithoutAvailableProvider_IsAccepted()
    {
        // Identity's own sign-in does not ask for a second factor when no provider can produce one, so neither does Basic.
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.TwoFactorEnabled = true;
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { }, twoFactorProviderAvailable: false);

        await application.SendAndAssert("/", "myName", "myPassword", async response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("myName|user-id", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        });
    }

    [Fact]
    public async Task AspNetCoreIdentity_LockedOutAccount_IsRejected()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.UtcNow.AddHours(1);
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { });

        await application.SendAndAssert("/", "myName", "myPassword", response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.OK)]
    public async Task AspNetCoreIdentity_RequireConfirmedAccount_IsEnforced(bool emailConfirmed, HttpStatusCode expectedStatusCode)
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.Email = "user@example.com";
        user.EmailConfirmed = emailConfirmed;
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { }, configureIdentity: options => options.SignIn.RequireConfirmedAccount = true);

        await application.SendAndAssert("/", "myName", "myPassword", response =>
        {
            Assert.Equal(expectedStatusCode, response.StatusCode);
        });
    }

    [Fact]
    public async Task AspNetCoreIdentity_UnknownUser_HashesThePassword()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");

        var passwordHasher = await SendRejectedIdentityRequestAsync(user, "unknown", "myPassword");

        Assert.Equal(1, passwordHasher.HashCount);
        Assert.Equal(0, passwordHasher.VerifyCount);
    }

    [Fact]
    public async Task AspNetCoreIdentity_UnknownUser_HasherErrorIsNotReported()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");

        var passwordHasher = await SendRejectedIdentityRequestAsync(user, "unknown", "myPassword", passwordHasher: new CountingPasswordHasher { RequireUser = true });

        Assert.Equal(1, passwordHasher.HashCount);
    }

    [Fact]
    public async Task AspNetCoreIdentity_WrongPassword_VerifiesThePasswordOnce()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");

        var passwordHasher = await SendRejectedIdentityRequestAsync(user, "myName", "invalid");

        Assert.Equal(0, passwordHasher.HashCount);
        Assert.Equal(1, passwordHasher.VerifyCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AspNetCoreIdentity_LockedOutAccount_HashesThePassword(bool lockoutOnFailure)
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.UtcNow.AddHours(1);

        var passwordHasher = await SendRejectedIdentityRequestAsync(user, "myName", "invalid", lockoutOnFailure);

        Assert.Equal(1, passwordHasher.HashCount);
        Assert.Equal(0, passwordHasher.VerifyCount);
    }

    [Fact]
    public async Task AspNetCoreIdentity_AttemptThatLocksTheAccount_VerifiesThePasswordOnce()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.LockoutEnabled = true;
        user.AccessFailedCount = 4;

        var passwordHasher = await SendRejectedIdentityRequestAsync(user, "myName", "invalid", lockoutOnFailure: true, configureIdentity: options => options.Lockout.MaxFailedAccessAttempts = 5);

        Assert.NotNull(user.LockoutEnd);
        Assert.Equal(0, passwordHasher.HashCount);
        Assert.Equal(1, passwordHasher.VerifyCount);
    }

    [Fact]
    public async Task AspNetCoreIdentity_AccountNotAllowedToSignIn_HashesThePassword()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.Email = "user@example.com";
        user.EmailConfirmed = false;

        var passwordHasher = await SendRejectedIdentityRequestAsync(user, "myName", "myPassword", configureIdentity: options => options.SignIn.RequireConfirmedAccount = true);

        Assert.Equal(1, passwordHasher.HashCount);
        Assert.Equal(0, passwordHasher.VerifyCount);
    }

    [Fact]
    public async Task AspNetCoreIdentity_AccountWithoutPassword_HashesThePassword()
    {
        var user = CreateIdentityUser(id: "user-id", username: "myName", password: "myPassword");
        user.PasswordHash = null;

        var passwordHasher = await SendRejectedIdentityRequestAsync(user, "myName", "myPassword");

        Assert.Equal(1, passwordHasher.HashCount);
        Assert.Equal(0, passwordHasher.VerifyCount);
    }

    [Fact]
    public void DecodeCredentials_ClearsPooledBuffers_WhenDecodingSucceeds()
    {
        var username = new string('u', 300);
        var encodedCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":synthetic-pool-secret"));
        var bytePool = new RecordingArrayPool<byte>();
        var charPool = new RecordingArrayPool<char>();

        var result = HttpBasicAuthenticationHandler.DecodeCredentials(encodedCredentials, bytePool, charPool, out var decodedUsername, out var decodedPassword);

        Assert.Equal(HttpBasicAuthenticationHandler.CredentialsDecodeResult.Success, result);
        Assert.Equal(username, decodedUsername);
        Assert.Equal("synthetic-pool-secret", decodedPassword);
        bytePool.AssertAllArraysReturnedCleared();
        charPool.AssertAllArraysReturnedCleared();
    }

    [Fact]
    public void DecodeCredentials_ClearsPooledBuffers_WhenBase64IsMalformedAfterADecodedPrefix()
    {
        var encodedCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('u', 300) + ":synthetic-pool-secret")) + "*AAA";
        var bytePool = new RecordingArrayPool<byte>();
        var charPool = new RecordingArrayPool<char>();

        var result = HttpBasicAuthenticationHandler.DecodeCredentials(encodedCredentials, bytePool, charPool, out var username, out var password);

        Assert.Equal(HttpBasicAuthenticationHandler.CredentialsDecodeResult.InvalidBase64, result);
        Assert.Equal("", username);
        Assert.Equal("", password);
        bytePool.AssertAllArraysReturnedCleared();
        Assert.Empty(charPool.Rented);
    }

    [Fact]
    public void DecodeCredentials_ClearsPooledBuffers_WhenUtf8IsInvalid()
    {
        byte[] plaintext = [.. Encoding.UTF8.GetBytes(new string('u', 300) + ":synthetic-pool-secret"), 0xFF];
        var encodedCredentials = Convert.ToBase64String(plaintext);
        var bytePool = new RecordingArrayPool<byte>();
        var charPool = new RecordingArrayPool<char>();

        var result = HttpBasicAuthenticationHandler.DecodeCredentials(encodedCredentials, bytePool, charPool, out var username, out var password);

        Assert.Equal(HttpBasicAuthenticationHandler.CredentialsDecodeResult.InvalidEncoding, result);
        Assert.Equal("", username);
        Assert.Equal("", password);
        bytePool.AssertAllArraysReturnedCleared();
        charPool.AssertAllArraysReturnedCleared();
    }

    [Theory]
    [InlineData("Basic dXNlcjpwYXNz")]
    [InlineData("basic dXNlcjpwYXNz")]
    [InlineData("BASIC dXNlcjpwYXNz")]
    [InlineData("Basic   dXNlcjpwYXNz")]
    [InlineData("Basic\tdXNlcjpwYXNz")]
    [InlineData("Basic \t dXNlcjpwYXNz")]
    [InlineData("Basic dXNlcjpwYXNz==")]
    [InlineData("Basic ====")]
    [InlineData("Basic +/+/")]
    [InlineData("Basic a")]
    [InlineData("Basic")]
    [InlineData("Basic ")]
    [InlineData("Basic \t")]
    [InlineData("Basic dXNlcjpwYXNz ")]
    [InlineData("Basic dXNlcjpwYXNz\t")]
    [InlineData(" Basic dXNlcjpwYXNz")]
    [InlineData("\tBasic dXNlcjpwYXNz")]
    [InlineData(",Basic dXNlcjpwYXNz")]
    [InlineData("Basic dXNlcjpwYXNz, Bearer token")]
    [InlineData("Basic dXNlcjpwYXNz,")]
    [InlineData("Basic dXNl cjpwYXNz")]
    [InlineData("Basic \"dXNlcjpwYXNz\"")]
    [InlineData("Basic \"dXNlcjpw")]
    [InlineData("Basic a=b, c=d")]
    [InlineData("Basic\r\n dXNlcjpwYXNz")]
    [InlineData("Basic\r\ndXNlcjpwYXNz")]
    [InlineData("Basic\u00A0dXNlcjpwYXNz")]
    [InlineData("Basic dXNlcjpwYXNz\u00E9")]
    [InlineData("Basic dXNl-cjpw_YXNz")]
    [InlineData("BasicdXNlcjpwYXNz")]
    [InlineData("Basic!dXNlcjpwYXNz")]
    [InlineData("Basic, dXNlcjpwYXNz")]
    [InlineData("Bas\u0131c dXNlcjpwYXNz")]
    [InlineData("BAS\u0130C dXNlcjpwYXNz")]
    [InlineData("Basi dXNlcjpwYXNz")]
    [InlineData("Basics dXNlcjpwYXNz")]
    [InlineData("Bas")]
    [InlineData("Bearer dXNlcjpwYXNz")]
    [InlineData("Negotiate dXNlcjpwYXNz")]
    [InlineData("not-a-valid-header-value")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1Basic dXNlcjpwYXNz")]
    [InlineData("!Basic dXNlcjpwYXNz")]
    public void ParseAuthorizationHeader_MatchesAuthenticationHeaderValue(string authorizationHeader)
    {
        AssertParseAuthorizationHeaderMatchesAuthenticationHeaderValue(new StringValues(authorizationHeader));
    }

    [Theory]
    [InlineData("Basic dXNlcjpwYXNz", "Basic YWJj")]
    [InlineData("Basic dXNlcjpwYXNz", "")]
    [InlineData("Bearer token", "Basic YWJj")]
    [InlineData("", "Basic YWJj")]
    public void ParseAuthorizationHeader_MatchesAuthenticationHeaderValue_MultipleValues(string first, string second)
    {
        AssertParseAuthorizationHeaderMatchesAuthenticationHeaderValue(new StringValues([first, second]));
        AssertParseAuthorizationHeaderMatchesAuthenticationHeaderValue(new StringValues([first]));
        AssertParseAuthorizationHeaderMatchesAuthenticationHeaderValue(StringValues.Empty);
    }

    // The behavior before the fast path: every header was parsed with AuthenticationHeaderValue.
    private static void AssertParseAuthorizationHeaderMatchesAuthenticationHeaderValue(StringValues authorizationHeaderValues)
    {
        var expectedResult = HttpBasicAuthenticationHandler.AuthorizationHeaderParseResult.NotBasic;
        var expectedCredentials = "";
        if (AuthenticationHeaderValue.TryParse(authorizationHeaderValues, out var headerValue) && string.Equals(headerValue.Scheme, HttpBasicAuthenticationDefaults.AuthenticationScheme, StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(headerValue.Parameter))
            {
                expectedResult = HttpBasicAuthenticationHandler.AuthorizationHeaderParseResult.MissingCredentials;
            }
            else
            {
                expectedResult = HttpBasicAuthenticationHandler.AuthorizationHeaderParseResult.Basic;
                expectedCredentials = headerValue.Parameter;
            }
        }

        var result = HttpBasicAuthenticationHandler.ParseAuthorizationHeader(authorizationHeaderValues, out var encodedCredentials);

        Assert.Equal(expectedResult, result);
        Assert.Equal(expectedCredentials, encodedCredentials.ToString());
    }

    private static ServiceProvider CreateServicesWithoutServer(HttpBasicCredentialValidator validator)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication().AddHttpBasic(options => options.ValidateCredentials = validator);
        return services.BuildServiceProvider();
    }

    private static async Task<AuthenticateResult> AuthenticateWithoutServerAsync(HttpBasicCredentialValidator validator, string authorizationHeader)
    {
        await using var services = CreateServicesWithoutServer(validator);
        await using var scope = services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = authorizationHeader;
        return await context.AuthenticateAsync(HttpBasicAuthenticationDefaults.AuthenticationScheme);
    }

    // Rejected requests must all cost one password hashing operation, so the response time does not tell why they failed.
    private static async Task<CountingPasswordHasher> SendRejectedIdentityRequestAsync(IdentityUser user, string username, string password, bool lockoutOnFailure = false, Action<IdentityOptions>? configureIdentity = null, CountingPasswordHasher? passwordHasher = null)
    {
        passwordHasher ??= new CountingPasswordHasher();
        await using var application = await TestApplication.CreateWithIdentityAsync([user], _ => { }, lockoutOnFailure, configureIdentity: configureIdentity, configureServices: services => services.AddSingleton<IPasswordHasher<IdentityUser>>(passwordHasher));

        await application.SendAndAssert("/", username, password, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        });

        return passwordHasher;
    }

    private static IdentityUser CreateIdentityUser(string id, string username, string password)
    {
        var user = new IdentityUser
        {
            Id = id,
            UserName = username,
            NormalizedUserName = username.ToUpperInvariant(),
        };

        var passwordHasher = new PasswordHasher<IdentityUser>();
        user.PasswordHash = passwordHasher.HashPassword(user, password);
        return user;
    }

    private static ValueTask<ClaimsPrincipal?> ValidateCredentials(string expectedUsername, string expectedPassword, string username, string password)
    {
        if ((username, password) != (expectedUsername, expectedPassword))
            return ValueTask.FromResult<ClaimsPrincipal?>(null);

        return ValueTask.FromResult<ClaimsPrincipal?>(CreatePrincipal(username));
    }

    private static ClaimsPrincipal CreatePrincipal(string username)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.Name, username),
            new Claim(ClaimTypes.NameIdentifier, username),
        };

        var identity = new ClaimsIdentity(claims, authenticationType: HttpBasicAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    // Hands out fresh zeroed arrays, so anything non-default left in a returned array was written by the caller.
    private sealed class RecordingArrayPool<T> : ArrayPool<T>
    {
        public List<T[]> Rented { get; } = [];

        public List<T[]> Returned { get; } = [];

        public override T[] Rent(int minimumLength)
        {
            var array = new T[minimumLength];
            Rented.Add(array);
            return array;
        }

        public override void Return(T[] array, bool clearArray = false)
        {
            if (clearArray)
            {
                Array.Clear(array);
            }

            Returned.Add(array);
        }

        public void AssertAllArraysReturnedCleared()
        {
            Assert.NotEmpty(Rented);
            Assert.HasCount(Rented.Count, Returned);
            Assert.All(Returned, (array, index) =>
            {
                Assert.Same(Rented[index], array);
                Assert.All(array, item => Assert.Equal(default, item));
            });
        }
    }

    private sealed class FakeBearerAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public FakeBearerAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers[HeaderNames.WWWAuthenticate] = StringValues.Concat(Response.Headers[HeaderNames.WWWAuthenticate], "Bearer realm=\"api\"");
            return Task.CompletedTask;
        }
    }

    private sealed class TestApplication : IAsyncDisposable
    {
        private TestApplication(WebApplication app, HttpClient client)
        {
            App = app;
            Client = client;
        }

        public WebApplication App { get; }

        public HttpClient Client { get; }

        public static async Task<TestApplication> CreateAsync(string username, string password)
        {
            return await CreateAsync(options => options.ValidateCredentials = (_, u, p) => ValidateCredentials(username, password, u, p));
        }

        public static async Task<TestApplication> CreateAsync(Action<HttpBasicAuthenticationOptions> configureOptions, string authenticationScheme = HttpBasicAuthenticationDefaults.AuthenticationScheme)
        {
            ArgumentNullException.ThrowIfNull(configureOptions);

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication(authenticationScheme)
                            .AddHttpBasic(authenticationScheme, configureOptions);
            builder.Services.AddAuthorization();

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapGet("/", (ClaimsPrincipal user) => user.Identity?.Name ?? "anonymous")
                .RequireAuthorization();
            await app.StartAsync(XunitCancellationToken);

            var client = app.GetTestClient();
            return new TestApplication(app, client);
        }

        public static async Task<TestApplication> CreateWithIdentityAsync(IReadOnlyCollection<IdentityUser> users, Action<HttpBasicAuthenticationOptions> configureOptions, bool lockoutOnFailure = false, string? authenticationScheme = null, Action<IdentityOptions>? configureIdentity = null, bool twoFactorProviderAvailable = true, Action<IServiceCollection>? configureServices = null)
        {
            ArgumentNullException.ThrowIfNull(users);
            ArgumentNullException.ThrowIfNull(configureOptions);

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton(sp => new InMemoryIdentityUserStore(users));
            builder.Services.AddSingleton<IUserStore<IdentityUser>>(sp => sp.GetRequiredService<InMemoryIdentityUserStore>());
            var identityBuilder = builder.Services.AddIdentityCore<IdentityUser>(configureIdentity ?? (_ => { }))
                                                  .AddSignInManager();
            if (twoFactorProviderAvailable)
            {
                identityBuilder.AddTokenProvider<UnusableTwoFactorTokenProvider>("Test");
            }

            var authenticationBuilder = builder.Services.AddAuthentication(authenticationScheme ?? HttpBasicAuthenticationDefaults.AuthenticationScheme);
            if (authenticationScheme is null)
            {
                authenticationBuilder.AddHttpBasicIdentity<IdentityUser>(configureOptions, lockoutOnFailure);
            }
            else if (lockoutOnFailure)
            {
                authenticationBuilder.AddHttpBasicIdentity<IdentityUser>(authenticationScheme, configureOptions, lockoutOnFailure);
            }
            else
            {
                authenticationBuilder.AddHttpBasicIdentity<IdentityUser>(authenticationScheme, configureOptions);
            }

            configureServices?.Invoke(builder.Services);
            builder.Services.AddAuthorization();

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapGet("/", (ClaimsPrincipal user) => $"{user.Identity?.Name}|{user.FindFirstValue(ClaimTypes.NameIdentifier)}")
                .RequireAuthorization();

            try
            {
                await app.StartAsync(XunitCancellationToken);
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }

            var client = app.GetTestClient();
            return new TestApplication(app, client);
        }

        public static async Task<TestApplication> CreateWithSecondSchemeAsync(Action<HttpBasicAuthenticationOptions> configureOptions)
        {
            ArgumentNullException.ThrowIfNull(configureOptions);

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication("Bearer")
                            .AddScheme<AuthenticationSchemeOptions, FakeBearerAuthenticationHandler>("Bearer", displayName: null, _ => { })
                            .AddHttpBasic(HttpBasicAuthenticationDefaults.AuthenticationScheme, configureOptions);
            builder.Services.AddAuthorization(options =>
            {
                options.DefaultPolicy = new AuthorizationPolicyBuilder("Bearer", HttpBasicAuthenticationDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser()
                    .Build();
            });

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapGet("/", (ClaimsPrincipal user) => user.Identity?.Name ?? "anonymous")
                .RequireAuthorization();
            await app.StartAsync(XunitCancellationToken);

            var client = app.GetTestClient();
            return new TestApplication(app, client);
        }

        public Task SendAndAssert(string url, Func<HttpResponseMessage, Task> assert)
        {
            return SendAndAssert(url, null, null, assert);
        }

        public async Task SendAndAssert(string url, string? username, string? password, Func<HttpResponseMessage, Task> assert)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (username is not null && password is not null)
            {
                request.Headers.Authorization = CreateAuthorizationHeader(username, password);
            }

            using var response = await Client.SendAsync(request);
            await assert(response);
        }

        public async Task SendAndAssert(string url, string? username, string? password, Action<HttpResponseMessage> assert)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (username is not null && password is not null)
            {
                request.Headers.Authorization = CreateAuthorizationHeader(username, password);
            }

            using var response = await Client.SendAsync(request);
            assert(response);
        }

        public async Task SendRawAndAssert(string url, byte[] credentials, Action<HttpResponseMessage> assert)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Authorization", HttpBasicAuthenticationDefaults.AuthenticationScheme + " " + Convert.ToBase64String(credentials));

            using var response = await Client.SendAsync(request);
            assert(response);
        }

        public async Task SendRawHeaderAndAssert(string url, string? authorizationHeader, Action<HttpResponseMessage> assert)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (authorizationHeader is not null)
            {
                request.Headers.TryAddWithoutValidation("Authorization", authorizationHeader);
            }

            using var response = await Client.SendAsync(request);
            assert(response);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }

        private static AuthenticationHeaderValue CreateAuthorizationHeader(string username, string password)
        {
            var value = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            return new AuthenticationHeaderValue(HttpBasicAuthenticationDefaults.AuthenticationScheme, value);
        }
    }

    // Counts the hashing operations of the default hasher. With RequireUser, it rejects a missing user, as a hasher that reads the user would.
    private sealed class CountingPasswordHasher : IPasswordHasher<IdentityUser>
    {
        private readonly PasswordHasher<IdentityUser> _passwordHasher = new();
        private int _hashCount;
        private int _verifyCount;

        public bool RequireUser { get; init; }

        public int HashCount => Volatile.Read(ref _hashCount);

        public int VerifyCount => Volatile.Read(ref _verifyCount);

        public string HashPassword(IdentityUser user, string password)
        {
            Interlocked.Increment(ref _hashCount);
            if (RequireUser)
            {
                ArgumentNullException.ThrowIfNull(user);
            }

            return _passwordHasher.HashPassword(user, password);
        }

        public PasswordVerificationResult VerifyHashedPassword(IdentityUser user, string hashedPassword, string providedPassword)
        {
            Interlocked.Increment(ref _verifyCount);
            if (RequireUser)
            {
                ArgumentNullException.ThrowIfNull(user);
            }

            return _passwordHasher.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    // Reports itself available for every user so Identity considers the second factor required, but never accepts a token.
    private sealed class UnusableTwoFactorTokenProvider : IUserTwoFactorTokenProvider<IdentityUser>
    {
        public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<IdentityUser> manager, IdentityUser user)
        {
            return Task.FromResult(true);
        }

        public Task<string> GenerateAsync(string purpose, UserManager<IdentityUser> manager, IdentityUser user)
        {
            throw new InvalidOperationException("No two-factor token is ever issued in these tests");
        }

        public Task<bool> ValidateAsync(string purpose, string token, UserManager<IdentityUser> manager, IdentityUser user)
        {
            return Task.FromResult(false);
        }
    }

#nullable enable
    private sealed class InMemoryIdentityUserStore : IUserPasswordStore<IdentityUser>, IUserLockoutStore<IdentityUser>, IUserTwoFactorStore<IdentityUser>, IUserEmailStore<IdentityUser>
    {
        private readonly List<IdentityUser> _users;

        public InMemoryIdentityUserStore(IReadOnlyCollection<IdentityUser> users)
        {
            _users = [.. users];
        }

        public Task<IdentityResult> CreateAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _users.Add(user);
            return Task.FromResult(IdentityResult.Success);
        }

        public Task<IdentityResult> DeleteAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _users.Remove(user);
            return Task.FromResult(IdentityResult.Success);
        }

        public void Dispose()
        {
        }

        public Task<IdentityUser?> FindByIdAsync(string userId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var user = _users.FirstOrDefault(x => string.Equals(x.Id, userId, StringComparison.Ordinal));
            return Task.FromResult(user);
        }

        public Task<IdentityUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var user = _users.FirstOrDefault(x => string.Equals(x.NormalizedUserName, normalizedUserName, StringComparison.Ordinal));
            return Task.FromResult(user);
        }

        public Task<string?> GetNormalizedUserNameAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.NormalizedUserName);
        }

        public Task<string?> GetPasswordHashAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.PasswordHash);
        }

        public Task<string> GetUserIdAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.Id);
        }

        public Task<string?> GetUserNameAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.UserName);
        }

        public Task<bool> HasPasswordAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.PasswordHash is not null);
        }

        public Task SetNormalizedUserNameAsync(IdentityUser user, string? normalizedName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.NormalizedUserName = normalizedName;
            return Task.CompletedTask;
        }

        public Task SetPasswordHashAsync(IdentityUser user, string? passwordHash, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.PasswordHash = passwordHash;
            return Task.CompletedTask;
        }

        public Task SetUserNameAsync(IdentityUser user, string? userName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.UserName = userName;
            return Task.CompletedTask;
        }

        public Task<int> GetAccessFailedCountAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.AccessFailedCount);
        }

        public Task<bool> GetLockoutEnabledAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.LockoutEnabled);
        }

        public Task<DateTimeOffset?> GetLockoutEndDateAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.LockoutEnd);
        }

        public Task<int> IncrementAccessFailedCountAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(++user.AccessFailedCount);
        }

        public Task ResetAccessFailedCountAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.AccessFailedCount = 0;
            return Task.CompletedTask;
        }

        public Task SetLockoutEnabledAsync(IdentityUser user, bool enabled, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.LockoutEnabled = enabled;
            return Task.CompletedTask;
        }

        public Task SetLockoutEndDateAsync(IdentityUser user, DateTimeOffset? lockoutEnd, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.LockoutEnd = lockoutEnd;
            return Task.CompletedTask;
        }

        public Task<IdentityResult> UpdateAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(IdentityResult.Success);
        }

        public Task<bool> GetTwoFactorEnabledAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.TwoFactorEnabled);
        }

        public Task SetTwoFactorEnabledAsync(IdentityUser user, bool enabled, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.TwoFactorEnabled = enabled;
            return Task.CompletedTask;
        }

        public Task<IdentityUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var user = _users.FirstOrDefault(x => string.Equals(x.NormalizedEmail, normalizedEmail, StringComparison.Ordinal));
            return Task.FromResult(user);
        }

        public Task<string?> GetEmailAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.Email);
        }

        public Task<bool> GetEmailConfirmedAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.EmailConfirmed);
        }

        public Task<string?> GetNormalizedEmailAsync(IdentityUser user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(user.NormalizedEmail);
        }

        public Task SetEmailAsync(IdentityUser user, string? email, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.Email = email;
            return Task.CompletedTask;
        }

        public Task SetEmailConfirmedAsync(IdentityUser user, bool confirmed, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.EmailConfirmed = confirmed;
            return Task.CompletedTask;
        }

        public Task SetNormalizedEmailAsync(IdentityUser user, string? normalizedEmail, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            user.NormalizedEmail = normalizedEmail;
            return Task.CompletedTask;
        }
    }
}
