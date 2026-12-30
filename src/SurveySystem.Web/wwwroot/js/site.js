// Shared by every page, and only a convenience: everything works without it.
// Page scripts talk to this file through events: "busy:start" on a button, "busy:reset" on a form, "content:added" on new markup.
(() => {
  "use strict";
  const root = document.documentElement;
  root.classList.add("js");
  const reduceMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => Array.from(el.querySelectorAll(s));

  // ---------- offline: keep what is shown, say so plainly ----------
  const offline = $(".offline-banner");
  const syncOnline = () => { if (offline) offline.hidden = navigator.onLine; };
  addEventListener("online", syncOnline);
  addEventListener("offline", syncOnline);
  syncOnline();

  // ---------- unfinished survey answers live only while that survey is open: any other page means the person left ----------
  try {
    Object.keys(sessionStorage)
      .filter(k => k.startsWith("survey-draft:") && k !== "survey-draft:" + location.pathname)
      .forEach(k => sessionStorage.removeItem(k));
  } catch { /* storage blocked: nothing was kept */ }

  // ---------- empty date boxes: our own words instead of the browser's hint ----------
  $$("input[data-empty-text]").forEach(input => {
    const box = document.createElement("span"), text = document.createElement("span");
    box.className = "date-box"; text.className = "date-empty"; text.textContent = input.dataset.emptyText;
    text.insertAdjacentHTML("beforeend", '<svg class="icon" aria-hidden="true"><use href="#i-calendar"></use></svg>');
    text.setAttribute("aria-hidden", "true");
    input.replaceWith(box); box.append(input, text);
    // With a mouse and keyboard the date is typed into the browser's own day/month/year parts, so they must be visible.
    const typing = matchMedia("(pointer: fine)").matches;
    const sync = () => box.classList.toggle("is-empty", !input.value && !input.validity.badInput && !(typing && document.activeElement === input));
    ["input", "change", "focus", "blur"].forEach(t => input.addEventListener(t, sync));
    input.form?.addEventListener("reset", () => setTimeout(sync));
    sync(); setTimeout(sync); // again once other scripts have filled in stored values
  });

  // ---------- focus server-side notices (error summary / age gate) ----------
  const auto = $("[data-autofocus]");
  if (auto) auto.focus({ preventScroll: false });

  // ---------- busy buttons: one click, one request ----------
  function busy(btn) {
    if (!btn) return;
    btn.classList.add("is-busy");
    btn.setAttribute("aria-busy", "true");
    const label = $(".btn-label", btn);
    if (!label || !btn.dataset.busyText) return;
    btn.dataset.idleText = label.textContent;
    label.textContent = btn.dataset.busyText;
  }
  function idle(btn) {
    btn.classList.remove("is-busy", "is-holding");
    btn.removeAttribute("aria-busy");
    const label = $(".btn-label", btn);
    if (label && btn.dataset.idleText) label.textContent = btn.dataset.idleText;
  }
  document.addEventListener("busy:start", e => busy(e.target));
  $$("form[data-busy-form]").forEach(f => {
    let sent = false;
    f.addEventListener("submit", e => {
      if (sent) { e.preventDefault(); return; }
      sent = true;
      busy(e.submitter || $("button[type=submit]", f));
    });
    // Sent by a script that took over the submit and did not send the form after all.
    f.addEventListener("busy:reset", () => { sent = false; $$("button", f).forEach(idle); });
  });
  // "Back" can bring the page back exactly as it was left: with its buttons still busy.
  addEventListener("pageshow", e => {
    if (!e.persisted) return;
    $$("form[data-busy-form]").forEach(f => f.dispatchEvent(new Event("busy:reset")));
    $$(".is-busy").forEach(idle);
  });

  // ---------- show/hide password ----------
  $$("[data-toggle-password]").forEach(btn => btn.addEventListener("click", () => {
    const input = document.getElementById(btn.dataset.togglePassword);
    const show = input.type === "password";
    input.type = show ? "text" : "password";
    btn.setAttribute("aria-pressed", String(show));
  }));

  // ---------- password rules: shown before typing, ticked as they're met ----------
  $$("[data-password-rules]").forEach(list => {
    const pw = document.getElementById(list.dataset.passwordRules);
    const rules = $$("li", list);
    const confirm = document.getElementById(rules.find(r => r.dataset.rule === "match")?.dataset.confirm || "");
    const isMet = {
      length: (v, rule) => v.length >= Number(rule.dataset.min),
      user: (v, rule) => v.length > 0 && !v.toLowerCase().includes((rule.dataset.user || "").toLowerCase()),
      match: v => v.length > 0 && v === confirm?.value,
    };
    const sync = () => rules.forEach(r => r.classList.toggle("is-met", isMet[r.dataset.rule](pw.value, r)));
    pw.addEventListener("input", sync);
    confirm?.addEventListener("input", sync);
  });

  // ---------- hold to confirm (destructive actions) ----------
  $$("[data-hold-to-confirm]").forEach(btn => {
    const ms = Number(btn.dataset.holdToConfirm) || 1200;
    btn.style.setProperty("--hold", ms + "ms");
    let timer = null, done = false, askedAt = 0;
    const confirmed = () => {
      done = true;
      busy(btn);
      btn.form.requestSubmit ? btn.form.requestSubmit() : btn.form.submit();
    };
    const start = e => {
      const ignoredKey = e.type === "keydown" && (e.repeat || (e.key !== "Enter" && e.key !== " "));
      if (done || ignoredKey) return;
      e.preventDefault();
      btn.classList.add("is-holding");
      timer = setTimeout(confirmed, ms);
    };
    const cancel = () => {
      if (done) return;
      clearTimeout(timer);
      btn.classList.remove("is-holding");
    };
    btn.addEventListener("pointerdown", start);
    btn.addEventListener("keydown", start);
    ["pointerup", "pointerleave", "pointercancel", "keyup", "blur"].forEach(t => btn.addEventListener(t, cancel));
    // Screen readers and quick taps send a plain click. One never deletes: it asks, and a second one (not a double click) confirms.
    const label = $("span:not(.hold-fill)", btn), usual = label.textContent;
    label.setAttribute("aria-live", "assertive");
    btn.addEventListener("click", e => {
      if (done) return;
      e.preventDefault();
      if (askedAt && e.timeStamp - askedAt > 600) { confirmed(); return; }
      if (askedAt) return;
      askedAt = e.timeStamp;
      label.textContent = document.body.dataset.confirmAgain;
      setTimeout(() => { askedAt = 0; if (!done) label.textContent = usual; }, 6000);
    });
    addEventListener("pageshow", e => { if (e.persisted) { done = false; idle(btn); } });
    btn.addEventListener("contextmenu", e => e.preventDefault());
  });

  // ---------- times: the server stores UTC, the browser shows and sends local time ----------
  $$("[data-tz-offset]").forEach(i => i.form.addEventListener("submit", () => {
    // The offset on the chosen day, not today's: summer time may start or end in between.
    const chosen = new Date($("input[type=datetime-local]", i.form).value);
    i.value = String((Number.isNaN(chosen.getTime()) ? new Date() : chosen).getTimezoneOffset());
  }));
  $$("input[data-utc]").forEach(i => {
    const d = new Date(i.dataset.utc);
    if (Number.isNaN(d.getTime())) return;
    const pad = n => String(n).padStart(2, "0");
    i.value = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
  });
  $$("time[datetime][data-local]").forEach(t => {
    const d = new Date(t.getAttribute("datetime"));
    if (!Number.isNaN(d.getTime())) t.textContent = d.toLocaleString(root.lang || undefined, { dateStyle: "medium", timeStyle: "short" });
  });

  // ---------- copy to clipboard ----------
  $$("[data-copy]").forEach(btn => btn.addEventListener("click", async () => {
    const input = $(btn.dataset.copy);
    try { await navigator.clipboard.writeText(input.value); } catch { input.select(); document.execCommand?.("copy"); }
    const label = $("span", btn), old = label.textContent;
    label.textContent = btn.dataset.copiedText;
    setTimeout(() => (label.textContent = old), 1600);
  }));

  // ---------- numbers roll like a counter (first paint only, < 300 ms) ----------
  if (!reduceMotion) $$("[data-count]").forEach(el => {
    const target = Number(el.dataset.count);
    if (!Number.isFinite(target) || target <= 0 || target >= 1000) return;
    const t0 = performance.now(), dur = 280;
    const tick = now => {
      const p = Math.min(1, (now - t0) / dur), eased = 1 - Math.pow(1 - p, 3);
      el.textContent = String(Math.round(target * eased));
      if (p < 1) requestAnimationFrame(tick);
    };
    requestAnimationFrame(tick);
  });

  // ---------- tabs: indicator slides, leading edge moves first ----------
  $$("[data-tabs]").forEach(nav => {
    const ind = $(".tab-indicator", nav);
    const cur = $('a[aria-current="page"]', nav);
    if (!ind || !cur) return;
    const prev = JSON.parse(sessionStorage.getItem("tab-ind") || "null"); // where it was on the page before this one
    const navBox = nav.getBoundingClientRect(), box = cur.getBoundingClientRect();
    const left = box.left - navBox.left + nav.scrollLeft, width = box.width;
    const place = at => {
      ind.style.left = at.left + "px";
      ind.style.width = at.width + "px";
    };
    ind.style.insetInlineStart = "0";
    place(prev || { left, width });
    nav.classList.add("is-ready");
    if (prev && (prev.left !== left || prev.width !== width)) requestAnimationFrame(() => {
      const movingRight = left > prev.left;
      if (!reduceMotion)
        ind.style.transition = `left 220ms var(--ease-out) ${movingRight ? 60 : 0}ms, width 220ms var(--ease-out) ${movingRight ? 0 : 60}ms`;
      place({ left, width });
    });
    sessionStorage.setItem("tab-ind", JSON.stringify({ left, width }));
  });

  // ---------- scrollable tables: fade edges hint at more content ----------
  function fades(el) {
    const max = el.scrollWidth - el.clientWidth;
    const x = Math.abs(el.scrollLeft);
    el.style.setProperty("--fade-start", x > 2 ? "1" : "0");
    el.style.setProperty("--fade-end", max - x > 2 ? "1" : "0");
  }
  const initFades = scope => $$(".table-scroll", scope).forEach(el => {
    fades(el);
    el.addEventListener("scroll", () => fades(el), { passive: true });
  });
  initFades(document);
  document.addEventListener("content:added", e => initFades(e.target));
  addEventListener("resize", () => $$(".table-scroll").forEach(fades));

  // ---------- toast ----------
  const toast = $("[data-toast]");
  if (toast) setTimeout(() => {
    toast.classList.add("is-leaving");
    setTimeout(() => toast.remove(), 200);
  }, 4000);

  // ---------- chart tooltips: delay only the first one ----------
  $$(".bar-chart").forEach(c => c.addEventListener("pointerover", () => setTimeout(() => c.classList.add("tips-warm"), 350), { once: true }));

  // "Back" keeps the list's scroll position by using real history when possible.
  $$("[data-back]").forEach(a => a.addEventListener("click", e => {
    const fromList = document.referrer.startsWith(location.origin + "/Admin") && !document.referrer.includes("/Edit/");
    if (fromList && history.length > 1) {
      e.preventDefault();
      history.back();
    }
  }));
})();
