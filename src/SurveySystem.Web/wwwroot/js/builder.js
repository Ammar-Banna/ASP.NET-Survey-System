// Survey builder: edits the draft definition (JSON) and autosaves it. The server validates every save.
// All UI is built with createElement/textContent (never innerHTML with data), so survey text can't inject markup.
(() => {
  "use strict";
  const root = document.getElementById("builder");
  const boot = document.getElementById("builder-data");
  if (!root || !boot) return;
  const data = JSON.parse(boot.textContent);
  const S = (k, ...args) => {
    let s = data.strings[k] ?? k;
    args.forEach((a, i) => { s = s.replace("{" + i + "}", a); });
    return s;
  };
  const def = data.definition;
  const limits = data.limits;
  const statusEl = document.querySelector("[data-save-status]");
  const unpublishedEl = document.querySelector("[data-unpublished]");
  const publishedJson = root.dataset.published || "";
  let revision = root.dataset.revision || "";
  let saveTimer = null, saving = null, dirty = false, conflict = false;
  let refused = false; // the server holds an older copy because the latest edits were not valid

  // ---------- helpers ----------
  const h = (tag, attrs = {}, ...children) => {
    const el = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs)) {
      if (v === null || v === undefined || v === false) continue;
      if (k === "class") el.className = v;
      else if (k === "text") el.textContent = v;
      else if (k.startsWith("on")) el.addEventListener(k.slice(2), v);
      else if (v === true) el.setAttribute(k, "");
      else el.setAttribute(k, v);
    }
    for (const c of children.flat()) if (c !== null && c !== undefined && c !== false) el.append(c.nodeType ? c : document.createTextNode(String(c)));
    return el;
  };
  const icon = name => {
    const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    svg.setAttribute("class", "icon"); svg.setAttribute("aria-hidden", "true");
    const use = document.createElementNS("http://www.w3.org/2000/svg", "use");
    use.setAttribute("href", "#i-" + name);
    svg.append(use);
    return svg;
  };
  let uid = 0;
  const nextId = p => `${p}-${++uid}`;
  const allKeys = () => {
    const keys = new Set();
    def.sections.forEach(s => { keys.add(s.key); s.questions.forEach(q => keys.add(q.key)); });
    return keys;
  };
  const KEY_CHARS = "abcdefghijklmnopqrstuvwxyz0123456789";
  const newKey = (prefix, taken) => {
    for (;;) {
      // Keys are not secrets (the server validates them), but crypto avoids Math.random on principle.
      const k = prefix + Array.from(crypto.getRandomValues(new Uint8Array(5)), b => KEY_CHARS[b % 36]).join("");
      if (!taken.has(k)) return k;
    }
  };
  const optionKey = list => newKey("o", new Set(list.map(o => o.key)));
  const live = h("p", { class: "visually-hidden", "aria-live": "polite" });
  const announce = msg => { live.textContent = ""; setTimeout(() => (live.textContent = msg), 30); };
  const langName = l => (l === "ar" ? "العربية" : "English");
  const langs = () => def.languages.slice().sort((a, b) => (a === def.primary ? -1 : b === def.primary ? 1 : 0));
  const text = (obj, lang) => (obj && obj[lang]) || "";
  const primaryText = obj => text(obj, def.primary) || text(obj, def.languages.find(l => l !== def.primary)) || "";
  const typeIcon = { short_text: "type", long_text: "align", email: "mail", number: "hash", date: "calendar", single: "radio", dropdown: "chevron-down",
    multi: "check-square", scale: "sliders", rating: "star", emoji: "smile", nps: "gauge", slider: "sliders", matrix: "grid", ranking: "list", duel: "swords", statement: "info" };
  const groups = [
    ["Builder.Group.Choice", ["single", "multi", "dropdown"]],
    ["Builder.Group.Text", ["short_text", "long_text", "email", "number", "date"]],
    ["Builder.Group.Scale", ["scale", "rating", "emoji", "nps", "slider"]],
    ["Builder.Group.Advanced", ["matrix", "ranking", "duel", "statement"]],
  ];
  const hasOptions = t => ["single", "dropdown", "multi", "matrix", "ranking", "duel"].includes(t);
  const canBranch = t => t === "single" || t === "dropdown";
  const canScore = t => t === "single" || t === "dropdown" || t === "multi";
  const maxOptions = t => (t === "duel" ? 5 : t === "ranking" ? 10 : t === "matrix" ? 7 : limits.MaxOptions);
  const questionCount = () => def.sections.reduce((n, s) => n + s.questions.length, 0);

  // ---------- save ----------
  function setStatus(key, kind) {
    statusEl.textContent = S(key);
    statusEl.dataset.kind = kind || "";
  }
  function changed() {
    repair();
    dirty = true;
    setStatus("Builder.Status.Unsaved", "pending");
    clearTimeout(saveTimer);
    saveTimer = setTimeout(save, 900);
    if (unpublishedEl && publishedJson) unpublishedEl.hidden = false;
  }
  async function save() {
    if (conflict) return;
    if (saving) { await saving; if (!dirty) return; }
    clearTimeout(saveTimer);
    dirty = false;
    setStatus("Builder.Status.Saving", "pending");
    saving = (async () => {
      try {
        const res = await fetch(root.dataset.api, {
          method: "PUT",
          headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": root.dataset.csrf },
          body: JSON.stringify({ definition: def, revision }),
          credentials: "same-origin",
        });
        if (res.ok) {
          revision = (await res.json()).revision;
          refused = false;
          showIssues([]);
          setStatus(dirty ? "Builder.Status.Unsaved" : "Builder.Status.Saved", dirty ? "pending" : "ok");
        } else if (res.status === 422) {
          const body = await res.json();
          refused = true;
          showIssues(body.issues || []);
          setStatus("Builder.Status.Invalid", "error");
        } else if (res.status === 409) {
          conflict = true;
          setStatus("Builder.Conflict", "error");
          showConflict();
        } else if (res.status === 401 || res.status === 403) {
          setStatus("Builder.Status.SignedOut", "error");
        } else {
          dirty = true;
          setStatus("Builder.Status.Failed", "error");
          saveTimer = setTimeout(save, 5000);
        }
      } catch {
        dirty = true;
        setStatus("Builder.Status.Offline", "error");
        saveTimer = setTimeout(save, 5000);
      }
    })();
    await saving;
    saving = null;
  }
  addEventListener("beforeunload", e => { if (dirty || saving) { e.preventDefault(); e.returnValue = ""; } });
  // Publishing and previewing use the server's copy: flush pending edits first.
  const publishForm = document.querySelector("[data-publish-form]");
  publishForm?.addEventListener("submit", async e => {
    if (!dirty && !saving && !refused && !conflict) return;
    e.preventDefault();
    await save();
    if (!dirty && !refused && !conflict) { publishForm.submit(); return; }
    publishForm.dispatchEvent(new Event("busy:reset"));
    if (!issuesBox.hidden) issuesBox.scrollIntoView({ block: "center" });
  });
  document.querySelector("[data-preview-link]")?.addEventListener("click", async e => {
    if (!dirty && !saving) return;
    e.preventDefault();
    const href = e.currentTarget.href;
    const win = window.open("about:blank", "_blank");
    await save();
    if (win) win.location = href;
  });

  const issuesBox = h("div", { class: "notice notice-danger builder-issues", role: "alert", hidden: true });
  function showIssues(issues) {
    issuesBox.replaceChildren();
    root.querySelectorAll(".has-issue").forEach(el => el.classList.remove("has-issue"));
    if (!issues.length) { issuesBox.hidden = true; return; }
    issuesBox.hidden = false;
    issuesBox.append(icon("alert"), h("div", {}, h("p", { class: "notice-title", text: S("Builder.Status.Invalid") }),
      h("ul", { class: "error-links" }, issues.map(i => h("li", { text: i.message })))));
    issues.forEach(i => { if (i.question) root.querySelector(`[data-qcard="${CSS.escape(i.question)}"]`)?.classList.add("has-issue"); });
  }
  function showConflict() {
    issuesBox.hidden = false;
    issuesBox.replaceChildren(icon("alert"), h("div", {}, h("p", { text: S("Builder.Conflict") }),
      h("button", { type: "button", class: "btn btn-secondary btn-sm", onclick: () => location.reload(), text: S("Builder.Reload") })));
  }

  // ---------- field builders ----------
  // A localized text field: one input per survey language, each with lang/dir so Arabic types right-to-left.
  function textField(label, obj, set, { multiline = false, maxLength = 200, placeholder = null, big = false } = {}) {
    const wrap = h("div", { class: "field b-field" });
    const ls = langs();
    ls.forEach((lang, i) => {
      const id = nextId("t");
      const attrs = {
        id, lang, dir: lang === "ar" ? "rtl" : "ltr", maxlength: maxLength, class: big ? "b-big" : null,
        placeholder: placeholder ? S(placeholder) : null,
        oninput: e => { const o = obj() || {}; o[lang] = e.target.value; set(o); changed(); },
      };
      const input = multiline ? h("textarea", { ...attrs, rows: 2 }) : h("input", attrs);
      input.value = text(obj(), lang);
      const tag = ls.length > 1 ? h("span", { class: "lang-tag", text: lang === "ar" ? "ع" : "EN", title: langName(lang) }) : null;
      wrap.append(h("label", { for: id, class: i === 0 ? "b-label" : "b-label visually-hidden" }, label + (ls.length > 1 ? ` (${langName(lang)})` : "")));
      wrap.append(h("div", { class: "lang-input" }, tag, input));
    });
    return wrap;
  }

  function selectField(label, options, value, onChange, { id = nextId("s"), small = true } = {}) {
    const sel = h("select", { id, class: small ? "select-sm" : null, onchange: e => onChange(e.target.value) },
      options.map(([v, l]) => h("option", { value: v, selected: String(v) === String(value) ? true : null, text: l })));
    return h("div", { class: "field b-field b-inline" }, h("label", { for: id, class: "b-label", text: label }), sel);
  }

  function numberField(label, value, onChange, { step = "any", min = null, max = null } = {}) {
    const id = nextId("n");
    const input = h("input", { id, type: "number", step, min, max, class: "input-short", oninput: e => { onChange(e.target.value === "" ? null : Number(e.target.value)); changed(); } });
    if (value !== null && value !== undefined) input.value = value;
    return h("div", { class: "field b-field b-inline" }, h("label", { for: id, class: "b-label", text: label }), input);
  }

  function toggle(label, checked, onChange, hint = null) {
    const id = nextId("c");
    return h("label", { class: "switch", for: id },
      h("input", { id, type: "checkbox", role: "switch", checked: checked ? true : null, onchange: e => { onChange(e.target.checked); changed(); } }),
      h("span", { class: "switch-track", "aria-hidden": "true" }),
      h("span", { class: "switch-label" }, label, hint ? h("span", { class: "hint", text: hint }) : null));
  }

  const iconButton = (name, label, onClick, extra = "") =>
    h("button", { type: "button", class: "btn btn-ghost btn-icon " + extra, "aria-label": label, title: label, onclick: onClick }, icon(name));

  // ---------- rendering ----------
  let focusAfterRender = null;
  function render() {
    const scrollY = window.scrollY;
    root.replaceChildren(issuesBox, live, renderHeader(), renderSettings(), ...def.sections.map(renderSection),
      h("div", { class: "b-add-section" },
        h("button", { type: "button", class: "btn btn-secondary", disabled: def.sections.length >= limits.maxSections ? true : null, onclick: addSection },
          icon("plus"), h("span", { text: S("Builder.AddSection") }))));
    root.setAttribute("aria-busy", "false");
    if (focusAfterRender) {
      const el = root.querySelector(focusAfterRender);
      focusAfterRender = null;
      if (el) { el.focus({ preventScroll: true }); el.scrollIntoView({ block: "center", behavior: "smooth" }); return; }
    }
    window.scrollTo(0, scrollY);
  }

  function renderHeader() {
    return h("section", { class: "card b-head", "aria-label": S("Builder.SurveyDetails") },
      textField(S("Builder.SurveyTitle"), () => def.title, v => (def.title = v), { maxLength: 200, big: true, placeholder: "Builder.SurveyTitlePlaceholder" }),
      textField(S("Builder.SurveyDescription"), () => def.description, v => (def.description = v), { multiline: true, maxLength: 2000, placeholder: "Builder.DescriptionPlaceholder" }));
  }

  function renderSettings() {
    const st = def.settings;
    const other = def.primary === "ar" ? "en" : "ar";
    const accent = h("div", { class: "accent-picker", role: "radiogroup", "aria-label": S("Builder.Accent") },
      data.accents.map(a => {
        const id = nextId("a");
        return h("label", { class: "accent-swatch accent-" + a, for: id, title: S("Builder.Accent." + a) },
          h("input", { id, type: "radio", name: "accent", value: a, checked: st.accent === a ? true : null, onchange: () => { st.accent = a; changed(); } }),
          h("span", { class: "visually-hidden", text: S("Builder.Accent." + a) }));
      }));
    const details = h("details", { class: "card b-settings", open: data.isNew ? null : null },
      h("summary", {}, icon("settings"), h("span", { text: S("Builder.Settings") }),
        h("span", { class: "muted small b-settings-summary", text: [
          def.languages.length > 1 ? S("Builder.Bilingual") : langName(def.primary),
          st.quiz ? S("Builder.QuizMode") : null,
          st.dedup !== "none" ? S("Builder.Dedup." + st.dedup) : null].filter(Boolean).join(" · ") })),
      h("div", { class: "b-settings-grid" },
        h("div", { class: "stack" },
          selectField(S("Builder.PrimaryLanguage"), [["en", "English"], ["ar", "العربية"]], def.primary, v => {
            def.primary = v;
            if (!def.languages.includes(v)) def.languages = [v];
            changed(); render();
          }),
          toggle(S("Builder.AlsoIn", langName(other)), def.languages.includes(other), on => {
            def.languages = on ? [def.primary, other] : [def.primary];
            render();
          }, S("Builder.AlsoInHint")),
          toggle(S("Builder.QuizMode"), st.quiz, on => { st.quiz = on; render(); }, S("Builder.QuizHint")),
          toggle(S("Builder.ShowProgress"), st.showProgress, on => { st.showProgress = on; })),
        h("div", { class: "stack" },
          selectField(S("Builder.DedupLabel"), ["none", "browser", "email"].map(m => [m, S("Builder.Dedup." + m)]), st.dedup, v => { st.dedup = v; changed(); render(); }, { small: false }),
          h("p", { class: "hint", text: S("Builder.DedupHint." + st.dedup) }),
          h("div", { class: "field b-field" }, h("span", { class: "b-label", text: S("Builder.Accent") }), accent),
          textField(S("Builder.ThankYou"), () => st.thankYou, v => (st.thankYou = v), { multiline: true, maxLength: 1000, placeholder: "Builder.ThankYouPlaceholder" }))));
    return details;
  }

  function targetOptions(sectionIndex, includeNext) {
    const opts = [];
    if (includeNext) opts.push(["", S("Builder.GoNext")]);
    def.sections.forEach((s, i) => { if (i > sectionIndex) opts.push([s.key, S("Builder.GoSection", i + 1, primaryText(s.title) || "")]); });
    opts.push(["end", S("Builder.GoEnd")]);
    return opts;
  }

  function renderSection(section, si) {
    const multi = def.sections.length > 1;
    const head = h("div", { class: "b-section-head" },
      h("h2", { class: "section-title" }, h("span", { class: "step-dot", "aria-hidden": "true", text: si + 1 }), S("Builder.SectionN", si + 1, def.sections.length)),
      h("div", { class: "b-tools" },
        iconButton("arrow-up", S("Builder.MoveSectionUp"), () => moveSection(si, -1), si === 0 ? "is-hidden" : ""),
        iconButton("arrow-down", S("Builder.MoveSectionDown"), () => moveSection(si, 1), si === def.sections.length - 1 ? "is-hidden" : ""),
        multi ? iconButton("trash", S("Builder.DeleteSection"), () => deleteSection(si), "btn-danger-ghost") : null));
    const body = h("div", { class: "b-section-body" });
    if (multi || text(section.title, def.primary)) {
      body.append(textField(S("Builder.SectionTitle"), () => section.title, v => (section.title = v), { maxLength: 200, placeholder: "Builder.SectionTitlePlaceholder" }));
      body.append(textField(S("Builder.SectionDescription"), () => section.description, v => (section.description = v), { multiline: true, maxLength: 2000 }));
    }
    const list = h("ol", { class: "b-questions" }, section.questions.map((q, qi) => renderQuestion(section, si, q, qi)));
    const palette = renderPalette(section, si);
    const after = multi && si < def.sections.length - 1
      ? selectField(S("Builder.AfterSection"), targetOptions(si, true), section.next ?? "", v => { section.next = v || null; changed(); }, { small: false })
      : null;
    return h("section", { class: "card b-section", "data-section": section.key, "aria-label": S("Builder.SectionN", si + 1, def.sections.length) }, head, body, list, palette, after);
  }

  function renderPalette(section, si) {
    const disabled = questionCount() >= limits.MaxQuestions;
    const menu = h("div", { class: "b-palette", role: "group", "aria-label": S("Builder.AddQuestion") },
      groups.map(([g, types]) => h("div", { class: "b-palette-group" },
        h("p", { class: "b-palette-title", text: S(g) }),
        h("div", { class: "b-palette-items" }, types.map(t => h("button", {
          type: "button", class: "b-type", disabled: disabled ? true : null, onclick: () => addQuestion(si, t),
        }, icon(typeIcon[t] || "plus"), h("span", { text: S("Builder.Type." + t) })))))));
    return h("details", { class: "b-add" }, h("summary", { class: "btn btn-secondary" }, icon("plus"), h("span", { text: S("Builder.AddQuestion") })), menu,
      disabled ? h("p", { class: "hint", text: S("Builder.Error.TooManyQuestions", limits.MaxQuestions) }) : null);
  }

  function renderQuestion(section, si, q, qi) {
    const cardId = "qc-" + q.key;
    const typeSel = h("select", { class: "select-sm b-type-select", "aria-label": S("Builder.QuestionType"), onchange: e => changeType(q, e.target.value) },
      groups.map(([g, types]) => h("optgroup", { label: S(g) }, types.map(t => h("option", { value: t, selected: q.type === t ? true : null, text: S("Builder.Type." + t) })))));
    const tools = h("div", { class: "b-tools" },
      iconButton("arrow-up", S("Builder.MoveUp"), () => moveQuestion(si, qi, -1), si === 0 && qi === 0 ? "is-hidden" : ""),
      iconButton("arrow-down", S("Builder.MoveDown"), () => moveQuestion(si, qi, 1), si === def.sections.length - 1 && qi === section.questions.length - 1 ? "is-hidden" : ""),
      iconButton("copy", S("Builder.DuplicateQuestion"), () => duplicateQuestion(si, qi)),
      iconButton("trash", S("Builder.DeleteQuestion"), () => deleteQuestion(si, qi), "btn-danger-ghost"));
    const card = h("li", { class: "b-question", id: cardId, "data-qcard": q.key },
      h("div", { class: "b-q-head" }, h("span", { class: "b-q-icon", "aria-hidden": "true" }, icon(typeIcon[q.type] || "plus")), typeSel, tools),
      textField(q.type === "statement" ? S("Builder.StatementText") : S("Builder.QuestionTitle"), () => q.title, v => (q.title = v), { maxLength: 500, placeholder: "Builder.QuestionPlaceholder" }));
    if (q.description || q.type === "statement") card.append(textField(S("Builder.QuestionDescription"), () => q.description, v => (q.description = v), { multiline: true, maxLength: 1000 }));
    if (q.type !== "statement") card.append(renderTypeEditor(q, si));
    const foot = h("div", { class: "b-q-foot" });
    if (q.type !== "statement") foot.append(toggle(S("Builder.Required"), !!q.required, on => { q.required = on; }));
    if (!q.description && q.type !== "statement")
      foot.append(h("button", { type: "button", class: "btn btn-ghost btn-sm", onclick: () => { q.description = {}; focusAfterRender = `#${cardId} textarea`; render(); } }, icon("plus"), h("span", { text: S("Builder.AddDescription") })));
    if (q.title && /\{\{q:/.test(JSON.stringify(q.title))) foot.append(h("span", { class: "badge", text: S("Builder.PipingOn") }));
    card.append(foot);
    if (def.settings.quiz && canScore(q.type)) card.append(renderQuiz(q));
    return card;
  }

  function renderTypeEditor(q, si) {
    const box = h("div", { class: "b-type-editor" });
    if (hasOptions(q.type)) {
      if (q.type === "matrix") box.append(renderOptionList(q, q.rows, "Builder.Rows", "Builder.Row", limits.MaxMatrixRows, si, false));
      box.append(renderOptionList(q, q.options, q.type === "matrix" ? "Builder.Columns" : "Builder.Options", q.type === "matrix" ? "Builder.Column" : "Builder.Option", maxOptions(q.type), si, true));
      if (q.type === "duel") box.append(h("p", { class: "hint", text: S("Builder.DuelHint", pairsCount(q.options.length)) }));
      if (q.type === "ranking") box.append(h("p", { class: "hint", text: S("Builder.RankingHint") }));
      if (q.type === "multi") {
        const n = q.options.length;
        const picks = [["", S("Builder.Any")]].concat(Array.from({ length: n }, (_, i) => [i + 1, String(i + 1)]));
        box.append(h("div", { class: "b-row" },
          selectField(S("Builder.MinPicks"), picks, q.minPicks ?? "", v => setPicks(q, "minPicks", v)),
          selectField(S("Builder.MaxPicks"), picks, q.maxPicks ?? "", v => setPicks(q, "maxPicks", v))));
      }
    }
    const labels = () => h("div", { class: "b-row b-labels" },
      textField(S("Builder.MinLabel"), () => q.minLabel, v => (q.minLabel = v), { maxLength: 200 }),
      textField(S("Builder.MaxLabel"), () => q.maxLabel, v => (q.maxLabel = v), { maxLength: 200 }));
    switch (q.type) {
      case "scale":
        box.append(h("div", { class: "b-row" },
          selectField(S("Builder.From"), [[0, "0"], [1, "1"]], q.min ?? 1, v => { q.min = Number(v); changed(); render(); }),
          selectField(S("Builder.To"), Array.from({ length: 10 }, (_, i) => [i + 2, String(i + 2)]), q.max ?? 5, v => { q.max = Number(v); changed(); render(); })),
          scalePreview(q.min ?? 1, q.max ?? 5), labels());
        break;
      case "rating":
        box.append(selectField(S("Builder.Stars"), Array.from({ length: 8 }, (_, i) => [i + 3, String(i + 3)]), q.max ?? 5, v => { q.max = Number(v); changed(); render(); }),
          h("p", { class: "b-preview-stars", "aria-hidden": "true", text: "★".repeat(q.max ?? 5) }));
        break;
      case "emoji":
        box.append(h("p", { class: "b-preview-emoji", "aria-hidden": "true", text: "😞 🙁 😐 🙂 😄" }));
        break;
      case "nps":
        box.append(scalePreview(0, 10), labels());
        break;
      case "slider":
        box.append(h("div", { class: "b-row" },
          numberField(S("Builder.Min"), q.min ?? 0, v => (q.min = v)),
          numberField(S("Builder.Max"), q.max ?? 100, v => (q.max = v)),
          numberField(S("Builder.Step"), q.step ?? 1, v => (q.step = v), { min: "0" })), labels());
        break;
      case "number":
        box.append(h("div", { class: "b-row" },
          numberField(S("Builder.MinOptional"), q.min, v => (q.min = v)),
          numberField(S("Builder.MaxOptional"), q.max, v => (q.max = v))));
        break;
      case "short_text": case "long_text": case "email": case "date":
        box.append(h("p", { class: "b-answer-preview", "aria-hidden": "true", text: S("Builder.AnswerPreview." + q.type) }));
        break;
    }
    return box;
  }

  const pairsCount = n => (n * (n - 1)) / 2;
  const scalePreview = (from, to) => h("div", { class: "b-scale-preview", "aria-hidden": "true" },
    Array.from({ length: to - from + 1 }, (_, i) => h("span", { text: String(from + i) })));

  function renderOptionList(q, list, titleKey, itemKey, max, si, isOptions) {
    const branch = isOptions && canBranch(q.type) && def.sections.length > 1 && si < def.sections.length - 1;
    const quiz = isOptions && def.settings.quiz && canScore(q.type);
    const ul = h("ol", { class: "b-options" }, list.map((o, oi) => {
      const row = h("li", { class: "b-option" },
        h("span", { class: "b-option-mark " + (q.type === "multi" ? "is-square" : ""), "aria-hidden": "true" }),
        textField(S(itemKey, oi + 1), () => o.label, v => (o.label = v), { maxLength: 200 }));
      if (quiz) {
        const id = nextId("k");
        row.append(h("label", { class: "b-correct", for: id, title: S("Builder.CorrectAnswer") },
          h("input", { id, type: "checkbox", checked: o.correct ? true : null, onchange: e => {
            if (q.type !== "multi" && e.target.checked) list.forEach(x => (x.correct = false));
            o.correct = e.target.checked; changed(); render();
          } }), icon("check"), h("span", { class: "visually-hidden", text: S("Builder.CorrectAnswer") })));
      }
      if (branch) {
        const sel = h("select", { class: "select-sm b-goto", "aria-label": S("Builder.GoToFor", primaryText(o.label) || S(itemKey, oi + 1)),
          onchange: e => { o.goto = e.target.value || null; changed(); } },
          targetOptions(si, true).map(([v, l]) => h("option", { value: v, selected: (o.goto ?? "") === v ? true : null, text: v === "" ? S("Builder.GoNextShort") : l })));
        row.append(h("span", { class: "b-goto-wrap" }, icon("corner"), sel));
      }
      row.append(h("span", { class: "b-option-tools" },
        iconButton("arrow-up", S("Builder.MoveUp"), () => { [list[oi - 1], list[oi]] = [list[oi], list[oi - 1]]; changed(); render(); }, oi === 0 ? "is-hidden" : ""),
        iconButton("x", S("Builder.RemoveOption"), () => { list.splice(oi, 1); changed(); render(); announce(S("Builder.Removed")); }, "btn-danger-ghost")));
      return row;
    }));
    const add = h("button", { type: "button", class: "btn btn-ghost btn-sm b-add-option", disabled: list.length >= max ? true : null, onclick: () => {
      list.push({ key: optionKey(list), label: {} });
      focusAfterRender = `[data-qcard="${CSS.escape(q.key)}"] .b-options${isOptions ? ":last-of-type" : ""} .b-option:last-child input`;
      changed(); render();
    } }, icon("plus"), h("span", { text: S(isOptions ? (q.type === "matrix" ? "Builder.AddColumn" : "Builder.AddOption") : "Builder.AddRow") }));
    return h("div", { class: "b-option-block" }, h("p", { class: "b-label", text: S(titleKey) }), ul, add);
  }

  function renderQuiz(q) {
    return h("div", { class: "b-quiz" },
      h("p", { class: "b-label" }, icon("award"), S("Builder.QuizSettings")),
      h("div", { class: "b-row" },
        numberField(S("Builder.Points"), q.points ?? 1, v => (q.points = Math.max(0, Math.min(100, Math.round(v ?? 0)))), { step: "1", min: "0", max: "100" })),
      textField(S("Builder.Explanation"), () => q.explanation, v => (q.explanation = v), { multiline: true, maxLength: 1000, placeholder: "Builder.ExplanationPlaceholder" }),
      q.options.some(o => o.correct) ? null : h("p", { class: "hint hint-warning", text: S("Builder.PickCorrect") }));
  }

  // ---------- mutations ----------
  function blankQuestion(type) {
    const keys = allKeys();
    const q = { key: newKey("q", keys), type, title: {}, required: false, options: [], rows: [], points: 1 };
    if (hasOptions(type)) {
      const n = type === "duel" ? 3 : 2;
      for (let i = 0; i < n; i++) { const o = { key: optionKey(q.options), label: {} }; o.label[def.primary] = S("Builder.Option", i + 1); q.options.push(o); }
    }
    if (type === "matrix") {
      for (let i = 0; i < 2; i++) { const r = { key: optionKey(q.rows), label: {} }; r.label[def.primary] = S("Builder.Row", i + 1); q.rows.push(r); }
    }
    if (type === "scale") { q.min = 1; q.max = 5; }
    if (type === "rating") q.max = 5;
    if (type === "slider") { q.min = 0; q.max = 100; q.step = 1; }
    return q;
  }
  function addQuestion(si, type) {
    if (questionCount() >= limits.MaxQuestions) return;
    const q = blankQuestion(type);
    def.sections[si].questions.push(q);
    focusAfterRender = `[data-qcard="${CSS.escape(q.key)}"] .b-field input`;
    changed(); render();
    announce(S("Builder.Added", S("Builder.Type." + type)));
  }
  function changeType(q, type) {
    const old = q.type;
    q.type = type;
    if (hasOptions(type) && q.options.length < 2) {
      while (q.options.length < 2) { const o = { key: optionKey(q.options), label: {} }; o.label[def.primary] = S("Builder.Option", q.options.length + 1); q.options.push(o); }
    }
    if (type === "duel" && q.options.length > 5) q.options.length = 5;
    if (type === "ranking" && q.options.length > 10) q.options.length = 10;
    if (type === "matrix" && q.options.length > 7) q.options.length = 7;
    if (type === "matrix" && !q.rows.length) for (let i = 0; i < 2; i++) { const r = { key: optionKey(q.rows), label: {} }; r.label[def.primary] = S("Builder.Row", i + 1); q.rows.push(r); }
    if (!canBranch(type)) q.options.forEach(o => (o.goto = null));
    if (!canScore(type)) q.options.forEach(o => (o.correct = false));
    if (type === "scale") { q.min = [0, 1].includes(q.min) ? q.min : 1; q.max = q.max >= 2 && q.max <= 11 ? q.max : 5; }
    if (type === "rating") q.max = q.max >= 3 && q.max <= 10 ? q.max : 5;
    if (type === "slider" && (q.min ?? 0) >= (q.max ?? 100)) { q.min = 0; q.max = 100; q.step = 1; }
    if (type === "statement") q.required = false;
    focusAfterRender = `[data-qcard="${CSS.escape(q.key)}"] .b-type-select`;
    changed(); render();
    announce(S("Builder.TypeChanged", S("Builder.Type." + old), S("Builder.Type." + type)));
  }
  function setPicks(q, which, value) {
    q[which] = value ? Number(value) : null;
    const asked = JSON.stringify([q.minPicks, q.maxPicks]);
    changed();
    if (asked !== JSON.stringify([q.minPicks, q.maxPicks])) render(); // repaired: show what was really kept
  }
  function moveQuestion(si, qi, dir) {
    const sec = def.sections[si];
    const q = sec.questions[qi];
    if (dir < 0 && qi > 0) [sec.questions[qi - 1], sec.questions[qi]] = [q, sec.questions[qi - 1]];
    else if (dir > 0 && qi < sec.questions.length - 1) [sec.questions[qi + 1], sec.questions[qi]] = [q, sec.questions[qi + 1]];
    else if (dir < 0 && si > 0) { sec.questions.splice(qi, 1); def.sections[si - 1].questions.push(q); }
    else if (dir > 0 && si < def.sections.length - 1) { sec.questions.splice(qi, 1); def.sections[si + 1].questions.unshift(q); }
    else return;
    focusAfterRender = `[data-qcard="${CSS.escape(q.key)}"] [aria-label="${CSS.escape(dir < 0 ? S("Builder.MoveUp") : S("Builder.MoveDown"))}"]`;
    changed(); render();
    announce(S(dir < 0 ? "Builder.MovedUp" : "Builder.MovedDown"));
  }
  function duplicateQuestion(si, qi) {
    if (questionCount() >= limits.MaxQuestions) return;
    const copy = JSON.parse(JSON.stringify(def.sections[si].questions[qi]));
    copy.key = newKey("q", allKeys());
    def.sections[si].questions.splice(qi + 1, 0, copy);
    focusAfterRender = `[data-qcard="${CSS.escape(copy.key)}"] .b-field input`;
    changed(); render();
    announce(S("Builder.Duplicated"));
  }
  function deleteQuestion(si, qi) {
    const sec = def.sections[si];
    const removed = sec.questions.splice(qi, 1)[0];
    changed(); render();
    undoToast(S("Builder.QuestionDeleted"), () => { sec.questions.splice(qi, 0, removed); changed(); render(); });
  }
  function addSection() {
    const s = { key: newKey("s", allKeys()), title: {}, questions: [] };
    s.title[def.primary] = "";
    def.sections.push(s);
    focusAfterRender = `[data-section="${CSS.escape(s.key)}"] .b-field input`;
    changed(); render();
  }
  function moveSection(si, dir) {
    const to = si + dir;
    if (to < 0 || to >= def.sections.length) return;
    [def.sections[si], def.sections[to]] = [def.sections[to], def.sections[si]];
    changed(); render();
    announce(S(dir < 0 ? "Builder.MovedUp" : "Builder.MovedDown"));
  }
  function deleteSection(si) {
    const removed = def.sections.splice(si, 1)[0];
    changed(); render();
    undoToast(S("Builder.SectionDeleted"), () => { def.sections.splice(si, 0, removed); changed(); render(); });
  }
  // An edit in one place can break a rule in another, where no control would be left to fix it. So after every edit:
  // branches that now point backwards or nowhere are dropped, and "pick N" limits shrink with the options.
  function repair() {
    const index = new Map(def.sections.map((s, i) => [s.key, i]));
    def.sections.forEach((s, i) => {
      const ok = t => t === "end" || (index.has(t) && index.get(t) > i);
      if (s.next && !ok(s.next)) s.next = null;
      s.questions.forEach(q => {
        q.options.forEach(o => { if (o.goto && !ok(o.goto)) o.goto = null; });
        const most = q.options.length || null;
        if (q.maxPicks > most) q.maxPicks = most;
        if (q.minPicks > (q.maxPicks ?? most)) q.minPicks = q.maxPicks ?? most;
      });
    });
  }

  function undoToast(message, undo) {
    document.querySelector(".toast.b-undo")?.remove();
    const btn = h("button", { type: "button", class: "btn btn-ghost btn-sm", text: S("Builder.Undo") });
    const t = h("div", { class: "toast b-undo", role: "status" }, h("span", { text: message }), btn);
    document.body.append(t);
    const timer = setTimeout(() => t.remove(), 7000);
    btn.addEventListener("click", () => { clearTimeout(timer); t.remove(); undo(); announce(S("Builder.Restored")); });
  }

  // ---------- go ----------
  def.settings = def.settings || {};
  def.settings.dedup = def.settings.dedup || "none";
  def.settings.accent = def.settings.accent || "blue";
  if (def.settings.showProgress === undefined) def.settings.showProgress = true;
  def.sections.forEach(s => s.questions.forEach(q => { q.options = q.options || []; q.rows = q.rows || []; }));
  render();
  if (data.isNew) {
    const first = root.querySelector(".b-head input");
    first?.focus(); first?.select();
  }
})();
