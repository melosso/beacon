// Workflow tasks show a short reference; a completed run's reference opens the audit log filtered to that run.
(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  await wait(800);
  showView("workflow");
  await wait(300);
  const status = document.getElementById("workflowStatusFilter");
  const pendingOnly = !document
    .getElementById("workflowTbody")
    .textContent.includes("WF-00000002");
  status.value = "all";
  status.dispatchEvent(new Event("change", { bubbles: true }));
  await wait(200);
  _workflowAllTasks.push({ id: "r1", status: "Running", taskType: "x" });
  renderWorkflowTable();
  const running = [...document.querySelectorAll("#workflowTbody .status-chip")]
    .some((c) => c.textContent === "Running");
  const refs = [
    ...document.querySelectorAll("#workflowTbody td:first-child"),
  ].map((td) => td.textContent.trim());
  const link = [
    ...document.querySelectorAll("#workflowTbody td:first-child .link-btn"),
  ].find((b) => b.textContent.trim() === "WF-00000002");
  link?.click();
  await wait(400);
  const audited = window.__requests.some(
    (u) => u.includes("/api/admin/audit") && u.includes("search=WF-00000002"),
  );
  const chip = document.getElementById("auditSearch").value;
  const removed = document
    .getElementById("auditBody")
    .textContent.includes("Personal data removed");
  const ok =
    pendingOnly &&
    running &&
    refs.includes("WF-00000001") &&
    !!link &&
    audited &&
    chip === "WF-00000002" &&
    removed &&
    location.search.includes("q=WF-00000002");
  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = `fails=${ok ? 0 : 1}\nrefs=${refs.join(",")} link=${!!link} auditRequest=${audited} chip=${chip} dataRemovedChip=${removed} url=${location.search}`;
  document.body.append(pre);
})();
