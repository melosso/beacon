// Prototype property names in ?view= and the remove passphrase generator.
(async () => {
  const out = [];
  for (const name of ["constructor", "__proto__", "toString"]) {
    let error = "";
    try {
      showView(name, false, true);
    } catch (e) {
      error = e.message;
    }
    out.push(`${error ? "FAIL" : "ok  "} showView("${name}") ${error}`);
  }
  const phrase = makePassphrase().split(" ");
  const fromList =
    phrase.length === 3 && phrase.every((w) => PASSPHRASE_WORDS.includes(w));
  out.push(
    `${fromList ? "ok  " : "FAIL"} passphrase has three listed words (${phrase.join(" ")})`,
  );
  out.unshift(`fails=${out.filter((l) => l.startsWith("FAIL")).length}`);
  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = out.join("\n");
  document.body.append(pre);
})();
