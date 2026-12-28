// Menu order, bucket switch, table search, keyboard sorting and focus.
(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  const out = [];
  const check = (ok, name) => out.push(`${ok ? "ok  " : "FAIL"} ${name}`);
  const $ = (id) => document.getElementById(id);
  const stub = window.fetch;
  const names = Array.from({ length: 60 }, (_, i) => `bucket_${i}`);
  const calls = [];
  window.fetch = async (url, options) => {
    calls.push(String(url));
    if (String(url) !== "/api/admin/buckets") return stub(url, options);
    return new Response(
      JSON.stringify(
        names.map((name) => ({ name, permissions: ["news"], totalRecords: 1 })),
      ),
      { status: 200, headers: { "content-type": "application/json" } },
    );
  };
  const type = (id, value) => {
    $(id).value = value;
    $(id).dispatchEvent(new Event("input", { bubbles: true }));
  };
  const count = (part) => calls.filter((c) => c.includes(part)).length;
  const last = (part) => calls.filter((c) => c.includes(part)).at(-1) ?? "";

  await wait(600);
  await loadBuckets();
  const views = [...document.querySelectorAll("#sidebar [data-view]")].map(
    (a) => a.dataset.view,
  );
  check(
    views.join() ===
      "overview,subscriptions,submissions,workflow,audit,settings",
    `menu order: ${views}`,
  );
  showBucket("bucket_59");
  const bucketSwitch = $("bucketSwitch");
  check(
    bucketSwitch.options.length === 60 && bucketSwitch.value === "bucket_59",
    `title lists all buckets and marks the open one: ${bucketSwitch.options.length}, ${bucketSwitch.value}`,
  );
  check(
    document.querySelector("#sidebar .active")?.dataset.view === "overview",
    "Buckets stays marked in the menu while a bucket is open",
  );
  bucketSwitch.value = "bucket_7";
  bucketSwitch.dispatchEvent(new Event("change", { bubbles: true }));
  check(
    currentBucket === "bucket_7" &&
      $("bucketTitle").textContent === formatPermission("bucket_7"),
    "choosing a bucket in the title opens it",
  );

  showView("subscriptions");
  await wait(200);
  calls.length = 0;
  $("subSearch").focus();
  type("subSearch", "an");
  type("subSearch", "anna ");
  await wait(500);
  check(
    count("/api/admin/identities") === 1 &&
      last("/api/admin/identities").includes("search=anna&searchType=any"),
    "typing sends one search",
  );
  check(
    $("subSearch").value === "anna " &&
      document.activeElement === $("subSearch"),
    "search keeps the typed text and the focus",
  );
  calls.length = 0;
  type("subSearch", "bob");
  showView("audit");
  await wait(500);
  check(
    count("/api/admin/identities") === 0,
    "leaving the page cancels a waiting search",
  );

  calls.length = 0;
  type("auditSearch", "anna");
  type("auditBucketSearch", "newsletter");
  await wait(500);
  check(
    /bucket=newsletter&search=anna/.test(last("/api/admin/audit?")) &&
      $("auditFilterBtn").textContent === "Filters (1)" &&
      !$("auditFilters").hidden,
    "audit combines search and bucket filter, and counts the filter",
  );
  clearAuditFilters();
  await wait(200);
  check(
    !last("/api/admin/audit?").includes("bucket=") &&
      last("/api/admin/audit?").includes("search=anna") &&
      $("auditFilters").hidden,
    "clearing the filters keeps the search",
  );
  showAuditForIdentity("c".repeat(64));
  await wait(200);
  check(
    last("/api/admin/audit?").includes(`emailHash=${"c".repeat(64)}`) &&
      !last("/api/admin/audit?").includes("search=") &&
      $("auditSearch").value !== "" &&
      $("auditBucketSearch").value === "",
    "opening the audit of one subscriber replaces and shows the filters",
  );
  type("auditActorSearch", "admin");
  await wait(500);
  check(
    last("/api/admin/audit?").includes(`emailHash=${"c".repeat(64)}`) &&
      last("/api/admin/audit?").includes("actor=admin"),
    "adding a filter keeps the selected subscriber",
  );

  showView("overview");
  await wait(300);
  const head = () => $("overviewHead").children[0];
  head().querySelector("button").focus();
  head().querySelector("button").click();
  await wait(50);
  const first = head().getAttribute("aria-sort");
  head().querySelector("button").click();
  await wait(50);
  check(
    first === "ascending" && head().getAttribute("aria-sort") === "descending",
    `sort state is announced: ${first}, ${head().getAttribute("aria-sort")}`,
  );
  check(
    head().contains(document.activeElement),
    "focus stays on the sorted column",
  );
  type("overviewSearch", "bucket_1*");
  check(
    $("overviewBody").rows.length === 11,
    `overview search with *: ${$("overviewBody").rows.length} rows`,
  );
  localStorage.removeItem("beacon_overview_sort_prefs");

  const fails = out.filter((l) => l.startsWith("FAIL")).length;
  document.body.insertAdjacentHTML(
    "beforeend",
    `<pre id="guardlog">${out.join("\n")}\nfails=${fails}</pre>`,
  );
})();
