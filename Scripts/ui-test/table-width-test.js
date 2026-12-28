(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  const out = [];
  const check = (label, ok) => out.push(`${ok ? "ok  " : "FAIL"} ${label}`);
  const json = (body) =>
    new Response(JSON.stringify(body), {
      status: 200,
      headers: { "content-type": "application/json" },
    });
  const row = (i, long) => ({
    emailHash: String(i).padStart(64, "0"),
    email: long
      ? `a.very.long.mailbox.name.${i}@subdomain.example-company.test`
      : `a${i}@x.test`,
    name: long ? `Bartholomew Maximilian Featherstonehaugh ${i}` : `Al ${i}`,
    permissions: { news: true },
    bucketCount: long ? 12 : 1,
    lastChanged: "2026-11-27T03:00:01Z",
    firstSeen: i % 2 ? "2026-10-01T03:00:01Z" : "2026-11-27T03:00:01Z",
  });
  const page = (url) =>
    Number(new URLSearchParams(String(url).split("?")[1]).get("page"));
  const stub = window.fetch;
  window.fetch = async (url) => {
    const path = String(url).split("?")[0];
    const long = page(url) === 2;
    if (path === "/api/admin/buckets/newsletter")
      return json({ name: "newsletter", permissions: window.__perms });
    if (path === "/api/admin/identities")
      return json({
        records: Array.from({ length: 10 }, (_, i) => row(i, long)),
        total: 40,
        page: page(url),
        pageSize: 10,
      });
    if (path === "/api/admin/buckets/newsletter/records") {
      await stub(url);
      return json({
        records: Array.from({ length: 10 }, (_, i) => row(i, long)),
        total: 40,
        page: page(url),
      });
    }
    return stub(url);
  };
  const widths = (headId) =>
    [...document.getElementById(headId).children].map(
      (th) => th.getBoundingClientRect().width,
    );
  const same = (a, b) =>
    a.length === b.length && a.every((w, i) => Math.abs(w - b[i]) < 1);
  const next = (pagerId) =>
    document
      .getElementById(pagerId)
      .querySelector('[aria-label="Next page"]')
      .click();

  window.__perms = ["news", "offers"];
  await wait(800);
  showBucket("newsletter");
  await wait(300);
  const bucketShort = widths("bucketTableHead");
  next("bucketPager");
  await wait(300);
  const bucketLong = widths("bucketTableHead");
  check(
    `bucket columns stable: ${bucketShort.map(Math.round)} vs ${bucketLong.map(Math.round)}`,
    same(bucketShort, bucketLong),
  );

  window.__perms = Array.from({ length: 8 }, (_, i) => `perm_${i}`);
  showBucket("newsletter");
  await wait(300);
  const eight = widths("bucketTableHead");
  check(
    `email width equal for 2 and 8 permissions: ${Math.round(bucketShort[1])} vs ${Math.round(eight[1])}`,
    Math.abs(bucketShort[1] - eight[1]) < 1,
  );
  window.__perms = Array.from({ length: 35 }, (_, i) => `perm_${i}`);
  showBucket("newsletter");
  await wait(300);
  const wide = widths("bucketTableHead");
  const summary = document.querySelector(
    "#bucketBody td .link-btn:not(.email-text)",
  );
  check(
    `35 permissions: ${wide.length} columns, email ${Math.round(wide[1])}px, summary "${summary?.textContent.trim()}"`,
    wide.length === 6 &&
      wide[1] >= 240 &&
      /^\d+ of 35 opted in$/.test(summary?.textContent.trim() ?? ""),
  );
  window.__perms = ["news", "offers"];

  showView("subscriptions");
  await wait(300);
  const subShort = widths("subscriptionsTableHead");
  next("subPager");
  await wait(300);
  const subLong = widths("subscriptionsTableHead");
  check(
    `identity columns stable: ${subShort.map(Math.round)} vs ${subLong.map(Math.round)}`,
    same(subShort, subLong),
  );
  const heights = new Set(
    [...document.getElementById("subscriptionsBody").rows].map((r) =>
      Math.round(r.getBoundingClientRect().height),
    ),
  );
  check(`identity rows share one height: ${[...heights]}`, heights.size === 1);
  const [rowHeight] = heights;
  const email = document.querySelector("#subscriptionsBody .email-text");
  check(
    `email column keeps a readable width: ${Math.round(subLong[1])}px`,
    subLong[1] >= 180,
  );
  check(
    "long email truncates inside its column",
    email.scrollWidth > email.clientWidth &&
      email.dataset.tooltip === email.textContent,
  );

  for (const [view, bodyId] of [
    ["submissions", "submissionBody"],
    ["workflow", "workflowTbody"],
    ["audit", "auditBody"],
  ]) {
    showView(view);
    await wait(400);
    const body = document.getElementById(bodyId);
    const table = body.closest("table");
    const area = table.closest(".scroll-area");
    area.scrollLeft = area.scrollWidth;
    const rows = [...body.rows];
    const clipped = [...body.querySelectorAll("td")].filter(
      (td) =>
        td.scrollWidth > td.clientWidth + 1 &&
        getComputedStyle(td).textOverflow !== "ellipsis",
    ).length;
    const action = rows[0].lastElementChild.getBoundingClientRect();
    check(
      `${view}: fixed layout, rows ${rows.map((r) => Math.round(r.getBoundingClientRect().height))}px, ${clipped} clipped cells, actions at the right edge`,
      table.classList.contains("table-fixed") &&
        rows.every(
          (r) => Math.round(r.getBoundingClientRect().height) === rowHeight,
        ) &&
        clipped === 0 &&
        Math.abs(action.right - area.getBoundingClientRect().right) < 1,
    );
  }
  const configRow = document.getElementById("auditBody").rows[1];
  check(
    `configuration audit row: "${configRow?.cells[4].textContent.trim()}", no identity, no custom fields button`,
    configRow?.cells[4].textContent.trim() === "Bucket archived" &&
      configRow.cells[1].textContent.trim() === "—" &&
      !configRow.querySelector('[aria-label="Custom fields"]'),
  );

  const sizeSelect = document.querySelector(
    "#workflowPaginationBar .page-size-input",
  );
  sizeSelect.value = "50";
  sizeSelect.dispatchEvent(new Event("change"));
  check(
    `workflow page size is saved: ${localStorage.getItem("beacon_page_size")}`,
    localStorage.getItem("beacon_page_size") === "50",
  );
  localStorage.removeItem("beacon_page_size");

  const fails = out.filter((l) => l.startsWith("FAIL")).length;
  const guardlog = document.createElement("pre");
  guardlog.id = "guardlog";
  guardlog.textContent = `${out.join("\n")}\nfails=${fails}`;
  document.body.append(guardlog);
})();
