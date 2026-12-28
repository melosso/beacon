// Runs in <head> before first paint to avoid a theme/font flash.
const APP_FONTS = {
  plex: '"IBM Plex Sans", system-ui, -apple-system, sans-serif',
  inter: '"Inter", system-ui, -apple-system, sans-serif',
  manrope: '"Manrope", system-ui, -apple-system, sans-serif',
  system: "system-ui, -apple-system, sans-serif",
};
try {
  const { theme, font } = JSON.parse(
    localStorage.getItem("beacon_settings") || "{}",
  );
  // Only display preferences stay in the browser: server settings include credentials.
  localStorage.setItem("beacon_settings", JSON.stringify({ theme, font }));
  if (theme && theme !== "system")
    document.documentElement.setAttribute("data-theme", theme);
  if (
    JSON.parse(localStorage.getItem("beacon_sidebar_prefs") || "{}").collapsed
  )
    document.documentElement.classList.add("sidebar-collapsed");
  document.documentElement.style.setProperty(
    "--app-font",
    APP_FONTS[font] || APP_FONTS.plex,
  );
} catch {
  /* Private mode or corrupt storage: defaults apply. */
}
