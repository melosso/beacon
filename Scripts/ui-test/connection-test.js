// Offline bar: shown once for a stopped server or a gateway error, without toasts, and removed on recovery.
(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  await wait(800);
  const out = [];
  const check = (ok, name) => out.push(`${ok ? "ok  " : "FAIL"} ${name}`);
  const toasts = () => document.querySelectorAll(".toast").length;
  const shown = () => !!document.querySelector("#connectionBar:popover-open");

  check(!shown(), "no bar while the server answers");
  for (const mode of [true, "proxy"]) {
    window.__offline = mode;
    for (const view of ["overview", "audit", "submissions", "workflow"])
      showView(view);
    await wait(300);
    check(
      shown() && toasts() === 0,
      `${mode === true ? "stopped server" : "gateway error"}: one bar, ${toasts()} toasts`,
    );
    check(
      document.querySelectorAll(".connection-bar").length === 1,
      "the page contains one bar",
    );
    window.__offline = false;
    window.__requests = [];
    await wait(5500);
    check(!shown(), "the bar closes on recovery");
    check(
      window.__requests.some((u) => u.includes("/data-policies/tasks")),
      "the current view reloads on recovery",
    );
  }

  showView("new-bucket");
  const input = document.getElementById("newBucketName");
  input.value = "draft";
  input.dispatchEvent(new Event("input", { bubbles: true }));
  window.__offline = true;
  await apiRequest("/api/admin/buckets");
  window.__offline = false;
  await wait(5500);
  check(!shown() && input.value === "draft", "recovery keeps unsaved edits");

  const stub = window.fetch;
  window.fetch = async () => {
    throw new TypeError("Failed to fetch");
  };
  const res = await apiRequest("/api/admin/buckets");
  window.fetch = stub;
  check(
    !shown() && toasts() === 1 && !res.ok,
    "one failed request on a working server shows a toast, not the bar",
  );

  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = [
    `fails=${out.filter((l) => l.startsWith("FAIL")).length}`,
    ...out,
  ].join("\n");
  document.body.append(pre);
})();
