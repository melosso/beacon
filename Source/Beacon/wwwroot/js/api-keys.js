// API KEYS VIEW
function triggerClass(el, cls, duration = 700) {
  if (!el) return;
  el.classList.remove(cls);
  void el.offsetWidth;
  el.classList.add(cls);
  setTimeout(() => el.classList.remove(cls), duration);
}

const KNOWN_PERMISSIONS = [
  { value: "_all", label: "Full access (_all)" },
  { value: "consent:read", label: "Consent — Read" },
  { value: "consent:write", label: "Consent — Write" },
  { value: "consent:export", label: "Consent — Export" },
  { value: "tokens:write", label: "Tokens — Generate" },
  { value: "buckets:read", label: "Buckets — Read" },
  { value: "buckets:write", label: "Buckets — Write" },
  { value: "submissions:read", label: "Submissions — Read" },
  { value: "submissions:write", label: "Submissions — Write" },
  { value: "audit:read", label: "Audit — Read" },
  { value: "webhooks:read", label: "Webhooks — Read" },
  { value: "webhooks:write", label: "Webhooks — Write" },
];

let _apiKeysAll = [],
  _apiKeysPage = 1,
  _apiKeysPageSize = 25;
let _editApiKey = null;
let _newRawApiKey = "";

async function loadApiKeys() {
  const [result, users] = await Promise.all([
    apiRequest("/api/admin/api-keys"),
    apiRequest("/api/admin/users"),
  ]);
  if (!result.ok) return;
  const userKeys = (users.ok ? users.data : []).map((u) => ({
    id: `user-${u.id}`,
    user: u,
    name: u.username,
    permissions: [u.role === "admin" ? "_all" : "user role"],
    isEnabled: u.isEnabled,
    createdAt: u.createdAt,
  }));
  _apiKeysAll = [...(result.data || []), ...userKeys];
  _apiKeysPage = 1;
  renderApiKeysPage();
}

function renderApiKeysPage() {
  const start = (_apiKeysPage - 1) * _apiKeysPageSize;
  renderApiKeysTable(_apiKeysAll.slice(start, start + _apiKeysPageSize));
  renderApiKeysPagination();
}

function renderApiKeysPagination() {
  const bar = document.getElementById("apiKeysPaginationBar");
  if (!bar) return;
  bar.hidden = _apiKeysAll.length <= _apiKeysPageSize;
  renderPager(bar, {
    page: _apiKeysPage,
    pageSize: _apiKeysPageSize,
    total: _apiKeysAll.length,
    sizes: [10, 25, 50],
    onPage: (n) => {
      _apiKeysPage = n;
      renderApiKeysPage();
    },
    onPageSize: (n) => {
      _apiKeysPageSize = n;
      _apiKeysPage = 1;
      renderApiKeysPage();
    },
  });
}

function renderPermissionBadges(permissions) {
  if (!permissions?.length) return html`<span class="text-muted">—</span>`;
  return permissions.map(
    (p) =>
      html`<span class="status-badge status-badge--sm${p === "_all" ? "" : " status-badge-muted"}">${p}</span>`,
  );
}

function apiKeyStatus(k) {
  if (!k.isEnabled) return { label: "Disabled", tone: "text-muted" };
  const now = new Date();
  if (k.activeFrom && now < parseServerDate(k.activeFrom))
    return { label: "Pending", tone: "text-warning" };
  if (k.activeUntil && now > parseServerDate(k.activeUntil))
    return { label: "Expired", tone: "text-danger" };
  return { label: "Active", tone: "text-success" };
}

function renderApiKeysTable(keys) {
  const tbody = document.getElementById("apiKeysBody");
  if (!keys.length) {
    paint(
      tbody,
      html`<tr><td colspan="7"><div class="table-empty-state">
          <svg width="32" height="32" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><circle cx="7.5" cy="15.5" r="5.5"/><path d="m21 2-9.6 9.6"/><path d="m15.5 7.5 3 3L22 7l-3-3"/></svg>
          <p class="empty-title">No API keys</p>
          <p class="empty-sub">Add an API key to grant programmatic access.</p>
        </div></td></tr>`,
    );
    return;
  }
  paint(
    tbody,
    html`${keys.map((k) => {
      const st = apiKeyStatus(k);
      return html`
        <tr>
          <td><strong>${k.name}</strong>${k.user ? html` <span class="status-badge status-badge--sm status-badge-muted">User</span>` : nothing}</td>
          <td>${renderPermissionBadges(k.permissions)}</td>
          <td><span class=${st.tone}>${st.label}</span></td>
          <td>${k.activeUntil ? parseServerDate(k.activeUntil).toLocaleDateString(UI_LOCALE, { timeZone: "UTC" }) : html`<span class="text-muted">—</span>`}</td>
          <td>${k.createdAt ? parseServerDate(k.createdAt).toLocaleDateString(UI_LOCALE) : "-"}</td>
          <td>${k.lastUsedAt ? formatRelativeTime(k.lastUsedAt) : html`<span class="text-muted">${k.user ? "—" : "Never"}</span>`}</td>
          <td class="col-actions">${rowMenu(
            `apiKeyDropdown-${k.id}`,
            k.user
              ? [
                  [
                    "Regenerate key",
                    () => regenerateUserApiKey(k.user.id, k.user.username),
                  ],
                ]
              : [
                  ["Edit API key", () => openEditApiKeyModal(k)],
                  [
                    k.isEnabled ? "Disable" : "Enable",
                    () => toggleApiKeyEnabled(k.id, k.isEnabled),
                  ],
                  ["Rotate key", () => rotateApiKey(k.id, k.name)],
                  ["Delete", () => deleteApiKey(k.id, k.name), true],
                ],
          )}</td>
        </tr>`;
    })}`,
  );
  staggerRows(tbody);
}

function buildPermissionCheckboxes(containerId, selected) {
  const container = document.getElementById(containerId);
  if (!container) return;
  // Initial sync keeps the saved selection; toggling _all sets every box to match it.
  const syncAllState = (event) => {
    const isAll = container.querySelector('input[value="_all"]').checked;
    container
      .querySelectorAll('input[type=checkbox]:not([value="_all"])')
      .forEach((cb) => {
        if (event || isAll) cb.checked = isAll;
        cb.disabled = isAll;
        if (isAll) triggerClass(cb, "cb-flash", 300);
      });
  };
  paint(
    container,
    html`${KNOWN_PERMISSIONS.map(
      (p) => html`
        <label class="check-row">
          <input type="checkbox" value=${p.value} ?checked=${selected.includes(p.value)}
            @change=${p.value === "_all" ? syncAllState : null}>
          ${p.label}
        </label>`,
    )}`,
  );
  syncAllState();
}

function getCheckedPermissions(containerId) {
  const container = document.getElementById(containerId);
  if (!container) return [];
  return Array.from(
    container.querySelectorAll("input[type=checkbox]:checked"),
  ).map((cb) => cb.value);
}

function openAddApiKeyModal() {
  document.getElementById("newApiKeyName").value = "";
  const today = new Date();
  document.getElementById("newApiKeyActiveFrom").value = isoDate(today);
  document.getElementById("newApiKeyActiveUntil").value = isoDate(
    new Date(today.getFullYear(), today.getMonth(), today.getDate() + 90),
  );
  document.getElementById("newApiKeyRevealSection").hidden = true;
  buildPermissionCheckboxes("newApiKeyPermissions", []);
  const btn = document.getElementById("addApiKeyBtn");
  btn.classList.remove("is-loading");
  btn.disabled = false;
  btn.querySelector(".btn-label").textContent = "Create API key";
  document.getElementById("addApiKeyCancelBtn").hidden = false;
  _newRawApiKey = "";
  openModal("addApiKeyModal");
  setTimeout(() => document.getElementById("newApiKeyName")?.focus(), 50);
}

function closeAddApiKeyModal(force) {
  closeModal("addApiKeyModal", force);
}

async function createApiKey() {
  if (_newRawApiKey) {
    closeAddApiKeyModal();
    return;
  }
  const name = document.getElementById("newApiKeyName").value.trim();
  const permissions = getCheckedPermissions("newApiKeyPermissions");
  const activeFrom = document.getElementById("newApiKeyActiveFrom").value;
  const activeUntil = document.getElementById("newApiKeyActiveUntil").value;

  if (!name) {
    notify("error", "Name required", "Enter a name.");
    return;
  }
  if (_apiKeysAll.some((k) => k.name.toLowerCase() === name.toLowerCase())) {
    notify(
      "error",
      "Duplicate name",
      "An API key with this name exists. Choose another name.",
    );
    return;
  }
  if (!permissions.length) {
    notify("error", "Permission required", "Select at least one permission.");
    return;
  }
  if (
    activeFrom &&
    activeUntil &&
    new Date(activeUntil) <= new Date(activeFrom)
  ) {
    notify("error", "Invalid dates", "Set active until after active from.");
    return;
  }

  const btn = document.getElementById("addApiKeyBtn");
  btn.classList.add("is-loading");
  btn.disabled = true;

  const body = { name, permissions };
  if (activeFrom)
    body.activeFrom =
      activeFrom === isoDate(new Date())
        ? new Date().toISOString()
        : activeFrom;
  if (activeUntil) body.activeUntil = activeUntil;

  const result = await apiRequest("/api/admin/api-keys", {
    method: "POST",
    body,
  });

  btn.classList.remove("is-loading");
  btn.disabled = false;

  if (result.ok) {
    _newRawApiKey = result.data.apiKey;
    const newKeyOut = document.getElementById("newApiKeyOutput");
    newKeyOut.textContent = _newRawApiKey;
    document.getElementById("newApiKeyRevealSection").hidden = false;
    document
      .getElementById("newApiKeyRevealSection")
      .setAttribute("data-uncopied", "");
    guardReset("addApiKeyModal");
    triggerClass(newKeyOut, "key-new", 1200);
    btn.querySelector(".btn-label").textContent = "Done";
    document.getElementById("addApiKeyCancelBtn").hidden = true;
    loadApiKeys();
  }
}

function copyNewApiKey() {
  if (!_newRawApiKey) return;
  document
    .getElementById("newApiKeyRevealSection")
    .removeAttribute("data-uncopied");
  clipboardWrite(_newRawApiKey).then(() => {
    triggerClass(document.getElementById("newApiKeyOutput"), "key-copied", 700);
    notify("success", "API key copied");
  });
}

async function deleteApiKey(id, name) {
  openConfirmModal(
    `Delete API Key`,
    html`Delete <strong>${name}</strong>? This action cannot be undone. Any services using this key will lose access.`,
    "Delete",
    async () => {
      const result = await apiRequest(`/api/admin/api-keys/${id}`, {
        method: "DELETE",
      });
      if (result.ok) {
        loadApiKeys();
        notify("success", "API key deleted");
      }
    },
  );
}

async function toggleApiKeyEnabled(id, currentEnabled) {
  const result = await apiRequest(`/api/admin/api-keys/${id}/enabled`, {
    method: "PATCH",
    body: { isEnabled: !currentEnabled },
  });
  if (result.ok) loadApiKeys();
}

async function rotateApiKey(id, name) {
  openConfirmModal(
    `Rotate API Key`,
    html`Rotate <strong>${name}</strong>? The current key will be invalidated immediately.`,
    "Rotate",
    async () => {
      const result = await apiRequest(`/api/admin/api-keys/${id}/rotate`, {
        method: "POST",
      });
      if (result.ok) {
        revealApiKey(result.data.apiKey, `New key for "${name}".`);
        loadApiKeys();
      }
    },
  );
}

// Shared by API keys, user keys and the own account key.
function revealApiKey(key, description) {
  document.getElementById("apiKeyRevealDesc").textContent = description;
  const out = document.getElementById("apiKeyRevealOutput");
  out.textContent = key;
  out.setAttribute("data-uncopied", "");
  openModal("apiKeyRevealModal");
  triggerClass(out, "key-new", 1200);
}

function closeApiKeyRevealModal(force) {
  if (closeModal("apiKeyRevealModal", force))
    document.getElementById("apiKeyRevealOutput").textContent = "";
}

function copyRevealedApiKey() {
  const out = document.getElementById("apiKeyRevealOutput");
  if (!out.textContent) return;
  out.removeAttribute("data-uncopied");
  clipboardWrite(out.textContent).then(() => {
    triggerClass(out, "key-copied", 700);
    notify("success", "API key copied");
  });
}

function openEditApiKeyModal(key) {
  _editApiKey = {
    id: key.id,
    dates: [key.activeFrom, key.activeUntil].map(
      (d) => d?.slice(0, 10) || null,
    ),
  };
  document.getElementById("editApiKeyDesc").textContent =
    `Permissions and dates of "${key.name}".`;
  buildPermissionCheckboxes("editApiKeyPermissionsList", key.permissions || []);
  _editApiKey.permissions = getCheckedPermissions(
    "editApiKeyPermissionsList",
  ).join();
  document.getElementById("editApiKeyActiveFrom").value =
    _editApiKey.dates[0] ?? "";
  document.getElementById("editApiKeyActiveUntil").value =
    _editApiKey.dates[1] ?? "";
  openModal("editApiKeyModal");
}

function closeEditApiKeyModal(force) {
  if (closeModal("editApiKeyModal", force)) _editApiKey = null;
}

async function saveApiKey() {
  const permissions = getCheckedPermissions("editApiKeyPermissionsList");
  const activeFrom =
    document.getElementById("editApiKeyActiveFrom").value || null;
  const activeUntil =
    document.getElementById("editApiKeyActiveUntil").value || null;
  if (!permissions.length) {
    notify("error", "Permission required", "Select at least one permission.");
    return;
  }
  if (
    activeFrom &&
    activeUntil &&
    new Date(activeUntil) <= new Date(activeFrom)
  ) {
    notify("error", "Invalid dates", "Set active until after active from.");
    return;
  }

  const edit = _editApiKey;
  const url = `/api/admin/api-keys/${edit.id}`;
  const btn = document.getElementById("editApiKeySaveBtn");
  btn.classList.add("is-loading");
  btn.disabled = true;
  let ok = true;
  // Only changed parts are sent. A retry after a partial failure skips the saved part.
  if (permissions.join() !== edit.permissions) {
    ok = (
      await apiRequest(`${url}/permissions`, {
        method: "PATCH",
        body: { permissions },
      })
    ).ok;
    if (ok) edit.permissions = permissions.join();
  }
  if (ok && [activeFrom, activeUntil].join() !== edit.dates.join()) {
    ok = (
      await apiRequest(`${url}/dates`, {
        method: "PATCH",
        body: { activeFrom, activeUntil },
      })
    ).ok;
  }
  btn.classList.remove("is-loading");
  btn.disabled = false;
  loadApiKeys();
  if (!ok) return;
  if (_editApiKey === edit) closeEditApiKeyModal(true);
  notify("success", "API key saved");
}
