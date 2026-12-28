// SETTINGS
// Paired files — keep in sync when adding/removing settings:
//   admin/views/settings.html      (UI cards and toggles)
//   admin/modals/system-settings.html  (modal dialogs)
//   Beacon.Core/Services/ISystemConfigurationService.cs  (SystemConfig model)
//   Beacon/Api/AdminEndpoints.cs   (validation + save endpoint)
const settingsDefaults = {
  allowDbLookup: true,
  enableCaching: false,
  theme: "system",
  font: "plex",
  defaultLanguage:
    typeof DEFAULT_LANGUAGE !== "undefined" ? DEFAULT_LANGUAGE : "en",
  loginFooterEnabled: false,
  loginFooter: "",
  promoBarEnabled: false,
  promoBar: "",
  promoBarDismissable: true,
  promoBarShowOnLogin: false,
  emailNotifications: false,
  emailProvider: "none",
  emailResendApiKey: "",
  emailFromAddress: "",
  emailFromName: "",
  emailSmtpHost: "",
  emailSmtpPort: 587,
  emailSmtpUsername: "",
  emailSmtpPassword: "",
  emailSmtpUseTls: true,
  emailQueueEnabled: false,
  objectStorage: false,
  enableDoubleOptIn: false,
  enableUtmTracking: false,
  enableUnsubscribeSurveys: false,
  emailQueueCron: "*/5 * * * *",
  emailErrorLimit: 10,
  dataPoliciesEnabled: false,
  dataPolicyCron: "0 0 * * *",
  retentionPurgeEnabled: false,
  retentionPurgeDays: 1095,
  pendingConfirmationPurgeEnabled: false,
  pendingConfirmationPurgeDays: 30,
  retentionPurgeRequireApproval: false,
  pendingConfirmationPurgeRequireApproval: false,
};
let appSettings = (() => {
  try {
    const saved = localStorage.getItem("beacon_settings");
    return saved
      ? {
          ...settingsDefaults,
          ...JSON.parse(saved),
        }
      : {
          ...settingsDefaults,
        };
  } catch {
    return {
      ...settingsDefaults,
    };
  }
})();

function loadSettings() {
  try {
    const saved = localStorage.getItem("beacon_settings");
    if (saved)
      appSettings = {
        ...settingsDefaults,
        ...JSON.parse(saved),
      };
  } catch {}
  document.getElementById("setting-enableCaching").checked =
    appSettings.enableCaching;
  document.getElementById("setting-emailNotifications").checked =
    appSettings.emailNotifications;
  document.getElementById("setting-objectStorage").checked =
    appSettings.objectStorage;
  // Font select
  const fontEl = document.getElementById("setting-font");
  if (fontEl) fontEl.value = appSettings.font || "plex";
  // Default language select
  const langEl = document.getElementById("setting-defaultLanguage");
  if (langEl) langEl.value = appSettings.defaultLanguage || "en";
  // Theme radios
  const themeEl = document.querySelector(
    `input[name="setting-theme"][value="${appSettings.theme || "system"}"]`,
  );
  if (themeEl) themeEl.checked = true;
  applyAppearance();
  const mode = typeof USER_AUTH_METHOD !== "undefined" ? USER_AUTH_METHOD : "";
  showSettingsSection(
    mode && currentUserRole !== "admin" ? "account" : "general",
    false,
  );
  // Load server-side settings
  loadServerSettings();
  // Apply read-only instance constraints (from config.js)
  applyInstanceConstraints();
}

function applyInstanceConstraints() {
  const emailDisabled =
    typeof DISABLE_EMAIL_NOTIFICATIONS !== "undefined" &&
    DISABLE_EMAIL_NOTIFICATIONS;
  if (!emailDisabled) return;

  // Show notice banner in Integrations section
  const notice = document.getElementById("email-disabled-notice");
  if (notice) notice.hidden = false;

  // Show notice banner in Modules section
  const modulesNotice = document.getElementById("modules-disabled-notice");
  if (modulesNotice) modulesNotice.hidden = false;

  // Disable email notifications toggle + gear button
  const emailToggle = document.getElementById("setting-emailNotifications");
  if (emailToggle) {
    emailToggle.disabled = true;
    emailToggle
      .closest(".settings-item-card-label")
      ?.classList.add("is-disabled");
  }
  const emailGear = document.querySelector(
    "#email-settings-items .btn-settings-gear",
  );
  if (emailGear) {
    emailGear.disabled = true;
  }

  updateDoubleOptInAvailability();
}

function updateDoubleOptInAvailability() {
  const instanceDisabled =
    typeof DISABLE_EMAIL_NOTIFICATIONS !== "undefined" &&
    DISABLE_EMAIL_NOTIFICATIONS;
  const provider = appSettings.emailProvider;
  const blocked =
    instanceDisabled ||
    !appSettings.emailNotifications ||
    (provider !== "smtp" && provider !== "resend") ||
    Boolean(validateEmailConfig(provider, appSettings));

  const toggle = document.getElementById("setting-enableDoubleOptIn");
  toggle.disabled = blocked;
  toggle
    .closest(".settings-item-card")
    ?.classList.toggle("is-disabled", blocked);
  document.getElementById("setting-doubleOptInHelp").textContent = blocked
    ? "Requires configured email notifications."
    : "Ask subscribers to confirm by email.";
}

async function loadServerSettings() {
  const mode = typeof USER_AUTH_METHOD !== "undefined" ? USER_AUTH_METHOD : "";
  if (mode && currentUserRole !== "admin") return;
  const res = await apiRequest("/api/admin/settings");
  if (res.ok && res.data) {
    appSettings.allowDbLookup = res.data.allowDbLookup ?? true;
    document.getElementById("setting-allowDbLookup").checked =
      appSettings.allowDbLookup;
    appSettings.defaultLanguage = res.data.defaultLanguage ?? "en";
    const langEl = document.getElementById("setting-defaultLanguage");
    if (langEl) langEl.value = appSettings.defaultLanguage;
    // Integration
    appSettings.emailNotifications = res.data.emailNotifications ?? false;
    document.getElementById("setting-emailNotifications").checked =
      appSettings.emailNotifications;
    appSettings.emailProvider = res.data.emailProvider ?? "none";
    appSettings.emailResendApiKey = res.data.emailResendApiKey ?? "";
    appSettings.emailFromAddress = res.data.emailFromAddress ?? "";
    appSettings.emailFromName = res.data.emailFromName ?? "";
    appSettings.emailSmtpHost = res.data.emailSmtpHost ?? "";
    appSettings.emailSmtpPort = res.data.emailSmtpPort ?? 587;
    appSettings.emailSmtpUsername = res.data.emailSmtpUsername ?? "";
    appSettings.emailSmtpPassword = res.data.emailSmtpPassword ?? "";
    appSettings.emailSmtpUseTls = res.data.emailSmtpUseTls ?? true;
    appSettings.emailQueueEnabled = res.data.emailQueueEnabled ?? false;
    appSettings.objectStorage = res.data.objectStorage ?? false;
    document.getElementById("setting-objectStorage").checked =
      appSettings.objectStorage;
    appSettings.objectStorageProvider =
      res.data.objectStorageProvider ?? "none";
    appSettings.objectStorageBucket = res.data.objectStorageBucket ?? "";
    appSettings.objectStorageRegion =
      res.data.objectStorageRegion ?? "us-east-1";
    appSettings.objectStorageEndpoint = res.data.objectStorageEndpoint ?? "";
    appSettings.objectStorageAccessKey = res.data.objectStorageAccessKey ?? "";
    appSettings.objectStorageSecretKey = res.data.objectStorageSecretKey ?? "";
    appSettings.objectStoragePublicUrl = res.data.objectStoragePublicUrl ?? "";
    appSettings.enableSubmissionForms = res.data.enableSubmissionForms ?? true;
    document.getElementById("setting-enableSubmissionForms").checked =
      appSettings.enableSubmissionForms;
    appSettings.submissionDefaultRateLimitPerMinute =
      res.data.submissionDefaultRateLimitPerMinute ?? 10;
    appSettings.submissionDefaultHoneypotEnabled =
      res.data.submissionDefaultHoneypotEnabled ?? true;
    appSettings.submissionDefaultConsentRequired =
      res.data.submissionDefaultConsentRequired ?? true;
    appSettings.enableCaching = res.data.enableCaching ?? false;
    document.getElementById("setting-enableCaching").checked =
      appSettings.enableCaching;
    appSettings.cacheTtlSeconds = res.data.cacheTtlSeconds ?? 300;
    appSettings.cacheConsentRecords = res.data.cacheConsentRecords ?? true;
    appSettings.cacheBucketData = res.data.cacheBucketData ?? true;
    appSettings.enableOptimization = res.data.enableOptimization ?? false;
    document.getElementById("setting-enableOptimization").checked =
      appSettings.enableOptimization;
    appSettings.optimizationCron = res.data.optimizationCron ?? "0 3 * * 0";
    appSettings.optimizationVacuum = res.data.optimizationVacuum ?? true;
    loadOptimizationStatus();
    appSettings.enableDoubleOptIn = res.data.enableDoubleOptIn ?? false;
    document.getElementById("setting-enableDoubleOptIn").checked =
      appSettings.enableDoubleOptIn;
    updateDoubleOptInAvailability();
    appSettings.enableUnsubscribeSurveys =
      res.data.enableUnsubscribeSurveys ?? false;
    document.getElementById("setting-enableUnsubscribeSurveys").checked =
      appSettings.enableUnsubscribeSurveys;
    appSettings.enableUtmTracking = res.data.enableUtmTracking ?? false;
    const utmToggle = document.getElementById("setting-enableUtmTracking");
    if (utmToggle) utmToggle.checked = appSettings.enableUtmTracking;
    appSettings.perPermissionEmail = res.data.perPermissionEmail ?? false;
    document.getElementById("setting-perPermissionEmail").value = String(
      appSettings.perPermissionEmail,
    );
    appSettings.emailQueueCron = res.data.emailQueueCron ?? "*/5 * * * *";
    const cronEl = document.getElementById("setting-emailQueueCron");
    if (cronEl) {
      cronEl.value = appSettings.emailQueueCron;
      validateCronInput(cronEl);
    }
    appSettings.emailErrorLimit = res.data.emailErrorLimit ?? 10;
    document.getElementById("setting-emailErrorLimit").value =
      appSettings.emailErrorLimit;
    appSettings.emailQueueRetentionDays =
      res.data.emailQueueRetentionDays ?? 90;
    appSettings.requireUserSignIn = res.data.requireUserSignIn ?? false;
    document.getElementById("setting-requireUserSignIn").checked =
      appSettings.requireUserSignIn;
    appSettings.webhooksEnabled = res.data.webhooksEnabled ?? true;
    document.getElementById("setting-webhooksEnabled").checked =
      appSettings.webhooksEnabled;
    appSettings.erasureNoticeEnabled = res.data.erasureNoticeEnabled ?? true;
    appSettings.erasureNoticeIncludeEmail =
      res.data.erasureNoticeIncludeEmail ?? false;
    document.getElementById("setting-erasureNoticeEnabled").checked =
      appSettings.erasureNoticeEnabled;
    document.getElementById("setting-erasureNoticeIncludeEmail").checked =
      appSettings.erasureNoticeIncludeEmail;
    // Data Policies
    appSettings.dataPoliciesEnabled = res.data.dataPoliciesEnabled ?? true;
    appSettings.dataPolicyCron = res.data.dataPolicyCron ?? "0 0 * * *";
    appSettings.retentionPurgeEnabled = res.data.retentionPurgeEnabled ?? true;
    appSettings.retentionPurgeDays = res.data.retentionPurgeDays ?? 1095;
    appSettings.pendingConfirmationPurgeEnabled =
      res.data.pendingConfirmationPurgeEnabled ?? true;
    appSettings.pendingConfirmationPurgeDays =
      res.data.pendingConfirmationPurgeDays ?? 30;
    appSettings.retentionPurgeRequireApproval =
      res.data.retentionPurgeRequireApproval ?? true;
    appSettings.pendingConfirmationPurgeRequireApproval =
      res.data.pendingConfirmationPurgeRequireApproval ?? true;
    syncDataPolicyFields();
    appSettings.loginFooterEnabled = res.data.loginFooterEnabled ?? false;
    appSettings.loginFooter = res.data.loginFooter ?? "";
    const footerToggle = document.getElementById("setting-loginFooterEnabled");
    if (footerToggle) footerToggle.checked = appSettings.loginFooterEnabled;
    appSettings.promoBarEnabled = res.data.promoBarEnabled ?? false;
    appSettings.promoBar = res.data.promoBar ?? "";
    appSettings.promoBarDismissable = res.data.promoBarDismissable ?? true;
    appSettings.promoBarShowOnLogin = res.data.promoBarShowOnLogin ?? false;
    const promoToggle = document.getElementById("setting-promoBarEnabled");
    if (promoToggle) promoToggle.checked = appSettings.promoBarEnabled;
    initPromoBar();
    if (res.data.version) {
      const sysHd = document.querySelector(
        "#settings-section-system .settings-content-hd h3",
      );
      if (sysHd) sysHd.textContent = `System (v${res.data.version})`;
    }
  }
}

// Sidebar toggle: flips light and dark, then mirrors the choice into the Appearance setting.
function cycleAdminTheme() {
  cycleTheme();
  appSettings.theme = effectiveTheme();
  const radio = document.querySelector(
    `input[name="setting-theme"][value="${appSettings.theme}"]`,
  );
  if (radio) radio.checked = true;
}

function applyAppearance() {
  document.documentElement.style.setProperty(
    "--app-font",
    APP_FONTS[appSettings.font] || APP_FONTS.plex,
  );
  const theme = appSettings.theme || "system";
  if (theme === "system") {
    document.documentElement.removeAttribute("data-theme");
  } else {
    document.documentElement.setAttribute("data-theme", theme);
  }
  // Appearance changes persist immediately, no save button needed
  try {
    const { theme: savedTheme, font } = appSettings;
    localStorage.setItem(
      "beacon_settings",
      JSON.stringify({ theme: savedTheme, font }),
    );
  } catch {}
  syncThemeToggle();
}

const SETTINGS_GROUPS = {
  account: ["account", "appearance"],
  general: ["general", "modules"],
  access: ["users", "api-keys"],
  connections: ["integration", "connectors"],
  branding: ["personalisation"],
  maintenance: ["data-policies", "system"],
};

// Accepts a group name or the name of one section in a group.
function showSettingsSection(section, pushState = true) {
  const mode = typeof USER_AUTH_METHOD !== "undefined" ? USER_AUTH_METHOD : "";
  const restricted = Boolean(mode) && currentUserRole !== "admin";
  const group = Object.keys(SETTINGS_GROUPS).find(
    (name) => name === section || SETTINGS_GROUPS[name].includes(section),
  );
  if (!group || (restricted && group !== "account")) {
    showSettingsSection(restricted ? "account" : "general", pushState);
    return;
  }
  const sections = SETTINGS_GROUPS[group];
  document.querySelectorAll(".settings-section").forEach((el) => {
    const name = el.id.replace("settings-section-", "");
    el.classList.toggle("active", sections.includes(name));
  });
  document
    .querySelectorAll("#view-settings .settings-subnav-item")
    .forEach((el) => {
      const current = el.dataset.section === group;
      el.classList.toggle("active", current);
      if (current) el.setAttribute("aria-current", "page");
      else el.removeAttribute("aria-current");
    });
  if (pushState) updateUrl({ view: "settings", section });
  if (group === "access") {
    loadUsers();
    loadApiKeys();
  }
  if (group === "account") loadAccount();
  if (group === "connections") loadEmailPause();
  if (group === "maintenance") loadDataPoliciesSection();
  if (group === "branding") loadBrandIdentities();
  // scrollIntoView also scrolls the page shell.
  const content = document.querySelector("#view-settings .settings-content");
  content.scrollTop = 0;
  if (sections.indexOf(section) > 0)
    content.scrollTop =
      document
        .getElementById(`settings-section-${section}`)
        .getBoundingClientRect().top - content.getBoundingClientRect().top;
  const nav = document.querySelector("#view-settings .settings-subnav");
  nav.scrollLeft +=
    nav.querySelector("[aria-current]").getBoundingClientRect().left -
    nav.getBoundingClientRect().left;
}

function saveSetting(key, value) {
  appSettings[key] = value;
}

function openWebhooksSheet() {
  openModal("webhooksSheet");
  loadWebhooksOverview();
}

function closeWebhooksSheet() {
  closeModal("webhooksSheet");
}

async function loadWebhooksOverview() {
  const el = document.getElementById("webhooksOverview");
  const result = await apiRequest("/api/admin/webhooks");
  if (!result.ok) return;
  const hooks = result.data || [];
  if (!hooks.length) {
    paint(
      el,
      html`<p class="settings-empty-state">No webhooks. Add an endpoint URL in a bucket's Options.</p>`,
    );
    return;
  }
  paint(
    el,
    html`<div class="table-wrapper">
      <table class="table">
        <thead>
          <tr><th>Bucket</th><th>Endpoint</th><th>Status</th></tr>
        </thead>
        <tbody>
          ${hooks.map(
            (
              h,
            ) => html`<tr class="cursor-pointer" @click=${() => openBucketWebhook(h.bucket)}>
              <td><strong>${h.bucket}</strong><span class="cell-sub">${
                h.lastTriggeredAt
                  ? html`${formatNumber(h.triggerCount)} sent · last ${formatRelativeTime(h.lastTriggeredAt)}`
                  : "Never sent"
              }</span></td>
              <td class="text-sm break-all">${h.method} ${h.url}</td>
              <td><span class="status-chip ${h.isEnabled ? "opted-in" : "pending"}">${h.isEnabled ? "Enabled" : "Disabled"}</span></td>
            </tr>`,
          )}
        </tbody>
      </table>
    </div>`,
  );
}

function openBucketWebhook(bucket) {
  closeWebhooksSheet();
  showBucket(bucket);
  showOptionsModal();
}

async function saveSettingImmediate(key, value) {
  saveSetting(key, value);
  await saveCurrentSettings();
}

async function saveEmailErrorLimit(input) {
  await saveNumberSetting("emailErrorLimit", input);
  await loadEmailPause();
}

async function loadEmailPause() {
  if (currentUserRole !== "admin") return;
  const res = await apiRequest("/api/admin/email-queue/status");
  if (!res.ok) return;
  const { paused, pausedAt, lastError, waiting } = res.data;
  for (const el of document.querySelectorAll("[data-email-paused]")) {
    el.hidden = !paused;
    paint(
      el,
      paused
        ? html`<span
              ><strong>Email sending is paused.</strong> The mail server failed
              too often (${lastError}, ${formatDate(pausedAt)}). Waiting emails:
              ${formatNumber(waiting)}. Check the email settings, then resume.</span
            >
            <span class="flex gap-2">
              ${
                el.closest("#view-settings")
                  ? nothing
                  : html`<button
                      class="btn btn-outline btn-sm"
                      @click=${() => openSettingsSection("connections")}
                    >
                      Email settings
                    </button>`
              }
              <button class="btn btn-primary btn-sm" @click=${resumeEmailSending}>
                Resume sending
              </button>
            </span>`
        : nothing,
    );
  }
}

async function resumeEmailSending(event) {
  const btn = event.currentTarget;
  btn.disabled = true;
  const res = await apiRequest("/api/admin/email-queue/resume", {
    method: "POST",
  });
  btn.disabled = false;
  if (!res.ok) return;
  notify("success", "Sending resumed", "Waiting emails go out now.");
  await loadEmailPause();
}

async function onObjectStorageToggle(checkbox) {
  if (
    checkbox.checked &&
    (appSettings.objectStorageProvider ?? "none") === "none"
  ) {
    checkbox.checked = false;
    notify(
      "error",
      "No provider configured",
      "Select a provider in the object storage settings first.",
    );
    return;
  }
  if (checkbox.checked && !appSettings.objectStoragePublicUrl) {
    checkbox.checked = false;
    notify(
      "error",
      "No public URL configured",
      "Enter a public URL in the object storage settings first.",
    );
    return;
  }
  await saveSettingImmediate("objectStorage", checkbox.checked);
}

async function saveCurrentSettings() {
  const res = await apiRequest("/api/admin/settings", {
    method: "PUT",
    body: {
      allowDbLookup: appSettings.allowDbLookup,
      defaultLanguage: appSettings.defaultLanguage,
      emailNotifications: appSettings.emailNotifications,
      emailProvider: appSettings.emailProvider,
      emailResendApiKey: appSettings.emailResendApiKey,
      emailFromAddress: appSettings.emailFromAddress,
      emailFromName: appSettings.emailFromName,
      emailSmtpHost: appSettings.emailSmtpHost,
      emailSmtpPort: appSettings.emailSmtpPort,
      emailSmtpUsername: appSettings.emailSmtpUsername,
      emailSmtpPassword: appSettings.emailSmtpPassword,
      emailSmtpUseTls: appSettings.emailSmtpUseTls,
      emailQueueEnabled: appSettings.emailQueueEnabled,
      objectStorage: appSettings.objectStorage,
      objectStorageProvider: appSettings.objectStorageProvider,
      objectStorageBucket: appSettings.objectStorageBucket,
      objectStorageRegion: appSettings.objectStorageRegion,
      objectStorageEndpoint: appSettings.objectStorageEndpoint,
      objectStorageAccessKey: appSettings.objectStorageAccessKey,
      objectStorageSecretKey: appSettings.objectStorageSecretKey,
      objectStoragePublicUrl: appSettings.objectStoragePublicUrl,
      enableSubmissionForms: appSettings.enableSubmissionForms,
      submissionDefaultRateLimitPerMinute:
        appSettings.submissionDefaultRateLimitPerMinute,
      submissionDefaultHoneypotEnabled:
        appSettings.submissionDefaultHoneypotEnabled,
      submissionDefaultConsentRequired:
        appSettings.submissionDefaultConsentRequired,
      enableCaching: appSettings.enableCaching,
      cacheTtlSeconds: appSettings.cacheTtlSeconds,
      cacheConsentRecords: appSettings.cacheConsentRecords,
      cacheBucketData: appSettings.cacheBucketData,
      enableOptimization: appSettings.enableOptimization,
      optimizationCron: appSettings.optimizationCron,
      optimizationVacuum: appSettings.optimizationVacuum,
      enableDoubleOptIn: appSettings.enableDoubleOptIn,
      enableUtmTracking: appSettings.enableUtmTracking,
      enableUnsubscribeSurveys: appSettings.enableUnsubscribeSurveys,
      perPermissionEmail: appSettings.perPermissionEmail,
      emailQueueCron: appSettings.emailQueueCron,
      emailErrorLimit: appSettings.emailErrorLimit,
      emailQueueRetentionDays: appSettings.emailQueueRetentionDays,
      webhooksEnabled: appSettings.webhooksEnabled,
      requireUserSignIn: appSettings.requireUserSignIn,
      erasureNoticeEnabled: appSettings.erasureNoticeEnabled,
      erasureNoticeIncludeEmail: appSettings.erasureNoticeIncludeEmail,
      dataPoliciesEnabled: appSettings.dataPoliciesEnabled,
      dataPolicyCron: appSettings.dataPolicyCron,
      retentionPurgeEnabled: appSettings.retentionPurgeEnabled,
      retentionPurgeDays: appSettings.retentionPurgeDays,
      pendingConfirmationPurgeEnabled:
        appSettings.pendingConfirmationPurgeEnabled,
      pendingConfirmationPurgeDays: appSettings.pendingConfirmationPurgeDays,
      retentionPurgeRequireApproval: appSettings.retentionPurgeRequireApproval,
      pendingConfirmationPurgeRequireApproval:
        appSettings.pendingConfirmationPurgeRequireApproval,
      loginFooterEnabled: appSettings.loginFooterEnabled,
      loginFooter: appSettings.loginFooter,
      promoBarEnabled: appSettings.promoBarEnabled,
      promoBar: appSettings.promoBar,
      promoBarDismissable: appSettings.promoBarDismissable,
      promoBarShowOnLogin: appSettings.promoBarShowOnLogin,
    },
  });
  if (res.ok) {
    updateDoubleOptInAvailability();
    notify("success", "Settings saved");
  } else {
    await loadServerSettings();
  }
}

const CRON_REGEX =
  /^(\*|[0-9]+(,[0-9]+)*|[0-9]+-[0-9]+)(\/[0-9]+)? (\*|[0-9]+(,[0-9]+)*|[0-9]+-[0-9]+)(\/[0-9]+)? (\*|[0-9]+(,[0-9]+)*|[0-9]+-[0-9]+)(\/[0-9]+)? (\*|[0-9]+(,[0-9]+)*|[0-9]+-[0-9]+)(\/[0-9]+)? (\*|[0-9]+(,[0-9]+)*|[0-9]+-[0-9]+)(\/[0-9]+)?$/;

function validateCronInput(input) {
  const valid = CRON_REGEX.test(input.value.trim());
  input.setAttribute("aria-invalid", String(!valid));
  const label = document.querySelector(`[data-cron-label="${input.id}"]`);
  if (label)
    label.textContent = valid
      ? (CRON_FIELDS[input.id].presets.find(
          (p) => p.expr === input.value.trim(),
        )?.label ?? "Custom schedule (UTC)")
      : "Invalid schedule. Pick one from the list.";
  return valid;
}

const DATA_POLICY_CRON_PRESETS = [
  {
    expr: "0 0 * * *",
    label: "Once a day (00:00 UTC)",
  },
  {
    expr: "0 2 * * *",
    label: "Once a day (02:00 UTC)",
  },
  {
    expr: "0 9 * * *",
    label: "Once a day (09:00 UTC)",
  },
  {
    expr: "0 0 * * 0",
    label: "Once a week (Sunday 00:00 UTC)",
  },
  {
    expr: "0 0 1 * *",
    label: "Once a month (1st at 00:00 UTC)",
  },
];

const OPTIMIZATION_CRON_PRESETS = [
  {
    expr: "0 3 * * *",
    label: "Once a day (03:00 UTC)",
  },
  {
    expr: "0 3 * * 0",
    label: "Once a week (Sunday 03:00 UTC)",
  },
  {
    expr: "0 3 1 * *",
    label: "Once a month (1st at 03:00 UTC)",
  },
];

const CRON_PRESETS = [
  {
    expr: "* * * * *",
    label: "Every minute",
  },
  {
    expr: "*/2 * * * *",
    label: "Every 2 minutes",
  },
  {
    expr: "*/5 * * * *",
    label: "Every 5 minutes",
  },
  {
    expr: "*/10 * * * *",
    label: "Every 10 minutes",
  },
  {
    expr: "*/15 * * * *",
    label: "Every 15 minutes",
  },
  {
    expr: "*/30 * * * *",
    label: "Every 30 minutes",
  },
  {
    expr: "0 * * * *",
    label: "Every hour",
  },
  {
    expr: "0 */2 * * *",
    label: "Every 2 hours",
  },
  {
    expr: "0 */6 * * *",
    label: "Every 6 hours",
  },
  {
    expr: "0 */12 * * *",
    label: "Every 12 hours",
  },
  {
    expr: "0 0 * * *",
    label: "Once a day (00:00 UTC)",
  },
  {
    expr: "0 9 * * *",
    label: "Once a day (09:00 UTC)",
  },
  {
    expr: "0 0 * * 0",
    label: "Once a week (Sunday 00:00 UTC)",
  },
];

// Cron inputs with a preset dropdown, keyed by input id.
const CRON_FIELDS = {
  "setting-emailQueueCron": {
    dropdown: "cronAutocomplete",
    presets: CRON_PRESETS,
    key: "emailQueueCron",
  },
  "setting-dataPolicyCron": {
    dropdown: "dataPolicyCronAutocomplete",
    presets: DATA_POLICY_CRON_PRESETS,
    key: "dataPolicyCron",
  },
  "setting-optimizationCron": {
    dropdown: "optimizationCronAutocomplete",
    presets: OPTIMIZATION_CRON_PRESETS,
    key: "optimizationCron",
  },
};
let selectedCronIndex = -1;

function showCronSuggestions(
  force = false,
  inputId = "setting-emailQueueCron",
) {
  const field = CRON_FIELDS[inputId];
  const input = document.getElementById(inputId);
  const dropdown = document.getElementById(field.dropdown);
  const query = input.value.trim().toLowerCase();
  const matches =
    force || !query
      ? field.presets
      : field.presets.filter(
          (p) =>
            p.expr.includes(query) || p.label.toLowerCase().includes(query),
        );
  if (
    !force &&
    (matches.length === 0 ||
      (matches.length === 1 && matches[0].expr === query))
  ) {
    dropdown.classList.remove("open");
    return;
  }
  selectedCronIndex = -1;
  paint(
    dropdown,
    html`${matches.map(
      (p, idx) => html`
    <div class="autocomplete-item" data-index=${idx} @click=${() => selectCronPreset(inputId, p.expr)} @mouseenter=${() => highlightCron(dropdown, idx)}>
      <div class="bucket-name">${p.label}</div>
      <div class="bucket-info">${p.expr}</div>
    </div>`,
    )}`,
  );
  positionDropdown(input, dropdown);
  dropdown.classList.add("open");
}

function onCronInput(input) {
  showCronSuggestions(false, input.id);
  validateCronInput(input);
  saveSetting(CRON_FIELDS[input.id].key, input.value);
}

function selectCronPreset(inputId, expr) {
  const input = document.getElementById(inputId);
  input.value = expr;
  hideCronSuggestions();
  saveCronField(input);
}

// Typing stages and validates; a finished, valid expression saves
async function saveCronField(input) {
  if (validateCronInput(input))
    await saveSettingImmediate(CRON_FIELDS[input.id].key, input.value.trim());
}

function hideCronSuggestions() {
  for (const field of Object.values(CRON_FIELDS))
    document.getElementById(field.dropdown)?.classList.remove("open");
  selectedCronIndex = -1;
}

function highlightCron(dropdown, index) {
  dropdown
    .querySelectorAll(".autocomplete-item")
    .forEach((item, i) => item.classList.toggle("selected", i === index));
  selectedCronIndex = index;
}

for (const [inputId, field] of Object.entries(CRON_FIELDS)) {
  document.getElementById(inputId)?.addEventListener("keydown", (e) => {
    const dropdown = document.getElementById(field.dropdown);
    if (!dropdown.classList.contains("open")) return;
    const items = dropdown.querySelectorAll(".autocomplete-item");
    if (items.length === 0) return;
    if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      const next = selectedCronIndex + (e.key === "ArrowDown" ? 1 : -1);
      highlightCron(dropdown, Math.max(0, Math.min(next, items.length - 1)));
    } else if (e.key === "Enter" && selectedCronIndex >= 0) {
      e.preventDefault();
      selectCronPreset(
        inputId,
        items[selectedCronIndex].querySelector(".bucket-name").textContent,
      );
    } else if (e.key === "Escape") {
      hideCronSuggestions();
    }
  });
}

function saveAppearance(key, value) {
  saveSetting(key, value);
  applyAppearance();
}

function openSettingsSection(section) {
  if (isModalOpen("optionsModal") && !closeOptionsModal()) return;
  showView("settings");
  showSettingsSection(section);
}
