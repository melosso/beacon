// Email pause: the notice, resume, a failed resume and the error limit field.
(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  await wait(800);
  const out = [];
  const check = (ok, name) => out.push(`${ok ? "ok  " : "FAIL"} ${name}`);
  const calls = [];
  let paused = true;
  let resumeStatus = 500;
  const stub = window.fetch;
  window.fetch = async (url, options = {}) => {
    const method = options.method ?? "GET";
    if (method !== "GET") calls.push({ method, url, body: options.body });
    if (String(url).endsWith("/email-queue/status"))
      return Response.json(
        paused
          ? {
              paused,
              pausedAt: "2026-12-28T10:00:00Z",
              lastError: "SMTP 530",
              waiting: 1200,
            }
          : { paused, pausedAt: null, lastError: null, waiting: 0 },
      );
    if (String(url).endsWith("/email-queue/resume")) {
      if (resumeStatus !== 204)
        return Response.json({ error: "failed" }, { status: resumeStatus });
      paused = false;
      return new Response(null, { status: 204 });
    }
    return stub(url, options);
  };
  const notices = [...document.querySelectorAll("[data-email-paused]")];
  check(
    notices.length === 2 && notices.every((n) => n.hidden),
    "no notice while sending works",
  );

  showView("overview");
  await wait(200);
  const text = notices[0].textContent;
  check(
    notices.every((n) => !n.hidden) &&
      text.includes("SMTP 530") &&
      text.includes(formatNumber(1200)),
    "the notice shows the last error and the waiting emails",
  );
  const button = (notice, label) =>
    [...notice.querySelectorAll("button")].find(
      (b) => b.textContent.trim() === label,
    );
  button(notices[0], "Email settings").click();
  await wait(200);
  check(
    document
      .getElementById("settings-section-integration")
      .classList.contains("active") && !button(notices[1], "Email settings"),
    "Email settings opens the email section",
  );

  const resume = button(notices[1], "Resume sending");
  resume.click();
  await wait(200);
  check(
    !notices[1].hidden && !resume.disabled,
    "a failed resume keeps the notice and the button",
  );
  resumeStatus = 204;
  resume.click();
  await wait(200);
  check(
    notices.every((n) => n.hidden) &&
      calls.filter((c) => c.url.endsWith("/resume") && c.method === "POST")
        .length === 2,
    "resume hides the notice",
  );

  const limit = document.getElementById("setting-emailErrorLimit");
  const enter = async (value) => {
    calls.length = 0;
    limit.value = value;
    limit.dispatchEvent(new Event("change", { bubbles: true }));
    await wait(100);
    return calls.find((c) => c.method === "PUT");
  };
  for (const value of ["0", "25"])
    check(
      JSON.parse((await enter(value))?.body ?? "{}").emailErrorLimit ===
        Number(value),
      `limit ${value} is saved`,
    );
  for (const bad of ["", "-1", "1.5", "1001"])
    check(
      !(await enter(bad)) && limit.value === "25",
      `limit "${bad}" is rejected and restored`,
    );

  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = [
    `fails=${out.filter((l) => l.startsWith("FAIL")).length}`,
    ...out,
  ].join("\n");
  document.body.append(pre);
})();
