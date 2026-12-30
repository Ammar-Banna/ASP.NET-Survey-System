using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Startup;

/// <summary>Logs, health checks, traces and metrics.</summary>
public static class Observability
{
    /// <summary>Structured JSON with trace correlation; no personal data (see <see cref="Pii"/>).</summary>
    public static void AddLogs(this WebApplicationBuilder builder)
    {
        builder.Logging.ClearProviders();
        if (builder.Environment.IsDevelopment()) builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.IncludeScopes = true; });
        else builder.Logging.AddJsonConsole(o => { o.IncludeScopes = true; o.UseUtcTimestamp = true; o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ"; });
        builder.Logging.Configure(o => o.ActivityTrackingOptions = ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId);
        // Errors also go to the app's own database: the free host gives no log access (D-14).
        builder.Services.AddSingleton<ErrorLogSink>();
        builder.Logging.Services.AddSingleton<ILoggerProvider, DbErrorLoggerProvider>();
    }

    public static void AddHealthAndTelemetry(this WebApplicationBuilder builder, string connectionString)
    {
        builder.Services.AddHealthChecks().AddAsyncCheck("sql", async ct =>
        {
            try
            {
                await using var connection = new SqlConnection(connectionString);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3));
                await connection.OpenAsync(cts.Token);
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT 1";
                await cmd.ExecuteScalarAsync(cts.Token);
                return HealthCheckResult.Healthy();
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Unhealthy("database unreachable", ex);
            }
        }, tags: ["ready"]);

        var otlp = !string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService("survey-system", serviceVersion: AppVersion.Value, serviceInstanceId: Environment.MachineName))
            .WithTracing(t =>
            {
                t.AddAspNetCoreInstrumentation(o => o.Filter = ctx =>
                    !ctx.Request.Path.StartsWithSegments("/health") && !ctx.Request.Path.StartsWithSegments("/metrics"));
                t.AddHttpClientInstrumentation();
                t.AddSqlClientInstrumentation();
                if (otlp) t.AddOtlpExporter();
            })
            .WithMetrics(m =>
            {
                m.AddAspNetCoreInstrumentation();
                m.AddMeter(AppMetrics.MeterName, "System.Net.Http", "Microsoft.AspNetCore.RateLimiting");
                m.AddPrometheusExporter();
                if (otlp) m.AddOtlpExporter();
            });
    }
}
