// Home page: the example deployment in the hero, and the latest version on the download button.
(() => {
  "use strict";

  // ---- Latest release: show its version and link straight to the MSI ----
  const button = document.querySelector("[data-download]");
  const versionLabel = document.querySelector("[data-version]");
  if (button && versionLabel && window.fetch) {
    fetch("https://api.github.com/repos/LukeHarrison1990/OpenDeploy/releases/latest", { headers: { Accept: "application/vnd.github+json" } })
      .then((r) => (r.ok ? r.json() : null))
      .then((release) => {
        if (!release || !release.tag_name) return;
        versionLabel.textContent = release.tag_name;
        const msi = (release.assets || []).find((a) => /\.msi$/i.test(a.name));
        if (msi) button.href = msi.browser_download_url;
      })
      .catch(() => { /* Keep the link to the releases page. */ });
  }

  // ---- The example deployment ----
  const list = document.querySelector("[data-rows]");
  const summary = document.querySelector("[data-summary]");
  const replay = document.querySelector("[data-replay]");
  if (!list || !summary) return;

  const INSTALL = "Install Google Chrome";
  const STAGES = ["Connecting", "Copying files", INSTALL];
  const AT_ONCE = 4;
  const TICK_MS = 520;

  // How each computer ends up. Most succeed; a few show the other results.
  const outcomes = {
    "LAB3-PC04": ["Skipped", "Already up to date"],
    "LAB3-PC07": ["Failed", INSTALL + ": exit code 1603"],
    "LAB3-PC11": ["Offline", "Not reachable on TCP 445"],
  };
  const names = Array.from({ length: 12 }, (_, i) => "LAB3-PC" + String(i + 1).padStart(2, "0"));

  // Sorted by Status, as the console's Deployments screen does (alphabetically), then by name.
  const byStatus = (a, b) => a.status.localeCompare(b.status) || a.name.localeCompare(b.name);
  const reduceMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  let rows = [];
  let timer = null;

  function make(name) {
    const li = document.createElement("li");
    li.innerHTML = '<span class="pc"></span><span class="pill"></span><span class="step"></span>';
    li.querySelector(".pc").textContent = name;
    // Some computers take longer over the install than others.
    const hold = [0, 2, 1, 3, 0, 1, 2, 0, 3, 1, 0, 2][names.indexOf(name)] || 0;
    return { name, status: "Queued", step: "", stage: -1, hold, li };
  }

  function paint(row) {
    const pill = row.li.querySelector(".pill");
    pill.className = "pill " + row.status;
    pill.textContent = row.status;
    row.li.querySelector(".step").textContent = row.step;
  }

  function finish(row) {
    const [status, step] = outcomes[row.name] || ["Success", "Done"];
    row.status = status;
    row.step = step;
  }

  // Re-sort the rows; animate each one from where it was to where it now belongs.
  function render(changed) {
    const before = new Map(rows.map((r) => [r.name, r.li.getBoundingClientRect().top]));
    rows.forEach(paint);
    rows.sort(byStatus).forEach((r) => list.appendChild(r.li));
    if (reduceMotion) return;
    rows.forEach((r) => {
      const was = before.get(r.name);
      const delta = was - r.li.getBoundingClientRect().top;
      if (was !== undefined && delta) {
        r.li.animate([{ transform: `translateY(${delta}px)` }, { transform: "none" }], { duration: 420, easing: "cubic-bezier(.2,.7,.2,1)" });
      }
      if (changed.has(r)) {
        r.li.classList.remove("changed");
        void r.li.offsetWidth; // restart the highlight
        r.li.classList.add("changed");
      }
    });
  }

  function describe(running) {
    const count = (s) => rows.filter((r) => r.status === s).length;
    const done = rows.filter((r) => r.status !== "Queued" && r.status !== "Running").length;
    if (running) {
      summary.textContent = `Running: ${done} of ${rows.length} computers done.`;
      return;
    }
    const parts = [
      [count("Success"), "succeeded"], [count("Skipped"), "skipped (already up to date)"],
      [count("Failed"), "failed"], [count("Offline"), "offline"],
    ].filter(([n]) => n > 0).map(([n, t]) => `${n} ${t}`);
    summary.textContent = "Finished: " + parts.join(", ") + ".";
  }

  function tick() {
    const changed = new Set();
    // Running computers move on a stage, or finish.
    rows.filter((r) => r.status === "Running").forEach((r) => {
      if (r.step === INSTALL && r.hold > 0) { r.hold -= 1; return; }
      r.stage += 1;
      // An offline computer never gets past connecting; a skipped one stops before installing.
      const end = { Offline: 1, Skipped: 2 }[(outcomes[r.name] || [])[0]] ?? STAGES.length;
      if (r.stage >= end) {
        finish(r);
        changed.add(r);
      } else {
        r.step = STAGES[r.stage];
      }
    });
    // Start queued computers, a few at a time.
    let running = rows.filter((r) => r.status === "Running").length;
    rows.filter((r) => r.status === "Queued").sort((a, b) => a.name.localeCompare(b.name)).forEach((r) => {
      if (running >= AT_ONCE) return;
      r.status = "Running";
      r.stage = 0;
      r.step = STAGES[0];
      running += 1;
    });

    render(changed);
    const stillGoing = rows.some((r) => r.status === "Running" || r.status === "Queued");
    describe(stillGoing);
    if (!stillGoing) {
      clearInterval(timer);
      timer = null;
      if (replay) replay.hidden = false;
    }
  }

  function start() {
    if (timer) clearInterval(timer);
    list.replaceChildren();
    rows = names.map(make);
    if (replay) replay.hidden = true;

    if (reduceMotion) {
      rows.forEach(finish);
      render(new Set());
      describe(false);
      return;
    }
    render(new Set());
    describe(true);
    timer = setInterval(tick, TICK_MS);
  }

  if (replay) replay.addEventListener("click", start);

  // Start when the panel is on screen.
  if ("IntersectionObserver" in window) {
    const seen = new IntersectionObserver((entries) => {
      if (entries.some((e) => e.isIntersecting)) { seen.disconnect(); start(); }
    }, { threshold: 0.3 });
    seen.observe(list);
    // Show the computers straight away, queued, until it starts.
    rows = names.map(make);
    render(new Set());
    describe(true);
  } else {
    start();
  }
})();
