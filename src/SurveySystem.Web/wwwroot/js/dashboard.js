// Admin dashboard: search while typing, scroll memory, recently viewed. Without it, search and paging are normal page loads.
(() => {
  "use strict";
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => Array.from(el.querySelectorAll(s));

  const live = $("[data-live-search]");
  if (!live) return;
  const reduceMotion = matchMedia("(prefers-reduced-motion: reduce)").matches;
  const recentIds = () => JSON.parse(sessionStorage.getItem("dash-recent") || "[]");
  const input = $("input[type=search]", live);
  const tpl = $("#skeleton-rows");
  let timer = null, controller = null, lastQuery = input.value.trim();

  async function load(url, push) {
    controller?.abort();                      // never two requests in flight
    controller = new AbortController();
    const region = $("[data-results]");
    const slowTimer = setTimeout(() => {
      region.setAttribute("aria-busy", "true");
      region.replaceChildren(tpl.content.cloneNode(true));
    }, 150);
    try {
      const rowsUrl = url.replace("/Admin?", "/Admin?handler=Rows&").replace(/\/Admin$/, "/Admin?handler=Rows");
      const res = await fetch(rowsUrl, { signal: controller.signal, headers: { "X-Requested-With": "fetch" }, credentials: "same-origin" });
      if (!res.ok) throw new Error(String(res.status));
      const html = await res.text();
      clearTimeout(slowTimer);
      const wrap = document.createElement("div");
      wrap.innerHTML = html;
      const next = wrap.firstElementChild;
      if (!reduceMotion) stagger($("tbody", next));
      $("[data-results]").replaceWith(next);
      next.dispatchEvent(new Event("content:added", { bubbles: true }));
      bindResults();
      history[push ? "pushState" : "replaceState"](null, "", url);
    } catch (err) {
      clearTimeout(slowTimer);
      if (err.name !== "AbortError") window.location.href = url; // fall back to a normal page load
    }
  }

  function stagger(tbody) {
    if (!tbody) return;
    tbody.classList.add("rows-enter");
    $$("tr", tbody).slice(0, 8).forEach((tr, i) => { tr.style.animationDelay = i * 50 + "ms"; });
  }

  const searchUrl = q => "/Admin" + (q ? "?" + new URLSearchParams({ q }) : "");

  input.addEventListener("input", () => {
    clearTimeout(timer);
    timer = setTimeout(() => {
      const q = input.value.trim();
      if (q === lastQuery) return;            // no duplicate requests for the same query
      lastQuery = q;
      load(searchUrl(q), false);
    }, 300);
  });
  live.addEventListener("submit", e => {
    e.preventDefault();
    clearTimeout(timer);
    lastQuery = input.value.trim();
    load(searchUrl(lastQuery), false);
  });

  function bindResults() {
    $$("[data-page-link]").forEach(a => a.addEventListener("click", e => {
      e.preventDefault();
      load(a.getAttribute("href"), true);
      $("#responses-title").scrollIntoView({ block: "start" });
    }));
    $$("[data-clear-search]").forEach(a => a.addEventListener("click", e => {
      e.preventDefault();
      input.value = "";
      lastQuery = "";
      load("/Admin", false);
      input.focus();
    }));
    $$("[data-remember-scroll]").forEach(a => a.addEventListener("click", () => {
      sessionStorage.setItem("dash-scroll", JSON.stringify({ url: location.pathname + location.search, y: scrollY }));
      const id = a.getAttribute("href").split("/").pop();
      sessionStorage.setItem("dash-recent", JSON.stringify([id, ...recentIds().filter(x => x !== id)].slice(0, 5)));
    }));
  }
  bindResults();
  addEventListener("popstate", () => load(location.pathname + location.search, false));

  // Restore the scroll position when coming back from a detail page
  const saved = JSON.parse(sessionStorage.getItem("dash-scroll") || "null");
  if (saved && saved.url === location.pathname + location.search) {
    scrollTo(0, saved.y);
    sessionStorage.removeItem("dash-scroll");
  }

  // Recently viewed (ids only, session-scoped: nothing personal is persisted in the browser)
  const recent = recentIds().filter(id => /^\d+$/.test(id));
  const box = $("[data-recent]");
  if (box && recent.length) {
    const links = $("[data-recent-links]", box);
    recent.forEach(id => {
      const a = document.createElement("a");
      a.href = "/Admin/Edit/" + id;
      a.textContent = "#" + id;
      a.className = "tabular";
      links.append(a);
    });
    box.hidden = false;
  }
})();
