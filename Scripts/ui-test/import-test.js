(async () => {
  try {
    const wait = (ms) => new Promise((r) => setTimeout(r, ms));
    await wait(800);
    const rows = parseCsv(
      'email,name,news,offers\r\n"a@x.test","Doe, Jane",yes,opted_out\n\nb@x.test,,0,\n',
    );
    const parsed =
      rows.length === 3 &&
      rows[1][1] === "Doe, Jane" &&
      rows[2][3] === "" &&
      parseCsv("email,name,news\na@x.test,Smith;1,0")[1].join("|") ===
        "a@x.test|Smith;1|0" &&
      parseCsv("email;name;news\na@x.test;Doe, Jane;1")[1].join("|") ===
        "a@x.test|Doe, Jane|1";

    showView("subscriptions", false, true);
    openImportSheet();
    const bucketInput = document.getElementById("importTarget");
    const suppressToggle = document.getElementById("importSuppress");
    const empty = selectedImportTarget() === null;
    bucketInput.value = "unknown";
    const unknown = selectedImportTarget() === null;
    suppressToggle.checked = true;
    await previewImport();
    const suppressed =
      selectedImportTarget() === IMPORT_SUPPRESS && bucketInput.disabled;
    suppressToggle.checked = false;
    bucketInput.value = "newsletter";
    await previewImport();
    const targets =
      empty &&
      unknown &&
      suppressed &&
      selectedImportTarget() === "newsletter" &&
      !bucketInput.disabled;

    importRows = rows;
    const { items, rowOf } = buildImportItems("newsletter");
    const built =
      items.length === 3 &&
      items[0].status === "opted_in" &&
      items[1].status === "opted_out" &&
      items[0].name === "Doe, Jane" &&
      items[2].permission === "news" &&
      rowOf.join() === "2,2,3";
    const suppress =
      buildImportItems(IMPORT_SUPPRESS)
        .items.map((i) => i.email)
        .join() === "a@x.test,b@x.test";

    window.__requests = [];
    await runImport();
    const sent =
      window.__requests.filter((u) => u === "/api/consent/override/batch")
        .length === 1 && !document.getElementById("importSheet").open;

    // 400 rows of 3 items: the first chunk ends after row 333 (999 items).
    const rows3 = Array.from({ length: 1200 }, (_, i) => 2 + Math.floor(i / 3));
    const chunked =
      importChunkEnd(rows3, 0) === 999 &&
      importChunkEnd(rows3, 999) === 1200 &&
      importChunkEnd([2, 3], 0) === 2;
    const ok = parsed && targets && built && suppress && sent && chunked;
    const pre = document.createElement("pre");
    pre.id = "guardlog";
    pre.textContent = `fails=${ok ? 0 : 1}\nparsed=${parsed} targets=${targets} built=${built} suppress=${suppress} sent=${sent} chunked=${chunked}`;
    document.body.append(pre);
  } catch (e) {
    const p = document.createElement("pre");
    p.id = "guardlog";
    p.textContent = "fails=1 error=" + e + " " + e.stack;
    document.body.append(p);
  }
})();
