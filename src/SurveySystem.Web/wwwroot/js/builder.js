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
    for (const c of children.flat()) if (c !== null && c !== undefined && c !== false) el.append(c); // strings become text nodes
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
  const cardOf = key => `[data-qcard="${CSS.escape(key)}"]`;
  const optionKey = list => newKey("o", new Set(list.map(o => o.key)));
  const live = h("p", { class: "visually-hidden", "aria-live": "polite" });
  const announce = msg => { live.textContent = ""; setTimeout(() => (live.textContent = msg), 30); };
  const langName = l => (l === "ar" ? "العربية" : "English");
  const langs = () => def.languages.slice().sort((a, b) => (a === def.primary ? -1 : b === def.primary ? 1 : 0));
  const text = (obj, lang) => (obj && obj[lang]) || "";
  const primaryText = obj => text(obj, def.primary) || text(obj, def.languages.find(l => l !== def.primary)) || "";
  const typeIcon = {
    single: "radio", multi: "check-square", dropdown: "chevron-down",
    short_text: "type", long_text: "align", email: "mail", number: "hash", date: "calendar",
    scale: "sliders", rating: "star", emoji: "smile", nps: "gauge", slider: "sliders",
    matrix: "grid", ranking: "list", duel: "swords", statement: "info",
  };
  const groups = [
    ["Builder.Group.Choice", ["single", "multi", "dropdown"]],
    ["Builder.Group.Text", ["short_text", "long_text", "email", "number", "date"]],
    ["Builder.Group.Scale", ["scale", "rating", "emoji", "nps", "slider"]],
    ["Builder.Group.Advanced", ["matrix", "ranking", "duel", "statement"]],
  ];
  const hasOptions = t => ["single", "dropdown", "multi", "matrix", "ranking", "duel"].includes(t);
  const canBranch = t => t === "single" || t === "dropdown";
  const canScore = t => t === "single" || t === "dropdown" || t === "multi";
  const maxOptions = t => ({ duel: 5, ranking: 10, matrix: 7 })[t] ?? limits.MaxOptions;
  const questionCount = () => def.sections.reduce((n, s) => n + s.questions.length, 0);

  // ---------- save ----------
  function setStatus(key, kind) {
    statusEl.textContent = S(key);
    statusEl.dataset.kind = kind || "";
  }
  /** An edit that the field itself already shows. */
  function changed() {
    repair();
    dirty = true;
    setStatus("Builder.Status.Unsaved", "pending");
    clearTimeout(saveTimer);
    saveTimer = setTimeout(save, 900);
    if (unpublishedEl && publishedJson) unpublishedEl.hidden = false;
  }
  /** An edit that changes which controls there are. */
  function update() {
    changed();
    render();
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
    issuesBox.append(icon("alert"), h("div", {},
      h("p", { class: "notice-title", text: S("Builder.Status.Invalid") }),
      h("ul", { class: "error-links" }, issues.map(i => h("li", { text: i.message })))));
    issues.filter(i => i.question).forEach(i => root.querySelector(cardOf(i.question))?.classList.add("has-issue"));
  }
  function showConflict() {
    issuesBox.hidden = false;
    issuesBox.replaceChildren(icon("alert"), h("div", {},
      h("p", { text: S("Builder.Conflict") }),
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
        oninput: e => { set({ ...obj(), [lang]: e.target.value }); changed(); },
      };
      const input = multiline ? h("textarea", { ...attrs, rows: 2 }) : h("input", attrs);
      input.value = text(obj(), lang);
      const several = ls.length > 1;
      wrap.append(
        h("label", { for: id, class: i === 0 ? "b-label" : "b-label visually-hidden" }, label + (several ? ` (${langName(lang)})` : "")),
        h("div", { class: "lang-input" },
          several ? h("span", { class: "lang-tag", text: lang === "ar" ? "ع" : "EN", title: langName(lang) }) : null, input));
    });
    return wrap;
  }

  function selectField(label, options, value, onChange, { id = nextId("s"), small = true } = {}) {
    const sel = h("select", { id, class: small ? "select-sm" : null, onchange: e => onChange(e.target.value) },
      options.map(([v, l]) => h("option", { value: v, selected: String(v) === String(value), text: l })));
    return h("div", { class: "field b-field b-inline" }, h("label", { for: id, class: "b-label", text: label }), sel);
  }

  function numberField(label, value, onChange, { step = "any", min = null, max = null } = {}) {
    const id = nextId("n");
    const input = h("input", {
      id, type: "number", step, min, max, class: "input-short",
      oninput: e => { onChange(e.target.value === "" ? null : Number(e.target.value)); changed(); },
    });
    if (value !== null && value !== undefined) input.value = value;
    return h("div", { class: "field b-field b-inline" }, h("label", { for: id, class: "b-label", text: label }), input);
  }

  function toggle(label, checked, onChange, hint = null) {
    const id = nextId("c");
    return h("label", { class: "switch", for: id },
      h("input", { id, type: "checkbox", role: "switch", checked: checked, onchange: e => { onChange(e.target.checked); changed(); } }),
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
        h("button", { type: "button", class: "btn btn-secondary", disabled: def.sections.length >= limits.maxSections, onclick: addSection },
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
      textField(S("Builder.SurveyTitle"), () => def.title, v => (def.title = v),
        { big: true, placeholder: "Builder.SurveyTitlePlaceholder" }),
      textField(S("Builder.SurveyDescription"), () => def.description, v => (def.description = v),
        { multiline: true, maxLength: 2000, placeholder: "Builder.DescriptionPlaceholder" }));
  }

  function renderSettings() {
    const st = def.settings;
    const other = def.primary === "ar" ? "en" : "ar";
    const summary = [
      def.languages.length > 1 ? S("Builder.Bilingual") : langName(def.primary),
      st.quiz ? S("Builder.QuizMode") : null,
      st.dedup !== "none" ? S("Builder.Dedup." + st.dedup) : null,
    ].filter(Boolean).join(" · ");
    return h("details", { class: "card b-settings" },
      h("summary", {}, icon("settings"), h("span", { text: S("Builder.Settings") }),
        h("span", { class: "muted small b-settings-summary", text: summary })),
      h("div", { class: "b-settings-grid" },
        h("div", { class: "stack" },
          selectField(S("Builder.PrimaryLanguage"), [["en", "English"], ["ar", "العربية"]], def.primary, v => {
            def.primary = v;
            if (!def.languages.includes(v)) def.languages = [v];
            update();
          }),
          toggle(S("Builder.AlsoIn", langName(other)), def.languages.includes(other), on => {
            def.languages = on ? [def.primary, other] : [def.primary];
            render();
          }, S("Builder.AlsoInHint")),
          toggle(S("Builder.QuizMode"), st.quiz, on => { st.quiz = on; render(); }, S("Builder.QuizHint")),
          toggle(S("Builder.ShowProgress"), st.showProgress, on => { st.showProgress = on; })),
        h("div", { class: "stack" },
          selectField(S("Builder.DedupLabel"), ["none", "browser", "email"].map(m => [m, S("Builder.Dedup." + m)]), st.dedup,
            v => { st.dedup = v; update(); }, { small: false }),
          h("p", { class: "hint", text: S("Builder.DedupHint." + st.dedup) }),
          h("div", { class: "field b-field" }, h("span", { class: "b-label", text: S("Builder.Accent") }), renderAccents(st)),
          textField(S("Builder.ThankYou"), () => st.thankYou, v => (st.thankYou = v),
            { multiline: true, maxLength: 1000, placeholder: "Builder.ThankYouPlaceholder" }))));
  }

  function renderAccents(st) {
    return h("div", { class: "accent-picker", role: "radiogroup", "aria-label": S("Builder.Accent") }, data.accents.map(a => {
      const id = nextId("a");
      return h("label", { class: "accent-swatch accent-" + a, for: id, title: S("Builder.Accent." + a) },
        h("input", { id, type: "radio", name: "accent", value: a, checked: st.accent === a, onchange: () => { st.accent = a; changed(); } }),
        h("span", { class: "visually-hidden", text: S("Builder.Accent." + a) }));
    }));
  }

  /** Where an answer or a section may lead: the next section, any later one, or the end. */
  const targetOptions = sectionIndex => [
    ["", S("Builder.GoNext")],
    ...def.sections.map((s, i) => [s.key, S("Builder.GoSection", i + 1, primaryText(s.title))]).slice(sectionIndex + 1),
    ["end", S("Builder.GoEnd")],
  ];

  function renderSection(section, si) {
    const multi = def.sections.length > 1;
    const head = h("div", { class: "b-section-head" },
      h("h2", { class: "section-title" },
        h("span", { class: "step-dot", "aria-hidden": "true", text: si + 1 }), S("Builder.SectionN", si + 1, def.sections.length)),
      h("div", { class: "b-tools" },
        iconButton("arrow-up", S("Builder.MoveSectionUp"), () => moveSection(si, -1), si === 0 ? "is-hidden" : ""),
        iconButton("arrow-down", S("Builder.MoveSectionDown"), () => moveSection(si, 1), si === def.sections.length - 1 ? "is-hidden" : ""),
        multi ? iconButton("trash", S("Builder.DeleteSection"), () => deleteSection(si), "btn-danger-ghost") : null));
    const body = h("div", { class: "b-section-body" });
    if (multi || text(section.title, def.primary)) {
      body.append(
        textField(S("Builder.SectionTitle"), () => section.title, v => (section.title = v), { placeholder: "Builder.SectionTitlePlaceholder" }),
        textField(S("Builder.SectionDescription"), () => section.description, v => (section.description = v), { multiline: true, maxLength: 2000 }));
    }
    const list = h("ol", { class: "b-questions" }, section.questions.map((q, qi) => renderQuestion(section, si, q, qi)));
    const after = multi && si < def.sections.length - 1
      ? selectField(S("Builder.AfterSection"), targetOptions(si), section.next ?? "",
        v => { section.next = v || null; changed(); }, { small: false })
      : null;
    return h("section", { class: "card b-section", "data-section": section.key, "aria-label": S("Builder.SectionN", si + 1, def.sections.length) },
      head, body, list, renderPalette(si), after);
  }

  function renderPalette(si) {
    const disabled = questionCount() >= limits.MaxQuestions;
    const menu = h("div", { class: "b-palette", role: "group", "aria-label": S("Builder.AddQuestion") },
      groups.map(([g, types]) => h("div", { class: "b-palette-group" },
        h("p", { class: "b-palette-title", text: S(g) }),
        h("div", { class: "b-palette-items" }, types.map(t => h("button", {
          type: "button", class: "b-type", disabled: disabled, onclick: () => addQuestion(si, t),
        }, icon(typeIcon[t] || "plus"), h("span", { text: S("Builder.Type." + t) })))))));
    return h("details", { class: "b-add" },
      h("summary", { class: "btn btn-secondary" }, icon("plus"), h("span", { text: S("Builder.AddQuestion") })), menu,
      disabled ? h("p", { class: "hint", text: S("Builder.Error.TooManyQuestions", limits.MaxQuestions) }) : null);
  }

  function renderQuestion(section, si, q, qi) {
    const statement = q.type === "statement";
    const isFirst = si === 0 && qi === 0;
    const isLast = si === def.sections.length - 1 && qi === section.questions.length - 1;
    const typeSelect = h("select",
      { class: "select-sm b-type-select", "aria-label": S("Builder.QuestionType"), onchange: e => changeType(q, e.target.value) },
      groups.map(([g, types]) => h("optgroup", { label: S(g) },
        types.map(t => h("option", { value: t, selected: q.type === t, text: S("Builder.Type." + t) })))));
    const tools = h("div", { class: "b-tools" },
      iconButton("arrow-up", S("Builder.MoveUp"), () => moveQuestion(si, qi, -1), isFirst ? "is-hidden" : ""),
      iconButton("arrow-down", S("Builder.MoveDown"), () => moveQuestion(si, qi, 1), isLast ? "is-hidden" : ""),
      iconButton("copy", S("Builder.DuplicateQuestion"), () => duplicateQuestion(si, qi)),
      iconButton("trash", S("Builder.DeleteQuestion"), () => deleteQuestion(si, qi), "btn-danger-ghost"));
    return h("li", { class: "b-question", id: "qc-" + q.key, "data-qcard": q.key },
      h("div", { class: "b-q-head" }, h("span", { class: "b-q-icon", "aria-hidden": "true" }, icon(typeIcon[q.type] || "plus")), typeSelect, tools),
      textField(S(statement ? "Builder.StatementText" : "Builder.QuestionTitle"), () => q.title, v => (q.title = v),
        { maxLength: 500, placeholder: "Builder.QuestionPlaceholder" }),
      q.description || statement
        ? textField(S("Builder.QuestionDescription"), () => q.description, v => (q.description = v), { multiline: true, maxLength: 1000 })
        : null,
      statement ? null : renderTypeEditor(q, si),
      renderQuestionFoot(q, statement),
      def.settings.quiz && canScore(q.type) ? renderQuiz(q) : null);
  }

  function renderQuestionFoot(q, statement) {
    const addDescription = () => {
      q.description = {};
      focusAfterRender = `${cardOf(q.key)} textarea`;
      render();
    };
    const usesEarlierAnswer = /\{\{q:/.test(JSON.stringify(q.title));
    return h("div", { class: "b-q-foot" },
      statement ? null : toggle(S("Builder.Required"), !!q.required, on => { q.required = on; }),
      statement || q.description ? null : h("button", { type: "button", class: "btn btn-ghost btn-sm", onclick: addDescription },
        icon("plus"), h("span", { text: S("Builder.AddDescription") })),
      usesEarlierAnswer ? h("span", { class: "badge", text: S("Builder.PipingOn") }) : null);
  }

  function renderTypeEditor(q, si) {
    const box = h("div", { class: "b-type-editor" });
    const rows = { title: "Builder.Rows", item: "Builder.Row", add: "Builder.AddRow" };
    const columns = { title: "Builder.Columns", item: "Builder.Column", add: "Builder.AddColumn" };
    const options = { title: "Builder.Options", item: "Builder.Option", add: "Builder.AddOption" };
    if (q.type === "matrix") box.append(renderOptionList(q, si, q.rows, rows, limits.MaxMatrixRows));
    if (hasOptions(q.type)) box.append(renderOptionList(q, si, q.options, q.type === "matrix" ? columns : options, maxOptions(q.type)));
    const labels = () => h("div", { class: "b-row b-labels" },
      textField(S("Builder.MinLabel"), () => q.minLabel, v => (q.minLabel = v), { maxLength: 200 }),
      textField(S("Builder.MaxLabel"), () => q.maxLabel, v => (q.maxLabel = v), { maxLength: 200 }));
    switch (q.type) {
      case "duel":
        box.append(h("p", { class: "hint", text: S("Builder.DuelHint", pairsCount(q.options.length)) }));
        break;
      case "ranking":
        box.append(h("p", { class: "hint", text: S("Builder.RankingHint") }));
        break;
      case "multi": {
        const picks = [["", S("Builder.Any")], ...numbers(1, q.options.length)];
        box.append(h("div", { class: "b-row" },
          selectField(S("Builder.MinPicks"), picks, q.minPicks ?? "", v => setPicks(q, "minPicks", v)),
          selectField(S("Builder.MaxPicks"), picks, q.maxPicks ?? "", v => setPicks(q, "maxPicks", v))));
        break;
      }
      case "scale":
        box.append(h("div", { class: "b-row" },
          selectField(S("Builder.From"), numbers(0, 1), q.min ?? 1, v => { q.min = Number(v); update(); }),
          selectField(S("Builder.To"), numbers(2, 11), q.max ?? 5, v => { q.max = Number(v); update(); })),
          scalePreview(q.min ?? 1, q.max ?? 5), labels());
        break;
      case "rating":
        box.append(selectField(S("Builder.Stars"), numbers(3, 10), q.max ?? 5, v => { q.max = Number(v); update(); }),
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

  /** Choices for a select: every whole number from one to the other. */
  const numbers = (from, to) => Array.from({ length: to - from + 1 }, (_, i) => [from + i, String(from + i)]);
  const pairsCount = n => (n * (n - 1)) / 2;
  const scalePreview = (from, to) => h("div", { class: "b-scale-preview", "aria-hidden": "true" },
    numbers(from, to).map(([, label]) => h("span", { text: label })));

  /** The choices of a question, or the rows of a matrix. `words` names the string keys. */
  function renderOptionList(q, si, list, words, max) {
    const isOptions = list === q.options;
    const canJump = isOptions && canBranch(q.type) && si < def.sections.length - 1;
    const hasAnswerKey = isOptions && def.settings.quiz && canScore(q.type);
    const items = list.map((o, oi) => h("li", { class: "b-option", "data-option": o.key },
      h("span", { class: "b-option-mark " + (q.type === "multi" ? "is-square" : ""), "aria-hidden": "true" }),
      textField(S(words.item, oi + 1), () => o.label, v => (o.label = v)),
      hasAnswerKey ? renderCorrect(q, o) : null,
      canJump ? renderJump(o, si, primaryText(o.label) || S(words.item, oi + 1)) : null,
      h("span", { class: "b-option-tools" },
        iconButton("arrow-up", S("Builder.MoveUp"), () => { swap(list, oi, oi - 1); update(); }, oi === 0 ? "is-hidden" : ""),
        iconButton("x", S("Builder.RemoveOption"), () => { list.splice(oi, 1); update(); announce(S("Builder.Removed")); }, "btn-danger-ghost"))));
    const add = () => {
      const key = optionKey(list);
      list.push({ key, label: {} });
      focusAfterRender = `${cardOf(q.key)} [data-option="${key}"] input`;
      update();
    };
    return h("div", { class: "b-option-block" },
      h("p", { class: "b-label", text: S(words.title) }),
      h("ol", { class: "b-options" }, items),
      h("button", { type: "button", class: "btn btn-ghost btn-sm b-add-option", disabled: list.length >= max, onclick: add },
        icon("plus"), h("span", { text: S(words.add) })));
  }

  /** Quiz: marks the right answer. Only a multiple choice can have several. */
  function renderCorrect(q, o) {
    const id = nextId("k");
    const mark = e => {
      if (q.type !== "multi" && e.target.checked) q.options.forEach(x => (x.correct = false));
      o.correct = e.target.checked;
      update();
    };
    return h("label", { class: "b-correct", for: id, title: S("Builder.CorrectAnswer") },
      h("input", { id, type: "checkbox", checked: o.correct, onchange: mark }), icon("check"),
      h("span", { class: "visually-hidden", text: S("Builder.CorrectAnswer") }));
  }

  /** Branching: where this answer leads. */
  function renderJump(o, si, name) {
    const jump = e => { o.goto = e.target.value || null; changed(); };
    return h("span", { class: "b-goto-wrap" }, icon("corner"),
      h("select", { class: "select-sm b-goto", "aria-label": S("Builder.GoToFor", name), onchange: jump },
        targetOptions(si).map(([value, label]) =>
          h("option", { value, selected: (o.goto ?? "") === value, text: value === "" ? S("Builder.GoNextShort") : label }))));
  }

  function renderQuiz(q) {
    return h("div", { class: "b-quiz" },
      h("p", { class: "b-label" }, icon("award"), S("Builder.QuizSettings")),
      h("div", { class: "b-row" },
        numberField(S("Builder.Points"), q.points ?? 1, v => (q.points = Math.max(0, Math.min(100, Math.round(v ?? 0)))),
          { step: "1", min: "0", max: "100" })),
      textField(S("Builder.Explanation"), () => q.explanation, v => (q.explanation = v),
        { multiline: true, maxLength: 1000, placeholder: "Builder.ExplanationPlaceholder" }),
      q.options.some(o => o.correct) ? null : h("p", { class: "hint hint-warning", text: S("Builder.PickCorrect") }));
  }

  // ---------- mutations ----------
  const swap = (list, a, b) => { [list[a], list[b]] = [list[b], list[a]]; };
  /** Adds "Option 1", "Option 2"… until there are at least n. */
  function fillUp(list, n, wordKey) {
    while (list.length < n) list.push({ key: optionKey(list), label: { [def.primary]: S(wordKey, list.length + 1) } });
  }
  function blankQuestion(type) {
    const q = { key: newKey("q", allKeys()), type, title: {}, required: false, options: [], rows: [], points: 1 };
    if (hasOptions(type)) fillUp(q.options, type === "duel" ? 3 : 2, "Builder.Option");
    if (type === "matrix") fillUp(q.rows, 2, "Builder.Row");
    if (type === "scale") { q.min = 1; q.max = 5; }
    if (type === "rating") q.max = 5;
    if (type === "slider") { q.min = 0; q.max = 100; q.step = 1; }
    return q;
  }
  function addQuestion(si, type) {
    if (questionCount() >= limits.MaxQuestions) return;
    const q = blankQuestion(type);
    def.sections[si].questions.push(q);
    focusAfterRender = `${cardOf(q.key)} .b-field input`;
    update();
    announce(S("Builder.Added", S("Builder.Type." + type)));
  }
  function changeType(q, type) {
    const old = q.type;
    q.type = type;
    if (hasOptions(type)) {
      fillUp(q.options, 2, "Builder.Option");
      q.options.splice(maxOptions(type));
    }
    if (type === "matrix" && !q.rows.length) fillUp(q.rows, 2, "Builder.Row");
    if (!canBranch(type)) q.options.forEach(o => (o.goto = null));
    if (!canScore(type)) q.options.forEach(o => (o.correct = false));
    if (type === "scale") {
      q.min = [0, 1].includes(q.min) ? q.min : 1;
      q.max = q.max >= 2 && q.max <= 11 ? q.max : 5;
    }
    if (type === "rating") q.max = q.max >= 3 && q.max <= 10 ? q.max : 5;
    if (type === "slider" && (q.min ?? 0) >= (q.max ?? 100)) { q.min = 0; q.max = 100; q.step = 1; }
    if (type === "statement") q.required = false;
    focusAfterRender = `${cardOf(q.key)} .b-type-select`;
    update();
    announce(S("Builder.TypeChanged", S("Builder.Type." + old), S("Builder.Type." + type)));
  }
  function setPicks(q, which, value) {
    q[which] = value ? Number(value) : null;
    const asked = JSON.stringify([q.minPicks, q.maxPicks]);
    changed();
    if (asked !== JSON.stringify([q.minPicks, q.maxPicks])) render(); // repaired: show what was really kept
  }
  /** One place up (-1) or down (1); past the edge of a section, into the neighbouring one. */
  function moveQuestion(si, qi, dir) {
    const list = def.sections[si].questions;
    const neighbour = def.sections[si + dir]?.questions;
    const q = list[qi];
    if (list[qi + dir]) swap(list, qi, qi + dir);
    else if (neighbour) {
      list.splice(qi, 1);
      neighbour.splice(dir < 0 ? neighbour.length : 0, 0, q);
    } else return;
    focusAfterRender = `${cardOf(q.key)} [aria-label="${CSS.escape(S(dir < 0 ? "Builder.MoveUp" : "Builder.MoveDown"))}"]`;
    update();
    announce(S(dir < 0 ? "Builder.MovedUp" : "Builder.MovedDown"));
  }
  function duplicateQuestion(si, qi) {
    if (questionCount() >= limits.MaxQuestions) return;
    const copy = JSON.parse(JSON.stringify(def.sections[si].questions[qi]));
    copy.key = newKey("q", allKeys());
    def.sections[si].questions.splice(qi + 1, 0, copy);
    focusAfterRender = `${cardOf(copy.key)} .b-field input`;
    update();
    announce(S("Builder.Duplicated"));
  }
  function deleteQuestion(si, qi) {
    const sec = def.sections[si];
    const removed = sec.questions.splice(qi, 1)[0];
    update();
    undoToast(S("Builder.QuestionDeleted"), () => { sec.questions.splice(qi, 0, removed); update(); });
  }
  function addSection() {
    const s = { key: newKey("s", allKeys()), title: { [def.primary]: "" }, questions: [] };
    def.sections.push(s);
    focusAfterRender = `[data-section="${CSS.escape(s.key)}"] .b-field input`;
    update();
  }
  function moveSection(si, dir) {
    if (!def.sections[si + dir]) return;
    swap(def.sections, si, si + dir);
    update();
    announce(S(dir < 0 ? "Builder.MovedUp" : "Builder.MovedDown"));
  }
  function deleteSection(si) {
    const removed = def.sections.splice(si, 1)[0];
    update();
    undoToast(S("Builder.SectionDeleted"), () => { def.sections.splice(si, 0, removed); update(); });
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
    btn.addEventListener("click", () => {
      clearTimeout(timer);
      t.remove();
      undo();
      announce(S("Builder.Restored"));
    });
  }

  // ---------- go ----------
  def.settings = { dedup: "none", accent: "blue", showProgress: true, ...def.settings };
  def.sections.forEach(s => s.questions.forEach(q => { q.options ||= []; q.rows ||= []; }));
  render();
  if (data.isNew) {
    const first = root.querySelector(".b-head input");
    first?.focus(); first?.select();
  }
})();
