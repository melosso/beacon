(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  await wait(800);
  renderBucketSurvey(
    [{ id: "r1", label: "Too many emails", responses: 2 }],
    "too_few_reasons",
  );
  const status = document.getElementById("bucketSurveyStatus");
  const rows = document.querySelectorAll(
    "#bucketSurveyReasons .permission-row",
  ).length;
  const blocked =
    !status.hidden && status.textContent.includes("at least two reasons");
  renderBucketSurvey(
    [
      { id: "r1", label: "A", responses: 0 },
      { id: "r2", label: "B", responses: 1 },
    ],
    null,
  );
  const active = status.hidden;

  const row = (id, kind, extra) => ({
    id,
    kind,
    bucket: "newsletter",
    emailHash: id.repeat(64).slice(0, 64),
    email: null,
    displayId: `${id.repeat(16).slice(0, 16)}...`,
    permission: "news",
    oldStatus: "OptedIn",
    newStatus: "OptedOut",
    source: "Url",
    changedAt: "2026-11-27T03:00:01Z",
    parentId: null,
    survey: null,
    ...extra,
  });
  FAKE["/api/admin/audit"] = {
    records: [
      row("f", "Feedback", {
        oldStatus: "OptedOut",
        parentId: "d",
        survey: {
          reason: "Too many emails",
          offeredAt: "2026-11-27T03:00:01Z",
          submittedAt: "2026-11-27T03:01:00Z",
        },
      }),
      row("d", "ConsentChange", {
        survey: {
          reason: "Too many emails",
          offeredAt: "2026-11-27T03:00:01Z",
          submittedAt: "2026-11-27T03:01:00Z",
        },
      }),
      row("e", "ConsentChange", {
        survey: {
          reason: null,
          offeredAt: "2026-11-26T03:00:01Z",
          submittedAt: null,
        },
      }),
    ],
    total: 3,
    page: 1,
    pageSize: 25,
  };
  showView("audit");
  await wait(400);
  const body = document.getElementById("auditBody");
  const cells = [...body.querySelectorAll("tr")].map((tr) =>
    tr.children[4]?.textContent.trim().replace(/\s+/g, " "),
  );
  const text = body.textContent;
  const reason =
    (text.match(/Reason:/g) ?? []).length === 1 &&
    text.includes("Reason: Too many emails") &&
    body.querySelectorAll('[aria-label="Survey not answered"]').length === 1;
  const types = cells[0] === "Reason: Too many emails";
  const header = document.querySelectorAll("#auditTableHead th").length === 8;

  const select = document.getElementById("auditTypeFilter");
  select.value = "Feedback";
  select.dispatchEvent(new Event("change", { bubbles: true }));
  await wait(300);
  const filtered =
    (window.__requests || []).some(
      (u) => u.includes("/api/admin/audit?") && u.includes("type=Feedback"),
    ) && location.search.includes("type=Feedback");

  const ok =
    rows === 1 && blocked && active && reason && types && header && filtered;
  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = `fails=${ok ? 0 : 1}\nrows=${rows} blocked=${blocked} active=${active} reason=${reason} types=${types} header=${header} filtered=${filtered}`;
  document.body.append(pre);
})();
