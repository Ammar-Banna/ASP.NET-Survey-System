using System.Diagnostics.Metrics;

namespace SurveySystem.Web.Infrastructure;

/// <summary>Business and reliability metrics (exported via OpenTelemetry / Prometheus).</summary>
public sealed class AppMetrics
{
    public const string MeterName = "SurveySystem";

    private readonly Counter<long> _submissions;
    private readonly Counter<long> _logins;
    private readonly Counter<long> _cache;
    private readonly Counter<long> _outbox;
    private readonly Counter<long> _rateLimited;
    private readonly Histogram<double> _submitDuration;

    public long OutboxPending { get; set; }
    public long OutboxDead { get; set; }

    public AppMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _submissions = meter.CreateCounter<long>("survey.submissions", description: "Survey submissions by result");
        _logins = meter.CreateCounter<long>("admin.login.attempts", description: "Admin login attempts by result");
        _cache = meter.CreateCounter<long>("cache.requests", description: "Cache lookups by cache and result (hit/miss)");
        _outbox = meter.CreateCounter<long>("outbox.messages", description: "Outbox deliveries by result");
        _rateLimited = meter.CreateCounter<long>("http.rate_limited", description: "Requests rejected by rate limiting");
        _submitDuration = meter.CreateHistogram<double>("survey.submit.duration", unit: "ms", description: "Submit transaction duration");
        meter.CreateObservableGauge("outbox.pending", () => OutboxPending, description: "Messages waiting to be delivered");
        meter.CreateObservableGauge("outbox.dead", () => OutboxDead, description: "Messages that exhausted retries (dead letters)");
    }

    public void Submission(string result) => _submissions.Add(1, new KeyValuePair<string, object?>("result", result));
    public void Login(string result) => _logins.Add(1, new KeyValuePair<string, object?>("result", result));
    public void Cache(string cache, bool hit) => _cache.Add(1, new("cache", cache), new("result", hit ? "hit" : "miss"));
    public void Outbox(string result) => _outbox.Add(1, new KeyValuePair<string, object?>("result", result));
    public void RateLimited(string policy) => _rateLimited.Add(1, new KeyValuePair<string, object?>("policy", policy));
    public void SubmitDuration(double ms) => _submitDuration.Record(ms);
}
