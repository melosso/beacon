// Every language select lists the 9 preference page languages, English first.
(async () => {
  await new Promise((r) => setTimeout(r, 800));
  const ids = [
    "tokenLanguage",
    "editLanguage",
    "nlLanguage",
    "setting-defaultLanguage",
  ];
  const lists = ids.map((id) =>
    [...document.getElementById(id).options].map((o) => o.value).join(),
  );
  const ok = lists.every((l) => l === "en,de,es,fr,it,nl,pl,pt,ja");
  const pre = document.createElement("pre");
  pre.id = "guardlog";
  pre.textContent = `fails=${ok ? 0 : 1}\n${ids.map((id, i) => `${id}=${lists[i]}`).join("\n")}`;
  document.body.append(pre);
})();
