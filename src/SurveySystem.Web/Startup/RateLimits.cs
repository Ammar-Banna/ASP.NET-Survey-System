using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Startup;

/// <summary>
/// Limits per client address (strict where a password is checked or something is stored), plus a global bulkhead for
/// password hashing. Counters live in each instance's memory.
/// </summary>
public static class RateLimits
{
    private const string Submit = "submit", Login = "login", Account = "account", Respond = "respond";

    private static readonly string[] LoginPaths =
    [
        "/Admin/Login", "/Admin/TwoFactor", "/Account/Login", "/Account/TwoFactor",
        "/Me/Settings", "/Admin/Security", // these also check a password or a code, so a stolen session cannot be used to guess it
    ];

    private static readonly string[] AccountPaths = ["/Account/Register", "/Account/Forgot", "/Account/Reset", "/Account/CheckEmail"];

    private static readonly string[] AssetFolders = ["/css", "/js", "/fonts", "/img"];

    public static void AddRateLimits(this IServiceCollection services, RateLimitingOptions limits) => services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        o.OnRejected = (ctx, _) =>
        {
            // No hint means the hashing bulkhead was full: try again shortly.
            var seconds = ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? (int)Math.Ceiling(retryAfter.TotalSeconds) : 2;
            ctx.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            ctx.HttpContext.RequestServices.GetRequiredService<AppMetrics>().RateLimited(PolicyFor(ctx.HttpContext.Request) ?? "general");
            return ValueTask.CompletedTask;
        };
        var hashing = HashingBulkhead(limits);
        o.GlobalLimiter = limits.Enabled ? PartitionedRateLimiter.CreateChained(General(limits), Sensitive(limits), hashing) : hashing;
    });

    /// <summary>
    /// Password hashing (PBKDF2, ~75 ms of CPU each) may use at most one core's worth of workers at a time.
    /// A sign-up or login flood then queues behind itself instead of starving people answering surveys.
    /// Global rather than per IP, and on even when per-IP limits are off.
    /// </summary>
    private static PartitionedRateLimiter<HttpContext> HashingBulkhead(RateLimitingOptions limits) =>
        PartitionedRateLimiter.Create<HttpContext, string>(ctx => PolicyFor(ctx.Request) is Login or Account
            ? RateLimitPartition.GetConcurrencyLimiter("hash", _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = limits.HashingConcurrency,
                QueueLimit = limits.HashingQueue,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            })
            : RateLimitPartition.GetNoLimiter("none"));

    private static PartitionedRateLimiter<HttpContext> General(RateLimitingOptions limits) =>
        PartitionedRateLimiter.Create<HttpContext, string>(ctx => IsExempt(ctx)
            ? RateLimitPartition.GetNoLimiter("exempt")
            : PerClient("g", ctx, limits.GeneralPerMinute, TimeSpan.FromMinutes(1)));

    private static PartitionedRateLimiter<HttpContext> Sensitive(RateLimitingOptions limits) =>
        PartitionedRateLimiter.Create<HttpContext, string>(ctx => PolicyFor(ctx.Request) switch
        {
            Submit => PerClient("s", ctx, limits.SubmitPerHour, TimeSpan.FromHours(1)),
            Login => PerClient("l", ctx, limits.LoginPer15Minutes, TimeSpan.FromMinutes(15)),
            Account => PerClient("a", ctx, limits.AccountPerHour, TimeSpan.FromHours(1)),
            Respond => PerClient("r", ctx, limits.RespondPerHour, TimeSpan.FromHours(1)),
            _ => RateLimitPartition.GetNoLimiter("none"),
        });

    private static RateLimitPartition<string> PerClient(string prefix, HttpContext ctx, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(prefix + ":" + ClientAddress.Key(ctx.Connection.RemoteIpAddress),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window, QueueLimit = 0 });

    private static bool IsExempt(HttpContext ctx) =>
        ctx.Request.Path.StartsWithSegments("/health") ||
        ctx.Request.Path.Equals("/favicon.ico") || AssetFolders.Any(f => ctx.Request.Path.StartsWithSegments(f)) ||
        // The second pass that renders the "too many requests" page must not be refused as well, or the page is blank.
        ctx.Features.Get<IStatusCodeReExecuteFeature>() is not null;

    /// <summary>The strict policy a request falls under, or null. Only POSTs change or check anything.</summary>
    private static string? PolicyFor(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method)) return null;
        var path = request.Path.Value?.TrimEnd('/') ?? "";
        bool Under(string prefix) => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        if (path.Equals("/skills", StringComparison.OrdinalIgnoreCase)) return Submit;
        if (LoginPaths.Any(Under)) return Login;
        if (AccountPaths.Any(Under)) return Account;
        if (Under("/s/")) return path.EndsWith("/report", StringComparison.OrdinalIgnoreCase) ? Account : Respond;
        return null;
    }
}
