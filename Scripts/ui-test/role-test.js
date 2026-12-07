// role: user
// Admin-only controls stay visible for a user: aria-disabled, "Admins only" tooltip, click ignored.
(async () => {
  await new Promise((r) => setTimeout(r, 800));
  const out = [];
  let fails = 0;
  const check = (ok, msg) => {
    if (!ok) fails++;
    out.push(`${ok ? "ok" : "FAIL"} ${msg}`);
  };
  const els = [...document.querySelectorAll("[data-admin-only]")];
  check(els.length >= 14, `${els.length} admin-only controls`);
  for (const el of els) {
    const id = el.id || el.dataset.click;
    check(
      el.checkVisibility?.() !== false ||
        el.closest("dialog, .view:not(.active), .bulk-bar"),
      `${id} not hidden by role`,
    );
    check(el.getAttribute("aria-disabled") === "true", `${id} aria-disabled`);
    check(
      /Admins only/.test(el.dataset.tooltip),
      `${id} tooltip ${el.dataset.tooltip}`,
    );
  }
  const nav = document.getElementById("navWorkflow");
  check(!nav.hidden, "workflow nav visible");
  nav.click();
  await new Promise((r) => setTimeout(r, 200));
  check(
    !document.getElementById("view-workflow").classList.contains("active"),
    "workflow click ignored",
  );
  check(
    document.getElementById("navWorkflow").dataset.tooltip ===
      "Workflow. Admins only.",
    "tooltip keeps label",
  );
  const calls = [];
  const realFetch = window.fetch;
  window.fetch = (url, ...rest) => {
    calls.push(String(url));
    return realFetch(url, ...rest);
  };
  refreshWorkflow();
  await new Promise((r) => setTimeout(r, 100));
  window.fetch = realFetch;
  check(
    !calls.some((u) => u.includes("data-policies/tasks")),
    "live update skips workflow tasks",
  );
  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = `fails=${fails}\n${out.join("\n")}`;
  document.body.append(pre);
})();
