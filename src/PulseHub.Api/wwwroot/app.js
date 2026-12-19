// PulseHub demo page. One publisher (REST) and two subscribers (SignalR), all in one tab.
"use strict";

const TYPE_BY_TOPIC = { orders: "order.created", deployments: "deploy.started", alerts: "latency.high" };

const SAMPLES = {
  orders: [
    ["order.created", "Info", () => `Order #${rand(10400, 10999)} placed by ${pick(["Contoso Ltd", "Northwind Traders", "Fabrikam", "Tailspin Toys"])}`],
    ["order.paid", "Info", () => `Order #${rand(10400, 10999)} paid: $${rand(40, 900)}.00`],
    ["order.refund_requested", "Warning", () => `Refund requested for order #${rand(10300, 10400)}`],
    ["order.payment_failed", "Critical", () => `Card declined 3 times for order #${rand(10400, 10999)}`],
  ],
  deployments: [
    ["deploy.started", "Info", () => `${pick(["checkout-api", "search", "billing-worker"])} v2.${rand(10, 20)}.${rand(0, 9)} rolling out`],
    ["deploy.succeeded", "Info", () => `${pick(["checkout-api", "search", "billing-worker"])} healthy on ${rand(3, 8)}/${rand(8, 8)} pods`],
    ["deploy.rolled_back", "Warning", () => `${pick(["search", "billing-worker"])} rolled back: error rate 4.${rand(1, 9)}%`],
  ],
  alerts: [
    ["latency.high", "Warning", () => `p95 latency ${rand(600, 1400)} ms on /api/${pick(["cart", "search", "checkout"])}`],
    ["disk.full", "Critical", () => `db-primary disk at ${rand(90, 99)}%`],
    ["cpu.recovered", "Info", () => `CPU back to ${rand(30, 55)}% on web-${rand(1, 6)}`],
  ],
};

function rand(a, b) { return Math.floor(Math.random() * (b - a + 1)) + a; }
function pick(list) { return list[Math.floor(Math.random() * list.length)]; }
function esc(s) { return String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c])); }
function time(iso) { return new Date(iso).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", second: "2-digit" }); }
function messageOf(e) { return e.payload && typeof e.payload.message === "string" ? e.payload.message : JSON.stringify(e.payload); }

async function getToken(username) {
  const res = await fetch("/auth/token", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ username }),
  });
  if (!res.ok) throw new Error(`Could not get a demo token for ${username} (${res.status})`);
  return res.json();
}

/* ---------------- Subscriber pane ---------------- */

class SubscriberPane {
  constructor(root, user, topics) {
    this.root = root;
    this.user = user;
    this.topics = topics;
    this.subs = [];
    this.lastSeenId = 0;
    this.seen = new Set();
    this.unread = { total: 0, byTopic: {} };
    this.presence = {};
    this.manualStop = false;

    root.append(document.getElementById("pane-template").content.cloneNode(true));
    this.el = name => root.querySelector(`[data-${name}]`);
    this.el("toggle").addEventListener("click", () => this.toggle());
    this.el("markall").addEventListener("click", () => this.markAllRead());
  }

  async init() {
    const auth = await getToken(this.user);
    this.token = auth.accessToken;
    this.el("name").textContent = auth.user.displayName;

    this.conn = new signalR.HubConnectionBuilder()
      .withUrl("/hubs/notifications", { accessTokenFactory: () => this.token })
      .withAutomaticReconnect()
      .build();

    this.conn.on("event", e => this.receive(e, true));
    this.conn.on("unread", s => this.setUnread(s));
    this.conn.on("presence", p => { this.presence[p.topic] = p.onlineUsers; this.renderPresence(); });
    this.conn.onreconnecting(() => this.setStatus(false));
    this.conn.onreconnected(() => { this.setStatus(true); this.catchUp(true); });
    this.conn.onclose(() => this.setStatus(false));

    await this.start(false);
  }

  async start(announce) {
    await this.conn.start();
    this.setStatus(true);
    this.subs = await this.conn.invoke("GetSubscriptions");
    this.renderChips();
    await this.catchUp(announce);
    this.setUnread(await this.conn.invoke("GetUnread"));
    for (const t of this.subs) {
      const p = await this.conn.invoke("GetPresence", t);
      this.presence[t] = p.onlineUsers;
    }
    this.renderPresence();
  }

  // The delivery guarantee in action: ask the server for everything after the last id we saw.
  async catchUp(announce) {
    const since = this.lastSeenId;
    let batch;
    let count = 0;
    do {
      batch = await this.conn.invoke("GetMissed", this.lastSeenId);
      batch.forEach(e => { if (this.add(e)) count++; });
    } while (batch.length >= 200);
    if (announce) {
      this.toast(count ? `Caught up on ${count} missed event${count === 1 ? "" : "s"} with GetMissed(${since})` : "Back online, nothing missed", "system", "Reconnected");
    }
    if (count) this.setUnread(await this.conn.invoke("GetUnread"));
  }

  async toggle() {
    const btn = this.el("toggle");
    btn.disabled = true;
    try {
      if (this.conn.state === signalR.HubConnectionState.Connected) {
        this.manualStop = true;
        await this.conn.stop();
        this.presence = {};
        this.renderPresence();
      } else {
        this.manualStop = false;
        await this.start(true);
      }
    } finally {
      btn.disabled = false;
    }
  }

  setStatus(online) {
    this.root.classList.toggle("offline", !online);
    this.el("status").classList.toggle("on", online);
    this.el("toggle").textContent = online ? "Disconnect" : "Reconnect";
  }

  receive(e, live) {
    if (!this.add(e)) return;
    if (live && !e.isRead) {
      this.unread.total++;
      this.unread.byTopic[e.topic] = (this.unread.byTopic[e.topic] || 0) + 1;
      this.renderUnread();
      this.toast(messageOf(e), e.severity, `${e.topic} · ${e.type}`);
    }
  }

  add(e) {
    if (this.seen.has(e.id)) return false;
    this.seen.add(e.id);
    this.lastSeenId = Math.max(this.lastSeenId, e.id);

    const feed = this.el("feed");
    feed.querySelector(".empty")?.remove();
    const li = document.createElement("li");
    li.className = `item ${e.severity}${e.isRead ? " read" : ""}`;
    li.dataset.id = e.id;
    li.innerHTML = `
      <span class="bar"></span>
      <div>
        <div class="meta">
          <span class="tag">${esc(e.topic)}</span>
          <span>${esc(e.type)}</span>
          ${e.targeted ? '<span class="target">to you</span>' : ""}
          <span>#${e.id} · ${time(e.createdAt)}</span>
        </div>
        <div class="msg">${esc(messageOf(e))}</div>
      </div>
      <span class="unread-dot" title="Unread"></span>`;
    li.addEventListener("click", () => this.ack(e.id, li));

    // Keep newest on top regardless of arrival order.
    const after = [...feed.children].find(c => Number(c.dataset.id) < e.id);
    feed.insertBefore(li, after || null);
    while (feed.children.length > 60) feed.lastElementChild.remove();
    return true;
  }

  async ack(id, li) {
    if (li.classList.contains("read") || this.conn.state !== signalR.HubConnectionState.Connected) return;
    li.classList.add("read");
    this.setUnread(await this.conn.invoke("Ack", [id]));
  }

  async markAllRead() {
    if (this.conn.state !== signalR.HubConnectionState.Connected) return;
    this.el("feed").querySelectorAll(".item").forEach(i => i.classList.add("read"));
    this.setUnread(await this.conn.invoke("MarkAllRead"));
  }

  setUnread(summary) {
    this.unread = { total: summary.total, byTopic: { ...summary.byTopic } };
    this.renderUnread();
  }

  renderUnread() {
    const badge = this.el("unread");
    badge.textContent = `${this.unread.total} unread`;
    badge.classList.toggle("zero", this.unread.total === 0);
    this.renderChips();
  }

  renderChips() {
    const box = this.el("chips");
    box.innerHTML = "";
    for (const t of this.topics) {
      const on = this.subs.includes(t);
      const n = this.unread.byTopic[t] || 0;
      const b = document.createElement("button");
      b.type = "button";
      b.className = `chip${on ? " on" : ""}`;
      b.title = on ? `Unsubscribe from ${t}` : `Subscribe to ${t}`;
      b.innerHTML = `${on ? "" : "+ "}${esc(t)}${n ? `<span class="count">${n}</span>` : ""}`;
      b.addEventListener("click", () => this.toggleTopic(t, on));
      box.append(b);
    }
    if (!this.el("feed").children.length) {
      this.el("feed").innerHTML = '<li class="empty">No events yet. Publish one on a subscribed topic.</li>';
    }
  }

  async toggleTopic(topic, on) {
    if (this.conn.state !== signalR.HubConnectionState.Connected) return;
    this.subs = await this.conn.invoke(on ? "Unsubscribe" : "Subscribe", topic);
    if (on) delete this.presence[topic];
    else this.presence[topic] = (await this.conn.invoke("GetPresence", topic)).onlineUsers;
    this.renderChips();
    this.renderPresence();
  }

  renderPresence() {
    const box = this.el("presence");
    const parts = this.subs.filter(t => this.presence[t]).map(t => {
      const users = this.presence[t];
      const who = users.length
        ? users.map(u => `<span class="who-item"><span class="dot on"></span>${esc(u)}</span>`).join(" ")
        : "nobody";
      return `<span><b>${esc(t)}</b> online: ${who}</span>`;
    });
    box.innerHTML = parts.join("") || "<span>Offline: presence unavailable</span>";
  }

  toast(text, kind, title) {
    const box = this.el("toasts");
    const t = document.createElement("div");
    t.className = `toast ${kind}`;
    t.innerHTML = `<strong>${esc(title)}</strong>${esc(text)}`;
    box.prepend(t);
    while (box.children.length > 3) box.lastElementChild.remove();
    setTimeout(() => { t.classList.add("out"); setTimeout(() => t.remove(), 300); }, 3500);
  }
}

/* ---------------- Publisher ---------------- */

class Publisher {
  constructor(topics) {
    this.topics = topics;
    this.form = document.getElementById("publish-form");
    this.result = document.getElementById("result");
    const select = document.getElementById("topic");
    select.innerHTML = topics.map(t => `<option value="${esc(t)}">${esc(t)}</option>`).join("");
    select.addEventListener("change", () => { document.getElementById("type").value = TYPE_BY_TOPIC[select.value] || "event"; });
    this.form.addEventListener("submit", e => { e.preventDefault(); this.sendFromForm(); });
    document.getElementById("auto").addEventListener("change", e => this.auto(e.target.checked));
  }

  async init() {
    this.token = (await getToken("alice")).accessToken;
    await this.refreshTopics();
    setInterval(() => this.refreshTopics(), 2500);
  }

  sendFromForm() {
    const target = document.getElementById("target").value;
    return this.send({
      topic: document.getElementById("topic").value,
      type: document.getElementById("type").value,
      severity: this.form.querySelector("input[name=severity]:checked").value,
      payload: { message: document.getElementById("message").value },
      targetUserIds: target ? [target] : null,
    });
  }

  async send(body) {
    const res = await fetch("/api/events", {
      method: "POST",
      headers: { "Content-Type": "application/json", Authorization: `Bearer ${this.token}` },
      body: JSON.stringify(body),
    });
    const data = await res.json().catch(() => ({}));
    if (res.ok) {
      this.result.className = "result";
      this.result.textContent = `Event #${data.event.id} stored and delivered to ${data.recipientCount} user${data.recipientCount === 1 ? "" : "s"}.`;
    } else {
      this.result.className = "result error";
      const detail = data.errors ? Object.values(data.errors).flat().join(" ") : data.detail || "";
      this.result.textContent = `${res.status} ${data.title || "Error"} ${detail}`;
    }
  }

  auto(on) {
    clearInterval(this.timer);
    if (!on) return;
    const fire = () => {
      const topic = pick(this.topics);
      const [type, severity, msg] = pick(SAMPLES[topic] || [["event", "Info", () => "Something happened"]]);
      const targeted = Math.random() < 0.12 ? [pick(["bob", "carol"])] : null;
      this.send({ topic, type, severity, payload: { message: msg(), source: "auto-generator" }, targetUserIds: targeted });
    };
    fire();
    this.timer = setInterval(fire, 1600);
  }

  async refreshTopics() {
    const res = await fetch("/api/topics", { headers: { Authorization: `Bearer ${this.token}` } });
    if (!res.ok) return;
    const topics = await res.json();
    document.getElementById("topic-list").innerHTML = topics.map(t => `
      <li>
        <span><span class="name">${esc(t.name)}</span> <span class="who">${t.subscriberCount} subscribed</span></span>
        <span class="who">${t.onlineUsers.length
          ? t.onlineUsers.map(u => `<span class="who-item"><span class="dot on"></span>${esc(u)}</span>`).join("")
          : '<span class="who-item"><span class="dot"></span>none online</span>'}</span>
      </li>`).join("");
  }
}

/* ---------------- Boot ---------------- */

(async () => {
  const topics = Object.keys(TYPE_BY_TOPIC);
  try {
    const publisher = new Publisher(topics);
    await publisher.init();
    for (const root of document.querySelectorAll(".subscriber")) {
      await new SubscriberPane(root, root.dataset.user, topics).init();
    }
  } catch (err) {
    const r = document.getElementById("result");
    r.className = "result error";
    r.textContent = `${err.message}. Is the app running in Development (demo tokens enabled)?`;
    console.error(err);
  }
})();
