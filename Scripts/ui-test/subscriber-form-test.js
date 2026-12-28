// Add subscriber: link settings are separate, and the result replaces the form.
(async () => {
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  const $ = (id) => document.getElementById(id);
  const out = [];
  const check = (ok, name) => out.push(`${ok ? "ok  " : "FAIL"} ${name}`);
  await wait(800);
  openNewTokenSheet();
  await wait(200);
  check(
    !$("tokenLinkSettings").open && $("tokenLinkSettings").contains($("tokenExpiry")),
    "link expiry is in the closed link section",
  );
  $("tokenBucket").value = "newsletter";
  $("tokenEmail").value = "sophie@example.com";
  tokenPermissions.add("news");
  renderPermissionsGrid();
  $("tokenExpiry").value = "1";
  $("generateTokenBtn").click();
  await wait(400);
  check(
    $("tokenFormFields").hidden && !$("tokenOutputWrapper").hidden,
    "the link replaces the form",
  );
  check(
    $("tokenOutput").value === "https://consent.acme-corporation.com/u/v2.abc.def" &&
      $("tokenOutput").readOnly,
    "the link uses the public address",
  );
  check(
    $("tokenOutputHint").textContent === "Expires in 1 day.",
    "the hint shows the expiry",
  );
  check(document.activeElement === $("tokenCopyBtn"), "Copy has the focus");
  $("generateTokenBtn").click();
  check(
    !$("tokenFormFields").hidden &&
      $("tokenOutputWrapper").hidden &&
      $("tokenEmail").value === "" &&
      $("generateTokenBtn").textContent.trim() === "Add subscriber",
    "Add another opens an empty form",
  );
  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = `${out.join("\n")}\nfails=${out.filter((l) => l.startsWith("FAIL")).length}`;
  document.body.append(pre);
})();
