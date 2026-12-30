// Answer page enhancements. Without this file every section shows and the server applies branching itself,
// so the result is the same: this script only makes it nicer (one section at a time, live piping, sliders,
// drag-to-rank, one duel at a time, inline required checks).
(() => {
  "use strict";
  const form = document.querySelector("[data-respond]");
  if (!form) return;
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => Array.from(el.querySelectorAll(s));
  const sections = $$("[data-section]", form);
  const hasServerErrors = !!$(".notice-danger", form);
  const preview = form.dataset.preview === "true";
  let stepping = sections.length > 1 && !hasServerErrors;
  const history = [0];
  const fieldName = (q, part) => "a." + q + (part !== undefined ? "." + part : "");
  const isChoice = el => el.type === "radio" || el.type === "checkbox";
  const tpl = (s, ...a) => a.reduce((acc, v, i) => acc.replace("{" + i + "}", v), s || "");

  // ---------- unfinished answers survive a refresh and a language switch, and nothing else ----------
  // Kept in this tab only. site.js drops them on any other page; opening the survey afresh drops them here.
  const draftKey = "survey-draft:" + location.pathname;
  const session = {
    get() { try { return JSON.parse(sessionStorage.getItem(draftKey)); } catch { return null; } },
    set(v) { try { sessionStorage.setItem(draftKey, JSON.stringify(v)); } catch { /* storage blocked: go on without */ } },
    drop() { try { sessionStorage.removeItem(draftKey); } catch { /* same */ } },
  };
  const isAnswer = el => el.name && (el.name.startsWith("a.") || el.name === "respondent_email");
  const draft = preview ? null : session.get();
  const switchedLanguage = !!draft?.anchor;
  const reloaded = performance.getEntriesByType("navigation")[0]?.type === "reload" || document.wasDiscarded === true;
  const resuming = !!draft && !hasServerErrors && (switchedLanguage || reloaded);
  if (!preview && !resuming && !hasServerErrors) session.drop();
  if (resuming) {
    Array.from(form.elements).filter(isAnswer).forEach(el => {
      const kept = draft.answers[el.name] || [];
      if (isChoice(el)) el.checked = kept.includes(el.value);
      else el.value = kept[0] ?? "";
      if (el.type === "date") el.dispatchEvent(new Event("input"));
    });
    // The same submission key, so sending again after a lost connection still counts once.
    form.elements.token.value = draft.token;
    form.elements.started.value = draft.started;
  }
  function save(anchor) {
    if (preview) return;
    const answers = {};
    Array.from(form.elements).filter(isAnswer).forEach(el => {
      if (isChoice(el) ? el.checked : el.value !== "") (answers[el.name] ||= []).push(el.value);
    });
    const { token, started } = form.elements;
    session.set({ answers, steps: stepping ? history : draft?.steps, token: token.value, started: started.value, anchor });
  }

  // ---------- answers ----------
  const questionEl = key => form.querySelector(`[data-q="${CSS.escape(key)}"]`);
  function answered(q) {
    const type = q.dataset.type, key = q.dataset.q;
    if (key === "respondent_email") return !!$("input", q).value.trim();
    switch (type) {
      case "matrix": return $$("tbody tr", q).every(tr => $$("input[type=radio]", tr).some(r => r.checked));
      case "ranking": return $$("select", q).every(s => s.value);
      case "duel": return $$("[data-duel]", q).every(f => $$("input", f).some(r => r.checked));
      default: return $$("input, select, textarea", q)
        .filter(i => i.name.startsWith("a."))
        .some(i => isChoice(i) ? i.checked : i.value.trim() !== "");
    }
  }
  function display(key) {
    const q = questionEl(key);
    if (!q) return "";
    const checked = $$("input:checked", q).map(i => i.closest("label")?.innerText.trim() || i.value);
    if (checked.length) return checked.join(", ");
    const sel = $("select", q);
    if (sel && sel.value) return sel.options[sel.selectedIndex].text;
    const input = $("input:not([type=radio]):not([type=checkbox]):not([type=range]), textarea", q);
    return input ? input.value.trim() : "";
  }

  // ---------- piping: {{q:key}} placeholders follow the earlier answer ----------
  const pipes = $$("[data-pipe]", form);
  const syncPipes = () => pipes.forEach(p => { p.textContent = display(p.dataset.pipe) || "…"; });

  // ---------- checks for one question ----------
  // Same digits and decimal mark the server accepts.
  const toNumber = v => {
    const s = v.trim()
      .replace(/[\u0660-\u0669]/g, c => c.charCodeAt(0) - 0x660)
      .replace(/[\u06F0-\u06F9]/g, c => c.charCodeAt(0) - 0x6F0)
      .replace("٫", ".");
    return /^[-+]?(\d+\.?\d*|\.\d+)$/.test(s) ? Number(s) : NaN;
  };
  function picksOk(q) {
    const n = $$("input:checked", q).length, { minPicks, maxPicks } = $(".choice-list", q).dataset;
    return !(minPicks && n < Number(minPicks)) && !(maxPicks && n > Number(maxPicks));
  }
  function numberOk(q) {
    const input = $("input[name]", q), { min, max, step } = (input.closest("[data-slider]") || input).dataset;
    const n = toNumber(input.value);
    const steps = step ? (n - Number(min)) / Number(step) : 0;
    return !Number.isNaN(n) && !(min && n < Number(min)) && !(max && n > Number(max)) && Math.abs(steps - Math.round(steps)) <= 1e-6;
  }
  // What the server would refuse is said on the spot, not after the last section. Returns the message, or "".
  function problem(q) {
    const { type, required } = q.dataset, msg = form.dataset;
    if (!answered(q)) {
      if (required !== "true") return "";
      return ["matrix", "ranking", "duel"].includes(type) ? msg.msgComplete : msg.msgRequired;
    }
    if (type === "multi") return picksOk(q) ? "" : msg.msgPicks;
    if (type === "email") return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test($("input", q).value.trim()) ? "" : msg.msgEmail;
    if (type === "number" || type === "slider") return numberOk(q) ? "" : msg.msgNumber;
    return "";
  }
  function validate(q) {
    const message = problem(q), ok = !message;
    const err = $(".field-error", q);
    if (err) {
      err.hidden = ok;
      if (!ok) err.textContent = message;
      q.setAttribute("aria-invalid", ok ? "false" : "true");
    }
    return ok;
  }
  form.addEventListener("change", e => {
    const q = e.target.closest("[data-q]");
    if (q && q.getAttribute("aria-invalid") === "true") validate(q);
    syncPipes();
    if (stepping) refreshStep();
    else showPath();
    save();
  });
  form.addEventListener("input", e => {
    const q = e.target.closest("[data-q]");
    if (q && q.getAttribute("aria-invalid") === "true" && answered(q)) validate(q);
    if (pipes.length) syncPipes();
    save();
  });

  // ---------- "pick up to N": at the limit the other boxes lock until one is unchecked ----------
  $$("[data-max-picks]", form).forEach(list => {
    const max = Number(list.dataset.maxPicks);
    if (!max) return;
    const boxes = $$("input", list), hint = $(".hint", list.closest("[data-q]")), usual = hint.textContent;
    const sync = () => {
      const full = boxes.filter(b => b.checked).length >= max && max < boxes.length;
      boxes.forEach(b => { b.disabled = full && !b.checked; });
      hint.textContent = full ? hint.dataset.full : usual;
    };
    list.addEventListener("change", sync);
    sync();
  });

  // ---------- textarea counters ----------
  $$("textarea[data-counter]").forEach(t => {
    const max = Number(t.getAttribute("maxlength")) || 2000;
    const c = document.createElement("p");
    c.className = "hint counter";
    c.setAttribute("aria-live", "polite");
    t.after(c);
    const sync = () => { const left = max - t.value.length; c.textContent = left < 200 ? String(left) : ""; };
    t.addEventListener("input", sync);
    sync();
  });

  // ---------- slider: a range control on top of the plain number box ----------
  $$("[data-slider]").forEach(box => {
    const input = $("input", box);
    const range = document.createElement("input");
    const { min, max, step } = box.dataset;
    Object.assign(range, { type: "range", className: "range", min, max, step });
    const label = document.querySelector(`label[for="${CSS.escape(input.id)}"]`);
    if (label) range.setAttribute("aria-label", label.innerText.replace("*", "").trim());
    const out = document.createElement("output");
    out.className = "range-value";
    // Untouched, the handle rests on the step nearest the middle.
    const size = Number(step) || 1;
    const middle = Number(min) + Math.round((Number(max) - Number(min)) / 2 / size) * size;
    range.value = input.value || String(middle);
    box.classList.toggle("is-untouched", !input.value);
    out.textContent = input.value || "—";
    const show = value => {
      out.textContent = value;
      box.classList.remove("is-untouched");
    };
    range.addEventListener("input", () => {
      input.value = range.value;
      show(range.value);
      input.dispatchEvent(new Event("change", { bubbles: true }));
    });
    input.addEventListener("input", () => {
      if (!input.value) return;
      range.value = input.value;
      show(input.value);
    });
    box.prepend(range, out);
    input.classList.add("range-number");
  });

  // ---------- ranking: drag or move with buttons; hidden selects carry the ranks ----------
  $$("[data-ranking]").forEach(list => {
    const q = list.closest("[data-q]");
    const items = () => $$(".rank-item", list);
    const rank = li => Number($("select", li).value);
    const number = () => items().forEach((li, i) => { $(".rank-pos", li).textContent = String(i + 1); });
    const commit = () => {
      items().forEach((li, i) => { $("select", li).value = String(i + 1); });
      number();
    };
    const commitAndTell = () => {
      commit();
      q.dispatchEvent(new Event("change", { bubbles: true }));
    };
    const preset = items().every(rank);
    if (preset) items().sort((a, b) => rank(a) - rank(b)).forEach(li => list.append(li));
    list.classList.add("is-enhanced");
    items().forEach(li => {
      const pos = document.createElement("span");
      pos.className = "rank-pos";
      pos.setAttribute("aria-hidden", "true");
      li.prepend(pos);
      const label = $(".rank-label", li).textContent.trim();
      const moveButton = (dir, text) => {
        const b = document.createElement("button");
        b.type = "button";
        b.className = "btn btn-ghost btn-icon rank-move";
        b.setAttribute("aria-label", text + ": " + label);
        b.innerHTML = `<svg class="icon" aria-hidden="true"><use href="#i-arrow-${dir}"></use></svg>`;
        b.addEventListener("click", () => {
          const other = dir === "up" ? li.previousElementSibling : li.nextElementSibling;
          if (!other) return;
          if (dir === "up") other.before(li);
          else other.after(li);
          b.focus();
          commitAndTell();
        });
        return b;
      };
      const tools = document.createElement("span");
      tools.className = "rank-tools";
      tools.append(moveButton("up", list.dataset.up), moveButton("down", list.dataset.down));
      li.append(tools);
      $("select", li).tabIndex = -1;
      li.draggable = true;
    });
    let dragging = null;
    list.addEventListener("dragstart", e => {
      dragging = e.target.closest(".rank-item");
      dragging?.classList.add("is-dragging");
      e.dataTransfer.effectAllowed = "move";
    });
    list.addEventListener("dragend", () => {
      dragging?.classList.remove("is-dragging");
      dragging = null;
      commitAndTell();
    });
    list.addEventListener("dragover", e => {
      if (!dragging) return;
      e.preventDefault();
      const after = items().find(li => li !== dragging && e.clientY < li.getBoundingClientRect().top + li.offsetHeight / 2);
      list.insertBefore(dragging, after ?? null);
    });
    if (preset || q.dataset.required === "true") commit();
    else number();
  });

  // ---------- duels: one pair at a time, then all of them for review ----------
  $$("[data-duels]").forEach(box => {
    const duels = $$("[data-duel]", box);
    const progress = $("[data-duel-progress]", box);
    const show = () => {
      const next = duels.findIndex(d => !$$("input", d).some(i => i.checked));
      duels.forEach((d, i) => { d.hidden = next !== -1 && i !== next; });
      box.classList.toggle("is-done", next === -1);
      if (progress) progress.textContent = next === -1 ? "✓" : tpl(progress.dataset.template, next + 1, duels.length);
    };
    box.addEventListener("change", () => setTimeout(show, 220));
    show();
  });

  syncPipes();

  // ---------- one section at a time, following the branching ----------
  const submitRow = $("[data-submit-row]", form);
  const bar = $("[data-step-bar]", form);
  const label = $("[data-step-label]", form);
  const current = () => history[history.length - 1];

  /** The section after this one, given its answers; -1 when it is the last. */
  function nextIndex(i) {
    const sec = sections[i];
    const jumps = $$("[data-branch]", sec).map(el =>
      el.tagName === "SELECT" ? el.selectedOptions[0]?.dataset.goto : el.checked && el.dataset.goto);
    const target = jumps.find(Boolean) || sec.dataset.next;
    if (target === "end") return -1;
    if (target) return sections.findIndex(s => s.dataset.section === target);
    return i + 1 < sections.length ? i + 1 : -1;
  }

  /** Sections on the way from the start, given the answers so far. The server follows the same path. */
  function pathFromStart() {
    const path = [0];
    for (let k = nextIndex(0); k !== -1 && path.length < sections.length; k = nextIndex(k)) path.push(k);
    return path;
  }
  // All sections at once (after a server error): show only the ones that apply, or a skipped question would block sending.
  function showPath() {
    const path = pathFromStart();
    sections.forEach((s, k) => { s.hidden = !path.includes(k); });
  }

  function refreshStep() {
    const i = current();
    const last = nextIndex(i) === -1;
    sections.forEach((s, k) => { s.hidden = k !== i; });
    const sec = sections[i];
    $("[data-step-next]", sec).hidden = last;
    $("[data-step-back]", sec).hidden = history.length === 1;
    submitRow.hidden = !last;
    // Progress: sections done so far against the longest path still possible
    let remaining = 0, k = i;
    while ((k = nextIndex(k)) !== -1 && remaining < sections.length) remaining++;
    const total = history.length + remaining;
    if (bar) {
      bar.style.transform = `scaleX(${history.length / total})`;
      bar.classList.toggle("is-complete", last);
    }
    if (label) label.textContent = tpl(form.dataset.stepText, history.length, total);
  }

  function go(to) {
    sections[current()].classList.remove("is-entering");
    if (to === -1) return;
    history.push(to);
    refreshStep();
    save();
    const sec = sections[to];
    sec.classList.add("is-entering");
    const start = $("h2", sec) || sec;
    start.setAttribute("tabindex", "-1");
    start.focus({ preventScroll: true });
    sec.scrollIntoView({ block: "start", behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
  }

  function back() {
    if (history.length === 1) return;
    history.pop();
    refreshStep();
    save();
    $("h2, input, select", sections[current()])?.focus();
  }

  /** Shows every problem in the section and puts the cursor on the first. */
  function validateSection(sec) {
    const bad = $$("[data-q]", sec).filter(q => !validate(q));
    if (bad.length) $("input, select, textarea, button", bad[0])?.focus();
    return !bad.length;
  }
  function next() {
    if (validateSection(sections[current()])) go(nextIndex(current()));
  }

  if (stepping) {
    form.classList.add("is-stepping");
    // Walk the kept steps along the branching again, so a changed survey can never strand anyone.
    for (const step of (resuming && draft.steps || []).slice(1)) {
      if (nextIndex(current()) !== step) break;
      history.push(step);
    }
    $$("[data-step-next]", form).forEach(b => b.addEventListener("click", next));
    $$("[data-step-back]", form).forEach(b => b.addEventListener("click", back));
    refreshStep();
  } else {
    $$(".step-actions, .form-progress", form).forEach(el => (el.hidden = true));
    showPath();
  }

  // ---------- switching language: come back to the same question ----------
  if (!preview) {
    // The header and the progress pill stay on screen; a question starts below both.
    const height = el => el?.offsetHeight || 0;
    const top = () => height($(".site-header")) + height($(".form-progress", form)) + 24;
    $$(".lang-switch").forEach(f => f.addEventListener("submit", () => {
      const seen = $$("[data-q]", form).find(q => q.getClientRects().length && q.getBoundingClientRect().bottom > top() + 40);
      save(scrollY > 0 && seen ? seen.dataset.q : "top");
    }));
    if (resuming && switchedLanguage) {
      save(); // the anchor is used once
      const q = draft.anchor !== "top" && questionEl(draft.anchor);
      if (q && q.getClientRects().length)
        window.scrollTo({ top: q.getBoundingClientRect().top + scrollY - top(), behavior: "instant" });
    }
  }

  let silenced = [];
  form.addEventListener("submit", e => {
    // Enter in a text box submits the form: before the last section it means "next".
    if (stepping && nextIndex(current()) !== -1) {
      e.preventDefault();
      next();
      return;
    }
    if (preview) { e.preventDefault(); return; }
    const applies = stepping ? history : pathFromStart();
    const bad = applies.find(i => !validateSection(sections[i]));
    if (bad !== undefined) {
      e.preventDefault();
      if (stepping && current() !== bad) {
        history.length = history.indexOf(bad) + 1;
        refreshStep();
        validateSection(sections[bad]); // again, now that it can take the focus
      }
      return;
    }
    // Answers in sections the respondent skipped are not sent at all.
    silenced = sections.filter((_, i) => !applies.includes(i))
      .flatMap(s => $$("input, select, textarea", s))
      .filter(el => !el.disabled);
    silenced.forEach(el => (el.disabled = true));
    $("[type=submit]", submitRow)?.dispatchEvent(new Event("busy:start", { bubbles: true }));
  });
  addEventListener("pageshow", e => { if (e.persisted) silenced.forEach(el => (el.disabled = false)); });
})();
