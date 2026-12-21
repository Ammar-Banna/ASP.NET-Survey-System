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
    private readonly Counter<long> _accounts;
    private readonly Counter<long> _forms;

    public long OutboxPending { get; set; }
    public long OutboxDead { get; set; }
    public long DatabaseUsedBytes { get; set; }

    public AppMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _submissions = meter.CreateCounter<long>("survey.submissions", description: "Survey submissions by result");
        _logins = meter.CreateCounter<long>("admin.login.attempts", description: "Admin login attempts by result");
        _cache = meter.CreateCounter<long>("cache.requests", description: "Cache lookups by cache and result (hit/miss)");
        _outbox = meter.CreateCounter<long>("outbox.messages", description: "Outbox deliveries by result");
        _rateLimited = meter.CreateCounter<long>("http.rate_limited", description: "Requests rejected by rate limiting");
        _submitDuration = meter.CreateHistogram<double>("survey.submit.duration", unit: "ms", description: "Submit transaction duration");
        _accounts = meter.CreateCounter<long>("account.events", description: "Member account events (register, verify, reset, ...)");
        _forms = meter.CreateCounter<long>("forms.events", description: "User-built survey events (created, published, response results)");
        meter.CreateObservableGauge("outbox.pending", () => OutboxPending, description: "Messages waiting to be delivered");
        meter.CreateObservableGauge("database.used.bytes", () => DatabaseUsedBytes, unit: "By", description: "Pages in use in the database data files");
        meter.CreateObservableGauge("outbox.dead", () => OutboxDead, description: "Messages that exhausted retries (dead letters)");
    }

    public void Submission(string result) => _submissions.Add(1, new KeyValuePair<string, object?>("result", result));
    public void Login(string result) => _logins.Add(1, new KeyValuePair<string, object?>("result", result));
    public void Cache(string cache, bool hit) => _cache.Add(1, new("cache", cache), new("result", hit ? "hit" : "miss"));
    public void Outbox(string result) => _outbox.Add(1, new KeyValuePair<string, object?>("result", result));
    public void RateLimited(string policy) => _rateLimited.Add(1, new KeyValuePair<string, object?>("policy", policy));
    public void Account(string evt) => _accounts.Add(1, new KeyValuePair<string, object?>("event", evt));
    public void Forms(string evt) => _forms.Add(1, new KeyValuePair<string, object?>("event", evt));
    public void SubmitDuration(double ms) => _submitDuration.Record(ms);
}
