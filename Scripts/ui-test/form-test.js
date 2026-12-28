// One-page submission form: required fields, the redirect select and the saved request body.
(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  await wait(800);
  const out = [];
  const check = (ok, name) => out.push(`${ok ? "ok  " : "FAIL"} ${name}`);
  const $ = (id) => document.getElementById(id);
  const bodies = [];
  const stub = window.fetch;
  window.fetch = async (url, options = {}) => {
    if (!options.method || options.method === "GET") return stub(url, options);
    bodies.push(JSON.parse(options.body));
    return new Response(JSON.stringify({ id: "f9" }), {
      status: 200,
      headers: { "content-type": "application/json" },
    });
  };

  showView("submission-create");
  await wait(150);
  check(
    $("nlPanelToggle").hidden && $("nlEnabledGroup").hidden,
    "new form hides share and enabled",
  );
  const required = {
    nlName: "Main",
    nlBucket: "newsletter",
    nlPermission: "news",
  };
  for (const [id, value] of Object.entries(required)) {
    await saveSubmissionForm();
    check(
      bodies.length === 0 && document.activeElement === $(id),
      `${id} is required and focused`,
    );
    $(id).value = value;
  }
  await saveSubmissionForm();
  check(
    bodies.length === 0 && document.activeElement === $("nlNewOrigin"),
    "origin is required and focused",
  );
  $("nlNewOrigin").value = "not a url";
  await saveSubmissionForm();
  check(
    bodies.length === 0 && $("nlNewOrigin").value === "not a url",
    "invalid typed origin blocks the save",
  );
  $("nlNewOrigin").value = "https://a.test/";
  $("nlRedirectMode").value = "form";
  await saveSubmissionForm();
  check(
    bodies.length === 0 && $("nlRedirectSuccess").checkVisibility() === false,
    "redirect without URL blocks the save",
  );
  toggleRedirectFields();
  await saveSubmissionForm();
  check(
    document.activeElement === $("nlRedirectSuccess") &&
      $("nlRedirectSuccess").closest("details").open,
    "missing redirect URL opens its section",
  );
  $("nlRedirectMode").value = "none";
  await saveSubmissionForm();
  const [b] = bodies;
  check(
    b?.allowedOrigins.join() === "https://a.test",
    "typed origin is included",
  );
  check(
    b?.disableRedirects === true &&
      b.isEnabled === true &&
      b.consentRequired === true,
    "default body needs no redirect URL",
  );
  check(
    !$("nlSharePanel").hidden && $("nlFormPanel").hidden,
    "save opens the share panel",
  );
  toggleSubmissionPanel();
  check(
    !$("nlFormPanel").hidden &&
      $("submissionWizardTitle").textContent === "Edit submission form",
    "share returns to the form",
  );

  const cases = {
    none: [false, false, true],
    form: [true, false, false],
    embed: [false, true, false],
    all: [true, true, false],
  };
  for (const [
    mode,
    [redirectFormPost, redirectJsEmbed, disableRedirects],
  ] of Object.entries(cases)) {
    initSubmissionWizard({
      id: "f1",
      name: "M",
      bucket: "b",
      permission: "p",
      allowedOrigins: ["https://a.test"],
      redirectSuccess: "https://a.test/ok",
      redirectFormPost,
      redirectJsEmbed,
      disableRedirects,
    });
    check(
      $("nlRedirectMode").value === mode &&
        $("nlRedirectUrls").hidden === (mode === "none"),
      `${mode}: loads`,
    );
    bodies.length = 0;
    await saveSubmissionForm();
    const s = bodies[0];
    check(
      s.redirectFormPost === redirectFormPost &&
        s.redirectJsEmbed === redirectJsEmbed &&
        s.disableRedirects === disableRedirects &&
        s.redirectSuccess === "https://a.test/ok",
      `${mode}: saves the same fields`,
    );
  }
  check(
    redirectMode({ redirectFormPost: false, redirectJsEmbed: false }) ===
      "none",
    "both redirects off loads as none",
  );

  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = [
    `fails=${out.filter((l) => l.startsWith("FAIL")).length}`,
    ...out,
  ].join("\n");
  document.body.append(pre);
})();
