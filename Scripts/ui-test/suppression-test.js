(async () => {
  try {
    const wait = (ms) => new Promise((r) => setTimeout(r, ms));
    await wait(800);
    const hash = "d".repeat(64);
    FAKE[`/api/admin/identities/${hash}`] = {
      emailHash: hash,
      email: "dana@example.com",
      name: "Dana",
      suppressed: true,
      subscriptions: [
        {
          bucket: "newsletter",
          permissions: { news: true },
          pendingPermissions: [],
          lastChanged: "2026-11-27T03:00:01Z",
        },
      ],
    };
    showView("subscriptions", false, true);
    await showIdentityDetails(hash, false);
    const badge = document.getElementById("subSuppressedBadge");
    const item = document.getElementById("subSuppressItem");
    const shown =
      !badge.hidden && item.textContent.trim() === "Lift suppression";

    await toggleIdentitySuppression();
    const lifted =
      badge.hidden &&
      item.textContent.trim() === "Suppress everywhere" &&
      (window.__requests || []).some(
        (u) => u === `/api/admin/identities/${hash}/suppression`,
      );

    FAKE["/api/admin/identities"] = {
      records: [],
      total: 0,
      page: 1,
      pageSize: 25,
    };
    await loadIdentities(false);
    const reset = badge.hidden;

    const ok = shown && lifted && reset;
    const pre = document.createElement("pre");
    pre.id = "guardlog";
    pre.textContent = `fails=${ok ? 0 : 1}\nshown=${shown} lifted=${lifted} reset=${reset}`;
    document.body.append(pre);
  } catch (e) {
    const p = document.createElement("pre");
    p.id = "guardlog";
    p.textContent = "fails=1 error=" + e + " " + e.stack;
    document.body.append(p);
  }
})();
