const eventsListEl = document.getElementById("eventsList");
const eventSelectEl = document.getElementById("eventSelect");
const bookingFormEl = document.getElementById("bookingForm");
const liveTrackerEl = document.getElementById("liveTracker");
const trackerStatusBadgeEl = document.getElementById("trackerStatusBadge");
const trackerDetailsEl = document.getElementById("trackerDetails");
const userBookingsBodyEl = document.getElementById("userBookingsBody");
const filterUserIdEl = document.getElementById("filterUserId");
const lookupBookingIdEl = document.getElementById("lookupBookingId");
const lookupResultEl = document.getElementById("lookupResult");

let eventsCache = [];
let selectedEventId = null;
let pollingTimer = null;

function formatCurrency(val) {
  return new Intl.NumberFormat("vi-VN", { style: "currency", currency: "VND" }).format(val);
}

function formatDate(iso) {
  if (!iso) return "-";
  return new Date(iso).toLocaleString("vi-VN");
}

function statusBadge(status) {
  const cls = (status || "pending").toLowerCase();
  return `<span class="badge badge-${cls}">${status}</span>`;
}

async function loadEvents() {
  try {
    const res = await fetch("/api/events");
    if (!res.ok) throw new Error("Failed to fetch events");
    eventsCache = await res.json();
    renderEvents();
  } catch (err) {
    eventsListEl.innerHTML = `<div class="empty-state">Lỗi tải sự kiện: ${err.message}</div>`;
  }
}

function renderEvents() {
  if (!eventsCache.length) {
    eventsListEl.innerHTML = `<div class="empty-state">Chưa có sự kiện nào.</div>`;
    return;
  }

  if (!selectedEventId || !eventsCache.some(e => e.id === selectedEventId)) {
    selectedEventId = eventsCache[0].id;
  }

  eventSelectEl.innerHTML = eventsCache
    .map(e => `<option value="${e.id}" ${e.id === selectedEventId ? "selected" : ""}>${e.name} (Còn ${e.availableTickets}/${e.totalTickets} vé)</option>`)
    .join("");

  eventsListEl.innerHTML = eventsCache.map(ev => {
    const pct = ev.totalTickets > 0 ? Math.round((ev.availableTickets / ev.totalTickets) * 100) : 0;
    const fillClass = ev.availableTickets === 0 ? "empty" : pct <= 25 ? "low" : "";
    const isSelected = ev.id === selectedEventId ? "selected" : "";
    return `
      <div class="event-card ${isSelected}" data-id="${ev.id}">
        <div class="event-top">
          <h3 class="event-title">${ev.name}</h3>
          <span class="event-price">${formatCurrency(ev.ticketPrice)}</span>
        </div>
        <div class="event-meta">📍 ${ev.venue} &nbsp;•&nbsp; 📅 ${formatDate(ev.eventDate)}</div>
        <div class="progress-bar">
          <div class="progress-fill ${fillClass}" style="width: ${pct}%"></div>
        </div>
        <div class="ticket-count">
          <span>Còn lại: <strong>${ev.availableTickets}</strong> / ${ev.totalTickets} vé</span>
        </div>
      </div>
    `;
  }).join("");

  document.querySelectorAll(".event-card").forEach(card => {
    card.addEventListener("click", () => {
      selectedEventId = card.dataset.id;
      renderEvents();
    });
  });
}

eventSelectEl.addEventListener("change", (e) => {
  selectedEventId = e.target.value;
  renderEvents();
});

async function loadUserBookings(userId) {
  if (!userId) return;
  try {
    const res = await fetch(`/api/users/${encodeURIComponent(userId)}/bookings`);
    if (!res.ok) throw new Error("Failed");
    const bookings = await res.json();

    if (!bookings.length) {
      userBookingsBodyEl.innerHTML = `<tr><td colspan="8" class="empty-cell">Người dùng '${userId}' chưa có đơn đặt vé nào.</td></tr>`;
      return;
    }

    userBookingsBodyEl.innerHTML = bookings.map(b => `
      <tr>
        <td class="mono" title="${b.id}">${b.id.slice(0, 8)}...</td>
        <td>${b.eventName}</td>
        <td>${b.userName} <span class="hint">(${b.userId})</span></td>
        <td><strong>${b.quantity}</strong></td>
        <td>${statusBadge(b.status)}</td>
        <td>${b.rejectionReason || "-"}</td>
        <td class="mono">${b.correlationId || "-"}</td>
        <td>${formatDate(b.createdAt)}</td>
      </tr>
    `).join("");
  } catch (err) {
    userBookingsBodyEl.innerHTML = `<tr><td colspan="8" class="empty-cell">Lỗi tải danh sách vé: ${err.message}</td></tr>`;
  }
}

function renderTracker(booking) {
  liveTrackerEl.classList.remove("hidden");
  trackerStatusBadgeEl.className = `badge badge-${booking.status.toLowerCase()}`;
  trackerStatusBadgeEl.textContent = booking.status;

  trackerDetailsEl.innerHTML = `
    <p><strong>Booking ID:</strong> <span class="mono">${booking.id}</span></p>
    <p><strong>Sự kiện:</strong> ${booking.eventName} (SL: ${booking.quantity})</p>
    <p><strong>Correlation ID:</strong> <span class="mono">${booking.correlationId}</span></p>
    ${booking.rejectionReason ? `<p style="color:#dc2626;"><strong>Lý do từ chối:</strong> ${booking.rejectionReason}</p>` : ""}
    <p><strong>Tạo lúc:</strong> ${formatDate(booking.createdAt)} ${booking.processedAt ? `| <strong>Xử lý lúc:</strong> ${formatDate(booking.processedAt)}` : "(Đang chờ BookingWorker xử lý...)"}</p>
  `;
}

function startPollingBooking(bookingId, userId) {
  if (pollingTimer) clearInterval(pollingTimer);

  let attempts = 0;
  pollingTimer = setInterval(async () => {
    attempts++;
    try {
      const res = await fetch(`/api/bookings/${bookingId}`);
      if (!res.ok) return;
      const booking = await res.json();
      renderTracker(booking);

      if (booking.status !== "Pending") {
        clearInterval(pollingTimer);
        pollingTimer = null;
        await Promise.all([loadEvents(), loadUserBookings(userId)]);
      } else if (attempts >= 60) {
        clearInterval(pollingTimer);
        pollingTimer = null;
      }
    } catch {
      // ignore transient poll errors
    }
  }, 1000);
}

bookingFormEl.addEventListener("submit", async (e) => {
  e.preventDefault();
  const payload = {
    eventId: eventSelectEl.value,
    userId: document.getElementById("userIdInput").value.trim(),
    userName: document.getElementById("userNameInput").value.trim(),
    quantity: parseInt(document.getElementById("quantityInput").value, 10)
  };

  const headers = { "Content-Type": "application/json" };
  const customCorr = document.getElementById("correlationInput").value.trim();
  if (customCorr) {
    headers["X-Correlation-Id"] = customCorr;
  }

  try {
    const res = await fetch("/api/bookings", {
      method: "POST",
      headers,
      body: JSON.stringify(payload)
    });
    const data = await res.json();

    if (!res.ok) {
      alert(data.error || data.detail || "Đặt vé thất bại!");
      return;
    }

    lookupBookingIdEl.value = data.id;
    filterUserIdEl.value = payload.userId;
    renderTracker(data);
    await loadUserBookings(payload.userId);
    startPollingBooking(data.id, payload.userId);
  } catch (err) {
    alert("Lỗi kết nối API: " + err.message);
  }
});

document.getElementById("btnLookupBooking").addEventListener("click", async () => {
  const id = lookupBookingIdEl.value.trim();
  if (!id) return;
  lookupResultEl.classList.remove("hidden");
  lookupResultEl.innerHTML = "Đang tra cứu...";

  try {
    const res = await fetch(`/api/bookings/${encodeURIComponent(id)}`);
    const data = await res.json();
    if (!res.ok) {
      lookupResultEl.innerHTML = `<p style="color:#dc2626;">${data.error || "Không tìm thấy đơn đặt vé."}</p>`;
      return;
    }
    lookupResultEl.innerHTML = `
      <p><strong>Trạng thái:</strong> ${statusBadge(data.status)}</p>
      <p><strong>Sự kiện:</strong> ${data.eventName} (SL: ${data.quantity})</p>
      <p><strong>Người đặt:</strong> ${data.userName} (${data.userId})</p>
      <p><strong>Correlation ID:</strong> <span class="mono">${data.correlationId}</span></p>
      ${data.rejectionReason ? `<p style="color:#dc2626;"><strong>Lý do từ chối:</strong> ${data.rejectionReason}</p>` : ""}
    `;
  } catch (err) {
    lookupResultEl.innerHTML = `<p style="color:#dc2626;">Lỗi: ${err.message}</p>`;
  }
});

document.getElementById("btnLoadUserBookings").addEventListener("click", () => {
  loadUserBookings(filterUserIdEl.value.trim());
});

// Initial load
loadEvents();
loadUserBookings(filterUserIdEl.value.trim());
