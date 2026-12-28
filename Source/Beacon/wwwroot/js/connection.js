const nativeFetch = window.fetch.bind(window);
const CONNECTION_PROBE_MS = 5000;

let connectionOk = true;
let connectionTimer = null;
let connectionCheck = null;

// A proxy answers for a stopped server; Beacon's own errors contain JSON.
function isGatewayError(res) {
  return (
    [502, 503, 504].includes(res.status) &&
    !res.headers.get("content-type")?.includes("application/json")
  );
}

window.fetch = async (...args) => {
  try {
    const res = await nativeFetch(...args);
    if (isGatewayError(res)) checkConnection();
    else setConnection(true);
    return res;
  } catch (err) {
    if (err instanceof TypeError) checkConnection();
    throw err;
  }
};

// Resolves to false if the server is unreachable. A request cancelled by navigation fails like a lost connection.
function checkConnection() {
  connectionCheck ??= nativeFetch("/health", { cache: "no-store" })
    .then(
      (res) => !isGatewayError(res),
      () => false,
    )
    .then((ok) => {
      connectionCheck = null;
      setConnection(ok);
      return ok;
    });
  return connectionCheck;
}

function connectionBar() {
  let bar = document.getElementById("connectionBar");
  if (bar) return bar;
  bar = document.createElement("div");
  bar.id = "connectionBar";
  bar.className = "connection-bar";
  bar.popover = "manual";
  bar.setAttribute("role", "status");
  document.body.append(bar);
  return bar;
}

function setConnection(ok) {
  if (ok === connectionOk) return;
  connectionOk = ok;
  const bar = connectionBar();
  if (ok) {
    clearInterval(connectionTimer);
    bar.hidePopover();
    window.dispatchEvent(new Event("connectionrestored"));
    return;
  }
  bar.showPopover();
  bar.textContent = "No connection to the server. Changes are not saved.";
  connectionTimer = setInterval(checkConnection, CONNECTION_PROBE_MS);
}

window.addEventListener("offline", checkConnection);
window.addEventListener("online", checkConnection);
