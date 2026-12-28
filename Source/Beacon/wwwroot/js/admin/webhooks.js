// WEBHOOK CONFIGURATION
const WEBHOOK_DEFAULT_BODY = JSON.stringify(
  {
    bucket: "{{bucket}}",
    emailHash: "{{emailHash}}",
    permissions: "{{permissions}}",
    timestamp: "{{timestamp}}",
  },
  null,
  2,
).replace('"{{permissions}}"', "{{permissions}}");

let webhookHeaders = {};

function insertWebhookVar(name) {
  const ta = document.getElementById("webhookBody");
  const start = ta.selectionStart;
  const end = ta.selectionEnd;
  const text = ta.value;
  const varText = `{{${name}}}`;
  ta.value = text.substring(0, start) + varText + text.substring(end);
  ta.selectionStart = ta.selectionEnd = start + varText.length;
  ta.dispatchEvent(new Event("input", { bubbles: true }));
  ta.focus();
}

function resetWebhookBodyTemplate() {
  const ta = document.getElementById("webhookBody");
  ta.value = WEBHOOK_DEFAULT_BODY;
  ta.dispatchEvent(new Event("input", { bubbles: true }));
  closeWebhookTemplateMenu();
}

function checkWebhookEmailVar(body) {
  const warning = document.getElementById("webhookEmailWarning");
  if (warning) warning.hidden = !/\{\{\s*email\s*\}\}/i.test(body);
}

function toggleWebhookTemplateMenu(trigger) {
  const menu = document.getElementById("webhookTemplateMenu");
  const isOpen = menu.classList.contains("open");
  closeAllMenus();
  if (!isOpen) {
    menu.classList.add("open");
    const rect = trigger.getBoundingClientRect();
    menu.style.top = `${rect.bottom + 4}px`;
    menu.style.left = `${rect.right - menu.offsetWidth}px`;
    openMenuId = "webhookTemplateMenu";
  }
}

function closeWebhookTemplateMenu() {
  document.getElementById("webhookTemplateMenu")?.classList.remove("open");
  if (openMenuId === "webhookTemplateMenu") openMenuId = null;
}

function formatBodyTemplate(template) {
  if (!template) return null;
  try {
    return JSON.stringify(JSON.parse(template), null, 2);
  } catch {
    return template;
  }
}

function setWebhookBadge(configured, enabled = true) {
  const badge = document.getElementById("webhookStatusBadge");
  if (configured) {
    badge.textContent = enabled ? "Active" : "Disabled";
    badge.classList.toggle("active", enabled);
  } else {
    badge.textContent = "Not configured";
    badge.classList.remove("active");
  }
}

async function showOptionsModal(pushState = true) {
  if (!currentBucket) return;

  // Set bucket ID in basic section
  document.getElementById("optionsBucketId").value = currentBucket;

  // Update archive button state
  const archiveBtn = document.getElementById("optionsArchiveBtn");
  archiveBtn.textContent = currentBucketArchived
    ? "Unarchive bucket"
    : "Archive bucket";

  // Load bucket permissions
  loadBucketPerms();

  // Reset webhook fields
  webhookHeaders = {};
  document.getElementById("webhookUrl").value = "";
  document.getElementById("webhookMethod").value = "POST";
  document.getElementById("webhookBody").value = WEBHOOK_DEFAULT_BODY;
  document.getElementById("webhookBucketEvents").checked = false;
  paint(document.getElementById("webhookHeadersGrid"), nothing);
  document.getElementById("deleteWebhookBtn").hidden = true;
  document.getElementById("webhookSecretSection").hidden = true;
  document.getElementById("webhookSecretValue").value = "";
  document.getElementById("webhookSecretKept").hidden = true;
  document.getElementById("webhookEnabledRow").hidden = true;
  document.getElementById("webhookAdvanced").open = false;
  setWebhookBadge(false);

  const sections = document.querySelectorAll("#optionsModal .options-section");
  sections.forEach((d, i) => (d.open = i === 0));

  // Load bucket options (email settings)
  loadBucketOptions();

  // Load existing webhook config if exists
  try {
    const result = await apiRequest(
      `/api/admin/buckets/${encodeURIComponent(currentBucket)}/webhook`,
    );
    if (result.ok && result.data?.configured) {
      const config = result.data;
      document.getElementById("webhookUrl").value = config.url || "";
      document.getElementById("webhookMethod").value = config.method || "POST";
      const webhookBodyVal =
        formatBodyTemplate(config.bodyTemplate) || WEBHOOK_DEFAULT_BODY;
      document.getElementById("webhookBody").value = webhookBodyVal;
      checkWebhookEmailVar(webhookBodyVal);
      webhookHeaders = config.headers || {};
      renderWebhookHeaders();
      document.getElementById("deleteWebhookBtn").hidden = false;
      document.getElementById("webhookSecretKept").hidden = false;
      document.getElementById("webhookEnabledRow").hidden = false;
      document.getElementById("webhookEnabled").checked = config.isEnabled;
      document.getElementById("webhookBucketEvents").checked =
        !!config.bucketEvents;
      document.getElementById("webhookAdvanced").open =
        document.getElementById("webhookMethod").value !== "POST" ||
        Object.keys(webhookHeaders).length > 0 ||
        webhookBodyVal !== WEBHOOK_DEFAULT_BODY;
      setWebhookBadge(true, config.isEnabled);

      sections[2].open = true;
    }
  } catch (err) {
    // No webhook configured
  }

  // Populate brand identity section
  const biContent = document.getElementById("optionsBrandIdentityContent");
  const biBadge = document.getElementById("optionsBrandBadge");
  const identity = getBrandIdentityForBucket(currentBucket);
  if (biContent) {
    if (identity) {
      const accent = safeColor(identity.settings?.primaryAccent, null);
      paint(
        biContent,
        html`<div class="identity-chip">${
          accent
            ? html`<span class="swatch" data-vars="--swatch:${accent}"></span>`
            : nothing
        }<span>${identity.name}</span></div>`,
      );
      if (biBadge) {
        biBadge.textContent = identity.name;
        biBadge.hidden = false;
      }
    } else {
      paint(
        biContent,
        html`<p class="list-empty">Uses the default identity.</p>`,
      );
      if (biBadge) biBadge.hidden = true;
    }
  }

  openModal("optionsModal");

  // Update URL to include modal state
  if (pushState) {
    const url = new URL(window.location);
    url.searchParams.set("modal", "options");
    history.pushState(null, "", url);
  }
}

function closeOptionsModal(force) {
  if (!closeModal("optionsModal", force)) return false;
  webhookHeaders = {};
  bucketPermsData = [];
  document.getElementById("newBucketPermInput").value = "";
  if (currentBucket) loadBucketFeatureBadges(currentBucket);

  // Remove modal param from URL
  const url = new URL(window.location);
  url.searchParams.delete("modal");
  history.replaceState(null, "", url);
  return true;
}

async function loadBucketOptions() {
  if (!currentBucket) return;
  const toggle = document.getElementById("bucketDoubleOptIn");
  const label = document.getElementById("bucketDoubleOptInLabel");
  const emailDisabled =
    typeof DISABLE_EMAIL_NOTIFICATIONS !== "undefined" &&
    DISABLE_EMAIL_NOTIFICATIONS;
  const reason = emailDisabled
    ? "Email is turned off on this server (DISABLE_EMAIL_NOTIFICATIONS), so confirmation emails cannot be sent."
    : !appSettings.emailNotifications
      ? "Email notifications are off. Turn them on under Settings, Connections to send confirmation emails."
      : (appSettings.emailProvider ?? "none") === "none"
        ? "No email provider is set. Choose one under Settings, Connections to send confirmation emails."
        : !appSettings.enableDoubleOptIn
          ? "Double opt-in is off for all buckets. Turn it on under Settings, Modules to set it per bucket."
          : null;
  const globalEnabled = !reason;
  const reasonEl = document.getElementById("bucketDoubleOptInReason");
  if (reasonEl) {
    if (reason) reasonEl.dataset.tooltip = reason;
    else delete reasonEl.dataset.tooltip;
  }

  // Default state: inherit global (true), grayed out when global feature is off or email is disabled
  if (toggle) toggle.checked = true;
  if (toggle) toggle.disabled = !globalEnabled;
  label
    ?.closest(".toggle-row")
    ?.querySelectorAll(":scope > div, .toggle-track")
    .forEach((el) => el.classList.toggle("is-disabled", !globalEnabled));

  const bucket = currentBucket;
  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(bucket)}/options`,
  );
  if (currentBucket !== bucket || !result.ok || !result.data) return;

  if (toggle) toggle.checked = result.data.doubleOptIn ?? true;
  const utmEl = document.getElementById("bucketUtmCampaign");
  if (utmEl) utmEl.value = result.data.utmCampaign ?? "";
  renderBucketSurvey(
    result.data.surveyReasons ?? [],
    result.data.surveyBlocker,
  );
  const { surveyOffered: offered = 0, surveyAnswered: answered = 0 } =
    result.data;
  document.getElementById("bucketSurveyRate").textContent = offered
    ? `${answered} of ${offered} shown surveys answered (${Math.round((answered / offered) * 100)}%).`
    : "No surveys shown yet.";
}

let bucketSurveyReasons = [];

const surveyBlockerText = {
  module_off:
    "Survey is off. Enable unsubscribe surveys under Settings, Modules.",
  archived: "Survey is off. Archived buckets do not show it.",
  too_few_reasons: "Survey is off. Add at least two reasons to show it.",
};

function renderBucketSurvey(reasons, blocker) {
  bucketSurveyReasons = reasons;
  const status = document.getElementById("bucketSurveyStatus");
  status.hidden = !blocker;
  status.textContent = surveyBlockerText[blocker] ?? "";
  const full = reasons.length >= 8;
  document.getElementById("newBucketSurveyReason").disabled = full;
  document.getElementById("bucketSurveyAdd").disabled = full;
  paint(
    document.getElementById("bucketSurveyReasons"),
    reasons.length === 0
      ? html`<p class="list-empty">No reasons.</p>`
      : html`${reasons.map(
          (reason) => html`
        <div class="permission-row">
          <span class="permission-name">${reason.label}</span>
          <span class="permission-count">${reason.responses} ${reason.responses === 1 ? "response" : "responses"}</span>
          <button type="button" class="btn-remove" @click=${() => removeBucketSurveyReason(reason.id)}
            data-tooltip="Remove" aria-label=${`Remove ${reason.label}`}>&times;</button>
        </div>`,
        )}`,
  );
}

async function saveBucketSurveyReasons(surveyReasons) {
  const bucket = currentBucket;
  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(bucket)}/options`,
    {
      method: "PUT",
      body: {
        doubleOptIn:
          document.getElementById("bucketDoubleOptIn")?.checked ?? true,
        utmCampaign:
          document.getElementById("bucketUtmCampaign")?.value.trim() || null,
        surveyReasons: surveyReasons.map(({ id, label }) => ({ id, label })),
      },
    },
  );
  if (currentBucket !== bucket) return false;
  if (!result.ok) {
    notify("error", "Reasons not saved", result.data?.error);
    return false;
  }
  await loadBucketOptions();
  return true;
}

async function addBucketSurveyReason() {
  const input = document.getElementById("newBucketSurveyReason");
  const label = input.value.trim();
  if (!label) {
    notify("warning", "Reason required", "Enter a reason.");
    return;
  }
  if (
    bucketSurveyReasons.some(
      (reason) => reason.label.toLowerCase() === label.toLowerCase(),
    )
  ) {
    notify(
      "warning",
      "Duplicate reason",
      "The survey already has this reason.",
    );
    return;
  }
  if (
    await saveBucketSurveyReasons([...bucketSurveyReasons, { id: null, label }])
  ) {
    input.value = "";
    input.focus();
  }
}

async function removeBucketSurveyReason(id) {
  if (
    await saveBucketSurveyReasons(
      bucketSurveyReasons.filter((reason) => reason.id !== id),
    )
  )
    document.getElementById("newBucketSurveyReason").focus();
}

async function saveBucketUtmCampaign() {
  if (!currentBucket) return;
  const utmEl = document.getElementById("bucketUtmCampaign");
  const utmCampaign = utmEl?.value.trim() || null;
  const doubleOptInToggle = document.getElementById("bucketDoubleOptIn");
  await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(currentBucket)}/options`,
    {
      method: "PUT",
      body: { doubleOptIn: doubleOptInToggle?.checked ?? true, utmCampaign },
    },
  );
}

async function saveBucketDoubleOptIn(value) {
  if (!currentBucket) return;
  const utmEl = document.getElementById("bucketUtmCampaign");
  const utmCampaign = utmEl?.value.trim() || null;
  const res = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(currentBucket)}/options`,
    {
      method: "PUT",
      body: { doubleOptIn: value, utmCampaign },
    },
  );
  if (res.ok) {
    notify("success", "Email settings saved");
  } else {
    notify("error", "Save failed", "Email settings not saved. Retry.");
    const toggle = document.getElementById("bucketDoubleOptIn");
    if (toggle) toggle.checked = !value;
  }
}

function addWebhookHeader() {
  const keyInput = document.getElementById("newHeaderKey");
  const valueInput = document.getElementById("newHeaderValue");
  const key = keyInput.value.trim();
  const value = valueInput.value.trim();

  if (!key || !value) return;

  webhookHeaders[key] = value;
  renderWebhookHeaders();
  keyInput.dispatchEvent(new Event("input", { bubbles: true }));

  keyInput.value = "";
  valueInput.value = "";
}

function removeWebhookHeader(key) {
  delete webhookHeaders[key];
  renderWebhookHeaders();
  document
    .getElementById("webhookHeadersGrid")
    .dispatchEvent(new Event("input", { bubbles: true }));
}

function renderWebhookHeaders() {
  const grid = document.getElementById("webhookHeadersGrid");
  const entries = Object.entries(webhookHeaders);

  paint(
    grid,
    entries.length === 0
      ? html`<p class="list-empty">No headers.</p>`
      : html`${entries.map(
          ([key, value]) => html`
        <div class="custom-field-row">
          <div class="custom-field-key">${key}</div>
          <div class="custom-field-value">${value}</div>
          <button type="button" class="btn-icon-small" @click=${() => removeWebhookHeader(key)} data-tooltip="Remove" aria-label="Remove header">
            <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true">
              <line x1="18" y1="6" x2="6" y2="18"></line>
              <line x1="6" y1="6" x2="18" y2="18"></line>
            </svg>
          </button>
        </div>`,
        )}`,
  );
}

async function saveWebhook() {
  const url = document.getElementById("webhookUrl").value.trim();
  const method = document.getElementById("webhookMethod").value;
  const bodyTemplate = document.getElementById("webhookBody").value.trim();

  if (!url) {
    notify("error", "URL required", "Enter a webhook endpoint URL.");
    return;
  }

  const payload = {
    url,
    method,
    headers: Object.keys(webhookHeaders).length > 0 ? webhookHeaders : null,
    bodyTemplate: bodyTemplate || null,
    bucketEvents: document.getElementById("webhookBucketEvents").checked,
  };

  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(currentBucket)}/webhook`,
    { method: "POST", body: payload },
  );

  if (result.ok) {
    guardReset("optionsModal");
    if (result.data?.signingSecret) {
      showWebhookSecret(result.data.signingSecret);
      document.getElementById("deleteWebhookBtn").hidden = false;
      document.getElementById("webhookEnabledRow").hidden = false;
      document.getElementById("webhookEnabled").checked = true;
      setWebhookBadge(true);
      notify(
        "success",
        "Webhook saved",
        "Copy the signing secret now. The secret is shown once.",
      );
    } else {
      setWebhookBadge(true);
      notify("success", "Webhook saved");
      closeOptionsModal();
    }
  }
}

async function setWebhookEnabled(enabled) {
  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(currentBucket)}/webhook/enabled`,
    { method: "PUT", body: { enabled } },
  );
  if (!result.ok) {
    document.getElementById("webhookEnabled").checked = !enabled;
    return;
  }
  setWebhookBadge(true, enabled);
  notify("success", enabled ? "Webhook enabled" : "Webhook disabled");
}

function showWebhookSecret(secret) {
  document.getElementById("webhookSecretValue").value = secret;
  const box = document.getElementById("webhookSecretSection");
  box.hidden = false;
  box.setAttribute("data-uncopied", "");
  document.getElementById("webhookSecretKept").hidden = true;
}

function rotateWebhookSecret() {
  openConfirmModal(
    "Rotate signing secret?",
    "Connected services reject requests until they use the new secret.",
    "Rotate secret",
    confirmRotateWebhookSecret,
  );
}

async function confirmRotateWebhookSecret() {
  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(currentBucket)}/webhook/secret`,
    { method: "POST" },
  );
  if (!result.ok) return;
  showWebhookSecret(result.data.signingSecret);
  notify(
    "success",
    "Secret rotated",
    "Copy the new signing secret now. The secret is shown once.",
  );
}

function deleteWebhook() {
  openConfirmModal(
    "Delete webhook?",
    "Consent changes in this bucket are no longer sent to the endpoint. This cannot be undone.",
    "Delete webhook",
    confirmDeleteWebhook,
  );
}

async function confirmDeleteWebhook() {
  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(currentBucket)}/webhook`,
    { method: "DELETE" },
  );
  if (result.ok) {
    guardReset("optionsModal");
    notify("success", "Webhook deleted");
    setWebhookBadge(false);
    closeOptionsModal();
  }
}

// ROW ACTIONS DROPDOWN
let openMenuId = null;
let openMenuTrigger = null;

// Menu keys: arrows and Home/End move focus, Esc closes and refocuses the trigger, Tab closes.
document.addEventListener("keydown", (e) => {
  if (!openMenuId) return;
  const menu = document.getElementById(openMenuId);
  const items = [
    ...(menu?.querySelectorAll(".dropdown-item:not(.disabled)") || []),
  ];
  const i = items.indexOf(document.activeElement);
  const move = {
    ArrowDown: i + 1,
    ArrowUp: i - 1,
    Home: 0,
    End: items.length - 1,
  }[e.key];
  if (move !== undefined && items.length) {
    e.preventDefault();
    items[(move + items.length) % items.length].focus();
  } else if (e.key === "Escape") {
    e.preventDefault();
    e.stopPropagation();
    const trigger = openMenuTrigger;
    closeAllMenus();
    trigger?.focus();
  } else if (e.key === "Tab") {
    closeAllMenus();
  }
});
// Close fixed-position menus on scroll and resize: their position is not recomputed.
document.addEventListener("scroll", () => openMenuId && closeAllMenus(), true);
window.addEventListener("resize", () => openMenuId && closeAllMenus());

function toggleRowMenu(event, idx) {
  event.stopPropagation();
  toggleMenu(`rowMenu-${idx}`, event.currentTarget);
}

function toggleOverviewMenu(event, idx) {
  event.stopPropagation();
  toggleMenu(`overviewMenu-${idx}`, event.currentTarget);
}

function toggleMenu(menuId, trigger) {
  const menu = document.getElementById(menuId);
  if (!menu) return;
  const wasOpen = openMenuId === menuId;
  closeAllMenus();
  if (wasOpen) return;

  menu.classList.add("open");
  menu.setAttribute("role", "menu");
  menu
    .querySelectorAll(".dropdown-item")
    .forEach((i) => i.setAttribute("role", "menuitem"));
  openMenuId = menuId;
  openMenuTrigger = trigger || null;

  if (trigger) {
    trigger.setAttribute("aria-expanded", "true");
    const rect = trigger.getBoundingClientRect();
    const below = rect.bottom + 4 + menu.offsetHeight <= window.innerHeight;
    menu.style.top = `${below ? rect.bottom + 4 : rect.top - 4 - menu.offsetHeight}px`;
    menu.style.left = `${Math.max(8, rect.right - menu.offsetWidth)}px`;
    menu
      .querySelector(".dropdown-item:not(.disabled)")
      ?.focus({ preventScroll: true });
  }
}

// Positions a dropdown under its input with Floating UI. Recomputes on scroll, resize and each animation frame until the dropdown closes.
const _anchoredDropdowns = new WeakSet();
function positionDropdown(input, dropdown) {
  if (_anchoredDropdowns.has(dropdown)) return;
  _anchoredDropdowns.add(dropdown);
  const { computePosition, autoUpdate, flip } = window.FloatingUIDOM;
  let first = true;
  const stop = autoUpdate(
    input,
    dropdown,
    () => {
      const open =
        dropdown.classList.contains("open") ||
        dropdown.matches(":popover-open");
      if (!first && !open) {
        stop();
        _anchoredDropdowns.delete(dropdown);
        return;
      }
      first = false;
      dropdown.style.width = `${input.getBoundingClientRect().width}px`;
      computePosition(input, dropdown, {
        strategy: "fixed",
        placement: "bottom-start",
        middleware: [flip()],
      }).then(({ x, y }) => {
        dropdown.style.left = `${x}px`;
        dropdown.style.top = `${y}px`;
      });
    },
    { animationFrame: true },
  );
}

function closeAllMenus() {
  if (openMenuId) {
    document.getElementById(openMenuId)?.classList.remove("open");
    openMenuId = null;
  }
  openMenuTrigger?.setAttribute("aria-expanded", "false");
  openMenuTrigger = null;
  document.getElementById("webhookErrorsDropdown")?.classList.remove("open");
  document
    .getElementById("overviewWebhookErrorsDropdown")
    ?.classList.remove("open");
  document
    .querySelectorAll(".autocomplete-dropdown.open")
    .forEach((d) => d.classList.remove("open"));
}

document.addEventListener("click", function (e) {
  if (e.target.closest(".autocomplete-wrapper")) return;
  closeAllMenus();
});

// WEBHOOK ERRORS
let webhookErrorsCache = [];
let overviewErrorsCache = []; // flat: [{bucket, ...errorFields}]
let activeErrorDetail = null;

async function loadWebhookErrors(bucket) {
  const trigger = document.getElementById("webhookErrorsTrigger");
  const dropdown = document.getElementById("webhookErrorsDropdown");

  trigger.classList.remove("has-errors");

  const errorsResult = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(bucket)}/webhook/errors`,
  );
  const errors = errorsResult.ok && errorsResult.data ? errorsResult.data : [];
  webhookErrorsCache = errors;

  trigger.classList.toggle("has-errors", errors.length > 0);
  paint(
    dropdown,
    errors.length === 0
      ? EMPTY_NOTIFICATIONS
      : html`<div class="error-header"><span>Recent errors</span><button class="clear-all-btn" @click=${(
          e,
        ) => {
          e.stopPropagation();
          clearAllWebhookErrors();
        }}>Clear all</button></div>
      ${errors.map(
        (err) => html`<div class="error-item" @click=${(e) => {
          e.stopPropagation();
          openErrorDetail(err);
        }}>
        <div class="error-time">${formatDate(err.occurredAt)}</div>
        <div class="error-msg">${truncate(err.errorMessage, 120)}${errorStatus(err)}</div>
      </div>`,
      )}`,
  );
}

const EMPTY_NOTIFICATIONS = html`<div class="error-header">Notifications</div><div class="error-empty">No notifications.</div>`;

function truncate(text, max) {
  return text.length > max ? text.substring(0, max) + "…" : text;
}

function errorStatus(err) {
  return err.statusCode
    ? html`<span class="error-status">${err.statusCode}</span>`
    : nothing;
}

function openOverviewErrorDetail(error) {
  currentBucket = error.bucket;
  showBucket(error.bucket);
  openErrorDetail(error);
  // Reflect in URL so the modal is directly linkable
  const url = new URL(window.location);
  url.searchParams.set("modal", "error-detail");
  url.searchParams.set("errorId", error.id);
  history.replaceState({}, "", url);
}

function openErrorDetail(error) {
  activeErrorDetail = error;
  document.getElementById("errorDetailTime").textContent = parseServerDate(
    error.occurredAt,
  ).toLocaleString(UI_LOCALE);
  paint(document.getElementById("errorDetailBadge"), errorStatus(error));
  const parts = [];
  if (error.requestMethod && error.requestUrl)
    parts.push(`${error.requestMethod} ${error.requestUrl}`);
  if (error.attemptCount > 0)
    parts.push(
      `${error.attemptCount} attempt${error.attemptCount !== 1 ? "s" : ""}`,
    );
  document.getElementById("errorDetailRequest").textContent = parts.join(" · ");

  document.getElementById("errorDetailMessage").textContent =
    error.errorMessage;

  // Stack trace
  const stackWrap = document.getElementById("errorDetailStackWrap");
  if (error.stackTrace) {
    document.getElementById("errorDetailStack").textContent = error.stackTrace;
    stackWrap.hidden = false;
  } else {
    stackWrap.hidden = true;
  }

  closeAllMenus();
  openModal("errorDetailModal");
}

function closeErrorDetailModal() {
  closeModal("errorDetailModal");
  activeErrorDetail = null;
  const url = new URL(window.location);
  if (url.searchParams.get("modal") === "error-detail") {
    url.searchParams.delete("modal");
    url.searchParams.delete("errorId");
    history.replaceState({}, "", url);
  }
}

function copyErrorMessage() {
  if (!activeErrorDetail) return;
  const e = activeErrorDetail;
  let text = e.errorMessage;
  const meta = [];
  if (e.requestMethod && e.requestUrl)
    meta.push(`Request: ${e.requestMethod} ${e.requestUrl}`);
  if (e.statusCode) meta.push(`Status: ${e.statusCode}`);
  if (e.attemptCount > 0) meta.push(`Attempts: ${e.attemptCount}`);
  meta.push(`Time: ${parseServerDate(e.occurredAt).toLocaleString(UI_LOCALE)}`);
  if (meta.length) text = meta.join("\n") + "\n\n" + text;
  if (e.stackTrace) text += "\n\nStack Trace:\n" + e.stackTrace;
  clipboardWrite(text).then(() => {
    notify("success", "Copied");
  });
}

async function removeWebhookError() {
  if (!activeErrorDetail) return;
  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(currentBucket)}/webhook/errors/${activeErrorDetail.id}`,
    { method: "DELETE" },
  );
  if (result.ok) {
    closeErrorDetailModal();
    await loadWebhookErrors(currentBucket);
  }
}

async function clearAllWebhookErrors() {
  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(currentBucket)}/webhook/errors`,
    { method: "DELETE" },
  );
  if (result.ok) {
    await loadWebhookErrors(currentBucket);
  }
}

function toggleWebhookErrors(event) {
  event.stopPropagation();
  const dropdown = document.getElementById("webhookErrorsDropdown");
  const trigger = document.getElementById("webhookErrorsTrigger");
  const isOpen = dropdown.classList.contains("open");

  closeAllMenus();

  if (!isOpen) {
    dropdown.classList.add("open");
    const rect = trigger.getBoundingClientRect();
    dropdown.style.top = `${rect.bottom + 4}px`;
    dropdown.style.left = `${Math.max(0, rect.right - dropdown.offsetWidth)}px`;
  }
}

function toggleOverviewWebhookErrors(event) {
  event.stopPropagation();
  const dropdown = document.getElementById("overviewWebhookErrorsDropdown");
  const trigger = document.getElementById("overviewWebhookErrorsTrigger");
  const isOpen = dropdown.classList.contains("open");

  closeAllMenus();

  if (!isOpen) {
    renderOverviewErrorsDropdown();
    dropdown.classList.add("open");
    const rect = trigger.getBoundingClientRect();
    dropdown.style.top = `${rect.bottom + 4}px`;
    dropdown.style.left = `${Math.max(0, rect.right - dropdown.offsetWidth)}px`;
  }
}

function renderOverviewErrorsDropdown() {
  const dropdown = document.getElementById("overviewWebhookErrorsDropdown");
  paint(
    dropdown,
    overviewErrorsCache.length === 0
      ? EMPTY_NOTIFICATIONS
      : html`<div class="error-header"><span>Notifications</span></div>
      ${overviewErrorsCache.map(
        (err) => html`<div class="error-item" @click=${(e) => {
          e.stopPropagation();
          openOverviewErrorDetail(err);
        }}>
        <div class="error-time"><strong>${err.bucket}</strong> &middot; ${formatDate(err.occurredAt)}</div>
        <div class="error-msg">${truncate(err.errorMessage, 100)}${errorStatus(err)}</div>
      </div>`,
      )}`,
  );
}

// EDIT PERMISSIONS MODAL
let editingRecord = null;
let editingBucket = "";

function openEditPermissions(record) {
  editingRecord = record;
  editingBucket = currentBucket;

  document.getElementById("editPermissionsEmail").textContent =
    editingRecord.email ||
    `Hash: ${editingRecord.emailHash?.substring(0, 16)}...`;
  document.getElementById("editPermissionsBucket").textContent = editingBucket;
  document.getElementById("editName").value = editingRecord.name || "";

  paint(
    document.getElementById("editPermissionsGrid"),
    html`${currentBucketPermissions.map((p) => {
      // Pending and unrecorded permissions start with no choice: saving leaves them unchanged
      const state = editingRecord.pendingPermissions?.includes(p)
        ? undefined
        : editingRecord.permissions[p];
      return html`
      <div class="permission-row" data-perm=${p}>
        <span class="permission-name">${formatPermission(p)}${editingRecord.pendingPermissions?.includes(p) ? html` ${consentChip(false, true)}` : nothing}</span>
        <div class="permission-toggle">
          <button type="button" class="opted-in ${state === true ? "active" : ""}" @click=${(e) => setPermState(e.currentTarget, true)}>In</button>
          <button type="button" class="opted-out ${state === false ? "active" : ""}" @click=${(e) => setPermState(e.currentTarget, false)}>Out</button>
        </div>
      </div>`;
    })}`,
  );

  document.getElementById("editLanguage").value =
    appSettings.defaultLanguage || "en";

  // Populate custom fields
  editCustomFields = { ...(editingRecord.customFields || {}) };
  renderEditCustomFieldsList();

  openModal("editPermissionsModal");
  closeAllMenus();
}

// Called from the subscriptions detail view to open the modal for a different bucket without changing the record being edited
function openEditFromSubscription(bucket, permissions, record) {
  currentBucketPermissions = permissions;
  openEditPermissions(record);
  editingBucket = bucket;
  document.getElementById("editPermissionsBucket").textContent = bucket;
}

function closeEditPermissionsModal(force) {
  if (!closeModal("editPermissionsModal", force)) return;
  document.getElementById("editName").value = "";
  editingRecord = null;
  editingBucket = "";
}

function showPermissionsConfirmModal() {
  if (!editingRecord || !editingRecord.email) {
    notify(
      "error",
      "Update failed",
      "Record data is missing. Reload the page and retry.",
    );
    return;
  }
  document.getElementById("permissionsDbLookupNote").hidden =
    appSettings.allowDbLookup !== false;
  openModal("permissionsConfirmModal");
}

function closePermissionsConfirmModal() {
  closeModal("permissionsConfirmModal");
}

async function confirmSavePermissions() {
  closePermissionsConfirmModal();
  await savePermissions();
}

function showDeleteRecordModal() {
  if (!editingRecord || !editingRecord.emailHash) {
    notify(
      "error",
      "Delete failed",
      "Record data is missing. Reload the page and retry.",
    );
    return;
  }
  document.getElementById("deleteRecordEmail").textContent =
    editingRecord.email || editingRecord.emailHash;
  openModal("deleteRecordModal");
}

function closeDeleteRecordModal() {
  closeModal("deleteRecordModal");
}

async function confirmDeleteRecord() {
  if (!editingRecord || !editingRecord.emailHash) {
    notify(
      "error",
      "Delete failed",
      "Record data is missing. Reload the page and retry.",
    );
    return;
  }

  const bucket = editingBucket || currentBucket;
  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(bucket)}/records/${encodeURIComponent(editingRecord.emailHash)}`,
    {
      method: "DELETE",
    },
  );

  if (result.ok) {
    notify("success", "Record deleted");
    closeDeleteRecordModal();
    closeEditPermissionsModal(true);
    if (currentView === "subscriptions" && subDetailHash) {
      showIdentityDetails(subDetailHash, false);
    } else if (currentBucket) {
      loadBucket(currentBucket);
    }
  }
}

async function savePermissions() {
  if (!editingRecord || !editingRecord.email) {
    notify(
      "error",
      "Update failed",
      "Record data is missing. Reload the page and retry.",
    );
    return;
  }

  const permissions = {};
  document
    .querySelectorAll("#editPermissionsGrid .permission-row")
    .forEach((row) => {
      const chosen = row.querySelector(".opted-in.active, .opted-out.active");
      if (chosen)
        permissions[row.dataset.perm] = chosen.classList.contains("opted-in")
          ? "OptedIn"
          : "OptedOut";
    });

  if (Object.keys(permissions).length === 0) {
    notify(
      "warning",
      "Nothing to save",
      "Choose In or Out for at least one permission.",
    );
    return;
  }

  const customFields =
    Object.keys(editCustomFields).length > 0 ? editCustomFields : undefined;
  const bucket = editingBucket || currentBucket;
  const nameVal = document.getElementById("editName").value.trim() || undefined;

  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(bucket)}/override`,
    {
      method: "POST",
      body: {
        email: editingRecord.email,
        name: nameVal,
        permissions,
        customFields,
      },
    },
  );

  if (result.ok) {
    notify("success", "Permissions saved");
    closeEditPermissionsModal(true);
    if (currentBucket) loadBucket(currentBucket);
  }
}

async function openOptOutPage(record) {
  closeAllMenus();

  if (!record.email) {
    notify(
      "error",
      "Link generation failed",
      "The record has no email address.",
    );
    return;
  }

  const language = document.getElementById("editLanguage")?.value || "en";
  const result = await apiRequest(
    `/api/admin/buckets/${encodeURIComponent(currentBucket)}/records/${encodeURIComponent(record.emailHash)}/preference-link`,
    { method: "POST", body: { language } },
  );

  if (result.ok) {
    const url = `${PUBLIC_URL || API_BASE}/u/${result.data.token}?assist=${encodeURIComponent(result.data.assist)}`;
    window.open(url, "_blank", "noopener");
  }
}

// SSE WEBHOOK ERROR NOTIFICATIONS
let eventSource = null;
let streamOpened = false;

// EventSource reconnects on network errors by itself; an HTTP error (expired session) closes it.
function connectSSE() {
  eventSource?.close();
  eventSource = new EventSource("/api/admin/events", { withCredentials: true });
  for (const type of ["webhook-error", "consent-update"]) {
    eventSource.addEventListener(type, (e) => handleSSEEvent(type, e.data));
  }
  // Reload workflow tasks on reconnect: the stream does not replay missed events.
  eventSource.addEventListener("open", () => {
    if (streamOpened) refreshWorkflow();
    streamOpened = true;
  });
  eventSource.addEventListener("workflow-update", refreshWorkflow);
  eventSource.addEventListener("error", checkConnection);
}

window.addEventListener("connectionrestored", () => {
  if (eventSource?.readyState === EventSource.CLOSED) connectSSE();
  // A reload of the view discards unsaved edits.
  const scopes = document.querySelectorAll(".view.active");
  if (document.querySelector("dialog[open]") || [...scopes].some(isDirty))
    return;
  restoreViewFromUrl();
});

function refreshWorkflow() {
  if (
    document.getElementById("navWorkflow")?.getAttribute("aria-disabled") !==
    "true"
  )
    loadWorkflowTasks();
}

// Events sent while the tab was hidden or the stream was down are not replayed: catch up on return
document.addEventListener("visibilitychange", () => {
  if (document.visibilityState !== "visible" || !eventSource) return;
  if (eventSource.readyState === EventSource.CLOSED) connectSSE();
  if (currentBucket) _consentUpdatePending.add(currentBucket);
  _flushConsentUpdates();
});

// Live updates coalesce into one refresh per window: bulk writes emit thousands of events.
const LIVE_REFRESH_MS = 2000;
let _consentUpdateTimer = null;
const _consentUpdatePending = new Set();
const _webhookErrorsPending = [];

function _scheduleLiveRefresh() {
  _consentUpdateTimer ??= setTimeout(_flushConsentUpdates, LIVE_REFRESH_MS);
}

// A repaint resets focused fields and closes open menus.
function _liveRefreshHeld() {
  return (
    openMenuId ||
    document.activeElement?.matches(
      "input:not([type=checkbox]):not([type=radio]), select, textarea",
    )
  );
}

function _flushConsentUpdates() {
  clearTimeout(_consentUpdateTimer);
  _consentUpdateTimer = null;

  const errors = _webhookErrorsPending.splice(0);
  if (errors.length === 1) {
    notify(
      "warning",
      "Webhook failed",
      `${errors[0].bucket}: ${errors[0].errorMessage}`,
    );
  } else if (errors.length > 1) {
    notify(
      "warning",
      "Webhooks failed",
      `${formatNumber(errors.length)} deliveries failed.`,
    );
  }
  if (currentBucket && errors.some((e) => e.bucket === currentBucket)) {
    loadWebhookErrors(currentBucket);
  }

  // Hidden tab: pending buckets wait for visibilitychange.
  if (document.hidden) return;
  if (_liveRefreshHeld()) {
    _scheduleLiveRefresh();
    return;
  }
  const pendingBuckets = new Set(_consentUpdatePending);
  _consentUpdatePending.clear();

  // Fetch fresh bucket list and diff against current
  apiRequest("/api/admin/buckets").then((result) => {
    if (!result.ok) return;
    const fresh = result.data || [];
    const oldNames = new Set(buckets.map((b) => b.name));
    const sidebarChanged =
      fresh.length !== buckets.length ||
      fresh.some((b) => !oldNames.has(b.name));

    // Always update data so record counts / permissions stay current
    buckets = fresh;
    try {
      sessionStorage.setItem("beacon_buckets", JSON.stringify(buckets));
    } catch {}

    // Only re-render sidebar DOM when the bucket list itself changed
    if (sidebarChanged) {
      renderBucketsSidebar();
    }

    if (currentView === "overview") {
      loadOverview();
    }

    // Refresh the active bucket view only if it was affected
    if (
      currentView === "bucket" &&
      currentBucket &&
      pendingBuckets.has(currentBucket)
    ) {
      loadBucket(currentBucket);
    }

    // Refresh subscriptions view if active
    if (currentView === "subscriptions") {
      if (subDetailHash) showIdentityDetails(subDetailHash, false);
      else loadIdentities(false);
    }
  });
}

function handleSSEEvent(type, data) {
  try {
    const evt = JSON.parse(data);
    if (type === "webhook-error") _webhookErrorsPending.push(evt);
    else if (type === "consent-update") _consentUpdatePending.add(evt.bucket);
    _scheduleLiveRefresh();
  } catch {}
}

// START
const URL_SHEETS = {
  options: ["optionsModal", () => closeOptionsModal()],
  "new-token": ["newTokenSheet", () => closeNewTokenSheet()],
  "new-bucket": ["newBucketSheet", () => closeNewBucketSheet()],
};

window.addEventListener("popstate", () => {
  const modal = new URLSearchParams(window.location.search).get("modal");
  for (const [key, [id, close]] of Object.entries(URL_SHEETS)) {
    if (key === modal || !isModalOpen(id)) continue;
    const url = new URL(window.location);
    if (!close()) {
      url.searchParams.set("modal", key);
      history.pushState(null, "", url);
      return;
    }
  }
  restoreViewFromUrl();
});
