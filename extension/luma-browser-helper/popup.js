const statusDot = document.getElementById("status-dot");
const statusTitle = document.getElementById("status-title");
const statusDetail = document.getElementById("status-detail");

chrome.runtime.sendMessage({ type: "helper_popup_status" })
  .then(renderStatus)
  .catch(error => renderStatus({
    ok: false,
    lastError: String(error?.message || error)
  }));

function renderStatus(status) {
  statusDot.className = "status-dot";
  if (!status?.ok || !status.connected) {
    statusDot.classList.add("disconnected");
    statusTitle.textContent = "Luma is not connected";
    statusDetail.textContent = status?.lastError
      || "Start Luma on this PC; the helper reconnects automatically.";
    return;
  }

  if (Number(status.activeTasks || 0) > 0) {
    statusDot.classList.add("working");
    statusTitle.textContent = "Jarvis is working in this browser";
    statusDetail.textContent = `${status.activeTasks} task tab${status.activeTasks === 1 ? "" : "s"} active · Helper ${status.version}`;
    return;
  }

  statusDot.classList.add("connected");
  statusTitle.textContent = "Connected to Luma";
  statusDetail.textContent = `Right-click a selection or image and choose “Ask Luma” · Helper ${status.version}`;
}
