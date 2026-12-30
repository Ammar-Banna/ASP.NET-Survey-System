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
      if (el.type === "radio" || el.type === "checkbox") el.checked = kept.includes(el.value);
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
      if ((el.type === "radio" || el.type === "checkbox") ? el.checked : el.value !== "") (answers[el.name] ||= []).push(el.value);
    });
    session.set({ answers, steps: stepping ? history : draft?.steps, token: form.elements.token.value, started: form.elements.started.value, anchor });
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
      default: {
        const inputs = $$("input, select, textarea", q).filter(i => i.name && i.name.startsWith("a."));
        return inputs.some(i => (i.type === "radio" || i.type === "checkbox") ? i.checked : i.value.trim() !== "");
      }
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
    const s = v.trim().replace(/[\u0660-\u0669]/g, c => c.charCodeAt(0) - 0x660).replace(/[\u06F0-\u06F9]/g, c => c.charCodeAt(0) - 0x6F0).replace("٫", ".");
    return /^[-+]?(\d+\.?\d*|\.\d+)$/.test(s) ? Number(s) : NaN;
  };
  // What the server would refuse is said on the spot, not after the last section. Returns the message, or "".
  function problem(q) {
    if (!answered(q)) return q.dataset.required !== "true" ? "" : ["matrix", "ranking", "duel"].includes(q.dataset.type) ? form.dataset.msgComplete : form.dataset.msgRequired;
    if (q.dataset.type === "multi") {
      const n = $$("input:checked", q).length, { minPicks, maxPicks } = $(".choice-list", q).dataset;
      return (minPicks && n < Number(minPicks)) || (maxPicks && n > Number(maxPicks)) ? form.dataset.msgPicks : "";
    }
    if (q.dataset.type === "email") return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test($("input", q).value.trim()) ? "" : form.dataset.msgEmail;
    if (q.dataset.type === "number" || q.dataset.type === "slider") {
      const input = $("input[name]", q), { min, max, step } = (input.closest("[data-slider]") || input).dataset;
      const n = toNumber(input.value), off = step ? (n - Number(min)) / Number(step) : 0;
      return Number.isNaN(n) || (min && n < Number(min)) || (max && n > Number(max)) || Math.abs(off - Math.round(off)) > 1e-6 ? form.dataset.msgNumber : "";
    }
    return "";
  }
  function validate(q, show = true) {
    const message = problem(q), ok = !message;
    const err = $(".field-error", q);
    if (show && err) {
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
    t.addEventListener("input", sync); sync();
  });

  // ---------- slider: a range control on top of the plain number box ----------
  $$("[data-slider]").forEach(box => {
    const input = $("input", box);
    const range = document.createElement("input");
    range.type = "range";
    range.min = box.dataset.min; range.max = box.dataset.max; range.step = box.dataset.step;
    range.className = "range";
    const label = document.querySelector(`label[for="${CSS.escape(input.id)}"]`);
    if (label) range.setAttribute("aria-label", label.innerText.replace("*", "").trim());
    const out = document.createElement("output");
    out.className = "range-value";
    const mid = (Number(box.dataset.min) + Number(box.dataset.max)) / 2;
    const step = Number(box.dataset.step) || 1;
    const snap = v => Math.round((v - Number(box.dataset.min)) / step) * step + Number(box.dataset.min);
    range.value = input.value || String(snap(mid));
    box.classList.toggle("is-untouched", !input.value);
    out.textContent = input.value || "—";
    range.addEventListener("input", () => {
      input.value = range.value; out.textContent = range.value; box.classList.remove("is-untouched");
      input.dispatchEvent(new Event("change", { bubbles: true }));
    });
    input.addEventListener("input", () => { if (input.value) { range.value = input.value; out.textContent = input.value; box.classList.remove("is-untouched"); } });
    box.prepend(range, out);
    input.classList.add("range-number");
  });

  // ---------- ranking: drag or move with buttons; hidden selects carry the ranks ----------
  $$("[data-ranking]").forEach(list => {
    const q = list.closest("[data-q]");
    const items = () => $$(".rank-item", list);
    const commit = () => items().forEach((li, i) => {
      $("select", li).value = String(i + 1);
      $(".rank-pos", li).textContent = String(i + 1);
    });
    const preset = items().every(li => $("select", li).value);
    if (preset) items().sort((a, b) => Number($("select", a).value) - Number($("select", b).value)).forEach(li => list.append(li));
    list.classList.add("is-enhanced");
    items().forEach(li => {
      const pos = document.createElement("span"); pos.className = "rank-pos"; pos.setAttribute("aria-hidden", "true");
      li.prepend(pos);
      const label = $(".rank-label", li).textContent.trim();
      const mk = (dir, text) => {
        const b = document.createElement("button");
        b.type = "button"; b.className = "btn btn-ghost btn-icon rank-move";
        b.setAttribute("aria-label", text + ": " + label);
        b.innerHTML = `<svg class="icon" aria-hidden="true"><use href="#i-arrow-${dir}"></use></svg>`;
        b.addEventListener("click", () => {
          const sib = dir === "up" ? li.previousElementSibling : li.nextElementSibling;
          if (!sib) return;
          dir === "up" ? list.insertBefore(li, sib) : list.insertBefore(sib, li);
          commit(); b.focus();
          q.dispatchEvent(new Event("change", { bubbles: true }));
        });
        return b;
      };
      const tools = document.createElement("span"); tools.className = "rank-tools";
      tools.append(mk("up", list.dataset.up), mk("down", list.dataset.down));
      li.append(tools);
      $("select", li).tabIndex = -1;
      li.draggable = true;
    });
    let dragging = null;
    list.addEventListener("dragstart", e => { dragging = e.target.closest(".rank-item"); dragging?.classList.add("is-dragging"); e.dataTransfer.effectAllowed = "move"; });
    list.addEventListener("dragend", () => { dragging?.classList.remove("is-dragging"); dragging = null; commit(); q.dispatchEvent(new Event("change", { bubbles: true })); });
    list.addEventListener("dragover", e => {
      if (!dragging) return;
      e.preventDefault();
      const after = items().find(li => li !== dragging && e.clientY < li.getBoundingClientRect().top + li.offsetHeight / 2);
      after ? list.insertBefore(dragging, after) : list.append(dragging);
    });
    if (preset || q.dataset.required === "true") commit();
    else items().forEach((li, i) => { $(".rank-pos", li).textContent = String(i + 1); });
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

  function nextIndex(i) {
    const sec = sections[i];
    for (const el of $$("[data-branch]", sec)) {
      let go = null;
      if (el.tagName === "SELECT") go = el.selectedOptions[0]?.dataset.goto;
      else if (el.checked) go = el.dataset.goto;
      if (go) return go === "end" ? -1 : sections.findIndex(s => s.dataset.section === go);
    }
    const n = sec.dataset.next;
    if (n) return n === "end" ? -1 : sections.findIndex(s => s.dataset.section === n);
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
    const backFinal = $("[data-step-back-final]", form);
    if (backFinal) backFinal.hidden = true;
    // progress: sections done so far against the longest path still possible
    let remaining = 0, k = i;
    while ((k = nextIndex(k)) !== -1 && remaining < sections.length) remaining++;
    const total = history.length + remaining;
    if (bar) { bar.style.transform = `scaleX(${history.length / total})`; bar.classList.toggle("is-complete", last); }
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
    (sec.querySelector("h2") || sec).setAttribute("tabindex", "-1");
    (sec.querySelector("h2") || sec).focus({ preventScroll: true });
    sec.scrollIntoView({ block: "start", behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
  }

  function validateSection(sec) {
    const qs = $$("[data-q]", sec);
    const bad = qs.filter(q => !validate(q));
    if (bad.length) {
      const first = $("input, select, textarea, button", bad[0]);
      first?.focus();
      return false;
    }
    return true;
  }

  if (stepping) {
    form.classList.add("is-stepping");
    // Walk the kept steps along the branching again, so a changed survey can never strand anyone.
    if (resuming) for (const step of (draft.steps || []).slice(1)) { if (nextIndex(current()) !== step) break; history.push(step); }
    sections.forEach(sec => {
      $("[data-step-next]", sec)?.addEventListener("click", () => { if (validateSection(sec)) go(nextIndex(current())); });
      $("[data-step-back]", sec)?.addEventListener("click", () => { if (history.length > 1) { history.pop(); refreshStep(); save(); sections[current()].querySelector("h2, input, select")?.focus(); } });
    });
    refreshStep();
  } else {
    $$(".step-actions, .form-progress", form).forEach(el => (el.hidden = true));
    showPath();
  }

  // ---------- switching language: come back to the same question ----------
  if (!preview) {
    // The header and the progress pill stay on screen; a question starts below both.
    const top = () => (document.querySelector(".site-header")?.offsetHeight || 0) + ($(".form-progress", form)?.offsetHeight || 0) + 24;
    $$(".lang-switch").forEach(f => f.addEventListener("submit", () => {
      const seen = $$("[data-q]", form).find(q => q.getClientRects().length && q.getBoundingClientRect().bottom > top() + 40);
      save(scrollY > 0 && seen ? seen.dataset.q : "top");
    }));
    if (resuming && switchedLanguage) {
      save(); // the anchor is used once
      const q = draft.anchor !== "top" && questionEl(draft.anchor);
      if (q && q.getClientRects().length) window.scrollTo({ top: q.getBoundingClientRect().top + scrollY - top(), behavior: "instant" });
    }
  }

  let silenced = [];
  form.addEventListener("submit", e => {
    // Enter in a text box submits the form: before the last section it means "next".
    if (stepping && nextIndex(current()) !== -1) {
      e.preventDefault();
      if (validateSection(sections[current()])) go(nextIndex(current()));
      return;
    }
    if (preview) { e.preventDefault(); return; }
    const applies = stepping ? history : pathFromStart();
    for (const sec of applies.map(i => sections[i])) {
      if (!validateSection(sec)) {
        e.preventDefault();
        if (stepping && sections[current()] !== sec) { while (history.length > 1 && sections[current()] !== sec) history.pop(); refreshStep(); validateSection(sec); }
        return;
      }
    }
    // Answers in sections the respondent skipped are not sent at all.
    silenced = sections.filter((_, i) => !applies.includes(i)).flatMap(s => $$("input, select, textarea", s)).filter(el => !el.disabled);
    silenced.forEach(el => (el.disabled = true));
  });
  addEventListener("pageshow", e => { if (e.persisted) silenced.forEach(el => (el.disabled = false)); });
})();
