import { DurableObject } from "cloudflare:workers";

/**
 * Every request goes to ONE container ("main"): the app keeps rate limits and caches in memory,
 * so a single instance keeps them consistent. The container sleeps after INACTIVITY_MS without
 * traffic and wakes on the next request (a few seconds of cold start).
 */
const PORT = 8080;
const INSTANCE = "main";
const INACTIVITY_MS = 15 * 60 * 1000; // long enough for queued e-mails to go out
const READY_DEADLINE_MS = 120_000; // a paused Azure SQL database can take ~1 min to resume

interface Env {
  APP: DurableObjectNamespace<SurveyApp>;
  [key: string]: unknown;
}

/** Worker vars/secrets named like ASP.NET Core config keys ("Section__Key") go to the container. */
function containerEnv(env: Env): Record<string, string> {
  const out: Record<string, string> = {
    ASPNETCORE_ENVIRONMENT: "Production",
    // Small instance: workstation GC uses far less memory than server GC.
    DOTNET_gcServer: "0",
    // Only this Worker can reach the container, and it overwrites X-Forwarded-* itself,
    // so the app may trust those headers from any address.
    Security__KnownNetworks__0: "0.0.0.0/0",
    Security__KnownNetworks__1: "::/0",
  };
  for (const [key, value] of Object.entries(env)) {
    if (key.includes("__") && typeof value === "string" && value !== "") out[key] = value;
  }
  return out;
}

export class SurveyApp extends DurableObject<Env> {
  private starting: Promise<void> | undefined;

  constructor(ctx: DurableObjectState, env: Env) {
    super(ctx, env);
    const container = ctx.container!;
    if (container.running) {
      void ctx.blockConcurrencyWhile(() => container.setInactivityTimeout(INACTIVITY_MS));
    }
  }

  async fetch(request: Request): Promise<Response> {
    try {
      this.starting ??= this.startAndWait().finally(() => {
        this.starting = undefined;
      });
      await this.starting;
    } catch (error) {
      console.error("container did not start", error);
      return unavailable();
    }

    const url = new URL(request.url);
    url.protocol = "http:";
    url.host = "container";
    const forwarded = new Request(url, request);
    forwarded.headers.delete("host"); // links use Survey__PublicBaseUrl; redirects are relative
    forwarded.headers.delete("x-forwarded-for");
    forwarded.headers.delete("x-forwarded-proto");
    forwarded.headers.delete("x-forwarded-host");
    forwarded.headers.set("x-forwarded-for", request.headers.get("cf-connecting-ip") ?? "0.0.0.0");
    forwarded.headers.set("x-forwarded-proto", "https");

    try {
      return await this.ctx.container!.getTcpPort(PORT).fetch(forwarded);
    } catch (error) {
      console.error("container request failed", error);
      return unavailable();
    }
  }

  private async startAndWait(): Promise<void> {
    const container = this.ctx.container!;
    if (!container.running) {
      container.start({
        image: container.images.base,
        instance: "basic",
        enableInternet: true, // Azure SQL (TCP 1433) and SMTP live outside Cloudflare
        env: containerEnv(this.env),
      });
    }
    await container.setInactivityTimeout(INACTIVITY_MS);

    const port = container.getTcpPort(PORT);
    const deadline = Date.now() + READY_DEADLINE_MS;
    let lastError: unknown;
    while (Date.now() < deadline) {
      try {
        const res = await port.fetch("http://container/health/live", { signal: AbortSignal.timeout(2000) });
        await res.body?.cancel();
        if (res.ok) return;
        lastError = new Error(`health ${res.status}`);
      } catch (error) {
        lastError = error;
      }
      await scheduler.wait(500);
    }
    throw new Error("container not ready", { cause: lastError });
  }
}

function unavailable(): Response {
  const html = `<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
<meta http-equiv="refresh" content="10"><title>Starting…</title>
<body style="font-family:system-ui,sans-serif;display:grid;place-items:center;min-height:90vh;text-align:center;color:#334">
<div><h1>Starting up…</h1><p>The site is waking up. This page reloads by itself in a few seconds.</p>
<p dir="rtl" lang="ar">الموقع يستيقظ الآن، ستُعاد الصفحة تلقائياً خلال ثوانٍ.</p></div></body></html>`;
  return new Response(html, {
    status: 503,
    headers: { "content-type": "text/html; charset=utf-8", "retry-after": "10", "cache-control": "no-store" },
  });
}

export default {
  fetch(request: Request, env: Env): Promise<Response> {
    return env.APP.getByName(INSTANCE).fetch(request);
  },
} satisfies ExportedHandler<Env>;
