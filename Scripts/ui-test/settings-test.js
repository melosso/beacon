// Settings groups, former section names, the days fields and the browser storage content.
(async () => {
  if (window !== top) return;
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  await wait(800);
  const out = [];
  const check = (ok, name) => out.push(`${ok ? "ok  " : "FAIL"} ${name}`);
  const shown = () =>
    [...document.querySelectorAll(".settings-section.active")]
      .map((el) => el.id.replace("settings-section-", ""))
      .join(" ");

  const all = Object.values(SETTINGS_GROUPS).flat();
  check(
    document.querySelectorAll(".settings-section").length === all.length &&
      all.every((s) => document.getElementById(`settings-section-${s}`)),
    "every section belongs to one group",
  );
  for (const [group, sections] of Object.entries(SETTINGS_GROUPS))
    for (const name of [group, ...sections]) {
      history.replaceState(null, "", `?view=settings&section=${name}`);
      restoreViewFromUrl();
      const nav = document.querySelectorAll(
        "#view-settings .settings-subnav-item[aria-current]",
      );
      check(
        shown() ===
          [...document.querySelectorAll(".settings-section")]
            .map((el) => el.id.replace("settings-section-", ""))
            .filter((s) => sections.includes(s))
            .join(" ") &&
          nav.length === 1 &&
          nav[0].dataset.section === group,
        `section=${name} opens ${group}`,
      );
    }
  showSettingsSection("constructor", false);
  check(shown() === "general modules", "unknown section opens general");

  await wait(200);
  const days = document.getElementById("setting-retentionPurgeDays");
  const enter = (value) => {
    days.value = value;
    days.dispatchEvent(new Event("change", { bubbles: true }));
  };
  enter("730");
  check(appSettings.retentionPurgeDays === 730, "valid days are saved");
  for (const bad of ["", "0", "-5", "1.5", "99999"]) {
    enter(bad);
    check(
      appSettings.retentionPurgeDays === 730 && days.value === "730",
      `days "${bad}" is rejected and restored`,
    );
  }

  const stored = () => localStorage.getItem("beacon_settings");
  appSettings.emailSmtpPassword = "s3cret";
  saveAppearance("font", "system");
  await saveCurrentSettings();
  check(
    Object.keys(JSON.parse(stored())).sort().join() === "font,theme",
    `storage holds display preferences only: ${stored()}`,
  );
  localStorage.setItem(
    "beacon_settings",
    JSON.stringify({ theme: "dark", font: "inter", emailResendApiKey: "re_1" }),
  );
  const frame = document.createElement("iframe");
  frame.src = location.pathname;
  document.body.append(frame);
  await new Promise((r) => (frame.onload = r));
  check(
    stored() === '{"theme":"dark","font":"inter"}',
    "page load purges stored credentials",
  );

  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = [
    `fails=${out.filter((l) => l.startsWith("FAIL")).length}`,
    ...out,
  ].join("\n");
  document.body.append(pre);
})();
