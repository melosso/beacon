// Typed removal, the API key editor and the key reveal: requests sent, failures and guards.
(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  await wait(800);
  const out = [];
  const check = (ok, name) => out.push(`${ok ? "ok  " : "FAIL"} ${name}`);
  const $ = (id) => document.getElementById(id);
  const calls = [];
  let status = 200;
  const stub = window.fetch;
  window.fetch = async (url, options = {}) => {
    if (!options.method || options.method === "GET") return stub(url, options);
    calls.push(`${options.method} ${url} ${options.body ?? ""}`.trim());
    return new Response(JSON.stringify({ apiKey: "key-1" }), {
      status,
      headers: { "content-type": "application/json" },
    });
  };
  const typePhrase = (value) => {
    $("passphraseInput").value = value;
    $("passphraseInput").dispatchEvent(new Event("input", { bubbles: true }));
  };

  currentBucket = "newsletter";
  const removals = {
    bucket: [
      () => initiateBucketRemoval("a/b"),
      "DELETE /api/admin/buckets/a%2Fb",
    ],
    form: [
      () => deleteSubmissionForm("f1", "Main"),
      "DELETE /api/admin/submissions/f1",
    ],
    permission: [
      () => showPermRemoveModal("news"),
      "DELETE /api/admin/buckets/newsletter/permissions/news",
    ],
  };
  for (const [name, [open, request]] of Object.entries(removals)) {
    calls.length = 0;
    open();
    const btn = $("confirmRemoveBtn");
    check(
      btn.disabled && btn.textContent === `Remove ${name}`,
      `${name}: button starts disabled`,
    );
    typePhrase("WRONG");
    await confirmRemoval();
    check(
      btn.disabled && calls.length === 0,
      `${name}: wrong passphrase sends nothing`,
    );
    typePhrase($("passphraseDisplay").textContent.toLowerCase());
    status = 500;
    btn.click();
    await wait(150);
    check(
      $("removeModal").open && !btn.disabled,
      `${name}: failure keeps the dialog open`,
    );
    status = 200;
    btn.click();
    await wait(150);
    check(
      !$("removeModal").open && calls.length === 2 && calls[1] === request,
      `${name}: ${calls[1]}`,
    );
    await confirmRemoval();
    check(calls.length === 2, `${name}: a closed dialog sends nothing`);
  }

  const key = {
    id: "k1",
    name: "CRM",
    permissions: [],
    activeFrom: "2026-01-01T00:00:00Z",
    activeUntil: null,
  };
  openEditApiKeyModal(key);
  const boxes = [
    ...document.querySelectorAll(
      "#editApiKeyPermissionsList input:not([value=_all])",
    ),
  ];
  key.permissions = [boxes[0].value];
  closeEditApiKeyModal(true);
  const edit = async (change) => {
    calls.length = 0;
    openEditApiKeyModal(key);
    change();
    await saveApiKey();
  };
  const box = (i) =>
    document.querySelectorAll(
      "#editApiKeyPermissionsList input:not([value=_all])",
    )[i];
  await edit(() => {});
  check(
    calls.length === 0 && !$("editApiKeyModal").open,
    "unchanged key sends nothing",
  );
  await edit(() => (box(1).checked = true));
  check(
    calls.length === 1 && calls[0].includes("/k1/permissions"),
    "permission change sends permissions only",
  );
  await edit(() => ($("editApiKeyActiveUntil").value = "2027-01-01"));
  check(
    calls.length === 1 &&
      calls[0].includes("/k1/dates") &&
      calls[0].includes('"activeFrom":"2026-01-01"'),
    `date change sends dates only: ${calls[0]}`,
  );
  await edit(() => ($("editApiKeyActiveUntil").value = "2025-01-01"));
  check(
    calls.length === 0 && $("editApiKeyModal").open,
    "end before start is rejected",
  );
  closeEditApiKeyModal(true);
  await edit(() => (box(0).checked = false));
  check(
    calls.length === 0 && $("editApiKeyModal").open,
    "no permission is rejected",
  );
  closeEditApiKeyModal(true);

  await regenerateUserApiKey("u1", "ann");
  await executeConfirmAction();
  check(
    $("apiKeyRevealModal").open &&
      $("apiKeyRevealOutput").textContent === "key-1",
    "regenerated user key is shown",
  );
  closeApiKeyRevealModal();
  check(
    $("apiKeyRevealModal").open && $("confirmModal").open,
    "closing without copying asks first",
  );
  await executeConfirmAction();
  check(
    !$("apiKeyRevealModal").open && !$("apiKeyRevealOutput").textContent,
    "closed dialog drops the key",
  );

  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = [
    `fails=${out.filter((l) => l.startsWith("FAIL")).length}`,
    ...out,
  ].join("\n");
  document.body.append(pre);
})();
