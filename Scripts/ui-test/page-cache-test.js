// Page cache: a visited page returns before its request ends, follows the server, and is dropped by a write.
(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  await wait(800);
  const out = [];
  const check = (ok, name) => out.push(`${ok ? "ok  " : "FAIL"} ${name}`);
  const $ = (id) => document.getElementById(id);
  const hash = "a".repeat(64);
  const stub = window.fetch;
  let email = "anna@example.com";
  let delay = 0;
  let status = 200;
  let refused = "none";
  window.fetch = async (url, options = {}) => {
    const path = String(url).split("?")[0];
    const row = { emailHash: hash, email, name: "Anna", bucketCount: 1 };
    const body =
      path === "/api/admin/identities"
        ? { records: [row], total: 1, page: 1, pageSize: 25 }
        : path === `/api/admin/identities/${hash}`
          ? { ...row, subscriptions: [{ bucket: "newsletter", permissions: { news: true } }] }
          : path === "/api/admin/buckets/newsletter"
            ? { permissions: ["news"], isArchived: false }
            : path === "/api/admin/buckets/newsletter/records"
              ? { records: [{ ...row, permissions: { news: true } }], total: 1 }
              : null;
    if (!body) return stub(url, options);
    if (String(url).includes(refused))
      return new Response(
        JSON.stringify({ errors: [{ code: "too_many_rows", message: "Too many subscribers." }] }),
        { status: 422, headers: { "content-type": "application/json" } },
      );
    await wait(delay);
    return new Response(JSON.stringify(body), {
      status,
      headers: { "content-type": "application/json" },
    });
  };
  const list = () => $("subscriptionsBody").textContent;

  showView("subscriptions");
  await wait(100);
  showIdentityDetails(hash);
  await wait(100);
  showBucket("newsletter");
  await wait(100);

  delay = 300;
  showView("subscriptions");
  check(list().includes(email), "visited list shows its rows at once");
  showIdentityDetails(hash);
  check(
    $("subBadge").textContent.includes(email) && list().includes("Newsletter"),
    "visited subscriber shows its details at once",
  );
  showBucket("newsletter");
  check(
    $("bucketBody").textContent.includes(email),
    "visited bucket shows its records at once",
  );

  email = "new@example.com";
  showView("subscriptions");
  check(list().includes("anna@example.com"), "last answer is shown first");
  await wait(450);
  check(
    list().includes("new@example.com") && !list().includes("anna@example.com"),
    "rows follow the server answer",
  );

  showIdentityDetails(hash);
  await wait(450);
  await apiRequest("/api/admin/submissions/f1", { method: "PATCH", body: {} });
  showView("subscriptions");
  check(!list().includes("@"), "a write drops the stored rows");
  await wait(450);
  check(list().includes(email), "rows return after the request");

  refused = "sortBy=email";
  toggleSubSort("email");
  await wait(900);
  check(
    subSortBy === "lastchanged" && list().includes(email),
    "If the server refuses to sort subscribers by email, the list returns to the Updated sort.",
  );
  showBucket("newsletter");
  await wait(450);
  toggleSort("email");
  await wait(900);
  check(
    sortBy === "lastchanged" && $("bucketBody").textContent.includes(email),
    "If the server refuses to sort a bucket by email, the list returns to the date sort.",
  );
  refused = "none";

  check(
    document.querySelector("main").getAttribute("aria-busy") === "false",
    "When the results arrive, the page no longer shows that it is loading.",
  );
  latestCall("bucket");
  const first = loadBucket();
  check(
    document.querySelector("main").getAttribute("aria-busy") === "true",
    "While a list is loading, the page shows that it is busy.",
  );
  const signal = latestCall("bucket").signal;
  latestCall("bucket");
  check(signal.aborted, "If a newer request arrives, the previous request is cancelled.");
  await first;
  const left = loadBucket();
  showView("settings", false, true);
  await left;
  check(
    document.querySelector("main").getAttribute("aria-busy") === "false",
    "If the user opens another page, the running search is cancelled and the new page is not dimmed.",
  );
  await loadBucket();

  renderIdentities($("subscriptionsBody"), { records: [], total: 50001 });
  const sortable = () =>
    $("subscriptionsTableHead").querySelectorAll(".th-sort").length;
  check(sortable() === 2, "A list above 50,000 subscribers can be sorted by buckets and date only.");
  renderIdentities($("subscriptionsBody"), { records: [], total: 50000 });
  check(sortable() === 4, "A list of up to 50,000 subscribers can also be sorted by email and name.");

  status = 404;
  showIdentityDetails(hash);
  await wait(450);
  showIdentityDetails(hash);
  check(!$("subBadge").textContent.includes("@"), "a failed page is not stored");
  check(
    !Object.values(localStorage).some((v) => v.includes("@example.com")),
    "browser storage contains no email",
  );

  out.push(`fails=${out.filter((l) => l.startsWith("FAIL")).length}`);
  document.body.innerHTML = '<pre id="guardlog"></pre>';
  $("guardlog").textContent = out.join("\n");
})();
