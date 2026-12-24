// Live results wall: re-fetches the server-rendered fragment every few seconds while the tab is visible.
// Only what differs is touched: rebuilding the page would replay every chart's entrance on each check.
(() => {
  "use strict";
  const wall = document.querySelector("[data-live]");
  if (!wall) return;
  const url = wall.dataset.live;
  let delay = 5000, timer = 0, busy = false, last = null;

  /** Makes `from` look like `to` in place. Returns whether anything changed. */
  function patch(from, to) {
    if (from.nodeType !== to.nodeType || from.nodeName !== to.nodeName || from.id !== to.id) { from.replaceWith(to.cloneNode(true)); return true; }
    if (from.nodeType !== Node.ELEMENT_NODE) {
      if (from.nodeValue === to.nodeValue) return false;
      from.nodeValue = to.nodeValue;
      return true;
    }
    let changed = false;
    for (const { name } of [...from.attributes]) if (!to.hasAttribute(name)) { from.removeAttribute(name); changed = true; }
    for (const { name, value } of to.attributes) if (from.getAttribute(name) !== value) { from.setAttribute(name, value); changed = true; }
    return patchChildren(from, to) || changed;
  }
  function patchChildren(from, to) {
    const old = [...from.childNodes], now = [...to.childNodes];
    let changed = old.length !== now.length;
    now.forEach((n, i) => { if (old[i]) changed = patch(old[i], n) || changed; else from.append(n.cloneNode(true)); });
    old.slice(now.length).forEach(n => n.remove());
    return changed;
  }

  function show(html) {
    if (html === last) return;
    last = html;
    wall.classList.add("is-updating"); // new parts appear in place, without the first-paint entrance
    const fresh = document.createElement("template");
    fresh.innerHTML = html;
    if (!patchChildren(wall, fresh.content)) return;
    const dot = document.querySelector(".live-dot");
    dot?.classList.remove("is-new");
    void dot?.offsetWidth; // restarts the single blink
    dot?.classList.add("is-new");
  }

  async function tick() {
    if (busy) return; // returning to the tab mid-request must not start a second loop
    clearTimeout(timer);
    if (document.hidden) { timer = setTimeout(tick, delay); return; }
    busy = true;
    try {
      const res = await fetch(url, { headers: { "X-Requested-With": "fetch" }, cache: "no-store" });
      if (res.ok) { show(await res.text()); delay = 5000; wall.removeAttribute("data-stale"); }
      else if (res.status === 410 || res.status === 404) { delay = 0; return; }
      else delay = Math.min(delay * 2, 60000);
    } catch { delay = Math.min(delay * 2, 60000); wall.setAttribute("data-stale", ""); }
    finally { busy = false; if (delay) timer = setTimeout(tick, delay); }
  }
  timer = setTimeout(tick, delay);
  document.addEventListener("visibilitychange", () => { if (!document.hidden && delay) tick(); });
})();
