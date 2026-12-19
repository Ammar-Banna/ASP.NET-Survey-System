// Live results wall: re-fetches the server-rendered fragment every few seconds while the tab is visible.
(() => {
  "use strict";
  const wall = document.querySelector("[data-live]");
  if (!wall) return;
  const url = wall.dataset.live;
  let delay = 5000, timer = 0;
  async function tick() {
    if (document.hidden) { timer = setTimeout(tick, delay); return; }
    try {
      const res = await fetch(url, { headers: { "X-Requested-With": "fetch" }, cache: "no-store" });
      if (res.ok) { wall.innerHTML = await res.text(); delay = 5000; wall.removeAttribute("data-stale"); }
      else if (res.status === 410 || res.status === 404) return;
      else delay = Math.min(delay * 2, 60000);
    } catch { delay = Math.min(delay * 2, 60000); wall.setAttribute("data-stale", ""); }
    timer = setTimeout(tick, delay);
  }
  timer = setTimeout(tick, delay);
  document.addEventListener("visibilitychange", () => { if (!document.hidden) { clearTimeout(timer); tick(); } });
})();
