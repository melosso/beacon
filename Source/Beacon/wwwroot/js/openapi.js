Scalar.createApiReference("#app", {
  url: "/openapi/v1.json",
  theme: "default",
  layout: "modern",
  defaultOpenAllTags: true,
  telemetry: false,
  withDefaultFonts: false,
  authentication: { preferredSecurityScheme: "Bearer" },
  agent: {
    disabled: true,
  },
  customCss: `:root, .light-mode, .dark-mode {
    --scalar-font: "IBM Plex Sans", system-ui, sans-serif;
    --scalar-font-code: "IBM Plex Mono", ui-monospace, monospace;
  }`,
  hideClientButton: true,
  hideSearch: true,
  hideModels: true,
  showDeveloperTools: "never",
});
console.log(
  "%c@melosso/beacon%c. Licensed under %cEUPL 1.2%c.",
  "color:#6f42c1;font-weight:bold",
  "",
  "color:#28a745;font-weight:bold",
  "",
);
