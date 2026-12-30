// Fixed forms (the skills survey and the admin's edit page): checks while typing, progress and the age hint.
// The server checks everything again.
(() => {
  "use strict";
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => Array.from(el.querySelectorAll(s));

  // ---------- inline validation: reward early, punish late ----------
  const emailOk = v => {
    v = v.replace(/\s+/g, "");
    const at = v.lastIndexOf("@");
    if (at < 1 || at !== v.indexOf("@") || at === v.length - 1 || v.length > 254) return false;
    const d = v.slice(at + 1);
    return d.includes(".") && !d.startsWith(".") && !d.endsWith(".") && !d.includes("..");
  };
  const nameOk = v => {
    v = v.trim().replace(/\s+/g, " ");
    return v.length >= 2 && v.length <= 100 && !/[<>]/.test(v) && (v.match(/\p{L}/gu) || []).length >= 2;
  };

  /** "required", "invalid", or null when the field is fine. */
  function check(el) {
    const kind = el.dataset.validate;
    if (kind === "radio") return $$("input[type=radio]", el).some(r => r.checked) ? null : "required";
    if (kind === "checkbox") return el.checked ? null : "required";
    const v = (el.value || "").trim();
    if (!v) return "required";
    if (kind === "email" && !emailOk(v)) return "invalid";
    if (kind === "name" && !nameOk(v)) return "invalid";
    return null;
  }

  const errorEl = el => document.getElementById((el.id || "") + "-error");

  function show(el, problem) {
    const err = errorEl(el);
    el.setAttribute("aria-invalid", problem ? "true" : "false");
    if (el.matches("input, select")) el.classList.toggle("is-valid", !problem && el.dataset.validate !== "checkbox");
    if (!err) return;
    if (problem) err.textContent = (problem === "invalid" && el.dataset.msgInvalid) || el.dataset.msgRequired;
    err.hidden = !problem;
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
      el.addEventListener("change", onLeave);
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

  // ---------- age gate hint ----------
  const age = $("#AgeId");
  const minorHint = $("[data-minor-hint]");
  if (age && minorHint) {
    const syncMinor = () => { minorHint.hidden = !age.selectedOptions[0]?.dataset.minor; };
    age.addEventListener("change", syncMinor);
    syncMinor();
  }

  // ---------- sending ----------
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
      (e.submitter || $("button[type=submit]", form))?.dispatchEvent(new Event("busy:start", { bubbles: true }));
    });
    form.addEventListener("reset", () => setTimeout(() => {
      fields.forEach(f => {
        f.setAttribute("aria-invalid", "false");
        f.classList.remove("is-valid");
        const err = errorEl(f);
        if (err) err.hidden = true;
      });
      updateProgress();
      if (minorHint) minorHint.hidden = true;
    }));
  }
})();
