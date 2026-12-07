(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  await wait(800);
  FAKE["/api/admin/database/optimize"] = {
    supported: true,
    running: false,
    lastRun: {
      finishedAt: "2026-12-04T03:00:00Z",
      durationMs: 4200,
      sizeBefore: 734003200,
      sizeAfter: 524288000,
      vacuumed: true,
    },
  };
  appSettings.optimizationCron = "0 3 * * 0";
  showView("settings");
  await wait(300);
  openOptimizationSheet();
  await wait(300);
  const sheet = document.getElementById("optimizationSheet");
  const status = document.getElementById("optimizationStatus").textContent;
  const open = sheet.open;
  const lastRun =
    status.startsWith("Last run") &&
    status.includes("700.0 MB to 500.0 MB") &&
    status.includes("4.2 s");
  const cron =
    document.getElementById("setting-optimizationCron").value === "0 3 * * 0";
  const runnable = !document.getElementById("btnRunOptimization").disabled;
  closeOptimizationSheet(true);

  FAKE["/api/admin/database/optimize"] = {
    supported: false,
    running: false,
    lastRun: null,
  };
  document.getElementById("setting-enableOptimization").checked = false;
  await loadOptimizationStatus();
  const unsupported =
    document.getElementById("setting-enableOptimization").disabled &&
    document.getElementById("btnRunOptimization").disabled &&
    document
      .getElementById("optimizationCardDesc")
      .textContent.startsWith("Available for SQLite");

  const ok = open && lastRun && cron && runnable && unsupported;
  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = `fails=${ok ? 0 : 1}\nopen=${open} lastRun=${lastRun} cron=${cron} runnable=${runnable} unsupported=${unsupported}\nstatus=${status}`;
  document.body.append(pre);
})();
