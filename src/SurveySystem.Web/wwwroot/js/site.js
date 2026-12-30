// Survey System — progressive enhancement only. Every page works without this file.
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
    Object.keys(sessionStorage).filter(k => k.startsWith("survey-draft:") && k !== "survey-draft:" + location.pathname).forEach(k => sessionStorage.removeItem(k));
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

  // ---------- inline validation: reward early, punish late ----------
  const emailOk = v => {
    v = v.replace(/\s+/g, "");
    const at = v.lastIndexOf("@");
    if (at < 1 || at !== v.indexOf("@") || at === v.length - 1 || v.length > 254) return false;
    const d = v.slice(at + 1);
    return d.includes(".") && !d.startsWith(".") && !d.endsWith(".") && !d.includes("..");
  };
  const nameOk = v => { v = v.trim().replace(/\s+/g, " "); return v.length >= 2 && v.length <= 100 && !/[<>]/.test(v) && (v.match(/\p{L}/gu) || []).length >= 2; };

  function check(el) {
    const kind = el.dataset.validate;
    if (kind === "radio") {
      return $$("input[type=radio]", el).some(r => r.checked) ? null : "required";
    }
    if (kind === "checkbox") return el.checked ? null : "required";
    const v = (el.value || "").trim();
    if (!v) return "required";
    if (kind === "email" && !emailOk(v)) return "invalid";
    if (kind === "name" && !nameOk(v)) return "invalid";
    return null;
  }

  function errorEl(el) {
    const id = (el.id || "") + "-error";
    return document.getElementById(id);
  }

  function show(el, problem) {
    const err = errorEl(el);
    el.setAttribute("aria-invalid", problem ? "true" : "false");
    const target = el.matches("input, select") ? el : null;
    if (target) target.classList.toggle("is-valid", !problem && el.dataset.validate !== "checkbox");
    if (!err) return;
    if (problem) {
      err.textContent = problem === "required" ? el.dataset.msgRequired : (el.dataset.msgInvalid || el.dataset.msgRequired);
      err.hidden = false;
    } else {
      err.hidden = true;
    }
  }

  const fields = $$("[data-validate]");
  fields.forEach(el => {
    let touched = el.getAttribute("aria-invalid") === "true";
    const onLeave = () => { touched = true; show(el, check(el)); updateProgress(); };
    const onChange = () => {
      const problem = check(el);
      // Errors appear only after leaving the field; success (and clearing an error) shows immediately.
      if (!problem) show(el, null);
      else if (touched) show(el, problem);
      updateProgress();
    };
    if (el.dataset.validate === "radio") {
      el.addEventListener("change", () => { touched = true; show(el, check(el)); updateProgress(); });
    } else {
      el.addEventListener("blur", onLeave);
      el.addEventListener("input", onChange);
      el.addEventListener("change", onChange);
    }
  });

  // ---------- survey progress ----------
  const form = $("[data-survey-form]");
  const bar = $("[data-progress-bar]");
  const text = $("[data-progress-text]");
  function updateProgress() {
    if (!form || !bar) return;
    const required = fields.filter(f => form.contains(f));
    const done = required.filter(f => !check(f)).length;
    bar.style.transform = `scaleX(${required.length ? done / required.length : 0})`;
    bar.classList.toggle("is-complete", done === required.length);
    text.textContent = text.dataset.template.replace("{0}", done).replace("{1}", required.length);
  }
  updateProgress();

  // age gate hint
  const age = $("#AgeId");
  const minorHint = $("[data-minor-hint]");
  if (age && minorHint) {
    const syncMinor = () => { minorHint.hidden = !age.selectedOptions[0]?.dataset.minor; };
    age.addEventListener("change", syncMinor);
    syncMinor();
  }

  if (form) {
    form.addEventListener("submit", e => {
      const invalid = fields.filter(f => form.contains(f)).map(f => [f, check(f)]).filter(([, p]) => p);
      if (invalid.length && !$("#AgeId")?.selectedOptions[0]?.dataset.minor) {
        e.preventDefault();
        invalid.forEach(([f, p]) => show(f, p));
        const first = invalid[0][0];
        (first.matches("fieldset") ? $("input", first) : first).focus();
        return;
      }
      busy(e.submitter || $("button[type=submit]", form));
    });
    form.addEventListener("reset", () => setTimeout(() => {
      fields.forEach(f => { f.setAttribute("aria-invalid", "false"); f.classList?.remove("is-valid"); const er = errorEl(f); if (er) er.hidden = true; });
      updateProgress();
      if (minorHint) minorHint.hidden = true;
    }));
  }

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
    const sync = () => rules.forEach(r => {
      const v = pw.value;
      const met = r.dataset.rule === "length" ? v.length >= Number(r.dataset.min)
        : r.dataset.rule === "user" ? v.length > 0 && !v.toLowerCase().includes((r.dataset.user || "").toLowerCase())
        : v.length > 0 && confirm && v === confirm.value;
      r.classList.toggle("is-met", !!met);
    });
    pw.addEventListener("input", sync);
    confirm?.addEventListener("input", sync);
  });

  // ---------- hold to confirm (destructive actions) ----------
  $$("[data-hold-to-confirm]").forEach(btn => {
    const ms = Number(btn.dataset.holdToConfirm) || 1200;
    btn.style.setProperty("--hold", ms + "ms");
    let timer = null, done = false, askedAt = 0;
    const confirmed = () => { done = true; busy(btn); btn.form.requestSubmit ? btn.form.requestSubmit() : btn.form.submit(); };
    const start = e => {
      if (done || (e.type === "keydown" && e.key !== "Enter" && e.key !== " ") || (e.type === "keydown" && e.repeat)) return;
      e.preventDefault();
      btn.classList.add("is-holding");
      timer = setTimeout(confirmed, ms);
    };
    const cancel = () => { if (done) return; clearTimeout(timer); btn.classList.remove("is-holding"); };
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
    if (!Number.isNaN(d.getTime())) t.textContent = d.toLocaleString(document.documentElement.lang || undefined, { dateStyle: "medium", timeStyle: "short" });
  });

  // ---------- copy to clipboard ----------
  $$("[data-copy]").forEach(btn => btn.addEventListener("click", async () => {
    const input = $(btn.dataset.copy);
    try { await navigator.clipboard.writeText(input.value); } catch { input.select(); document.execCommand?.("copy"); }
    const label = $("span", btn); const old = label.textContent;
    label.textContent = btn.dataset.copiedText; setTimeout(() => (label.textContent = old), 1600);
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
    const place = (a, animate) => {
      const prev = JSON.parse(sessionStorage.getItem("tab-ind") || "null");
      const navBox = nav.getBoundingClientRect(), box = a.getBoundingClientRect();
      const left = box.left - navBox.left + nav.scrollLeft, width = box.width;
      ind.style.insetInlineStart = "0";
      ind.style.left = (prev && animate ? prev.left : left) + "px";
      ind.style.width = (prev && animate ? prev.width : width) + "px";
      nav.classList.add("is-ready");
      if (prev && animate && !reduceMotion && (prev.left !== left || prev.width !== width)) {
        const movingRight = left > prev.left;
        requestAnimationFrame(() => {
          ind.style.transition = `left 220ms var(--ease-out) ${movingRight ? 60 : 0}ms, width 220ms var(--ease-out) ${movingRight ? 0 : 60}ms`;
          ind.style.left = left + "px";
          ind.style.width = width + "px";
        });
      }
      sessionStorage.setItem("tab-ind", JSON.stringify({ left, width }));
    };
    place(cur, true);
  });

  // ---------- scrollable tables: fade edges hint at more content ----------
  function fades(el) {
    const max = el.scrollWidth - el.clientWidth;
    const x = Math.abs(el.scrollLeft);
    el.style.setProperty("--fade-start", x > 2 ? "1" : "0");
    el.style.setProperty("--fade-end", max - x > 2 ? "1" : "0");
  }
  const initFades = (scope = document) => $$(".table-scroll", scope).forEach(el => { fades(el); el.addEventListener("scroll", () => fades(el), { passive: true }); });
  initFades();
  addEventListener("resize", () => $$(".table-scroll").forEach(fades));

  // ---------- toast ----------
  const toast = $("[data-toast]");
  if (toast) setTimeout(() => { toast.classList.add("is-leaving"); setTimeout(() => toast.remove(), 200); }, 4000);

  // ---------- chart tooltips: delay only the first one ----------
  $$(".bar-chart").forEach(c => c.addEventListener("pointerover", () => setTimeout(() => c.classList.add("tips-warm"), 350), { once: true }));

  // ---------- dashboard: live search, scroll memory, recently viewed ----------
  const live = $("[data-live-search]");
  if (live) {
    const input = $("input[type=search]", live);
    const tpl = $("#skeleton-rows");
    let timer = null, controller = null, lastQuery = input.value.trim();

    async function load(url, push) {
      controller?.abort();                      // never two requests in flight
      controller = new AbortController();
      const region = $("[data-results]");
      const slowTimer = setTimeout(() => { region.setAttribute("aria-busy", "true"); region.replaceChildren(tpl.content.cloneNode(true)); }, 150);
      try {
        const res = await fetch(url.replace("/Admin?", "/Admin?handler=Rows&").replace(/\/Admin$/, "/Admin?handler=Rows"), { signal: controller.signal, headers: { "X-Requested-With": "fetch" }, credentials: "same-origin" });
        if (!res.ok) throw new Error(String(res.status));
        const html = await res.text();
        clearTimeout(slowTimer);
        const wrap = document.createElement("div");
        wrap.innerHTML = html;
        const next = wrap.firstElementChild;
        if (!reduceMotion) { const tbody = $("tbody", next); if (tbody) { tbody.classList.add("rows-enter"); $$("tr", tbody).slice(0, 8).forEach((tr, i) => (tr.style.animationDelay = i * 50 + "ms")); } }
        $("[data-results]").replaceWith(next);
        initFades(next);
        bindResults();
        history[push ? "pushState" : "replaceState"](null, "", url);
      } catch (err) {
        clearTimeout(slowTimer);
        if (err.name !== "AbortError") window.location.href = url; // fall back to a normal page load
      }
    }

    function buildUrl(q, page) {
      const p = new URLSearchParams();
      if (q) p.set("q", q);
      if (page && page > 1) p.set("page", page);
      const s = p.toString();
      return "/Admin" + (s ? "?" + s : "");
    }

    input.addEventListener("input", () => {
      clearTimeout(timer);
      timer = setTimeout(() => {
        const q = input.value.trim();
        if (q === lastQuery) return;            // no duplicate requests for the same query
        lastQuery = q;
        load(buildUrl(q), false);
      }, 300);
    });
    live.addEventListener("submit", e => { e.preventDefault(); clearTimeout(timer); lastQuery = input.value.trim(); load(buildUrl(lastQuery), false); });

    function bindResults() {
      $$("[data-page-link]").forEach(a => a.addEventListener("click", e => { e.preventDefault(); load(a.getAttribute("href"), true); $("#responses-title").scrollIntoView({ block: "start" }); }));
      $$("[data-clear-search]").forEach(a => a.addEventListener("click", e => { e.preventDefault(); input.value = ""; lastQuery = ""; load("/Admin", false); input.focus(); }));
      $$("[data-remember-scroll]").forEach(a => a.addEventListener("click", () => {
        sessionStorage.setItem("dash-scroll", JSON.stringify({ url: location.pathname + location.search, y: scrollY }));
        const id = a.getAttribute("href").split("/").pop();
        const recent = JSON.parse(sessionStorage.getItem("dash-recent") || "[]").filter(x => x !== id);
        recent.unshift(id);
        sessionStorage.setItem("dash-recent", JSON.stringify(recent.slice(0, 5)));
      }));
    }
    bindResults();
    addEventListener("popstate", () => load(location.pathname + location.search, false));

    // restore scroll position when coming back from a detail page
    const saved = JSON.parse(sessionStorage.getItem("dash-scroll") || "null");
    if (saved && saved.url === location.pathname + location.search) { scrollTo(0, saved.y); sessionStorage.removeItem("dash-scroll"); }

    // recently viewed (ids only, session-scoped: nothing personal is persisted in the browser)
    const recent = JSON.parse(sessionStorage.getItem("dash-recent") || "[]");
    const box = $("[data-recent]");
    if (box && recent.length) {
      const links = $("[data-recent-links]", box);
      recent.forEach(id => { if (!/^\d+$/.test(id)) return; const a = document.createElement("a"); a.href = "/Admin/Edit/" + id; a.textContent = "#" + id; a.className = "tabular"; links.append(a); });
      box.hidden = false;
    }
  }

  // "Back" keeps the list's scroll position by using real history when possible.
  $$("[data-back]").forEach(a => a.addEventListener("click", e => {
    if (document.referrer.startsWith(location.origin + "/Admin") && !document.referrer.includes("/Edit/") && history.length > 1) { e.preventDefault(); history.back(); }
  }));
})();
