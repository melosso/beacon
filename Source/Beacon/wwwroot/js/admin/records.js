// BUCKET SELECTION
let bucketSelectedHashes = new Set();

function updateBucketBulkBar() {
  const bar = document.getElementById("bucketBulkBar");
  const count = bucketSelectedHashes.size;
  if (bar) bar.hidden = !(count > 0);
  const countEl = document.getElementById("bucketBulkCount");
  if (countEl) countEl.textContent = `${count} selected`;
}

function toggleBucketSelect(hash, checked) {
  if (checked) bucketSelectedHashes.add(hash);
  else bucketSelectedHashes.delete(hash);
  updateBucketBulkBar();
  const all = document.getElementById("bucketSelectAll");
  if (all) {
    const rows = document.querySelectorAll(
      '#bucketBody input[type="checkbox"]',
    );
    all.checked = rows.length > 0 && [...rows].every((r) => r.checked);
    all.indeterminate = bucketSelectedHashes.size > 0 && !all.checked;
  }
}

function toggleBucketSelectAll(checked) {
  document
    .querySelectorAll('#bucketBody input[type="checkbox"]')
    .forEach((cb) => {
      cb.checked = checked;
      const hash = cb.dataset.hash;
      if (hash) {
        if (checked) bucketSelectedHashes.add(hash);
        else bucketSelectedHashes.delete(hash);
      }
    });
  updateBucketBulkBar();
}

function clearBucketSelection() {
  bucketSelectedHashes.clear();
  document
    .querySelectorAll('#bucketBody input[type="checkbox"]')
    .forEach((cb) => (cb.checked = false));
  const all = document.getElementById("bucketSelectAll");
  if (all) {
    all.checked = false;
    all.indeterminate = false;
  }
  updateBucketBulkBar();
}

function openBucketExportModal() {
  const count = bucketSelectedHashes.size;
  document.getElementById("bucketExportCount").textContent =
    count > 0 ? count : "all";
  document.getElementById("bucketExportName").textContent = currentBucket;

  const permSel = document.getElementById("exportPermission");
  if (permSel) {
    paint(
      permSel,
      html`<option value="">All permissions</option>
        ${currentBucketPermissions.map(
          (p) => html`<option value=${p}>${formatPermission(p)}</option>`,
        )}`,
    );
  }

  document.getElementById("exportIncludeTracking").checked = false;
  document.getElementById("exportIncludeUtm").checked = false;
  document.getElementById("exportUtmRow").hidden =
    !appSettings.enableUtmTracking;
  document.getElementById("exportExpiryDays").value = "30";
  document.getElementById("exportUtmCampaign").value = "";
  document.getElementById("exportUtmSource").value = "";
  document.getElementById("exportUtmMedium").value = "";
  updateExportToggles();

  openModal("bucketExportModal");
}

function closeBucketExportModal() {
  closeModal("bucketExportModal");
}

function updateExportToggles() {
  const includeTracking = document.getElementById(
    "exportIncludeTracking",
  ).checked;
  const includeUtm = document.getElementById("exportIncludeUtm")?.checked;
  document.getElementById("exportTrackingConfig").hidden = !includeTracking;
  if (document.getElementById("exportUtmConfig"))
    document.getElementById("exportUtmConfig").hidden = !includeUtm;
}

async function confirmBucketExport() {
  const format = document.getElementById("bucketExportFormat").value;
  const includeTracking = document.getElementById(
    "exportIncludeTracking",
  ).checked;
  const btn = document.getElementById("bucketExportConfirmBtn");
  btn.disabled = true;
  btn.textContent = "Exporting…";

  const body = {
    format,
    includeTracking,
    ...(bucketSelectedHashes.size > 0
      ? { hashes: [...bucketSelectedHashes] }
      : {}),
  };

  if (includeTracking) {
    body.permission = document.getElementById("exportPermission").value || null;
    body.expiryDays =
      parseInt(document.getElementById("exportExpiryDays").value, 10) || 30;
    if (document.getElementById("exportIncludeUtm")?.checked) {
      body.utmCampaign =
        document.getElementById("exportUtmCampaign").value.trim() || null;
      body.utmSource =
        document.getElementById("exportUtmSource").value.trim() || null;
      body.utmMedium =
        document.getElementById("exportUtmMedium").value.trim() || null;
    }
  }

  try {
    if (
      await downloadExport(
        `/api/admin/buckets/${encodeURIComponent(currentBucket)}/records/export`,
        body,
        `beacon-records-${currentBucket}.${format}`,
      )
    )
      closeBucketExportModal();
  } finally {
    btn.disabled = false;
    btn.textContent = "Export";
  }
}

// POSTs an export request and saves the response as a file. Returns false on failure.
async function downloadExport(endpoint, body, fallbackName) {
  try {
    const res = await fetch(endpoint, {
      method: "POST",
      credentials: "include",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });
    if (!res.ok) {
      const err = await res.json().catch(() => ({}));
      notify(
        "error",
        "Export failed",
        err.errors?.[0]?.message || err.error || `HTTP ${res.status}`,
      );
      return false;
    }
    const filename =
      (res.headers.get("Content-Disposition") || "").match(
        /filename="([^"]+)"/,
      )?.[1] || fallbackName;
    const url = URL.createObjectURL(await res.blob());
    const a = document.createElement("a");
    a.href = url;
    a.download = filename;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 0);
    const total = res.headers.get("X-Total-Count");
    if (total !== null)
      notify(
        "success",
        "Export ready",
        `${formatNumber(Number(total))} row(s) exported.`,
      );
    return true;
  } catch {
    notify(
      "error",
      "Export failed",
      "Server unreachable. Check the connection and retry.",
    );
    return false;
  }
}

// OVERVIEW
let webhookBuckets = new Set();

let overviewErrorBuckets = new Set();
let overviewQuery = "";
const _overviewSortPrefs = JSON.parse(
  localStorage.getItem("beacon_overview_sort_prefs") || "{}",
);
let overviewSortBy = _overviewSortPrefs.sortBy || "";
let overviewSortDir = _overviewSortPrefs.sortDir || "asc";

function toggleOverviewSort(column) {
  if (overviewSortBy === column)
    overviewSortDir = overviewSortDir === "asc" ? "desc" : "asc";
  else {
    overviewSortBy = column;
    overviewSortDir = column === "records" ? "desc" : "asc";
  }
  localStorage.setItem(
    "beacon_overview_sort_prefs",
    JSON.stringify({ sortBy: overviewSortBy, sortDir: overviewSortDir }),
  );
  renderOverview();
}

function toggleOverviewSearchPopover(event) {
  event.stopPropagation();
  const popover = document.getElementById("overviewSearchPopover");
  popover.classList.toggle("open");
  document
    .getElementById("overviewSearchTrigger")
    .classList.toggle("active", popover.classList.contains("open"));
  if (popover.classList.contains("open"))
    setTimeout(
      () => document.getElementById("overviewSearchInput")?.focus(),
      50,
    );
}

function searchOverview(query) {
  overviewQuery = (
    query ??
    document.getElementById("overviewSearchInput")?.value ??
    ""
  ).trim();
  document.getElementById("overviewSearchPopover")?.classList.remove("open");
  document.getElementById("overviewSearchTrigger")?.classList.remove("active");
  renderOverview();
}

// Same rule as the server's MatchesWildcard: without * a substring match, with * a full match.
function overviewMatches(b) {
  if (!overviewQuery) return true;
  const q = overviewQuery.toLowerCase();
  const test = q.includes("*")
    ? (text) =>
        new RegExp(
          `^${q
            .split("*")
            .map((p) => p.replace(/[.+?^${}()|[\]\\]/g, "\\$&"))
            .join(".*")}$`,
        ).test(text)
    : (text) => text.includes(q);
  return (
    test(b.name.toLowerCase()) || test(formatPermission(b.name).toLowerCase())
  );
}

async function loadOverview(refresh = false) {
  if (refresh) {
    const result = await apiRequest("/api/admin/buckets");
    if (!result.ok) return;
    buckets = result.data || [];
    renderBucketsSidebar();
  }

  // Fetch which buckets have webhooks configured; also refresh brand identities if needed
  const [whResult, biResult] = await Promise.all([
    apiRequest("/api/admin/webhooks/buckets"),
    _brandIdentities.length === 0 && currentUserRole === "admin"
      ? apiRequest("/api/admin/brand-identities")
      : Promise.resolve({ ok: true, data: _brandIdentities }),
  ]);
  if (whResult.ok) webhookBuckets = new Set(whResult.data || []);
  if (biResult.ok && biResult.data) _brandIdentities = biResult.data;

  // Fetch errors for webhook-enabled buckets
  overviewErrorBuckets = new Set();
  overviewErrorsCache = [];
  if (webhookBuckets.size > 0) {
    const errorChecks = await Promise.all(
      [...webhookBuckets].map(async (name) => {
        const r = await apiRequest(
          `/api/admin/buckets/${encodeURIComponent(name)}/webhook/errors`,
        );
        const errors = r.ok && r.data ? r.data : [];
        return { name, errors };
      }),
    );
    errorChecks.forEach((c) => {
      if (c.errors.length > 0) {
        overviewErrorBuckets.add(c.name);
        c.errors.forEach((e) =>
          overviewErrorsCache.push({ bucket: c.name, ...e }),
        );
      }
    });
  }
  const overviewTrigger = document.getElementById(
    "overviewWebhookErrorsTrigger",
  );
  if (overviewTrigger)
    overviewTrigger.classList.toggle(
      "has-errors",
      overviewErrorsCache.length > 0,
    );

  renderOverview();
}

// Share of a bucket's consent records (one per email and permission) that are opted in
function permissionSummary(record) {
  const total = currentBucketPermissions.length;
  const optedIn = currentBucketPermissions.filter(
    (p) => record.permissions[p] !== false,
  ).length;
  const pending = record.pendingPermissions?.length ?? 0;
  return html`<td>
    <button
      type="button"
      class="link-btn"
      ?disabled=${currentBucketArchived}
      @click=${() => openEditPermissions(record)}
    >
      ${formatNumber(optedIn)} of ${formatNumber(total)} opted in</button
    >${
      pending
        ? html` <span class="status-chip pending"
            >${formatNumber(pending)} pending</span
          >`
        : nothing
    }
  </td>`;
}

function optInRate(b) {
  return b.totalConsents ? b.optedInConsents / b.totalConsents : -1;
}

function renderOverview() {
  paint(
    document.getElementById("overviewHead"),
    html`<th class="col-email">
        ${searchColumn({
          label: "Bucket",
          sortActive: overviewSortBy === "name",
          sortDir: overviewSortDir,
          onSort: () => toggleOverviewSort("name"),
          ids: {
            trigger: "overviewSearchTrigger",
            popover: "overviewSearchPopover",
            input: "overviewSearchInput",
          },
          fixedLabel: "Bucket name or label, use * as wildcard",
          placeholder: "e.g., newsletter*",
          query: overviewQuery,
          title: "Search buckets",
          onToggle: toggleOverviewSearchPopover,
          onSearch: () => searchOverview(),
          onClear: () => searchOverview(""),
        })}
      </th>
      ${sortHeader("Records", overviewSortBy === "records", overviewSortDir, () => toggleOverviewSort("records"), "col-count")}
      ${sortHeader("Opted in", overviewSortBy === "optin", overviewSortDir, () => toggleOverviewSort("optin"), "col-count")}
      <th>Permissions</th>
      <th class="col-actions col-actions--wide"></th>`,
  );

  const body = document.getElementById("overviewBody");
  const dir = overviewSortDir === "asc" ? 1 : -1;
  const shown = buckets.filter(overviewMatches);
  if (overviewSortBy === "name")
    shown.sort((a, b) => dir * a.name.localeCompare(b.name));
  else if (overviewSortBy === "records")
    shown.sort((a, b) => dir * ((a.totalRecords ?? 0) - (b.totalRecords ?? 0)));
  else if (overviewSortBy === "optin")
    shown.sort((a, b) => dir * (optInRate(a) - optInRate(b)));
  // Stable sort: archived buckets last, column order kept within each group.
  shown.sort((a, b) => Number(!!a.isArchived) - Number(!!b.isArchived));

  if (buckets.length > 0 && shown.length === 0) {
    paint(
      body,
      html`<tr><td class="table-empty" colspan="5">No buckets match "${overviewQuery}".</td></tr>`,
    );
    return;
  }

  if (buckets.length === 0) {
    paint(
      body,
      html`<tr>
        <td class="table-empty" colspan="5"
        >
          No buckets. A bucket is created with its first token.
        </td>
      </tr>`,
    );
    return;
  }

  paint(
    body,
    html`${shown.map((b, idx) => {
      const brandId = getBrandIdentityForBucket(b.name);
      const brandStroke =
        brandId?.settings?.primaryAccent || "hsl(var(--muted-foreground))";
      return html` <tr class=${b.isArchived ? "row--archived" : ""}>
        <td class="cursor-pointer cell-clip" @click=${() => showBucket(b.name)}>
          <strong data-tooltip=${formatPermission(b.name) || "N/A"}>${formatPermission(b.name) || "N/A"}</strong>${
            b.isArchived
              ? html` <span class="status-badge status-badge--sm">Archived</span>`
              : nothing
          }<span class="cell-sub">${b.name}</span>
        </td>
        <td>
          ${b.totalRecords != null ? formatNumber(b.totalRecords) : "N/A"}
        </td>
        <td
          data-tooltip=${
            b.totalConsents
              ? `${formatNumber(b.optedInConsents)} of ${formatNumber(b.totalConsents)} consents`
              : ""
          }
        >
          ${b.totalConsents ? `${Math.round(optInRate(b) * 100)}%` : "—"}
        </td>
        <td>
          ${
            b.permissions?.length
              ? b.permissions.map(
                  (p) =>
                    html`<span
                    class="select-none cursor-pointer"
                    @click=${() => copyTextNow(p)} data-tooltip=${p}><span class="status-badge">${formatPermission(p)}</span
                    ></span
                  > `,
                )
              : "None"
          }
        </td>
        <td class="col-actions">
          <div class="row-actions">
            <span class="row-status-icons">
              ${
                overviewErrorBuckets.has(b.name)
                  ? html`<span data-tooltip="Webhook errors. Open the bucket to review them.">
                    <svg class="align-middle"
                      width="14"
                      height="14"
                      viewBox="0 0 24 24"
                      fill="none"
                      stroke="hsl(var(--destructive))"
                      stroke-width="2"
                      stroke-linecap="round"
                      stroke-linejoin="round"
                      aria-hidden="true"
                    >
                      <path
                        d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9"
                      ></path>
                      <path d="M13.73 21a2 2 0 0 1-3.46 0"></path>
                    </svg>
                    
                  </span>`
                  : nothing
              }
              ${
                webhookBuckets.has(b.name)
                  ? html`<span data-tooltip="Webhook configured">
                    <svg class="align-middle"
                      width="14"
                      height="14"
                      viewBox="0 0 24 24"
                      fill="none"
                      stroke="hsl(var(--muted-foreground))"
                      stroke-width="2"
                      stroke-linecap="round"
                      stroke-linejoin="round"
                      aria-hidden="true"
                    >
                      <path
                        d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71"
                      />
                      <path
                        d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71"
                      />
                    </svg>
                    
                  </span>`
                  : nothing
              }
              ${
                brandId
                  ? html`<span data-tooltip=${brandId.name}>
                    <svg class="align-middle"
                      width="14"
                      height="14"
                      viewBox="0 0 24 24"
                      fill="none"
                      stroke=${brandStroke}
                      stroke-width="2"
                      stroke-linecap="round"
                      stroke-linejoin="round"
                      aria-hidden="true"
                    >
                      <circle cx="13.5" cy="6.5" r=".5" fill=${brandStroke} />
                      <circle cx="17.5" cy="10.5" r=".5" fill=${brandStroke} />
                      <circle cx="8.5" cy="7.5" r=".5" fill=${brandStroke} />
                      <circle cx="6.5" cy="12.5" r=".5" fill=${brandStroke} />
                      <path
                        d="M12 2C6.5 2 2 6.5 2 12a10 10 0 0 0 10 10c.926 0 1.648-.746 1.648-1.688 0-.437-.18-.835-.437-1.125-.29-.289-.438-.652-.438-1.125a1.64 1.64 0 0 1 1.668-1.668h1.996c3.051 0 5.555-2.503 5.555-5.554C21.965 6.012 17.461 2 12 2z"
                      />
                    </svg>
                    
                  </span>`
                  : nothing
              }
            </span>
            <button
                class="btn-icon btn-icon--sm"
                aria-label="Actions"
                @click=${(e) => toggleOverviewMenu(e, idx)}
              >${KEBAB_ICON}</button>
            <div class="dropdown-menu" id="overviewMenu-${idx}">
              <button class="dropdown-item" @click=${() => showBucket(b.name)}>
                View records
              </button>
              <button
                class="dropdown-item"
                @click=${() => {
                  showBucket(b.name);
                  showOptionsModal();
                }}
              >
                Edit settings
              </button>
              <button
                class="dropdown-item"
                @click=${() =>
                  b.isArchived
                    ? showUnarchiveModal(b.name)
                    : showArchiveModal(b.name)}
              >
                ${b.isArchived ? "Unarchive bucket" : "Archive bucket"}
              </button>
              <button
                class="dropdown-item${b.isArchived ? "" : " disabled"}"
                @click=${() =>
                  b.isArchived
                    ? initiateBucketRemoval(b.name)
                    : notify(
                        "error",
                        "Archive first",
                        "Archive this bucket before removing it.",
                      )}
              >
                Remove bucket
              </button>
            </div>
          </div>
        </td>
      </tr>`;
    })}`,
  );
}

let currentBucketPermissions = [];
const PERMISSION_GRID_MAX = 8;
const permissionGrid = () =>
  currentBucketPermissions.length <= PERMISSION_GRID_MAX;

async function copyBucketName() {
  if (!currentBucket) return;
  try {
    await clipboardWrite(currentBucket);
    notify("success", "Copied", currentBucket);
  } catch (err) {
    console.error("Failed to copy text: ", err);
  }
}

async function loadBucketFeatureBadges(bucket) {
  const webhookBadge = document.getElementById("bucketWebhookBadge");
  const surveyBadge = document.getElementById("bucketSurveyBadge");
  webhookBadge.hidden = surveyBadge.hidden = true;
  const [wh, opts] = await Promise.all([
    apiRequest("/api/admin/webhooks/buckets"),
    apiRequest(`/api/admin/buckets/${encodeURIComponent(bucket)}/options`),
  ]);
  if (currentBucket !== bucket) return;
  if (wh.ok) webhookBuckets = new Set(wh.data || []);
  webhookBadge.hidden = !webhookBuckets.has(bucket);
  surveyBadge.hidden =
    !opts.ok || !opts.data || opts.data.surveyBlocker != null;
}

// BUCKET RECORDS
async function loadBucket(bucket = currentBucket) {
  const isCurrent = latestCall("bucket");
  const thead = document.getElementById("bucketTableHead");
  const body = document.getElementById("bucketBody");

  const detailsResult = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(bucket)}`,
  );
  if (!detailsResult.ok || !isCurrent()) return;

  const details = detailsResult.data;
  currentBucketPermissions = details.permissions || [];
  currentBucketArchived = details.isArchived || false;
  const archivedBadge = document.getElementById("archivedBadge");
  if (archivedBadge) archivedBadge.hidden = !currentBucketArchived;
  document
    .getElementById("bucketTitle")
    ?.classList.toggle("is-archived", currentBucketArchived);

  const removeBtn = document.getElementById("removeBucketBtn");
  if (removeBtn) {
    removeBtn.disabled = !currentBucketArchived;
    removeBtn.dataset.tooltip = currentBucketArchived
      ? "Deletes the bucket and its records"
      : "Archive the bucket to enable removal";
  }

  const brandBadge = document.getElementById("bucketBrandBadge");
  const accent = details.brandIdentity?.accent;
  brandBadge.textContent = details.brandIdentity?.name || "Default";
  brandBadge.classList.toggle("status-badge--brand", !!accent);
  if (accent) {
    brandBadge.style.setProperty("--badge-bg", accent);
    brandBadge.style.setProperty("--badge-fg", contrastFg(accent));
  } else {
    brandBadge.style.removeProperty("--badge-bg");
    brandBadge.style.removeProperty("--badge-fg");
  }

  loadBucketFeatureBadges(bucket);

  // Fetch webhook errors for this bucket
  loadWebhookErrors(bucket);

  paint(
    thead,
    html` <th class="col-select">
        <label class="row-check" data-tooltip="Select all"
          ><input
            type="checkbox"
            id="bucketSelectAll"
            aria-label="Select all"
            @change=${(e) => toggleBucketSelectAll(e.target.checked)}
        /></label>
      </th>
      <th class="col-email">
        ${searchColumn({
          label: "Email",
          sortActive: sortBy === "email",
          sortDir,
          onSort: () => toggleSort("email"),
          ids: {
            trigger: "searchTrigger",
            popover: "searchPopover",
            input: "searchInput",
          },
          type: searchType,
          types: ["email", "name", "id"],
          query: searchQuery,
          idLabel: "Enter ID from logs (e.g., a1b2c3d4e5f6)",
          onToggle: toggleSearchPopover,
          onType: setSearchType,
          onSearch: searchRecords,
          onClear: clearSearch,
        })}
      </th>
      ${sortHeader("Name", sortBy === "name", sortDir, () => toggleSort("name"), "col-name")}
      ${
        permissionGrid()
          ? currentBucketPermissions.map(
              (p) =>
                html`<th class="col-perm">
                  <span
                    class="perm-head select-none cursor-pointer"
                    @click=${() => copyTextNow(p)}
                    data-tooltip=${`${formatPermission(p)} (${p})`}
                    >${formatPermission(p)}</span
                  >
                </th>`,
            )
          : html`<th class="col-perm-summary">
              Permissions
              <span class="cell-sub-inline"
                >${formatNumber(currentBucketPermissions.length)}</span
              >
            </th>`
      }
      ${sortHeader(
        "Last changed",
        sortBy === "lastchanged",
        sortDir,
        () => toggleSort("lastchanged"),
        "col-date",
      )}
      <th class="col-actions"></th>`,
  );

  thead
    .closest("table")
    .style.setProperty(
      "--perm-cols",
      permissionGrid() ? currentBucketPermissions.length : 2,
    );

  let url = `/api/admin/buckets/${encodeURIComponent(bucket)}/records?page=${currentPage}&pageSize=${pageSize}&sortBy=${sortBy}&sortDir=${sortDir}`;
  if (searchQuery) {
    url += `&search=${encodeURIComponent(searchQuery)}&searchType=${searchType}`;
  }
  const recordsResult = await apiRequest(url);
  if (!recordsResult.ok || !isCurrent()) return;

  const data = recordsResult.data;
  totalRecords = data.total;

  if (data.records.length === 0) {
    const noResultsMsg = searchQuery
      ? `No records match "${searchQuery}". Try another identifier or search type.`
      : "No consent records. Records appear after the first API call for this bucket.";
    paint(
      body,
      html`<tr>
        <td class="table-empty" colspan=${(permissionGrid() ? currentBucketPermissions.length : 1) + 5}
        >
          ${noResultsMsg}
        </td>
      </tr>`,
    );
  } else {
    paint(
      body,
      html`${data.records.map((r, idx) => {
        const record = {
          email: r.email,
          name: r.name,
          emailHash: r.emailHash,
          permissions: r.permissions || {},
          pendingPermissions: r.pendingPermissions || [],
          customFields: r.customFields || {},
        };
        return html` <tr>
          <td class="col-select" @click=${(e) => e.stopPropagation()}>
            <label class="row-check"
              ><input
                type="checkbox"
                data-hash=${r.emailHash}
                .checked=${bucketSelectedHashes.has(r.emailHash)}
                aria-label="Select row"
                @change=${(e) =>
                  toggleBucketSelect(r.emailHash, e.target.checked)}
            /></label>
          </td>
          <td class="col-email">
            ${
              r.email
                ? html`<button
                    type="button"
                    class="link-btn email-text"
                    data-tooltip=${r.email}
                    @click=${() => openSubscriber(r.emailHash)}
                  >
                    ${r.email}
                  </button>`
                : html`<span class="email-hash" data-tooltip=${r.emailHash || ""}
                  >${
                    r.emailHash ? r.emailHash.substring(0, 16) + "…" : "N/A"
                  }</span
                >`
            }
          </td>
          <td>
            ${
              r.name
                ? html`<span class="name-text" data-tooltip=${r.name}>${r.name}</span>`
                : html`<span class="muted">—</span>`
            }
          </td>
          ${
            permissionGrid()
              ? currentBucketPermissions.map(
                  (p) =>
                    html`<td>
                      ${consentChip(r.permissions?.[p], r.pendingPermissions?.includes(p))}
                    </td>`,
                )
              : permissionSummary(record)
          }
          <td class="cell-date">${formatDate(r.lastChanged)}</td>
          <td class="col-actions">
            <div
              class="row-actions${currentBucketArchived ? " is-disabled" : ""}"
            >
              <button
                  class="btn-icon btn-icon--sm"
                  aria-label="Actions"
                  ?disabled=${currentBucketArchived}
                  @click=${(e) => toggleRowMenu(e, idx)} data-tooltip=${
                    currentBucketArchived
                      ? "Actions disabled (archived)"
                      : "Actions"
                  }>${KEBAB_ICON}</button>
              <div class="dropdown-menu" id="rowMenu-${idx}">
                <button
                  class="dropdown-item"
                  @click=${() => openEditPermissions(record)}
                >
                  Edit permissions
                </button>
                <button
                  class="dropdown-item"
                  @click=${() => openOptOutPage(record)}
                >
                  Open consent page
                  <svg
                    class="dropdown-item-icon"
                    width="12"
                    height="12"
                    viewBox="0 0 24 24"
                    fill="none"
                    stroke="currentColor"
                    stroke-width="2"
                    stroke-linecap="round"
                    stroke-linejoin="round"
                    aria-hidden="true"
                  >
                    <path
                      d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"
                    ></path>
                    <polyline points="15 3 21 3 21 9"></polyline>
                    <line x1="10" y1="14" x2="21" y2="3"></line>
                  </svg>
                </button>
                <button
                  class="dropdown-item"
                  @click=${() =>
                    showAuditForBucketAndIdentity(currentBucket, r.emailHash)}
                >
                  View audit
                </button>
              </div>
            </div>
          </td>
        </tr>`;
      })}`,
    );
  }

  // Sync select-all indeterminate state
  const all = document.getElementById("bucketSelectAll");
  if (all && bucketSelectedHashes.size > 0) {
    const visible = data.records.map((r) => r.emailHash);
    const allSel = visible.every((h) => bucketSelectedHashes.has(h));
    const someSel = visible.some((h) => bucketSelectedHashes.has(h));
    all.checked = allSel;
    all.indeterminate = someSel && !allSel;
  }

  updatePagination();
}

function updatePagination() {
  renderPager(document.getElementById("bucketPager"), {
    page: currentPage,
    pageSize,
    total: totalRecords,
    onPage: (n) => {
      currentPage = n;
      syncBucketUrl(true);
      loadBucket(currentBucket);
    },
    onPageSize: (n) => {
      pageSize = n;
      currentPage = 1;
      syncBucketUrl(true);
      loadBucket(currentBucket);
    },
  });
}

function toggleSort(column) {
  if (sortBy === column) {
    sortDir = sortDir === "asc" ? "desc" : "asc";
  } else {
    sortBy = column;
    sortDir = column === "lastchanged" ? "desc" : "asc";
  }
  localStorage.setItem(
    "beacon_sort_prefs",
    JSON.stringify({ sortBy, sortDir }),
  );
  currentPage = 1;
  if (currentBucket) {
    syncBucketUrl(true);
    loadBucket(currentBucket);
  }
}

function toggleSearchPopover(event) {
  event.stopPropagation();
  const popover = document.getElementById("searchPopover");
  const trigger = document.getElementById("searchTrigger");
  popover.classList.toggle("open");
  trigger.classList.toggle("active", popover.classList.contains("open"));
  if (popover.classList.contains("open")) {
    setTimeout(() => document.getElementById("searchInput")?.focus(), 50);
  }
}

function setSearchType(type) {
  searchType = type;
  applySearchType("searchPopover", type);
}

function searchRecords() {
  const input = document.getElementById("searchInput");
  searchQuery = input ? input.value.trim() : "";
  currentPage = 1;
  document.getElementById("searchPopover")?.classList.remove("open");
  if (currentBucket) {
    syncBucketUrl(true);
    loadBucket(currentBucket);
  }
}

function clearSearch() {
  const input = document.getElementById("searchInput");
  if (input) input.value = "";
  searchQuery = "";
  currentPage = 1;
  if (currentBucket) {
    syncBucketUrl(true);
    loadBucket(currentBucket);
  }
}

// Close search popover when clicking outside
document.addEventListener("click", (e) => {
  const popover = document.getElementById("searchPopover");
  const trigger = document.getElementById("searchTrigger");
  if (popover && !popover.contains(e.target) && !trigger?.contains(e.target)) {
    popover.classList.remove("open");
    trigger?.classList.remove("active");
  }
});

// BUCKET FIELD (token sheet)
attachBucketPicker(document.getElementById("tokenBucket"), {
  onSelect: selectBucket,
});

async function selectBucket(name) {
  document.getElementById("tokenBucket").value = name;
  tokenPermissions.clear();
  removedPermissions.clear();
  tokenDefaultOptOut = false;

  // If global double opt-in is on, check whether this bucket has it enabled
  if (appSettings.enableDoubleOptIn) {
    try {
      const r = await apiRequest(
        `/api/admin/buckets/${encodeURIComponent(name)}/options`,
      );
      if (r.ok && r.data) {
        tokenDefaultOptOut = r.data.doubleOptIn ?? true;
      }
    } catch {}
  }

  // Show/hide confirmation email notice + skip-email toggle
  document.getElementById("tokenDoubleOptInNotice").hidden =
    !tokenDefaultOptOut;
  document.getElementById("tokenSkipEmailGroup").hidden = !tokenDefaultOptOut;
  if (tokenDefaultOptOut)
    document.getElementById("tokenSendConfirmation").checked = true;

  renderPermissionsGrid();
}

// When the bucket field loses focus without an autocomplete selection, treat it the same as
// selecting from the dropdown: normalize the name, clear stale permissions, check double opt-in.
document.getElementById("tokenBucket")?.addEventListener("blur", function () {
  const name = this.value
    .trim()
    .toLowerCase()
    .replace(/\s+/g, "_")
    .replace(/[^a-z0-9_-]/g, "");
  if (!name) return;
  selectBucket(name);
});

// Close autocomplete when clicking outside their wrapper
document.addEventListener("click", function (e) {
  const permWrapper = document.getElementById(
    "permissionAutocomplete",
  )?.parentElement;
  if (permWrapper && !permWrapper.contains(e.target)) {
    hidePermissionSuggestions();
  }
  const wrapper = e.target.closest(".autocomplete-wrapper");
  for (const field of Object.values(CRON_FIELDS)) {
    const dropdown = document.getElementById(field.dropdown);
    if (dropdown && !wrapper?.contains(dropdown))
      dropdown.classList.remove("open");
  }
});

// Add bucket
let newBucketPerms = [];

function openNewBucketSheet(pushState = true) {
  if (!isModalOpen("newBucketSheet")) renderNewBucketPerms();
  openUrlSheet("newBucketSheet", "new-bucket", pushState);
}

function closeNewBucketSheet(force) {
  if (!closeUrlSheet("newBucketSheet", force)) return false;
  newBucketPerms = [];
  document.getElementById("newBucketName").value = "";
  renderNewBucketPerms();
  return true;
}

function renderNewBucketPerms() {
  const container = document.getElementById("newBucketPermsList");
  paint(
    container,
    newBucketPerms.length === 0
      ? html`<p class="list-empty">No permissions. Add one below.</p>`
      : html`${newBucketPerms.map(
          (p) =>
            html` <div class="permission-row" data-perm=${p}>
              <span class="permission-name">${formatPermission(p)}</span>
              <button
                type="button"
                class="btn-remove"
                @click=${() => removeNewBucketPerm(p)}
                data-tooltip="Remove"
                aria-label="Remove"
              >
                &times;
              </button>
            </div>`,
        )}`,
  );
}

function addNewBucketPerm() {
  const input = document.getElementById("createBucketPermInput");
  const perm = input.value
    .trim()
    .toLowerCase()
    .replace(/\s+/g, "_")
    .replace(/[^a-z0-9_-]/g, "");
  if (!perm) {
    notify("warning", "Permission name required", "Enter a permission name.");
    return;
  }
  if (newBucketPerms.includes(perm)) {
    notify(
      "warning",
      "Duplicate permission",
      "The permission is already in the list.",
    );
    return;
  }
  newBucketPerms.push(perm);
  input.value = "";
  renderNewBucketPerms();
}

function removeNewBucketPerm(perm) {
  newBucketPerms = newBucketPerms.filter((p) => p !== perm);
  renderNewBucketPerms();
}

async function createNewBucket() {
  const name = document
    .getElementById("newBucketName")
    .value.trim()
    .toLowerCase()
    .replace(/\s+/g, "_")
    .replace(/[^a-z0-9_-]/g, "");
  if (!name) {
    notify("warning", "Bucket name required", "Enter a bucket name.");
    return;
  }
  if (newBucketPerms.length === 0) {
    notify("warning", "Permission required", "Add at least one permission.");
    return;
  }
  if (buckets.some((b) => b.name === name)) {
    notify(
      "warning",
      "Bucket exists",
      `Bucket "${name}" already exists. Choose another name.`,
    );
    return;
  }

  let ok = true;
  for (const perm of newBucketPerms) {
    const result = await apiRequest(
      `/api/admin/buckets/${encodeURIComponent(name)}/permissions`,
      {
        method: "POST",
        body: { permission: perm },
      },
    );
    if (!result.ok) {
      ok = false;
      break;
    }
  }

  if (ok) {
    notify(
      "success",
      "Bucket created",
      `${name} has ${newBucketPerms.length} permission(s).`,
    );
    closeNewBucketSheet(true);
    await loadBuckets();
    showBucket(name);
  }
}
