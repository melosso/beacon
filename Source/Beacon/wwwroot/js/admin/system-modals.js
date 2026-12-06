// Subset of Markdown (bold, italic, links) mirrored from LoginFooterParser; returns lit parts, never raw HTML.
const PROMO_TOKEN =
  /\*\*(.+?)\*\*|__(.+?)__|\*(.+?)\*|_(.+?)_|\[(.*?)\]\(([^)]*)\)/;

function promoMarkdown(text) {
  const parts = [];
  while (text) {
    const m = PROMO_TOKEN.exec(text);
    if (!m) {
      parts.push(text);
      break;
    }
    const [token, bold1, bold2, em1, em2, linkText, url] = m;
    parts.push(text.slice(0, m.index));
    if (bold1 ?? bold2)
      parts.push(html`<strong>${promoMarkdown(bold1 ?? bold2)}</strong>`);
    else if (em1 ?? em2)
      parts.push(html`<em>${promoMarkdown(em1 ?? em2)}</em>`);
    else parts.push(promoLink(linkText, url));
    text = text.slice(m.index + token.length);
  }
  return parts;
}

function promoLink(text, url) {
  if (/^(https?:\/\/|\/\/)/i.test(url))
    return html`<a href=${url} target="_blank" rel="noopener noreferrer">${text}</a>`;
  if (/^(\/|#|mailto:|tel:)/i.test(url))
    return html`<a href=${url}>${text}</a>`;
  return text;
}

function initPromoBar() {
  updatePromoBar();
}

function updatePromoBar() {
  let bar = document.getElementById("promoBar");
  if (!appSettings.promoBarEnabled || !appSettings.promoBar.trim()) {
    if (bar) bar.classList.remove("is-visible");
    return;
  }
  if (!bar) {
    bar = document.createElement("div");
    bar.id = "promoBar";
    bar.className = "promo-bar";
    bar.setAttribute("role", "region");
    bar.setAttribute("aria-label", "Announcement");
    document.body.insertBefore(bar, document.querySelector(".app-shell"));
  }
  paint(
    bar,
    html`<div class="promo-bar-inner"><div class="promo-bar-content">${promoMarkdown(appSettings.promoBar)}</div>${
      (appSettings.promoBarDismissable ?? true)
        ? html`<button type="button" class="promo-bar-close" aria-label="Dismiss announcement" @click=${dismissPromoBar}><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M18 6L6 18M6 6l12 12"/></svg></button>`
        : nothing
    }</div>`,
  );
  requestAnimationFrame(showPromoBar);
}

async function onPromoBarToggle(checkbox) {
  if (checkbox.checked && !appSettings.promoBar.trim()) {
    checkbox.checked = false;
    notify(
      "error",
      "No announcement content",
      "Add announcement text in the announcement settings first.",
    );
    return;
  }
  saveSetting("promoBarEnabled", checkbox.checked);
  await saveCurrentSettings();
  updatePromoBar();
}

function openPromoBarModal() {
  const el = document.getElementById("modal-promoBar");
  el.value = appSettings.promoBar;
  updateCharCount(el);
  document.getElementById("modal-promoBarDismissable").checked =
    appSettings.promoBarDismissable ?? true;
  document.getElementById("modal-promoBarShowOnLogin").checked =
    appSettings.promoBarShowOnLogin ?? false;
  openModal("promoBarModal");
}

function closePromoBarModal(force) {
  closeModal("promoBarModal", force);
}

async function savePromoBarSettings() {
  const val = document.getElementById("modal-promoBar").value;
  appSettings.promoBar = val;
  appSettings.promoBarDismissable = document.getElementById(
    "modal-promoBarDismissable",
  ).checked;
  appSettings.promoBarShowOnLogin = document.getElementById(
    "modal-promoBarShowOnLogin",
  ).checked;
  if (!val.trim()) appSettings.promoBarEnabled = false;
  const toggle = document.getElementById("setting-promoBarEnabled");
  if (toggle) toggle.checked = appSettings.promoBarEnabled;
  await saveCurrentSettings();
  updatePromoBar();
  closePromoBarModal(true);
}

async function onLoginFooterToggle(checkbox) {
  if (checkbox.checked && !appSettings.loginFooter.trim()) {
    checkbox.checked = false;
    notify(
      "error",
      "No footer content",
      "Add footer text in the footer settings first.",
    );
    return;
  }
  saveSetting("loginFooterEnabled", checkbox.checked);
  await saveCurrentSettings();
}

function updateCharCount(textarea) {
  document.getElementById(`${textarea.id}-count`).textContent =
    `${textarea.value.length} / 500`;
}

async function savePerPermissionEmail(value) {
  await saveSettingImmediate("perPermissionEmail", value === "true");
}

function openLoginFooterModal() {
  const el = document.getElementById("modal-loginFooter");
  el.value = appSettings.loginFooter;
  updateCharCount(el);
  openModal("loginFooterModal");
}

function closeLoginFooterModal(force) {
  closeModal("loginFooterModal", force);
}

async function saveLoginFooterSettings() {
  const val = document.getElementById("modal-loginFooter").value;
  appSettings.loginFooter = val;
  if (!val.trim()) appSettings.loginFooterEnabled = false;
  const toggle = document.getElementById("setting-loginFooterEnabled");
  if (toggle) toggle.checked = appSettings.loginFooterEnabled;
  await saveCurrentSettings();
  closeLoginFooterModal(true);
}

function openCacheSettingsModal() {
  document.getElementById("setting-cacheTtlSeconds").value =
    appSettings.cacheTtlSeconds ?? 300;
  document.getElementById("setting-cacheConsentRecords").checked =
    appSettings.cacheConsentRecords ?? true;
  document.getElementById("setting-cacheBucketData").checked =
    appSettings.cacheBucketData ?? true;
  document.getElementById("cacheStatsResult").textContent = "";
  openModal("cacheSettingsModal");
  loadCacheStats();
}

function closeCacheSettingsModal(force) {
  closeModal("cacheSettingsModal", force);
}

async function saveCacheSettings() {
  appSettings.cacheTtlSeconds =
    parseInt(document.getElementById("setting-cacheTtlSeconds").value, 10) ||
    300;
  appSettings.cacheConsentRecords = document.getElementById(
    "setting-cacheConsentRecords",
  ).checked;
  appSettings.cacheBucketData = document.getElementById(
    "setting-cacheBucketData",
  ).checked;
  await saveCurrentSettings();
  closeCacheSettingsModal(true);
}

async function flushCache() {
  const btn = document.getElementById("btnFlushCache");
  if (btn) btn.disabled = true;
  try {
    const res = await apiRequest("/api/admin/cache", {
      method: "DELETE",
    });
    if (res.ok) {
      notify("success", "Cache flushed");
      loadCacheStats();
    } else {
      notify("error", "Flush failed", "The cache was not flushed. Retry.");
    }
  } finally {
    if (btn) btn.disabled = false;
  }
}

async function loadCacheStats() {
  const el = document.getElementById("cacheStatsResult");
  if (!el) return;
  const res = await apiRequest("/api/admin/cache/stats");
  if (res.ok && res.data) {
    const { enabled, provider, approximateKeyCount } = res.data;
    // The settings page toggle shows the disabled state.
    el.textContent = enabled
      ? `Provider: ${provider} — ~${approximateKeyCount} key${approximateKeyCount !== 1 ? "s" : ""} tracked`
      : "";
  }
}

// OPTIMIZATION SHEET
function openOptimizationSheet() {
  document.getElementById("setting-optimizationCron").value =
    appSettings.optimizationCron ?? "0 3 * * 0";
  document.getElementById("setting-optimizationVacuum").checked =
    appSettings.optimizationVacuum ?? true;
  openModal("optimizationSheet");
  loadOptimizationStatus();
}

function closeOptimizationSheet(force) {
  hideCronSuggestions();
  closeModal("optimizationSheet", force);
}

function formatBytes(bytes) {
  const units = ["B", "KB", "MB", "GB", "TB"];
  let i = 0;
  while (bytes >= 1024 && i < units.length - 1) {
    bytes /= 1024;
    i++;
  }
  return `${bytes.toFixed(i === 0 ? 0 : 1)} ${units[i]}`;
}

function describeOptimizationRun(run) {
  const seconds = (run.durationMs / 1000).toFixed(1);
  const size =
    run.sizeAfter < run.sizeBefore
      ? `${formatBytes(run.sizeBefore)} to ${formatBytes(run.sizeAfter)}`
      : formatBytes(run.sizeAfter);
  return `Last run ${new Date(run.finishedAt).toLocaleString()}: ${seconds} s, ${size}.`;
}

// Disables the controls on databases other than SQLite.
async function loadOptimizationStatus() {
  const res = await apiRequest("/api/admin/database/optimize");
  if (!res.ok || !res.data) return;
  const { supported, running, lastRun } = res.data;
  const toggle = document.getElementById("setting-enableOptimization");
  if (toggle) toggle.disabled = !supported && !toggle.checked;
  const desc = document.getElementById("optimizationCardDesc");
  if (desc && !supported)
    desc.textContent =
      "Available for SQLite. PostgreSQL, SQL Server and MySQL free storage and update statistics themselves.";
  const btn = document.getElementById("btnRunOptimization");
  if (btn) btn.disabled = !supported || running;
  const el = document.getElementById("optimizationStatus");
  if (!el) return;
  el.textContent = !supported
    ? "Optimization requires SQLite."
    : running
      ? "Optimization is running."
      : lastRun
        ? describeOptimizationRun(lastRun)
        : "No run since the last restart.";
}

async function runOptimization() {
  const btn = document.getElementById("btnRunOptimization");
  const el = document.getElementById("optimizationStatus");
  btn.disabled = true;
  el.textContent = "Optimizing. Large databases take several minutes.";
  try {
    const res = await apiRequest("/api/admin/database/optimize", {
      method: "POST",
    });
    // apiRequest reports failures.
    if (res.ok && res.data) notify("success", "Database optimized");
  } finally {
    await loadOptimizationStatus();
  }
}

// EMAIL SETTINGS MODAL
function openEmailSettingsModal() {
  if (
    typeof DISABLE_EMAIL_NOTIFICATIONS !== "undefined" &&
    DISABLE_EMAIL_NOTIFICATIONS
  )
    return;
  document.getElementById("emailProvider").value =
    appSettings.emailProvider || "none";
  document.getElementById("emailResendApiKey").value =
    appSettings.emailResendApiKey || "";
  document.getElementById("emailFromAddress").value =
    appSettings.emailFromAddress || "";
  document.getElementById("emailFromName").value =
    appSettings.emailFromName || "";
  document.getElementById("emailSmtpHost").value =
    appSettings.emailSmtpHost || "";
  document.getElementById("emailSmtpPort").value =
    appSettings.emailSmtpPort || 587;
  document.getElementById("emailSmtpUsername").value =
    appSettings.emailSmtpUsername || "";
  document.getElementById("emailSmtpPassword").value =
    appSettings.emailSmtpPassword || "";
  document.getElementById("emailSmtpUseTls").checked =
    appSettings.emailSmtpUseTls !== false;
  document.getElementById("emailQueueEnabled").checked =
    !!appSettings.emailQueueEnabled;
  showEmailProviderFields(appSettings.emailProvider || "none");
  openModal("emailSettingsModal");
}

function closeEmailSettingsModal(force) {
  closeModal("emailSettingsModal", force);
}

function showEmailProviderFields(provider) {
  const isConfigured = provider === "resend" || provider === "smtp";
  document.getElementById("email-fields-resend").hidden = !(
    provider === "resend"
  );
  document.getElementById("email-fields-smtp").hidden = !(provider === "smtp");
  document.getElementById("email-fields-sender").hidden = !isConfigured;
  document.getElementById("email-fields-queue").hidden = !isConfigured;
}

function validateEmailConfig(provider, fields) {
  if (provider === "resend") {
    if (!fields.emailResendApiKey?.trim()) return "Resend API key is required.";
  }
  if (provider === "smtp") {
    if (!fields.emailSmtpHost?.trim()) return "SMTP host is required.";
    if (
      !Number.isInteger(fields.emailSmtpPort) ||
      fields.emailSmtpPort < 1 ||
      fields.emailSmtpPort > 65535
    )
      return "Enter an SMTP port from 1 to 65535.";
    if (!fields.emailSmtpUsername?.trim()) return "SMTP username is required.";
    if (!fields.emailSmtpPassword?.trim()) return "SMTP password is required.";
  }
  if (provider === "resend" || provider === "smtp") {
    const sender = document.createElement("input");
    sender.type = "email";
    sender.required = true;
    sender.value = fields.emailFromAddress?.trim() || "";
    if (!sender.validity.valid) return "Enter a valid From address.";
  }
  return null;
}

async function onEmailNotificationsToggle(checkbox) {
  if (
    typeof DISABLE_EMAIL_NOTIFICATIONS !== "undefined" &&
    DISABLE_EMAIL_NOTIFICATIONS
  ) {
    checkbox.checked = false;
    return;
  }
  if (!checkbox.checked) {
    await saveSettingImmediate("emailNotifications", false);
    return;
  }
  const provider = appSettings.emailProvider || "none";
  if (provider === "none") {
    checkbox.checked = false;
    notify(
      "error",
      "No provider configured",
      "Select a provider in the email settings first.",
    );
    return;
  }
  const error = validateEmailConfig(provider, appSettings);
  if (error) {
    checkbox.checked = false;
    notify("error", "Incomplete configuration", error);
    return;
  }
  await saveSettingImmediate("emailNotifications", true);
}

async function saveEmailSettings() {
  const draft = {
    emailProvider: document.getElementById("emailProvider").value,
    emailResendApiKey: document.getElementById("emailResendApiKey").value,
    emailFromAddress: document.getElementById("emailFromAddress").value,
    emailFromName: document.getElementById("emailFromName").value,
    emailSmtpHost: document.getElementById("emailSmtpHost").value,
    emailSmtpPort:
      parseInt(document.getElementById("emailSmtpPort").value) || 587,
    emailSmtpUsername: document.getElementById("emailSmtpUsername").value,
    emailSmtpPassword: document.getElementById("emailSmtpPassword").value,
    emailSmtpUseTls: document.getElementById("emailSmtpUseTls").checked,
    emailQueueEnabled: document.getElementById("emailQueueEnabled").checked,
  };

  if (appSettings.emailNotifications && draft.emailProvider !== "none") {
    const error = validateEmailConfig(draft.emailProvider, draft);
    if (error) {
      notify("error", "Incomplete configuration", error);
      return;
    }
  }

  Object.assign(appSettings, draft);
  await saveCurrentSettings();
  closeEmailSettingsModal(true);
}

function openDoubleOptInSettingsModal() {
  const perPerm = appSettings.perPermissionEmail ?? false;
  document.getElementById("setting-perPermissionEmail").value = String(perPerm);
  openModal("doubleOptInSettingsModal");
}

function closeDoubleOptInSettingsModal() {
  closeModal("doubleOptInSettingsModal");
}

function openErasureNoticeModal() {
  document.getElementById("setting-erasureNoticeIncludeEmail").checked =
    !!appSettings.erasureNoticeIncludeEmail;
  openModal("erasureNoticeModal");
}

function closeErasureNoticeModal() {
  closeModal("erasureNoticeModal");
}

function toggleReveal(inputId, btn) {
  const input = document.getElementById(inputId);
  const isHidden = input.type === "password";
  input.type = isHidden ? "text" : "password";
  btn.classList.toggle("active", isHidden);
  btn.setAttribute("aria-pressed", String(isHidden));
}

function openObjectStorageModal() {
  document.getElementById("objectStorageProvider").value =
    appSettings.objectStorageProvider || "none";
  document.getElementById("objectStorageBucket").value =
    appSettings.objectStorageBucket || "";
  document.getElementById("objectStorageRegion").value =
    appSettings.objectStorageRegion || "us-east-1";
  document.getElementById("objectStorageEndpoint").value =
    appSettings.objectStorageEndpoint || "";
  document.getElementById("objectStorageAccessKey").value =
    appSettings.objectStorageAccessKey || "";
  document.getElementById("objectStorageSecretKey").value =
    appSettings.objectStorageSecretKey || "";
  document.getElementById("objectStoragePublicUrl").value =
    appSettings.objectStoragePublicUrl || "";
  document.getElementById("objectStorageTestResult").textContent = "";
  showObjectStorageProviderFields(appSettings.objectStorageProvider || "none");
  openModal("objectStorageModal");
}

function closeObjectStorageModal(force) {
  closeModal("objectStorageModal", force);
}

function showObjectStorageProviderFields(provider) {
  const endpointRow = document.getElementById("objectStorageEndpointRow");
  const regionRow = document.getElementById("objectStorageRegionRow");
  if (endpointRow)
    endpointRow.hidden = provider === "s3" || provider === "none";
  if (regionRow) regionRow.hidden = provider === "r2" || provider === "none";
}

async function testObjectStorageConnection() {
  const btn = document.getElementById("btnTestObjectStorage");
  const result = document.getElementById("objectStorageTestResult");
  if (btn) btn.disabled = true;
  result.textContent = "Testing…";
  result.className = "";
  try {
    const res = await apiRequest("/api/admin/settings/object-storage/test", {
      method: "POST",
      body: {
        provider: document.getElementById("objectStorageProvider").value,
        endpoint: document.getElementById("objectStorageEndpoint").value,
        bucket: document.getElementById("objectStorageBucket").value,
        region: document.getElementById("objectStorageRegion").value,
        accessKey: document.getElementById("objectStorageAccessKey").value,
        secretKey: document.getElementById("objectStorageSecretKey").value,
      },
    });
    if (res.ok && res.data) {
      result.textContent = res.data.success
        ? `Connected (${res.data.latencyMs}ms)`
        : res.data.message;
      result.className = res.data.success
        ? "test-result-ok"
        : "test-result-fail";
    }
  } catch {
    result.textContent = "Request failed.";
    result.className = "test-result-fail";
  } finally {
    if (btn) btn.disabled = false;
  }
}

async function saveObjectStorageSettings() {
  const provider = document.getElementById("objectStorageProvider").value;
  const bucket = document.getElementById("objectStorageBucket").value.trim();
  if (appSettings.objectStorage && provider !== "none" && !bucket) {
    notify("error", "Bucket required", "Enter a bucket name before saving.");
    return;
  }
  const publicUrl = document
    .getElementById("objectStoragePublicUrl")
    .value.trim();
  if (appSettings.objectStorage && !publicUrl) {
    notify("error", "Public URL required", "Enter a public URL before saving.");
    return;
  }
  appSettings.objectStorageProvider = provider;
  appSettings.objectStorageBucket = bucket;
  appSettings.objectStorageRegion = document
    .getElementById("objectStorageRegion")
    .value.trim();
  appSettings.objectStorageEndpoint = document
    .getElementById("objectStorageEndpoint")
    .value.trim();
  appSettings.objectStorageAccessKey = document.getElementById(
    "objectStorageAccessKey",
  ).value;
  appSettings.objectStorageSecretKey = document.getElementById(
    "objectStorageSecretKey",
  ).value;
  appSettings.objectStoragePublicUrl = publicUrl;
  await saveCurrentSettings();
  closeObjectStorageModal(true);
}

function openSubmissionFormsSettingsModal() {
  document.getElementById("setting-submissionDefaultRateLimitPerMinute").value =
    appSettings.submissionDefaultRateLimitPerMinute ?? 10;
  document.getElementById("setting-submissionDefaultHoneypotEnabled").checked =
    appSettings.submissionDefaultHoneypotEnabled ?? true;
  document.getElementById("setting-submissionDefaultConsentRequired").checked =
    appSettings.submissionDefaultConsentRequired ?? true;
  openModal("submissionFormsSettingsModal");
}

function closeSubmissionFormsSettingsModal(force) {
  closeModal("submissionFormsSettingsModal", force);
}

async function saveSubmissionFormsSettings() {
  appSettings.submissionDefaultRateLimitPerMinute =
    parseInt(
      document.getElementById("setting-submissionDefaultRateLimitPerMinute")
        .value,
      10,
    ) || 10;
  appSettings.submissionDefaultHoneypotEnabled = document.getElementById(
    "setting-submissionDefaultHoneypotEnabled",
  ).checked;
  appSettings.submissionDefaultConsentRequired = document.getElementById(
    "setting-submissionDefaultConsentRequired",
  ).checked;
  await saveCurrentSettings();
  closeSubmissionFormsSettingsModal(true);
}

function updateSidebarUser() {
  const name = currentUsername || "Admin";
  const nameEl = document.getElementById("sidebarUserName");
  const avatarEl = document.getElementById("sidebarUserAvatar");
  if (nameEl) nameEl.textContent = name.charAt(0).toUpperCase() + name.slice(1);
  if (avatarEl) avatarEl.textContent = name.charAt(0).toUpperCase();
}

function setupUserAuthNav(role) {
  const mode = typeof USER_AUTH_METHOD !== "undefined" ? USER_AUTH_METHOD : "";
  const isAdmin = !mode || role === "admin";
  document.documentElement.toggleAttribute("data-admin", isAdmin);
  const settingsNavAccount = document.getElementById("settingsNavAccount");
  const settingsNavDivider = document.getElementById("settingsNavDivider");
  const settingsNavUsers = document.getElementById("settingsNavUsers");
  if (settingsNavAccount) settingsNavAccount.hidden = false;
  if (isAdmin && settingsNavDivider) settingsNavDivider.hidden = false;
  if (isAdmin && settingsNavUsers) settingsNavUsers.hidden = false;
  const settingsNavApiKeys = document.getElementById("settingsNavApiKeys");
  if (isAdmin && settingsNavApiKeys) settingsNavApiKeys.hidden = false;
  const authNotice = document.getElementById("users-auth-disabled-notice");
  if (authNotice) authNotice.hidden = mode;
  const navWorkflow = document.getElementById("navWorkflow");
  if (navWorkflow) navWorkflow.hidden = !isAdmin;
  if (!isAdmin) {
    for (const id of [
      "settingsNavGeneral",
      "settingsNavModules",
      "settingsNavDataPolicies",
      "settingsNavIntegration",
      "settingsNavSystem",
      "settingsNavSystemDivider",
      "settingsNavConnectors",
      "settingsNavPersonalisation",
    ]) {
      const el = document.getElementById(id);
      if (el) el.hidden = true;
    }
  }
}
