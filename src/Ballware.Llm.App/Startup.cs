using System.Globalization;
using Ballware.Llm.App.Auth;
using Ballware.Llm.App.Chat;
using Ballware.Llm.App.Components;
using Ballware.Llm.Hosting;
using Ballware.Shared.Web.Oidc;
using Ballware.Shared.Web.Oidc.Configuration;
using Ballware.Shared.Web.Session;
using Ballware.Shared.Web.Session.Configuration;
using DevExpress.AIIntegration;
using DevExpress.AIIntegration.Chat;
using DevExpress.Blazor;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Serilog;

namespace Ballware.Llm.App;

public class Startup(IWebHostEnvironment environment, ConfigurationManager configuration, IServiceCollection services)
{
    private IWebHostEnvironment Environment { get; } = environment;
    private ConfigurationManager Configuration { get; } = configuration;
    private IServiceCollection Services { get; } = services;

    private string FrameAncestorsPolicy { get; } = ResolveFrameAncestorsPolicy(configuration);

    private static string ResolveFrameAncestorsPolicy(ConfigurationManager configuration)
    {
        var configured = configuration["ContentSecurity:FrameAncestors"];

        if (string.IsNullOrWhiteSpace(configured))
        {
            return "'self'";
        }

        return NormalizeFrameAncestorsPolicy(configured.Trim());
    }

    private static string NormalizeFrameAncestorsPolicy(string policy)
    {
        if (string.Equals(policy, "self", StringComparison.OrdinalIgnoreCase))
        {
            return "'self'";
        }

        if (string.Equals(policy, "none", StringComparison.OrdinalIgnoreCase))
        {
            return "'none'";
        }

        if (policy.StartsWith("self ", StringComparison.OrdinalIgnoreCase))
        {
            return "'self' " + policy.Substring(5);
        }

        return policy;
    }

    private bool FramingFromForeignOriginsAllowed =>
        !string.Equals(FrameAncestorsPolicy, "'self'", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(FrameAncestorsPolicy, "'none'", StringComparison.OrdinalIgnoreCase);

    private string[] PrivateNetworkAllowedOrigins { get; } = ResolvePrivateNetworkAllowedOrigins(configuration);

    private static string[] ResolvePrivateNetworkAllowedOrigins(ConfigurationManager configuration)
    {
        var configured = configuration.GetSection("ContentSecurity:PrivateNetworkAllowedOrigins").Get<string[]>();

        return configured is { Length: > 0 } ? configured : [];
    }

    /// <summary>
    /// Answers Chrome's Private Network Access preflight (OPTIONS with
    /// <c>Access-Control-Request-Private-Network: true</c>) so that browsers allow
    /// public→local requests, e.g. the OIDC callback from the identity provider's
    /// login document back to a locally running instance of this app.
    /// </summary>
    private async Task HandlePrivateNetworkPreflight(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.ToString();

        context.Response.Headers.Vary = "Origin";

        if (string.IsNullOrWhiteSpace(origin) ||
            !PrivateNetworkAllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;

            return;
        }

        context.Response.StatusCode = StatusCodes.Status204NoContent;
        context.Response.Headers["Access-Control-Allow-Origin"] = origin;
        context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
        context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST";
    }

    private Task HandleRemoteFailure(RemoteFailureContext context)
    {
        var error = context.Failure is OpenIdConnectProtocolException protocolException &&
            protocolException.Data.Contains("error")
                ? protocolException.Data["error"] as string
                : null;

        string? state = null;

        if (context.Properties?.Items.TryGetValue(OpenIdConnectParameterNames.State, out var stateValue) == true)
        {
            state = stateValue;
        }

        Log.Warning(
            context.Failure,
            "OIDC remote failure: {Error} on {Method} {Path} (returnUrl: {ReturnUrl}, state: {State})",
            error ?? context.Failure.GetType().Name,
            context.HttpContext.Request.Method,
            context.HttpContext.Request.Path,
            context.Properties?.RedirectUri,
            DescribeState(state));

        if (error is "login_required" or "interaction_required" or "consent_required" &&
            context.HttpContext.Request.Path != "/signin")
        {
            var returnUrl = context.Properties?.RedirectUri ?? "/";

            context.HandleResponse();
            context.HttpContext.Response.Redirect($"/signin?returnUrl={Uri.EscapeDataString(returnUrl)}");

            return Task.CompletedTask;
        }

        return Task.CompletedTask;
    }

    private static string DescribeState(string? state) =>
        string.IsNullOrEmpty(state) ? "<none>" : $"{state[..Math.Min(8, state.Length)]}…(len {state.Length})";

    private static string DescribeCode(string? code) =>
        string.IsNullOrEmpty(code) ? "<none>" : $"{code[..Math.Min(6, code.Length)]}…(len {code.Length})";

    private static bool IsLocalRedirect(string returnUrl) =>
        returnUrl.StartsWith('/') &&
        !returnUrl.StartsWith("//") &&
        !returnUrl.Contains("..");

    public void InitializeServices()
    {
        Services.AddBallwareLlmCoreConfiguration(Configuration);

        var sessionOptions = Configuration.GetSection("Session").Get<WebSessionOptions>() ?? new WebSessionOptions
        {
            EnableSession = true,
            SessionCookieName = ".Ballware.Llm.Session",
            SessionCacheKeyPrefix = "llm:session:",
            SessionCacheExpirationInMinutes = 60,
            SuppressDefaultSessionCookie = true,
            DataProtectionPurpose = "Ballware.Llm.Session.ClaimsPrincipal"
        };

        Services.AddBallwareBrowserAuthorization(Configuration, sessionOptions);

        Services.Configure<OpenIdConnectOptions>(
            OpenIdConnectDefaults.AuthenticationScheme,
            options =>
            {
                options.MapInboundClaims = false;
                options.Prompt = "none";
                options.Events.OnRemoteFailure = HandleRemoteFailure;
                options.Events.OnAuthorizationCodeReceived = static code =>
                {
                    Log.Information(
                        "Received authorization code {Code} (state: {State})",
                        DescribeCode(code.ProtocolMessage.Code),
                        DescribeState(code.ProtocolMessage.State));

                    return Task.CompletedTask;
                };
            });

        Services.AddHttpClient<ISessionTokenRefresher, SessionTokenRefresher>()
#if DEBUG
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler()
            {
                ServerCertificateCustomValidationCallback =
                    HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            })
#endif
            ;

        Services.AddSingleton<TerminatedSessionRegistry>();

        var detailedErrors = Configuration.GetValue<bool?>("DetailedErrors") ?? Environment.IsDevelopment();

        Services.AddRazorComponents()
            .AddInteractiveServerComponents(options => options.DetailedErrors = detailedErrors)
            .AddHubOptions(options => options.MaximumReceiveMessageSize = 256 * 1024);

        Services.Configure<AntiforgeryOptions>(options =>
        {
            options.SuppressXFrameOptionsHeader = FramingFromForeignOriginsAllowed;
            options.Cookie.Name = ".Ballware.Antiforgery";
        });

        Services.AddBallwareLlmClients(Configuration);
        Services.AddBallwareLlmDataStore(Configuration);
        Services.AddBallwareLlmSharedAuthorizationUtils(Configuration);
        Services.AddBallwareLlmMetadataAndStorageAdapters();
        Services.AddBallwareLlmTools();
        Services.AddBallwareLlmContextAndInference(Configuration);

        Services.AddMvcCore();
        Services.AddDevExpressBlazor();
        Services.AddDevExpressAI();

        Services.AddOptions<ChatSessionOptions>().Bind(Configuration.GetSection("Chat"));

        Services.AddScoped<BallwareChatScope>();
        Services.AddScoped<BallwareChatResponseProvider>();
        Services.AddKeyedScoped<IChatResponseProvider>(
            BallwareChatScope.ProviderServiceKey,
            static (serviceProvider, _) => serviceProvider.GetRequiredService<BallwareChatResponseProvider>());
    }

    public void InitializeApp(WebApplication app)
    {
        var authorizationOptions = app.Services.GetRequiredService<IOptions<BrowserAuthorizationOptions>>().Value;

        if (string.IsNullOrWhiteSpace(authorizationOptions.PublicBaseUrl))
        {
            Log.Warning(
                "Authorization:PublicBaseUrl is not configured. The OIDC sign-in redirect_uri is derived from the incoming request ({ClientId}), so every host the app is reached with must be registered as a valid redirect URI for its callback path at the identity provider.",
                authorizationOptions.ClientId);
        }

        if (Environment.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
            IdentityModelEventSource.ShowPII = true;
        }

        app.UseExceptionHandler(errorApp =>
        {
            errorApp.Run(async context =>
            {
                var exceptionFeature = context.Features.Get<IExceptionHandlerPathFeature>();
                var exception = exceptionFeature?.Error;

                if (exception != null)
                {
                    Log.Error(exception, "Unhandled exception occurred");

                    var problemDetails = new ProblemDetails
                    {
                        Type = "https://httpstatuses.com/500",
                        Title = "An unexpected error occurred.",
                        Status = StatusCodes.Status500InternalServerError,
                        Detail = app.Environment.IsDevelopment() ? exception.ToString() : null,
                        Instance = context.Request.Path
                    };

                    context.Response.StatusCode = problemDetails.Status.Value;
                    context.Response.ContentType = "application/problem+json";
                    await context.Response.WriteAsJsonAsync(problemDetails);
                }
            });
        });

        app.UseForwardedHeaders(new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        });

        app.Use(async (context, next) =>
        {
            if (HttpMethods.IsOptions(context.Request.Method) &&
                context.Request.Headers.TryGetValue("Access-Control-Request-Private-Network", out var privateNetwork) &&
                string.Equals(privateNetwork, "true", StringComparison.OrdinalIgnoreCase))
            {
                await HandlePrivateNetworkPreflight(context);

                return;
            }

            await next();
        });

        app.UseRouting();

        app.UseBallwareWebSession();
        app.UseBallwareChallengeDifferentiation();

        app.UseAuthentication();
        app.UseBallwareSignInChallengeFallback();

        app.UseAuthorization();
        app.UseAntiforgery();
        app.UseStaticFiles();

        app.Use(async (context, next) =>
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            await next();
        });

        app.MapGet("/signin", async (HttpContext httpContext, string? returnUrl) =>
        {
            if (string.IsNullOrWhiteSpace(returnUrl) || !IsLocalRedirect(returnUrl))
            {
                returnUrl = "/";
            }

            var properties = new AuthenticationProperties { RedirectUri = returnUrl };
            properties.SetParameter(OpenIdConnectParameterNames.Prompt, "login");

            await httpContext.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, properties);
        });

        app.MapRazorComponents<Ballware.Llm.App.Components.App>()
            .AddInteractiveServerRenderMode(options =>
            {
                options.ContentSecurityFrameAncestorsPolicy = FrameAncestorsPolicy;
            });
    }
}
