namespace SurveySystem.Web.Infrastructure;

public sealed class SurveyOptions
{
    public string ConsentVersion { get; set; } = "2026-12";
    /// <summary>Responses older than this are deleted by the retention worker. 0 disables.</summary>
    public int RetentionDays { get; set; } = 730;
    /// <summary>Absolute public URL used in e-mails (never derived from the Host header).</summary>
    public string PublicBaseUrl { get; set; } = "http://localhost:5000";
}

public sealed class CachingOptions
{
    public bool Enabled { get; set; } = true;
    public int LookupTtlSeconds { get; set; } = 600;
    /// <summary>Dashboard aggregates are recomputed at most this often per instance and culture.</summary>
    public int StatsTtlSeconds { get; set; } = 30;
    /// <summary>Survey results and live walls are recomputed at most this often per survey, culture and filter.</summary>
    public int ResultsTtlSeconds { get; set; } = 5;
}

public sealed class RateLimitingOptions
{
    public bool Enabled { get; set; } = true;
    public int GeneralPerMinute { get; set; } = 300;
    public int SubmitPerHour { get; set; } = 10;
    public int LoginPer15Minutes { get; set; } = 10;
    /// <summary>Register, resend, forgot-password and abuse reports per client IP.</summary>
    public int AccountPerHour { get; set; } = 10;
    /// <summary>Answers to user-built surveys per client IP (classrooms share one IP, so higher than SubmitPerHour).</summary>
    public int RespondPerHour { get; set; } = 60;
    /// <summary>Sign-ins, sign-ups and password changes hashing at the same time, across all clients.</summary>
    public int HashingConcurrency { get; set; } = Math.Max(1, Environment.ProcessorCount);
    /// <summary>Further ones wait in line; beyond this they get 429 with Retry-After.</summary>
    public int HashingQueue { get; set; } = 100;
}

public sealed class SecurityOptions
{
    /// <summary>"Always" in production. "SameAsRequest" only for local http setups.</summary>
    public string CookieSecure { get; set; } = "Always";
    public int MaxFailedLogins { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    public string[] KnownProxies { get; set; } = [];
    public string[] KnownNetworks { get; set; } = [];
    public string? MetricsToken { get; set; }
}

public sealed class EmailOptions
{
    /// <summary>Log | File | Smtp | Brevo</summary>
    public string Provider { get; set; } = "Log";
    public string FromAddress { get; set; } = "no-reply@example.com";
    public string FromName { get; set; } = "Survey System";
    public string SenderPostalAddress { get; set; } = "";
    public string FileDirectory { get; set; } = "mail-drop";
    /// <summary>Kept at the provider's free daily quota (Brevo: 300/day) so messages wait instead of bouncing.</summary>
    public int DailyCap { get; set; } = 300;
    public SmtpOptions Smtp { get; set; } = new();
    public BrevoOptions Brevo { get; set; } = new();
}

public sealed class BrevoOptions
{
    public string ApiKey { get; set; } = "";
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public bool UseStartTls { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 10;
}

public sealed class OutboxOptions
{
    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 5;
    public int BatchSize { get; set; } = 20;
    public int MaxAttempts { get; set; } = 5;
    public int BaseBackoffSeconds { get; set; } = 30;
    public int LeaseSeconds { get; set; } = 120;
}

/// <summary>Limits for self-service accounts and user-built surveys (abuse and cost bounds).</summary>
public sealed class PlatformOptions
{
    public bool RegistrationOpen { get; set; } = true;
    /// <summary>Recorded with each new account; change it when the terms change materially.</summary>
    public string TermsVersion { get; set; } = "2026-12";
    public int MinimumAge { get; set; } = 13;
    public int MaxSurveysPerAccount { get; set; } = 4;
    public int MaxQuestions { get; set; } = 60;
    public int MaxOptions { get; set; } = 30;
    public int MaxMatrixRows { get; set; } = 10;
    public int MaxTextAnswer { get; set; } = 2000;
    public int MaxDefinitionBytes { get; set; } = 128 * 1024;
    public int MaxResponsesPerSurvey { get; set; } = 5000;
    public int UnverifiedAccountDays { get; set; } = 7;
    /// <summary>The host's database size limit in MB (MonsterASP free: 1024). 0 turns the storage guard off.</summary>
    public int StorageLimitMb { get; set; }
    public int StorageWarnPercent { get; set; } = 85;
    /// <summary>At this level new surveys and new answers are refused; everything else keeps working.</summary>
    public int StorageFullPercent { get; set; } = 95;
    public int StorageCheckSeconds { get; set; } = 300;
}
