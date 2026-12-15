"use strict";

const $ = selector => document.querySelector(selector);
const all = selector => Array.from(document.querySelectorAll(selector));
const SVG_NS = "http://www.w3.org/2000/svg";
const illustrations = {
  captain: ["captain", "swords", "Game plugin", "Bring the Captain’s strategy controller into Steam lobbies and local skirmishes."],
  terrain: ["terrain", "map", "Editor plugin", "Paint grass and dirt across a 1,600-tile terrain project in the map editor."],
  "map-generator": ["terrain", "map", "Standalone tool", "Generate a seeded skirmish map for two, four, or six players."],
  "six-keeps": ["terrain", "flag", "Standalone tool", "Play solo or with a friend against four custom lords."],
  skirmish: ["skirmish", "flag", "Standalone tool", "Pit the Captain against the Iron Warden and watch the battle replay."],
};
const labels = {"play-wide":"Play 1600 map", generate:"Generate map", enable:"Enable mod", disable:"Disable mod", run:"Run skirmish", locations:"Show file locations", folder:"Choose game folder"};

const COMPARE_CHART_SPECS = [
  {key: "gold", title: "Gold", unit: "gold", showPeakMarker: false},
  {key: "food", title: "Food", unit: "food", showPeakMarker: false},
  {key: "population", title: "Population", unit: "pop", showPeakMarker: false},
  {key: "army", title: "Army Size / Peak", unit: "troops", showPeakMarker: true},
  {key: "recruits", title: "Recruits", unit: "recruits", showPeakMarker: false},
  {key: "masonry", title: "Masonry", unit: "tiles", showPeakMarker: false},
];

const RECRUIT_SOURCE_LABELS = {
  recorded: "Recorded recruits",
  observed_units: "Cumulative observed units",
  army_increases: "Estimated from positive army gains",
};

const FALLBACK_SKIRMISH_OPTIONS = {
  maps: ["Border Patrol", "Crater Lake"],
  lords: ["The Copper Rider", "The Salt Widow", "The Bellfounder", "The Orchard Keeper", "The Captain"],
  opponents: [
    {count: 1, label: "1 · The Iron Warden"},
    {count: 2, label: "2 · The Iron Warden + The Kestrel"},
    {count: 3, label: "3 · The Iron Warden + The Kestrel + The Sapper"},
  ],
  startingGold: [
    {value: 2000, label: "2,000 (Standard)"},
    {value: 10000, label: "10,000 (War Chest)"},
  ],
  peaceRange: {min: 0, max: 60, default: 0},
  scratchRoot: "D:\\tmp\\modloader-skirmish",
};

let state = null;
let replayState = null;
let replayFilter = "all";
let replayLoading = false;
let replayError = "";
let replayRequestSeq = 0;

let compareSelection = {a: null, b: null};
let compareActive = false;
let compareLoading = false;
let compareError = "";
let compareData = null;
let compareSeats = {a: null, b: null};
let compareRequestSeq = 0;
let compareScrubTick = null;
let compareChartControllers = [];

let skirmishState = null;
let skirmishCollapsed = false;
let skirmishSubmitting = false;
let skirmishFormError = "";
let skirmishFormValues = {
  map: "Border Patrol",
  frontierLord: "The Copper Rider",
  opponents: "1",
  startingGold: "2000",
  peaceMinutes: "0",
  seed: "",
};
let skirmishPollTimer = null;
let skirmishTickTimer = null;
let skirmishAnchorMono = 0;
let skirmishAnchorElapsed = 0;
let skirmishDismissedRunId = null;
let lastHandledRunId = null;
let lastPublishedReplayId = null;

let view = "library";
let filter = "all";
let busy = false;
let timer;
let activeDialog = null;
let lastFocus = null;

const dialog = $("#detail");
const cards = $("#cards");
const replaysList = $("#replays-list");
const replaysEmpty = $("#replays-empty");
const skirmishPanel = $("#skirmish-panel");
const compareDock = $("#compare-dock");
const replayCompare = $("#replay-compare");
const workspaceToolbar = $("#workspace-toolbar");

function el(tag, cls, value) {
  const node = document.createElement(tag);
  if (cls) node.className = cls;
  if (value !== undefined) node.textContent = value;
  return node;
}
function svgEl(tag, attrs = {}) {
  const node = document.createElementNS(SVG_NS, tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (v !== undefined && v !== null) node.setAttribute(k, String(v));
  }
  return node;
}
function icon(id) {
  const svg = svgEl("svg", {"aria-hidden": "true"});
  svg.append(svgEl("use", {href: "#" + id}));
  return svg;
}
function category(mod) {
  if (mod.kind === "Standalone tool") return "tools";
  return mod.kind === "Custom lords" ? "lords" : "plugins";
}
function art(mod) {
  return illustrations[mod.key] || (category(mod) === "lords"
    ? ["lords","crown",mod.kind,mod.description] : ["terrain","shield",mod.kind,mod.description]);
}
function asset(mod) {
  const img = el("img");
  img.src = "assets/"+art(mod)[0]+".jpg";
  img.alt = "";
  return img;
}
function metadata(mod) {
  const meta = el("div","card-meta");
  meta.append(icon(art(mod)[1]),el("span","",art(mod)[2]));
  return meta;
}
function badge(mod) {
  const cls = mod.status === "Enabled" ? "enabled" : mod.status === "Ready" ? "ready" :
    ["Conflict","Incomplete","Update available","Mixed"].includes(mod.status) ? "problem" : "";
  const mark = el("span","badge "+cls);
  mark.append(el("i"),document.createTextNode(mod.status));
  return mark;
}
function actionLabel(mod) {
  if (mod.status === "Update available") return "Update and enable";
  if (mod.status === "Mixed") return "Enable all parts";
  return labels[mod.action];
}
function actionButton(mod, cls) {
  const btn = el("button",cls);
  const label = actionLabel(mod);
  if (mod.action === "run") btn.append(icon("play"));
  btn.append(document.createTextNode(label));
  btn.setAttribute("aria-label",label+" · "+mod.title);
  btn.disabled = busy;
  btn.dataset.mod = mod.key;
  btn.onclick = () => {
    if (mod.action === "play-wide") {
      if (!dialog.open) return openDetails(mod.key);
      return perform(mod.action,mod.key,{landscape:dialog.querySelector("[name=landscape]").value});
    }
    if (mod.action !== "generate") return perform(mod.action,mod.key);
    if (!dialog.open) return openDetails(mod.key);
    const form = $("#generator-options");
    form.requestSubmit();
  };
  return btn;
}
function card(mod) {
  const item = el("article","card");
  const picture = el("div","card-art");
  picture.append(asset(mod),badge(mod));
  const info = el("div","card-info");
  const heading = el("h3");
  const link = el("button","details-link",mod.page || mod.roster?.length ? "View guide" : mod.title);
  link.dataset.key = mod.key;
  link.setAttribute("aria-haspopup","dialog");
  link.onclick = () => openDetails(mod.key);
  const foot = el("div","card-footer");
  const chevron = icon("chevron");
  chevron.classList.add("card-hint");
  foot.append(actionButton(mod,"card-action"));
  if (mod.page || mod.roster?.length) {
    heading.textContent = mod.title;
    link.classList.add("guide-hint");
    link.setAttribute("aria-label","View guide · "+mod.title);
    link.append(chevron);
    foot.append(link);
  } else {
    heading.append(link);
    foot.append(chevron);
  }
  info.append(metadata(mod),heading,el("p","",art(mod)[3]),foot);
  item.append(picture,info);
  return item;
}
function showToast(message, error=false) {
  clearTimeout(timer);
  const t = $("#toast");
  t.hidden = !message;
  t.textContent = message || "";
  const inline = $("#dialog-status");
  inline.hidden = !message || !dialog.open;
  inline.textContent = dialog.open ? (message || "") : "";
  if (message && !error && !busy) timer = setTimeout(() => {t.hidden=true;inline.hidden=true;},5000);
}
function button(text,cls,click) {
  const btn = el("button",cls,text);
  btn.type = "button";
  btn.disabled = busy;
  btn.onclick = click;
  return btn;
}
function formatDuration(seconds) {
  const safe = Math.max(0, Math.round(Number(seconds) || 0));
  const hrs = Math.floor(safe / 3600);
  const mins = Math.floor((safe % 3600) / 60);
  const secs = safe % 60;
  if (hrs > 0) return hrs + ":" + String(mins).padStart(2, "0") + ":" + String(secs).padStart(2, "0");
  return mins + ":" + String(secs).padStart(2, "0");
}
function formatBytes(bytes) {
  const value = Math.max(0, Number(bytes) || 0);
  if (value >= 1024 * 1024) return (value / (1024 * 1024)).toFixed(1) + " MB";
  if (value >= 1024) return Math.round(value / 1024) + " KB";
  return value + " B";
}
function formatNumber(value) {
  if (value === null || value === undefined || !Number.isFinite(Number(value))) return "—";
  return Math.round(Number(value)).toLocaleString();
}
function formatCompactAxis(value) {
  const n = Number(value);
  if (!Number.isFinite(n)) return "";
  const abs = Math.abs(n);
  if (abs >= 1000000) return (n / 1000000).toFixed(1).replace(/\.0$/, "") + "M";
  if (abs >= 10000) return Math.round(n / 1000) + "k";
  if (abs >= 1000) return (n / 1000).toFixed(1).replace(/\.0$/, "") + "k";
  return String(Math.round(n));
}
function formatSignedDelta(delta, pct) {
  if (delta === null || delta === undefined || !Number.isFinite(Number(delta))) return "—";
  const n = Math.round(Number(delta));
  const prefix = n > 0 ? "+" : n < 0 ? "−" : "";
  const base = prefix + Math.abs(n).toLocaleString();
  if (pct !== null && pct !== undefined && Number.isFinite(Number(pct))) {
    const p = Number(pct);
    const pPrefix = p > 0 ? "+" : p < 0 ? "−" : "";
    return base + " (" + pPrefix + Math.abs(p).toFixed(1) + "%)";
  }
  return base;
}
function formatRecordedAt(iso) {
  if (!iso) return "Unknown date";
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return iso;
  try {
    return new Intl.DateTimeFormat(undefined, {dateStyle: "medium", timeStyle: "short"}).format(date);
  } catch {
    return date.toLocaleString();
  }
}
function replayOutcomeBadge(text, tone) {
  const cls = tone === "victory" ? "enabled" : tone === "defeat" ? "problem" : tone === "recording" ? "ready" : "";
  const mark = el("span", "badge replay-outcome " + cls);
  mark.append(el("i"), document.createTextNode(text || "Outcome unrecorded"));
  return mark;
}
function watchLink(url, label, cls, ariaLabel, disabled=false) {
  const safe = typeof url === "string" && /^replays\/[a-z0-9-]+$/.test(url);
  if (!safe || disabled) {
    const btn = el("button", cls);
    btn.type = "button";
    btn.disabled = true;
    btn.append(icon("play"), document.createTextNode(label));
    btn.setAttribute("aria-label", ariaLabel);
    return btn;
  }
  const link = el("a", cls);
  link.href = url;
  link.target = "_blank";
  link.rel = "noopener noreferrer";
  link.append(icon("play"), document.createTextNode(label));
  link.setAttribute("aria-label", ariaLabel);
  return link;
}
function statCell(label, value, titleText) {
  const cell = el("div", "replay-stat");
  const dt = el("span", "replay-stat-label", label);
  const dd = el("strong", "replay-stat-value", value);
  if (titleText) cell.title = titleText;
  cell.append(dt, dd);
  return cell;
}

/* ---------- 1-Click Local Skirmish Launcher ---------- */

function skirmishOptions() {
  return skirmishState?.options || FALLBACK_SKIRMISH_OPTIONS;
}
function currentSkirmishElapsed() {
  if (!skirmishState) return 0;
  if (!skirmishState.active) return Number(skirmishState.elapsedSeconds) || 0;
  const delta = Math.max(0, (performance.now() - skirmishAnchorMono) / 1000);
  return skirmishAnchorElapsed + delta;
}
function stopSkirmishTimers() {
  if (skirmishPollTimer) {
    clearTimeout(skirmishPollTimer);
    skirmishPollTimer = null;
  }
  if (skirmishTickTimer) {
    clearInterval(skirmishTickTimer);
    skirmishTickTimer = null;
  }
}
function syncSkirmishTimers() {
  const active = Boolean(skirmishState && skirmishState.active);
  const navDot = $("#nav-skirmish-dot");
  if (navDot) navDot.hidden = !active;
  if (!active) {
    stopSkirmishTimers();
    return;
  }
  if (!skirmishTickTimer) {
    skirmishTickTimer = setInterval(() => {
      const clock = $("#skirmish-elapsed");
      if (clock) clock.textContent = formatDuration(currentSkirmishElapsed());
    }, 1000);
  }
  if (!skirmishPollTimer) {
    skirmishPollTimer = setTimeout(() => {
      skirmishPollTimer = null;
      readSkirmish({fromPoll: true}).catch(() => {});
    }, 1200);
  }
}
function applySkirmishState(nextState, {fromPoll = false} = {}) {
  const prevStatus = skirmishState?.status;
  const prevRunId = skirmishState?.runId;
  skirmishState = nextState;
  skirmishAnchorMono = performance.now();
  skirmishAnchorElapsed = Number(nextState?.elapsedSeconds) || 0;
  if (nextState?.active) {
    skirmishCollapsed = false;
    skirmishDismissedRunId = null;
  }
  const runId = nextState?.runId;
  const finishedNewRun = Boolean(runId && runId !== lastHandledRunId && ["completed", "failed", "cancelled"].includes(nextState?.status));
  const transitionedFromActive = Boolean(fromPoll && prevStatus && ["running", "cancelling"].includes(prevStatus) && prevRunId === runId);

  if (nextState?.status === "completed" && (finishedNewRun || transitionedFromActive)) {
    lastHandledRunId = runId;
    if (nextState.publishedReplay?.id) {
      lastPublishedReplayId = nextState.publishedReplay.id;
    }
    readReplays().catch(() => {});
    if (fromPoll || transitionedFromActive) {
      showToast("Local skirmish complete. Replay published to Replays.");
    }
  } else if (nextState?.status === "cancelled" && transitionedFromActive) {
    lastHandledRunId = runId;
    showToast("Local skirmish cancelled.");
  } else if (nextState?.status === "failed" && transitionedFromActive) {
    lastHandledRunId = runId;
    showToast(nextState.error || "Local skirmish failed.", true);
  }

  syncSkirmishTimers();
  if (view === "replays" && !compareActive) {
    renderSkirmishPanel();
  }
}
async function readSkirmish(opts = {}) {
  const response = await fetch("api/skirmish");
  const data = await response.json();
  if (!response.ok) throw Error(data.error || "Could not read local skirmish status.");
  applySkirmishState(data, opts);
  return data;
}
async function startLocalSkirmish() {
  if (skirmishSubmitting || skirmishState?.active) return;
  skirmishFormError = "";
  const peaceText = String(skirmishFormValues.peaceMinutes ?? "").trim();
  if (!/^\d{1,2}$/.test(peaceText) || Number(peaceText) < 0 || Number(peaceText) > 60) {
    skirmishFormError = "Peace time must be a whole number from 0 to 60 minutes.";
    renderSkirmishPanel();
    return;
  }
  const seedText = String(skirmishFormValues.seed ?? "").trim();
  if (seedText && !/^-?\d{1,10}$/.test(seedText)) {
    skirmishFormError = "Seed must be a 32-bit integer or left blank for random.";
    renderSkirmishPanel();
    return;
  }

  skirmishSubmitting = true;
  renderSkirmishPanel();
  try {
    const response = await fetch("api/action", {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify({
        action: "skirmish-start",
        map: skirmishFormValues.map,
        frontierLord: skirmishFormValues.frontierLord,
        opponents: Number(skirmishFormValues.opponents),
        startingGold: Number(skirmishFormValues.startingGold),
        peaceMinutes: Number(peaceText),
        seed: seedText,
      }),
    });
    const data = await response.json();
    if (!response.ok) {
      throw Error(data.error || "Could not start local skirmish.");
    }
    if (data.skirmish) applySkirmishState(data.skirmish);
    showToast(data.message || "Local headless skirmish started.");
  } catch (err) {
    skirmishFormError = err.message;
    showToast(err.message, true);
  } finally {
    skirmishSubmitting = false;
    renderSkirmishPanel();
  }
}
async function cancelLocalSkirmish() {
  try {
    const response = await fetch("api/action", {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify({action: "skirmish-cancel"}),
    });
    const data = await response.json();
    if (!response.ok) throw Error(data.error || "Could not cancel skirmish.");
    if (data.skirmish) applySkirmishState(data.skirmish);
    showToast(data.message || "Cancelling local skirmish…");
  } catch (err) {
    showToast(err.message, true);
  }
}
function renderSkirmishBanner(st) {
  if (!st || st.status === "idle") return null;
  if (!st.active && st.runId && st.runId === skirmishDismissedRunId) return null;

  const isRunning = st.active;
  const isCompleted = st.status === "completed";
  const isFailed = st.status === "failed";
  const cls = isRunning ? "is-running" : isCompleted ? "is-completed" : isFailed ? "is-failed" : "";
  const banner = el("div", "skirmish-banner " + cls);
  banner.setAttribute("role", "status");
  banner.setAttribute("aria-live", "polite");

  const top = el("div", "skirmish-banner-top");
  const info = el("div", "skirmish-banner-info");
  const toneCls = isCompleted ? "enabled" : isFailed ? "problem" : isRunning ? "ready" : "";
  const statusLabel = st.status === "running" ? "Running" :
    st.status === "cancelling" ? "Cancelling" :
    st.status === "completed" ? "Completed" :
    st.status === "cancelled" ? "Cancelled" : "Failed";
  const pill = el("span", "badge " + toneCls);
  pill.append(el("i"), document.createTextNode(statusLabel));

  const stage = el("span", "skirmish-stage", st.stage || statusLabel);
  const elapsed = el("span", "skirmish-elapsed", formatDuration(currentSkirmishElapsed()));
  elapsed.id = "skirmish-elapsed";
  info.append(pill, stage, elapsed);

  const actions = el("div", "skirmish-banner-actions");
  if (isRunning) {
    const cancelBtn = el("button", "danger");
    cancelBtn.type = "button";
    cancelBtn.id = "skirmish-cancel-btn";
    cancelBtn.disabled = st.status === "cancelling";
    cancelBtn.append(icon("stop-icon"), document.createTextNode(st.status === "cancelling" ? "Cancelling…" : "Cancel"));
    cancelBtn.onclick = cancelLocalSkirmish;
    actions.append(cancelBtn);
  } else {
    if (isCompleted && st.publishedReplay?.watchUrl) {
      const templateMissing = replayState && replayState.templateAvailable === false;
      actions.append(watchLink(
        st.publishedReplay.watchUrl,
        "Watch Replay",
        "gold replay-watch",
        "Watch published replay · " + (st.publishedReplay.title || "Skirmish"),
        templateMissing
      ));
      if (st.publishedReplay.id) {
        const cmpBtn = el("button", "secondary");
        cmpBtn.type = "button";
        cmpBtn.append(icon("compare-icon"), document.createTextNode("Select for Compare"));
        cmpBtn.onclick = () => toggleCompareSelection(st.publishedReplay.id);
        actions.append(cmpBtn);
      }
    }
    const dismiss = el("button", "secondary", "Dismiss");
    dismiss.type = "button";
    dismiss.onclick = () => {
      skirmishDismissedRunId = st.runId;
      renderSkirmishPanel();
    };
    actions.append(dismiss);
  }

  top.append(info, actions);
  banner.append(top);

  if (st.config) {
    const parts = [
      st.config.map,
      st.config.frontierLord + " vs " + (st.config.opponentsLabel || (st.config.opponents + " opponent(s)")),
      formatNumber(st.config.startingGold) + " gold",
      st.config.peaceMinutes + " min peace",
      "Seed " + st.config.seed,
    ];
    if (isCompleted && st.publishedReplay?.outcome) {
      parts.push(st.publishedReplay.outcome);
    }
    banner.append(el("p", "skirmish-meta", parts.join(" · ")));
  }

  if (isRunning) {
    const track = el("div", "skirmish-progress");
    track.setAttribute("aria-hidden", "true");
    track.append(el("div", "skirmish-progress-bar"));
    banner.append(track);
  }

  if (st.error) {
    banner.append(el("p", "skirmish-error", st.error));
  } else if (isRunning && st.lastOutput) {
    banner.append(el("p", "skirmish-log", st.lastOutput));
  }
  return banner;
}
function renderSkirmishPanel() {
  const show = view === "replays" && !compareActive;
  skirmishPanel.hidden = !show;
  if (!show) return;

  const opts = skirmishOptions();
  const active = Boolean(skirmishState && skirmishState.active);
  const gameValid = Boolean(state && state.valid);
  const locked = active || skirmishSubmitting;

  const activeId = skirmishPanel.contains(document.activeElement) ? document.activeElement.id : "";
  const activeName = !activeId && skirmishPanel.contains(document.activeElement) ? document.activeElement.name : "";

  skirmishPanel.replaceChildren();

  const head = el("div", "skirmish-head");
  const headLeft = el("div", "skirmish-head-left");
  headLeft.append(
    el("h3", "", "Run Local Skirmish"),
    el("span", "skirmish-sub", "Headless simulation on D: · zero console windows · auto-publishes to Replays")
  );
  const toggleBtn = el("button", "secondary skirmish-toggle", skirmishCollapsed ? "Expand" : "Hide");
  toggleBtn.type = "button";
  toggleBtn.id = "skirmish-toggle-btn";
  toggleBtn.setAttribute("aria-expanded", String(!skirmishCollapsed));
  toggleBtn.onclick = () => {
    skirmishCollapsed = !skirmishCollapsed;
    renderSkirmishPanel();
  };
  head.append(headLeft, toggleBtn);
  skirmishPanel.append(head);

  const banner = renderSkirmishBanner(skirmishState);
  if (skirmishCollapsed) {
    if (banner) {
      const wrap = el("div", "skirmish-body");
      wrap.append(banner);
      skirmishPanel.append(wrap);
    }
    return;
  }

  const body = el("div", "skirmish-body");
  if (banner) body.append(banner);

  const form = el("form", "skirmish-form");
  form.id = "skirmish-form";
  form.noValidate = true;
  const grid = el("div", "skirmish-grid");

  function selectField(name, labelText, items, valueFn, textFn) {
    const label = el("label", "skirmish-field");
    label.append(el("span", "", labelText));
    const select = el("select");
    select.name = name;
    select.disabled = locked;
    for (const item of items) {
      const opt = el("option", "", textFn(item));
      opt.value = String(valueFn(item));
      select.append(opt);
    }
    select.value = String(skirmishFormValues[name] ?? valueFn(items[0]));
    skirmishFormValues[name] = select.value;
    select.onchange = () => {
      skirmishFormValues[name] = select.value;
      skirmishFormError = "";
    };
    label.append(select);
    return label;
  }

  grid.append(
    selectField("map", "Map", opts.maps, m => m, m => m),
    selectField("frontierLord", "Frontier Lord", opts.lords, l => l, l => l),
    selectField("opponents", "Opponent(s)", opts.opponents, o => o.count, o => o.label),
    selectField("startingGold", "Starting Gold", opts.startingGold, g => g.value, g => g.label)
  );

  const peaceField = el("label", "skirmish-field");
  peaceField.append(el("span", "", "Peace Time (min)"));
  const peaceInput = el("input");
  peaceInput.type = "number";
  peaceInput.name = "peaceMinutes";
  peaceInput.min = String(opts.peaceRange?.min ?? 0);
  peaceInput.max = String(opts.peaceRange?.max ?? 60);
  peaceInput.step = "1";
  peaceInput.value = String(skirmishFormValues.peaceMinutes ?? "0");
  peaceInput.disabled = locked;
  peaceInput.oninput = () => {
    skirmishFormValues.peaceMinutes = peaceInput.value;
    skirmishFormError = "";
  };
  peaceField.append(peaceInput);

  const seedField = el("label", "skirmish-field");
  seedField.append(el("span", "", "Seed"));
  const seedInput = el("input");
  seedInput.type = "text";
  seedInput.name = "seed";
  seedInput.inputMode = "numeric";
  seedInput.maxLength = 11;
  seedInput.placeholder = "Random";
  seedInput.value = String(skirmishFormValues.seed ?? "");
  seedInput.disabled = locked;
  seedInput.oninput = () => {
    skirmishFormValues.seed = seedInput.value;
    skirmishFormError = "";
  };
  seedField.append(seedInput);

  grid.append(peaceField, seedField);
  form.append(grid);

  const actions = el("div", "skirmish-actions");
  const runBtn = el("button", "gold skirmish-run-btn");
  runBtn.type = "submit";
  runBtn.id = "skirmish-start-btn";
  runBtn.disabled = locked || !gameValid;
  runBtn.append(icon("play"), document.createTextNode(
    active ? "Skirmish Running…" : skirmishSubmitting ? "Starting…" : "Run Local Skirmish"
  ));

  const hintText = !gameValid
    ? "Select your Crusader Definitive Edition game folder in Settings to run local skirmishes."
    : "Scratch stays on " + (opts.scratchRoot || "D:\\tmp\\modloader-skirmish") + ". Published replay appears below automatically.";
  actions.append(runBtn, el("p", "skirmish-hint", hintText));
  form.append(actions);

  if (skirmishFormError) {
    form.append(el("p", "skirmish-error", skirmishFormError));
  }

  form.onsubmit = event => {
    event.preventDefault();
    startLocalSkirmish();
  };

  body.append(form);
  skirmishPanel.append(body);

  if (activeId) {
    const target = document.getElementById(activeId);
    if (target && !target.disabled) target.focus({preventScroll: true});
  } else if (activeName) {
    const target = skirmishPanel.querySelector('[name="' + activeName + '"]');
    if (target && !target.disabled) target.focus({preventScroll: true});
  }
}

/* ---------- Side-by-Side A/B Replay Compare ---------- */

function replayById(id) {
  if (!id || !replayState?.replays) return null;
  return replayState.replays.find(m => m.id === id) || null;
}
function pruneCompareSelection() {
  if (!replayState?.replays) return;
  const known = new Set(replayState.replays.map(m => m.id));
  if (compareSelection.a && !known.has(compareSelection.a)) compareSelection.a = null;
  if (compareSelection.b && !known.has(compareSelection.b)) compareSelection.b = null;
  if (!compareSelection.a && compareSelection.b) {
    compareSelection.a = compareSelection.b;
    compareSelection.b = null;
  }
}
function toggleCompareSelection(id) {
  if (!id) return;
  if (compareSelection.a === id) {
    compareSelection.a = compareSelection.b;
    compareSelection.b = null;
  } else if (compareSelection.b === id) {
    compareSelection.b = null;
  } else if (!compareSelection.a) {
    compareSelection.a = id;
  } else {
    compareSelection.b = id;
  }
  renderReplays();
}
function swapCompareSelection() {
  const prevA = compareSelection.a;
  compareSelection.a = compareSelection.b;
  compareSelection.b = prevA;
  const prevSeatA = compareSeats.a;
  compareSeats.a = compareSeats.b;
  compareSeats.b = prevSeatA;
  if (compareActive && compareSelection.a && compareSelection.b) {
    loadReplayCompare(compareSelection.a, compareSelection.b, compareSeats.a, compareSeats.b);
  } else {
    renderReplays();
  }
}
function clearCompareSelection() {
  compareSelection = {a: null, b: null};
  compareSeats = {a: null, b: null};
  renderReplays();
}
function closeReplayCompare() {
  compareActive = false;
  compareLoading = false;
  compareError = "";
  compareScrubTick = null;
  compareChartControllers = [];
  renderReplays();
  $(".workspace")?.scrollIntoView({block: "start"});
}
async function loadReplayCompare(idA, idB, seatA = null, seatB = null) {
  const seq = ++compareRequestSeq;
  compareActive = true;
  compareLoading = true;
  compareError = "";
  compareScrubTick = null;
  compareChartControllers = [];
  compareSelection = {a: idA, b: idB};
  compareSeats = {a: seatA, b: seatB};
  renderReplays();
  $(".workspace")?.scrollIntoView({block: "start"});

  const params = new URLSearchParams({a: idA, b: idB});
  if (seatA !== null && seatA !== undefined) params.set("seatA", String(seatA));
  if (seatB !== null && seatB !== undefined) params.set("seatB", String(seatB));

  try {
    const response = await fetch("api/replays/compare?" + params.toString());
    const data = await response.json();
    if (!response.ok) throw Error(data.error || "Could not compare selected replays.");
    if (seq !== compareRequestSeq) return;
    compareData = data;
    compareSeats = {a: data.a.seat, b: data.b.seat};
  } catch (err) {
    if (seq !== compareRequestSeq) return;
    compareError = err.message;
    compareData = null;
  } finally {
    if (seq === compareRequestSeq) {
      compareLoading = false;
      renderReplays();
    }
  }
}
function replayShortLabel(match) {
  if (!match) return "";
  const sub = match.recordingLabel || (match.filename ? match.filename.replace(/\.html$/i, "") : "");
  return sub && sub !== match.title ? match.title + " · " + sub : match.title;
}
function renderCompareDock() {
  const hasSelection = Boolean(compareSelection.a || compareSelection.b);
  const show = view === "replays" && !compareActive && hasSelection;
  compareDock.hidden = !show;
  if (!show) return;

  const matchA = replayById(compareSelection.a);
  const matchB = replayById(compareSelection.b);

  compareDock.replaceChildren();
  const slots = el("div", "compare-dock-slots");

  function slotChip(letter, match, onClear) {
    const box = el("div", "compare-slot is-" + letter + (match ? "" : " is-empty"));
    box.append(el("span", "slot-tag slot-tag-" + letter, letter.toUpperCase()));
    if (match) {
      const label = el("span", "compare-slot-title", replayShortLabel(match));
      label.title = match.filename || match.title;
      const clearBtn = el("button", "compare-slot-clear");
      clearBtn.type = "button";
      clearBtn.setAttribute("aria-label", "Remove Replay " + letter.toUpperCase());
      clearBtn.append(icon("close"));
      clearBtn.onclick = onClear;
      box.append(label, clearBtn);
    } else {
      box.append(el("span", "", "Select another replay below"));
    }
    return box;
  }

  slots.append(
    slotChip("a", matchA, () => toggleCompareSelection(compareSelection.a)),
    el("span", "compare-vs", "VS"),
    slotChip("b", matchB, () => toggleCompareSelection(compareSelection.b))
  );

  const actions = el("div", "compare-dock-actions");
  if (matchA && matchB) {
    const swapBtn = el("button", "secondary");
    swapBtn.type = "button";
    swapBtn.append(icon("swap-icon"), document.createTextNode("Swap"));
    swapBtn.onclick = swapCompareSelection;
    actions.append(swapBtn);
  }
  const clearBtn = el("button", "secondary", "Clear");
  clearBtn.type = "button";
  clearBtn.onclick = clearCompareSelection;
  actions.append(clearBtn);

  const compareBtn = el("button", "gold");
  compareBtn.type = "button";
  compareBtn.id = "compare-launch-btn";
  compareBtn.disabled = !(matchA && matchB);
  compareBtn.append(icon("compare-icon"), document.createTextNode("Compare A vs B"));
  compareBtn.onclick = () => {
    if (compareSelection.a && compareSelection.b) {
      loadReplayCompare(compareSelection.a, compareSelection.b);
    }
  };
  actions.append(compareBtn);

  compareDock.append(slots, actions);
}

function pointAtOrBefore(points, tick) {
  if (!points || !points.length) return null;
  let lo = 0;
  let hi = points.length - 1;
  if (tick < points[0][0]) return null;
  if (tick >= points[hi][0]) return points[hi];
  while (lo <= hi) {
    const mid = (lo + hi) >>> 1;
    if (points[mid][0] <= tick) lo = mid + 1;
    else hi = mid - 1;
  }
  return hi >= 0 ? points[hi] : null;
}

function setSyncedScrubTick(tick) {
  compareScrubTick = tick;
  for (const ctrl of compareChartControllers) {
    ctrl.updateScrub(tick);
  }
}

function buildCompareChartCard(spec, data) {
  const cardNode = el("article", "compare-chart-card");
  cardNode.dataset.metric = spec.key;

  const seriesA = data.a.series?.[spec.key] || [];
  const seriesB = data.b.series?.[spec.key] || [];
  const metaA = data.a.seriesMeta?.[spec.key] || {available: false};
  const metaB = data.b.seriesMeta?.[spec.key] || {available: false};
  const maxTick = Math.max(1, Number(data.maxTick) || 1);

  const head = el("div", "compare-chart-head");
  head.append(el("h5", "compare-chart-title", spec.title));
  const readout = el("div", "compare-chart-readout");
  head.append(readout);
  cardNode.append(head);

  const W = 540;
  const H = 204;
  const padL = 48;
  const padR = 16;
  const padT = 16;
  const padB = 28;
  const plotW = W - padL - padR;
  const plotH = H - padT - padB;

  const svg = svgEl("svg", {
    viewBox: `0 0 ${W} ${H}`,
    class: "compare-chart-svg",
    role: "img",
    tabindex: "0",
    "aria-label": `${spec.title} comparison chart: Replay A (${data.a.lord}) vs Replay B (${data.b.lord})`,
  });

  const allVals = [...seriesA.map(p => p[1]), ...seriesB.map(p => p[1])].filter(Number.isFinite);
  if (spec.key === "army") {
    if (Number.isFinite(data.a.summary?.peakArmy)) allVals.push(data.a.summary.peakArmy);
    if (Number.isFinite(data.b.summary?.peakArmy)) allVals.push(data.b.summary.peakArmy);
  }

  const hasAny = allVals.length > 0;
  let minY = hasAny ? Math.min(0, ...allVals) : 0;
  let maxY = hasAny ? Math.max(1, ...allVals) : 10;
  if (maxY <= minY) maxY = minY + 1;
  // Add gentle headroom so peak dots don't clip the top rule.
  const ySpan = maxY - minY;
  maxY = maxY + ySpan * 0.08;

  const mapX = tick => padL + (Math.max(0, Math.min(maxTick, tick)) / maxTick) * plotW;
  const mapY = val => padT + plotH - ((val - minY) / (maxY - minY)) * plotH;

  // Horizontal grid & Y axis labels (4 intervals).
  const yTicks = 4;
  for (let i = 0; i <= yTicks; i++) {
    const frac = i / yTicks;
    const val = minY + (maxY - minY) * frac;
    const y = Number(mapY(val).toFixed(1));
    svg.append(svgEl("line", {x1: padL, y1: y, x2: W - padR, y2: y, class: i === 0 ? "cmp-axis" : "cmp-grid"}));
    const lbl = svgEl("text", {x: padL - 7, y: y + 3.5, "text-anchor": "end", class: "cmp-axis-text"});
    lbl.textContent = formatCompactAxis(val);
    svg.append(lbl);
  }

  // Vertical X grid & tick labels (4 intervals).
  const xTicks = 4;
  for (let i = 0; i <= xTicks; i++) {
    const tickVal = Math.round((maxTick * i) / xTicks);
    const x = Number(mapX(tickVal).toFixed(1));
    if (i > 0 && i < xTicks) {
      svg.append(svgEl("line", {x1: x, y1: padT, x2: x, y2: padT + plotH, class: "cmp-grid"}));
    }
    const anchor = i === 0 ? "start" : i === xTicks ? "end" : "middle";
    const lbl = svgEl("text", {x, y: H - 8, "text-anchor": anchor, class: "cmp-axis-text"});
    lbl.textContent = i === 0 ? "0" : formatCompactAxis(tickVal);
    svg.append(lbl);
  }
  svg.append(svgEl("line", {x1: padL, y1: padT, x2: padL, y2: padT + plotH, class: "cmp-axis"}));

  function polylinePath(points) {
    return points.map((pt, idx) => (idx === 0 ? "M" : "L") + mapX(pt[0]).toFixed(1) + "," + mapY(pt[1]).toFixed(1)).join(" ");
  }
  function areaPath(points) {
    if (points.length < 2) return "";
    const baseY = mapY(Math.max(0, minY)).toFixed(1);
    const startX = mapX(points[0][0]).toFixed(1);
    const endX = mapX(points[points.length - 1][0]).toFixed(1);
    return `${polylinePath(points)} L${endX},${baseY} L${startX},${baseY} Z`;
  }
  function diamondPoints(cx, cy, r) {
    return `${cx.toFixed(1)},${(cy - r).toFixed(1)} ${(cx + r).toFixed(1)},${cy.toFixed(1)} ${cx.toFixed(1)},${(cy + r).toFixed(1)} ${(cx - r).toFixed(1)},${cy.toFixed(1)}`;
  }

  let crosshair = null;
  let dotA = null;
  let dotB = null;

  if (!hasAny) {
    const msg = svgEl("text", {x: padL + plotW / 2, y: padT + plotH / 2 + 4, "text-anchor": "middle", class: "cmp-empty-msg"});
    msg.textContent = "Not recorded in these replays";
    svg.append(msg);
  } else {
    if (seriesA.length >= 2) svg.append(svgEl("path", {d: areaPath(seriesA), class: "cmp-area-a"}));
    if (seriesB.length >= 2) svg.append(svgEl("path", {d: areaPath(seriesB), class: "cmp-area-b"}));
    if (seriesA.length >= 1) svg.append(svgEl("path", {d: polylinePath(seriesA), class: "cmp-line-a"}));
    if (seriesB.length >= 1) svg.append(svgEl("path", {d: polylinePath(seriesB), class: "cmp-line-b"}));

    if (seriesA.length === 1) {
      svg.append(svgEl("circle", {cx: mapX(seriesA[0][0]).toFixed(1), cy: mapY(seriesA[0][1]).toFixed(1), r: 3.5, class: "cmp-dot-a"}));
    }
    if (seriesB.length === 1) {
      svg.append(svgEl("polygon", {points: diamondPoints(mapX(seriesB[0][0]), mapY(seriesB[0][1]), 4.2), class: "cmp-dot-b"}));
    }

    if (spec.showPeakMarker) {
      if (metaA.available && Number.isFinite(metaA.peak) && Number.isFinite(metaA.peakTick)) {
        svg.append(svgEl("circle", {cx: mapX(metaA.peakTick).toFixed(1), cy: mapY(metaA.peak).toFixed(1), r: 4.5, class: "cmp-peak-a"}));
      }
      if (metaB.available && Number.isFinite(metaB.peak) && Number.isFinite(metaB.peakTick)) {
        svg.append(svgEl("polygon", {points: diamondPoints(mapX(metaB.peakTick), mapY(metaB.peak), 5.2), class: "cmp-peak-b"}));
      }
    }

    crosshair = svgEl("line", {x1: padL, y1: padT, x2: padL, y2: padT + plotH, class: "cmp-crosshair is-hidden"});
    dotA = svgEl("circle", {cx: padL, cy: padT, r: 4.2, class: "cmp-dot-a is-hidden"});
    dotB = svgEl("polygon", {points: diamondPoints(padL, padT, 5), class: "cmp-dot-b is-hidden"});
    svg.append(crosshair, dotA, dotB);
  }

  function renderDefaultReadout() {
    readout.replaceChildren();
    if (!hasAny) {
      readout.append(el("span", "", "Unavailable"));
      return;
    }
    const peakAVal = spec.key === "army" ? (data.a.summary?.peakArmy ?? metaA.peak) : metaA.peak;
    const peakBVal = spec.key === "army" ? (data.b.summary?.peakArmy ?? metaB.peak) : metaB.peak;
    const spanA = el("span", "readout-a", "A peak " + formatNumber(peakAVal));
    const spanB = el("span", "readout-b", "B peak " + formatNumber(peakBVal));
    readout.append(spanA, spanB);
  }

  function updateScrub(tick) {
    if (!hasAny || tick === null || tick === undefined) {
      if (crosshair) crosshair.classList.add("is-hidden");
      if (dotA) dotA.classList.add("is-hidden");
      if (dotB) dotB.classList.add("is-hidden");
      renderDefaultReadout();
      return;
    }
    const clamped = Math.max(0, Math.min(maxTick, Math.round(tick)));
    const x = mapX(clamped).toFixed(1);
    if (crosshair) {
      crosshair.setAttribute("x1", x);
      crosshair.setAttribute("x2", x);
      crosshair.classList.remove("is-hidden");
    }
    const ptA = pointAtOrBefore(seriesA, clamped);
    const ptB = pointAtOrBefore(seriesB, clamped);
    if (dotA) {
      if (ptA) {
        dotA.setAttribute("cx", mapX(ptA[0]).toFixed(1));
        dotA.setAttribute("cy", mapY(ptA[1]).toFixed(1));
        dotA.classList.remove("is-hidden");
      } else {
        dotA.classList.add("is-hidden");
      }
    }
    if (dotB) {
      if (ptB) {
        dotB.setAttribute("points", diamondPoints(mapX(ptB[0]), mapY(ptB[1]), 5));
        dotB.classList.remove("is-hidden");
      } else {
        dotB.classList.add("is-hidden");
      }
    }
    readout.replaceChildren();
    readout.append(
      el("span", "readout-tick", "Tick " + clamped.toLocaleString()),
      el("span", "readout-a", "A: " + (ptA ? formatNumber(ptA[1]) : "—")),
      el("span", "readout-b", "B: " + (ptB ? formatNumber(ptB[1]) : "—"))
    );
    if (ptA && ptB) {
      const diff = ptB[1] - ptA[1];
      readout.append(el("span", "readout-tick", "Δ " + formatSignedDelta(diff, null)));
    }
  }

  renderDefaultReadout();

  if (hasAny) {
    const scrubFromClientX = clientX => {
      const rect = svg.getBoundingClientRect();
      if (!rect.width) return;
      const svgX = ((clientX - rect.left) / rect.width) * W;
      const frac = Math.max(0, Math.min(1, (svgX - padL) / plotW));
      setSyncedScrubTick(Math.round(frac * maxTick));
    };
    svg.addEventListener("pointermove", e => scrubFromClientX(e.clientX));
    svg.addEventListener("click", e => scrubFromClientX(e.clientX));
    svg.addEventListener("pointerleave", () => setSyncedScrubTick(null));
    svg.addEventListener("keydown", e => {
      const step = Math.max(1, Math.round(maxTick / 40));
      if (e.key === "ArrowRight") {
        e.preventDefault();
        setSyncedScrubTick(compareScrubTick === null ? step : Math.min(maxTick, compareScrubTick + step));
      } else if (e.key === "ArrowLeft") {
        e.preventDefault();
        setSyncedScrubTick(compareScrubTick === null ? maxTick - step : Math.max(0, compareScrubTick - step));
      } else if (e.key === "Home") {
        e.preventDefault();
        setSyncedScrubTick(0);
      } else if (e.key === "End") {
        e.preventDefault();
        setSyncedScrubTick(maxTick);
      } else if (e.key === "Escape" && compareScrubTick !== null) {
        e.preventDefault();
        e.stopPropagation();
        setSyncedScrubTick(null);
      }
    });
    compareChartControllers.push({updateScrub});
  }

  cardNode.append(svg);

  const foot = el("div", "compare-chart-foot");
  const finalText = "Final: A " + formatNumber(metaA.final) + " · B " + formatNumber(metaB.final);
  let noteText = "Game ticks (0 – " + maxTick.toLocaleString() + ")";
  if (spec.key === "recruits") {
    const src = metaA.source || metaB.source;
    if (src && RECRUIT_SOURCE_LABELS[src]) noteText = RECRUIT_SOURCE_LABELS[src];
  } else if (spec.key === "army") {
    noteText = "Markers show peak army";
  }
  foot.append(el("span", "", finalText), el("span", "", noteText));
  cardNode.append(foot);

  return cardNode;
}

function deltaTone(delta, polarity) {
  if (delta === null || delta === undefined || delta === 0 || polarity === "neutral") return "is-neutral";
  if (polarity === "lower") return delta < 0 ? "is-good" : "is-bad";
  return delta > 0 ? "is-good" : "is-bad";
}

function outcomeDeltaText(sumA, sumB) {
  const rank = tone => tone === "victory" ? 2 : tone === "defeat" ? 0 : 1;
  const rA = rank(sumA.outcomeTone);
  const rB = rank(sumB.outcomeTone);
  if (sumA.outcome === sumB.outcome) return {text: "Same outcome", cls: "is-neutral"};
  if (rB > rA) return {text: "Improved", cls: "is-good"};
  if (rB < rA) return {text: "Regressed", cls: "is-bad"};
  return {text: "Changed", cls: "is-neutral"};
}

function renderReplayCompare() {
  replayCompare.hidden = !(view === "replays" && compareActive);
  if (replayCompare.hidden) return;

  compareChartControllers = [];
  replayCompare.replaceChildren();

  const topbar = el("div", "compare-topbar");
  const topLeft = el("div", "compare-topbar-left");
  const backBtn = el("button", "secondary");
  backBtn.type = "button";
  backBtn.id = "compare-back-btn";
  backBtn.append(icon("arrow-left"), document.createTextNode("Back to Replays"));
  backBtn.onclick = closeReplayCompare;
  topLeft.append(backBtn, el("span", "compare-breadcrumb", "Side-by-side metrics and curves"));

  const topActions = el("div", "compare-topbar-actions");
  if (compareSelection.a && compareSelection.b) {
    const swapBtn = el("button", "secondary");
    swapBtn.type = "button";
    swapBtn.id = "compare-swap-btn";
    swapBtn.append(icon("swap-icon"), document.createTextNode("Swap A / B"));
    swapBtn.onclick = swapCompareSelection;
    topActions.append(swapBtn);
  }
  topbar.append(topLeft, topActions);
  replayCompare.append(topbar);

  if (compareLoading) {
    replayCompare.append(el("div", "compare-loading", "Extracting curves and headline metrics…"));
    return;
  }
  if (compareError || !compareData) {
    const box = el("div", "compare-error-box");
    box.append(
      el("h4", "", "Could not compare selected replays"),
      el("p", "", compareError || "One of the selected replays could not be read."),
      button("Back to Replays", "secondary", closeReplayCompare)
    );
    replayCompare.append(box);
    return;
  }

  const data = compareData;
  const templateMissing = replayState && replayState.templateAvailable === false;

  // Side-by-side A and B summary cards with 1-click Open in Replay Theater buttons.
  const sideGrid = el("div", "compare-cards");
  for (const letter of ["a", "b"]) {
    const side = data[letter];
    const cardNode = el("article", "compare-side-card is-" + letter);
    const head = el("div", "compare-side-head");
    const titleWrap = el("div", "compare-side-title-row");
    titleWrap.append(el("span", "slot-tag slot-tag-" + letter, letter.toUpperCase()));
    const titles = el("div");
    titles.append(
      el("h4", "compare-side-title", side.title),
      el("p", "compare-side-sub", side.lord + (side.opponents?.length ? " vs " + side.opponents.join(", ") : ""))
    );
    titleWrap.append(titles);
    head.append(titleWrap, replayOutcomeBadge(side.summary.outcome, side.summary.outcomeTone));
    cardNode.append(head);

    const chips = el("div", "compare-meta-chips");
    chips.append(el("span", "meta-chip", "Map: " + side.map));
    if (side.seed !== null && side.seed !== undefined) chips.append(el("span", "meta-chip", "Seed: " + side.seed));
    if (side.commit) chips.append(el("span", "meta-chip", "Commit: " + side.commit));
    if (side.peaceMinutes !== null && side.peaceMinutes !== undefined) chips.append(el("span", "meta-chip", "Peace: " + side.peaceMinutes + "m"));
    if (side.goldPerSeat !== null && side.goldPerSeat !== undefined) chips.append(el("span", "meta-chip", "Start: " + formatNumber(side.goldPerSeat) + "g"));
    cardNode.append(chips);

    const foot = el("div", "compare-side-foot");
    const openLabel = "Open Replay " + letter.toUpperCase();
    foot.append(watchLink(side.watchUrl, openLabel, "gold replay-watch", openLabel + " in Replay Theater · " + side.title, templateMissing));

    if (side.availableSeats && side.availableSeats.length > 1) {
      const seatLabel = el("label", "compare-seat-picker");
      seatLabel.append(el("span", "", "Seat"));
      const select = el("select");
      select.name = "compareSeat-" + letter;
      select.setAttribute("aria-label", "Seat for Replay " + letter.toUpperCase());
      for (const s of side.availableSeats) {
        const opt = el("option", "", "Seat " + s.seat + " · " + s.name + (s.recorded ? "" : " (public)"));
        opt.value = String(s.seat);
        select.append(opt);
      }
      select.value = String(side.seat);
      select.onchange = () => {
        const nextSeat = Number(select.value);
        const nextA = letter === "a" ? nextSeat : compareSeats.a;
        const nextB = letter === "b" ? nextSeat : compareSeats.b;
        loadReplayCompare(compareSelection.a, compareSelection.b, nextA, nextB);
      };
      seatLabel.append(select);
      foot.append(seatLabel);
    } else if (side.filename) {
      const note = el("span", "replay-foot-note replay-file", side.filename);
      note.title = side.filename;
      foot.append(note);
    }
    cardNode.append(foot);
    sideGrid.append(cardNode);
  }
  replayCompare.append(sideGrid);

  // Headline Comparison & Delta Table.
  const tableSection = el("section", "compare-section");
  const tableHead = el("div", "compare-section-head");
  tableHead.append(
    el("h4", "", "Headline Comparison"),
    el("p", "compare-section-note", "Delta shows Replay B minus Replay A.")
  );
  tableSection.append(tableHead);

  const tableWrap = el("div", "compare-table-wrap");
  const table = el("table", "compare-table");
  const thead = el("thead");
  const headRow = el("tr");
  headRow.append(
    el("th", "", "Metric"),
    el("th", "col-a", "Replay A · " + data.a.lord),
    el("th", "col-b", "Replay B · " + data.b.lord),
    el("th", "", "Delta (B − A)")
  );
  thead.append(headRow);
  const tbody = el("tbody");

  function appendNumericRow(label, field, {polarity = "higher", subA = "", subB = ""} = {}) {
    const d = data.deltas[field] || {a: null, b: null, delta: null, pct: null};
    const tr = el("tr");
    tr.append(el("td", "compare-metric-name", label));

    const tdA = el("td", "compare-val");
    tdA.append(document.createTextNode(formatNumber(d.a)));
    if (subA) tdA.append(el("span", "compare-val-sub", subA));

    const tdB = el("td", "compare-val");
    tdB.append(document.createTextNode(formatNumber(d.b)));
    if (subB) tdB.append(el("span", "compare-val-sub", subB));

    const tdDelta = el("td");
    tdDelta.append(el("span", "delta-pill " + deltaTone(d.delta, polarity), formatSignedDelta(d.delta, d.pct)));
    tr.append(tdA, tdB, tdDelta);
    tbody.append(tr);
  }

  // Row 1: Outcome.
  const outTr = el("tr");
  outTr.append(el("td", "compare-metric-name", "Outcome"));
  const outTdA = el("td");
  outTdA.append(replayOutcomeBadge(data.a.summary.outcome, data.a.summary.outcomeTone));
  const outTdB = el("td");
  outTdB.append(replayOutcomeBadge(data.b.summary.outcome, data.b.summary.outcomeTone));
  const outDelta = outcomeDeltaText(data.a.summary, data.b.summary);
  const outTdD = el("td");
  outTdD.append(el("span", "delta-pill " + outDelta.cls, outDelta.text));
  outTr.append(outTdA, outTdB, outTdD);
  tbody.append(outTr);

  appendNumericRow("Survival Tick", "survivalTick", {
    polarity: "higher",
    subA: "≈ " + formatDuration(data.a.summary.durationSeconds),
    subB: "≈ " + formatDuration(data.b.summary.durationSeconds),
  });
  appendNumericRow("Peak Army", "peakArmy", {polarity: "higher"});
  appendNumericRow("Recruits", "recruits", {polarity: "higher"});
  appendNumericRow("Buildings Lost", "buildingsLost", {polarity: "lower"});
  appendNumericRow("Stone Produced", "stoneProduced", {polarity: "higher"});
  appendNumericRow("Iron Produced", "ironProduced", {polarity: "higher"});
  appendNumericRow("Peak Masonry", "peakMasonry", {polarity: "higher"});

  // Metadata row (Map / Seed / Commit).
  const metaTr = el("tr");
  metaTr.append(el("td", "compare-metric-name", "Map / Seed / Commit"));
  const fmtMeta = side => [
    side.map,
    side.seed !== null && side.seed !== undefined ? "Seed " + side.seed : "Seed —",
    side.commit ? "Rev " + side.commit : "Rev —",
  ].join(" · ");
  metaTr.append(
    el("td", "", fmtMeta(data.a)),
    el("td", "", fmtMeta(data.b)),
    el("td", "", (data.a.map === data.b.map && data.a.seed === data.b.seed) ? "Matched arena" : "Different setup")
  );
  tbody.append(metaTr);

  table.append(thead, tbody);
  tableWrap.append(table);
  tableSection.append(tableWrap);
  replayCompare.append(tableSection);

  // Overlaid Time-Series Comparison Charts.
  const chartsSection = el("section", "compare-section");
  const chartsHead = el("div", "compare-section-head");
  chartsHead.append(
    el("h4", "", "Time-Series Curves vs Game Tick"),
    el("p", "compare-section-note", "Hover, click, or focus any chart and use arrow keys to scrub ticks across all graphs.")
  );
  chartsSection.append(chartsHead);

  const legend = el("div", "compare-legend");
  const legendItems = el("div", "compare-legend-items");
  for (const [letter, cls, side] of [["a", "legend-swatch-a", data.a], ["b", "legend-swatch-b", data.b]]) {
    const item = el("span", "legend-item");
    const sw = svgEl("svg", {viewBox: "0 0 24 10", class: "legend-swatch", "aria-hidden": "true"});
    sw.append(svgEl("line", {x1: 0, y1: 5, x2: 24, y2: 5, class: cls}));
    item.append(
      el("span", "slot-tag slot-tag-" + letter, letter.toUpperCase()),
      sw,
      document.createTextNode(side.lord + " · " + side.title + (side.commit ? " (" + side.commit + ")" : ""))
    );
    legendItems.append(item);
  }
  legend.append(legendItems, el("span", "compare-section-note", "Solid = A · Dashed = B"));
  chartsSection.append(legend);

  const chartsGrid = el("div", "compare-charts");
  for (const spec of COMPARE_CHART_SPECS) {
    chartsGrid.append(buildCompareChartCard(spec, data));
  }
  chartsSection.append(chartsGrid);
  replayCompare.append(chartsSection);
}

/* ---------- Replays Library Cards & Rendering ---------- */

function replayCard(match) {
  const item = el("article", "replay-card");
  item.dataset.source = match.source;
  item.dataset.replayId = match.id;
  const slot = compareSelection.a === match.id ? "a" : compareSelection.b === match.id ? "b" : "";
  if (slot) item.dataset.compareSlot = slot;
  if (lastPublishedReplayId && match.id === lastPublishedReplayId) item.classList.add("is-fresh");

  const head = el("div", "replay-head");
  const headingWrap = el("div", "replay-heading-wrap");
  const kicker = el("div", "replay-kicker");
  if (slot) {
    kicker.append(el("span", "slot-tag slot-tag-" + slot, slot.toUpperCase()));
  }
  kicker.append(
    el("span", "replay-source replay-source-" + match.source, match.sourceLabel),
    el("span", "replay-coverage", match.seatCoverage)
  );
  if (lastPublishedReplayId && match.id === lastPublishedReplayId) {
    kicker.append(el("span", "replay-fresh-tag", "Just published"));
  }
  const title = el("h3", "replay-title", match.title);
  headingWrap.append(kicker, title);
  if (match.source === "battles" && match.map && match.map !== match.title) {
    headingWrap.append(el("p", "replay-sub", "Map: " + match.map));
  } else if (match.recordingLabel) {
    headingWrap.append(el("p", "replay-sub", match.recordingLabel));
  }
  head.append(headingWrap, replayOutcomeBadge(match.outcome, match.outcomeTone));

  const stats = el("div", "replay-stats");
  const ticksText = (Number(match.ticks) || 0).toLocaleString() + " ticks";
  stats.append(
    statCell("Recorded", formatRecordedAt(match.recordedAt), match.recordedAt),
    statCell("Duration", formatDuration(match.durationSeconds) + " (" + ticksText + ")", "Estimated at 40 ticks/sec · " + ticksText),
    statCell("File size", formatBytes(match.fileSize))
  );
  if (match.peaceMinutes > 0) {
    stats.append(statCell("Peace", match.peaceMinutes + " min"));
  }

  const lordsRow = el("div", "replay-lords");
  lordsRow.setAttribute("role", "list");
  lordsRow.setAttribute("aria-label", "Lords in match");
  for (const lord of match.lords || []) {
    const classes = ["lord-pill"];
    if (lord.recorded) classes.push("is-recorded");
    if (lord.winner) classes.push("is-winner");
    if (lord.eliminated) classes.push("is-eliminated");
    const pill = el("span", classes.join(" "));
    pill.setAttribute("role", "listitem");
    const tipParts = ["Seat " + lord.seat];
    if (lord.recorded) tipParts.push("Recorded perspective");
    if (lord.outcome) tipParts.push(lord.outcome);
    pill.title = tipParts.join(" — ");
    if (lord.recorded) pill.append(el("i"));
    pill.append(document.createTextNode(lord.name));
    lordsRow.append(pill);
  }

  const foot = el("div", "replay-footer");
  const footActions = el("div", "replay-footer-actions");
  const templateMissing = replayState && replayState.templateAvailable === false;
  const primaryLabel = match.isCombined ? "Watch Combined Match" : "Watch Replay";
  footActions.append(watchLink(match.watchUrl, primaryLabel, "gold replay-watch", primaryLabel + " · " + match.title, templateMissing));

  const compareLabel = slot === "a" ? "Selected A" :
    slot === "b" ? "Selected B" :
    !compareSelection.a ? "Select A" :
    !compareSelection.b ? "Select B" : "Replace B";
  const pickBtn = el("button", "secondary compare-pick" + (slot ? " is-slot-" + slot : ""));
  pickBtn.type = "button";
  pickBtn.setAttribute("aria-pressed", String(Boolean(slot)));
  pickBtn.setAttribute("aria-label", compareLabel + " for comparison · " + match.title);
  pickBtn.append(icon("compare-icon"), document.createTextNode(compareLabel));
  pickBtn.onclick = () => toggleCompareSelection(match.id);
  footActions.append(pickBtn);

  const footNoteText = match.isCombined
    ? (match.hasWholeMatchFile ? "Whole match · " : "") + (match.seats?.length || 0) + " seats combined"
    : match.isLegacy
      ? "Opens in upgraded Replay Theater"
      : "Single-seat recording";
  const footNote = el("span", "replay-foot-note", footNoteText);
  if (match.filename) footNote.title = match.filename;
  foot.append(footActions, footNote);

  item.append(head, stats);
  if (lordsRow.childElementCount > 0) item.append(lordsRow);
  item.append(foot);

  if (match.seats && match.seats.length > 1) {
    const drawer = el("details", "replay-seats");
    const summary = el("summary");
    summary.append(document.createTextNode("Individual seats (" + match.seats.length + ")"), icon("chevron"));
    const seatList = el("ul", "seat-list");
    for (const seat of match.seats) {
      const li = el("li", "seat-row");
      const info = el("div", "seat-info");
      info.append(
        el("span", "seat-num", "Seat " + seat.seat),
        el("strong", "seat-lord", seat.lord),
        el("span", "seat-meta", formatDuration(seat.durationSeconds)),
        el("span", "seat-meta", formatBytes(seat.fileSize))
      );
      if (seat.filename) info.title = seat.filename;
      const seatBtn = watchLink(
        seat.watchUrl,
        "Watch seat",
        "card-action seat-watch",
        "Watch seat " + seat.seat + " · " + seat.lord,
        templateMissing
      );
      li.append(info, seatBtn);
      seatList.append(li);
    }
    drawer.append(summary, seatList);
    item.append(drawer);
  }
  return item;
}
function renderReplaysEmpty(allCount, liveCount, query) {
  replaysEmpty.replaceChildren();
  if (replayLoading && !replayState) {
    replaysEmpty.append(el("p", "", "Scanning recorded games…"));
    return;
  }
  if (replayError && !replayState) {
    replaysEmpty.append(
      el("h3", "", "Could not load recorded games"),
      el("p", "", replayError),
      el("div", "empty-actions")
    );
    replaysEmpty.lastChild.append(button("Try again", "secondary", () => refresh()));
    return;
  }
  if (allCount === 0) {
    const actions = el("div", "empty-actions");
    actions.append(
      button("Open Replays Folder", "gold", () => perform("open-replays-folder")),
      button("Refresh", "secondary", () => refresh())
    );
    replaysEmpty.append(
      el("h3", "", "No recorded games yet"),
      el("p", "", "Run a Local Skirmish above or play a match with Frontier Lords. Recordings save automatically to your local Replays folder."),
      el("p", "path empty-path", replayState?.liveFolder || "%LOCALAPPDATA%\\CrusaderCaptain\\Replays"),
      actions
    );
    return;
  }
  if (replayFilter === "live" && liveCount === 0 && !query) {
    const actions = el("div", "empty-actions");
    actions.append(
      button("Open Replays Folder", "secondary", () => perform("open-replays-folder")),
      button("Show all replays", "secondary", () => { replayFilter = "all"; renderReplays(); })
    );
    replaysEmpty.append(
      el("h3", "", "No live match recordings yet"),
      el("p", "", "Run a Local Skirmish above or play a Custom Skirmish / Steam lobby match with Frontier Lords enabled. Recordings appear automatically from:"),
      el("p", "path empty-path", replayState?.liveFolder || "%LOCALAPPDATA%\\CrusaderCaptain\\Replays"),
      actions
    );
    return;
  }
  const actions = el("div", "empty-actions");
  actions.append(button("Reset filters", "secondary", () => {
    replayFilter = "all";
    $("#search").value = "";
    renderReplays();
  }));
  replaysEmpty.append(
    el("h3", "", "No matching replays"),
    el("p", "", "No recorded games match your current search or filter."),
    actions
  );
}
function syncNavSelection() {
  all("[data-view]").forEach(b => {
    b.classList.toggle("selected", b.dataset.view === view);
    if (b.dataset.view === view) b.setAttribute("aria-current", "page");
    else b.removeAttribute("aria-current");
  });
}
function renderReplays() {
  pruneCompareSelection();
  syncNavSelection();
  $("#page-title").textContent = compareActive ? "A vs B Replay Comparison" : "Replays";
  $("#import").hidden = true;
  $("#open-replays-folder").hidden = false;
  $("#filters").hidden = true;
  $("#replay-filters").hidden = compareActive;
  workspaceToolbar.hidden = compareActive;
  cards.hidden = true;
  $("#empty").hidden = true;

  renderSkirmishPanel();
  renderCompareDock();
  renderReplayCompare();

  if (compareActive) {
    replaysList.hidden = true;
    replaysEmpty.hidden = true;
    $("#total").textContent = "A vs B";
    return;
  }

  replaysList.hidden = false;
  replaysList.setAttribute("aria-busy", String(replayLoading));
  $("#search").placeholder = "Search replays…";
  $("#search").setAttribute("aria-label", "Search replays");
  $("#refresh").title = "Refresh replays";
  $("#refresh").setAttribute("aria-label", "Refresh replays");
  all("[data-replay-filter]").forEach(b => b.setAttribute("aria-pressed", String(b.dataset.replayFilter === replayFilter)));

  const items = replayState?.replays || [];
  const query = $("#search").value.trim().toLowerCase();
  const matching = items.filter(m => {
    if (replayFilter !== "all" && m.source !== replayFilter) return false;
    if (!query) return true;
    const hay = [
      m.title, m.map, m.outcome, m.sourceLabel, m.seatCoverage, m.matchId, m.filename, m.recordingLabel,
      ...(m.lords || []).map(l => l.name),
      ...(m.seats || []).flatMap(s => [s.lord, s.filename, "seat " + s.seat]),
    ];
    return hay.some(v => typeof v === "string" && v.toLowerCase().includes(query));
  });

  const totalMatches = items.length;
  $("#total").textContent = matching.length === totalMatches
    ? totalMatches + " " + (totalMatches === 1 ? "match" : "matches")
    : matching.length + " of " + totalMatches + " matches";
  replaysList.replaceChildren(...matching.map(replayCard));
  replaysEmpty.hidden = matching.length > 0;
  if (matching.length === 0) {
    renderReplaysEmpty(totalMatches, replayState?.counts?.live || 0, query);
  }
}
function renderCards() {
  if (view === "replays") {
    renderReplays();
    return;
  }
  syncNavSelection();
  $("#import").hidden = false;
  $("#open-replays-folder").hidden = true;
  $("#replay-filters").hidden = true;
  workspaceToolbar.hidden = false;
  skirmishPanel.hidden = true;
  compareDock.hidden = true;
  replayCompare.hidden = true;
  cards.hidden = false;
  replaysList.hidden = true;
  replaysEmpty.hidden = true;
  $("#search").placeholder = "Search library…";
  $("#search").setAttribute("aria-label", "Search library");
  $("#refresh").title = "Refresh library";
  $("#refresh").setAttribute("aria-label", "Refresh library");
  if (!state) return;
  const title = {library:"Mod library", enabled:"Enabled mods", tools:"Tools", plugins:"Plugins", lords:"Lords"}[view];
  $("#page-title").textContent = title;
  const selected = state.mods.filter(m => view === "library" || (view === "enabled" ? m.status === "Enabled" : category(m) === view));
  $("#total").textContent = selected.length+" "+(selected.length === 1 ? "item" : "items");
  const query = $("#search").value.trim().toLowerCase();
  const matching = selected.filter(m => (filter === "all" || category(m) === filter)
    && [m.title,m.kind,m.description,...(m.roster || []).map(lord=>lord.name)].some(value => value.toLowerCase().includes(query)));
  cards.replaceChildren(...matching.map(card));
  $("#empty").hidden = matching.length > 0;
  $("#empty").textContent = query || filter !== "all" ? "No items match these filters." :
      view === "enabled" ? "No mods enabled. Choose a mod in the library to enable it." : "No items in this collection.";
  $("#filters").hidden = view !== "library" && view !== "enabled";
  all("[data-filter]").forEach(b => b.setAttribute("aria-pressed",String(b.dataset.filter===filter)));
}
function render() {
  renderCards();
  if (replayState) $("#nav-replays").textContent = replayState.counts?.all ?? (replayState.replays?.length || 0);
  if (state) {
    $("#nav-total").textContent = state.mods.length;
    $("#nav-enabled").textContent = state.mods.filter(m=>m.status==="Enabled").length;
    for (const section of ["tools","plugins","lords"])
      $("#nav-"+section).textContent = state.mods.filter(m=>category(m)===section).length;
    document.querySelector("#game-tag span").textContent = state.valid ? "Game detected" : "Game folder needed";
    $("#game-tag").classList.toggle("ok",state.valid);
    $("#launch").disabled = busy || !state.valid;
  }
  $("#import").disabled = $("#open-replays-folder").disabled = $("#refresh").disabled = busy;
  cards.setAttribute("aria-busy",String(busy));
  const notices = $("#notices");
  notices.replaceChildren();
  function notice(message,btn) {
    const row = el("div","notice");
    row.append(el("span","",message));
    if (btn) row.append(btn);
    notices.append(row);
  }
  if (state && !state.valid) notice("Select your Crusader Definitive Edition installation.",button("Game folder","secondary",()=>perform("folder")));
  if (state && state.canRestore) notice("A synced session can be restored.",button("Restore my mods","secondary",()=>perform("restore")));
  if (skirmishState?.active && view !== "replays") {
    notice("Local headless skirmish running (" + formatDuration(currentSkirmishElapsed()) + ").", button("View progress", "secondary", () => {
      view = "replays";
      compareActive = false;
      render();
    }));
  }
  const seen = new Set();
  for (const issue of [...(state?.issues || []), ...(view === "replays" ? (replayState?.issues || []) : [])]) {
    if (!seen.has(issue)) {
      seen.add(issue);
      notice(issue);
    }
  }
}
function present(type,title) {
  if (!dialog.open) {
    lastFocus = document.activeElement;
    dialog.showModal();
  }
  dialog.classList.remove("has-page");
  activeDialog = type;
  $("#dialog-status").hidden = true;
  dialog.setAttribute("aria-label",title);
  const body = $("#dialog-body");
  body.replaceChildren();
  return body;
}
function landscapeOptions(choices=state.landscapes) {
  const label = el("label","","Landscape");
  const select = el("select");
  select.name = "landscape";
  select.addEventListener("change", sendPageContext);
  for (const [value,name] of Object.entries(choices)) {
    const option = el("option","",name);
    option.value = value;
    select.append(option);
  }
  label.append(select);
  return label;
}
function generatorOptions() {
  const form = el("form","generator-options");
  form.id = "generator-options";
  const layout = el("label","","Layout");
  const select = el("select");
  select.name = "preset";
  for (const [value,name] of Object.entries(state.presets)) {
    const option = el("option","",value+" · "+name);
    option.value = value;
    select.append(option);
  }
  select.value = "2v4";
  select.addEventListener("change", sendPageContext);
  layout.append(select);
  const seedLabel = el("label","","Seed");
  const input = el("input");
  input.name = "seed";
  input.placeholder = "Random";
  input.inputMode = "numeric";
  input.pattern = "[0-9]{1,10}";
  input.maxLength = 10;
  seedLabel.append(input);
  form.append(layout,landscapeOptions(),seedLabel);
  form.onsubmit = e => {
    e.preventDefault();
    if (!busy) perform("generate","map-generator",{preset:select.value,landscape:form.elements.landscape.value,seed:input.value});
  };
  return form;
}
function sendPageContext() {
  const frame = dialog.querySelector(".mod-page");
  const mod = state.mods.find(entry => entry.key === activeDialog);
  if (!frame?.contentWindow || !mod) return;
  const preset = dialog.querySelector("[name=preset]")?.value;
  const landscape = dialog.querySelector("[name=landscape]")?.value;
  frame.contentWindow.postMessage({type:"crusader:context", key:mod.key, status:mod.status, preset, landscape}, "*");
}
window.addEventListener("message", event => {
  const frame = dialog.querySelector(".mod-page");
  if (!dialog.open || !frame || event.source !== frame.contentWindow || event.origin !== "null") return;
  if (event.data?.type === "crusader:close") dialog.close();
  if (event.data?.type === "crusader:resize" && Number.isFinite(event.data.height)) {
    frame.height = Math.min(800, Math.max(120, Math.ceil(event.data.height)));
  }
});
function embeddedPage(mod) {
  const frame = el("iframe","mod-page");
  frame.title = mod.title + " interactive guide";
  frame.setAttribute("sandbox","allow-scripts");
  frame.referrerPolicy = "no-referrer";
  frame.height = 350;
  frame.addEventListener("load",sendPageContext);
  frame.src = mod.page;
  return frame;
}
function openDetails(key,locations) {
  const mod = state.mods.find(m=>m.key===key);
  if (!mod) return;
  const body = present(key,mod.title);
  const image = asset(mod);
  image.className = "dialog-art";
  const pad = el("div","dialog-pad");
  pad.append(metadata(mod),el("h2","",mod.title),badge(mod));
  let page = mod.page;
  if (mod.roster?.length) {
    const choice = el("select");
    const label = el("label","roster-choice","Explore a lord");
    for (const lord of mod.roster) choice.add(new Option(lord.name, lord.page || ""));
    label.append(choice);
    const summary = el("p","",mod.roster[0].description);
    summary.setAttribute("aria-live","polite");
    pad.append(label,summary);
    page = choice.value;
    choice.onchange = () => {
      summary.textContent = mod.roster[choice.selectedIndex].description;
      const old = pad.querySelector(".mod-page");
      old?.remove();
      if (choice.value) summary.after(embeddedPage({...mod,title:choice.selectedOptions[0].text,page:choice.value}));
    };
  }
  if (page) {
    dialog.classList.add("has-page");
    pad.append(embeddedPage({...mod,title:mod.roster?.[0]?.name || mod.title,page}));
    const instructions = el("details","mod-instructions");
    instructions.append(el("summary","","How to use"),el("p","",mod.description),el("p","",mod.use));
    pad.append(instructions);
  } else {
    pad.append(el("p","",mod.description),el("h3","","How to use"),el("p","",mod.use));
  }
  if (locations) {
    pad.append(el("h3","","File locations"),el("p","","Check for missing files or duplicate active and disabled copies."));
    if (!locations.length) pad.append(el("p","","No existing managed files were found."));
    locations.forEach(path=>pad.append(el("p","path",path)));
  }
  if (mod.action==="generate") pad.append(generatorOptions());
  if (mod.action==="play-wide") {
    const options = el("div","generator-options");
    options.append(landscapeOptions(state.wideLandscapes));
    pad.append(options);
  }
  pad.append(actionButton(mod,"gold"));
  if (mod.action==="play-wide") {
    for (const [mode,label] of [["steam-host","Host 1600 through Steam"],["host","Host LAN co-op"],["join","Join LAN co-op"]])
      pad.append(button(label,"secondary",()=>perform("play-wide",mod.key,{mode,landscape:pad.querySelector("[name=landscape]").value})));
  }
  if (!page) body.append(image);
  body.append(pad);
}
function openSettings() {
  if (!state) return;
  const body = present("settings","Settings");
  const pad = el("div","dialog-pad");
  pad.append(el("h2","","Settings"),el("h3","","Game folder"),el("p","path",state.game),
    button("Choose game folder…","secondary",()=>perform("folder")));
  pad.append(el("h3","","Steam lobby sync"),
    el("p","","Launch Crusader on both PCs and join through Steam Multiplayer. Choose Always sync with this host in the lobby to sync automatically on future joins."));
  if (state.hasTrustedHosts) pad.append(button("Forget trusted hosts","secondary",()=>perform("forget-hosts")));
  if (state.canRestore) pad.append(button("Restore my mods","secondary",()=>perform("restore")));
  body.append(pad);
}
async function readState() {
  const response = await fetch("api/state");
  const data = await response.json();
  if (!response.ok) throw Error(data.error || "Could not read the library.");
  state = data;
  render();
}
async function readReplays() {
  const seq = ++replayRequestSeq;
  replayLoading = true;
  replayError = "";
  if (view === "replays") renderReplays();
  try {
    const response = await fetch("api/replays");
    const data = await response.json();
    if (!response.ok) throw Error(data.error || "Could not read recorded games.");
    if (seq !== replayRequestSeq) return;
    replayState = data;
  } catch (err) {
    if (seq !== replayRequestSeq) return;
    replayError = err.message;
    throw err;
  } finally {
    if (seq === replayRequestSeq) {
      replayLoading = false;
      render();
    }
  }
}
async function perform(action,key,options={}) {
  if (busy) return;
  busy = true;
  const messages = {generate:"Building and testing the map in the Crusader engine…",launch:"Preparing Steam lobby sync and launching Crusader…",run:"Skirmish running…",
    enable:"Enabling mod…",disable:"Disabling mod…",restore:"Restoring your mods…",
    "open-replays-folder":"Opening replays folder…",
    folder:"Choose the game folder in the file picker.",import:"Choose a mod package in the file picker."};
  showToast(messages[action]);
  render();
  dialog.querySelectorAll(".gold,.secondary").forEach(b=>b.disabled=true);
  let result = {};
  let error = "";
  try {
    const response = await fetch("api/action",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({action,key,...options})});
    result = await response.json();
    if (!response.ok) throw Error(result.error || "Operation failed.");
  } catch (err) {
    error = err.message;
  } finally {
    busy = false;
    try { await readState(); } catch (err) { error = error || err.message; render(); }
    if (action === "open-replays-folder" || action === "run") {
      readReplays().catch(() => {});
    }
  }
  if (result.key && action==="import") {
    view="library"; filter="all"; $("#search").value=""; renderCards();
    openDetails(result.key);
  } else if (result.locations) openDetails(key,result.locations);
  else if (dialog.open && activeDialog==="settings") openSettings();
  else if (dialog.open && activeDialog) openDetails(activeDialog);
  if (result.map) {
    if (!dialog.open) openDetails(key);
    const pad = dialog.querySelector(".dialog-pad");
    pad.append(el("h3","","Saved map"),el("p","path",result.map),el("p","",result.report));
    pad.lastChild.scrollIntoView({block:"nearest"});
  }
  if (action==="generate" && dialog.open && $("#generator-options")) {
    const form=$("#generator-options");
    form.elements.preset.value=options.preset;
    form.elements.landscape.value=options.landscape;
    form.elements.seed.value=options.seed;
    sendPageContext();
  }
  showToast(error || result.message,Boolean(error));
}
async function refresh() {
  if (busy) return;
  try {
    if (view === "replays") {
      await readReplays();
      readSkirmish().catch(() => {});
      readState().catch(() => {});
      if (compareActive && compareSelection.a && compareSelection.b) {
        await loadReplayCompare(compareSelection.a, compareSelection.b, compareSeats.a, compareSeats.b);
      }
      showToast("Replays refreshed.");
    } else {
      await readState();
      readReplays().catch(() => {});
      showToast("Library refreshed.");
    }
  }
  catch (err) { showToast(err.message,true); }
}
all("[data-view]").forEach(b=>{
  b.setAttribute("aria-label",b.querySelector("span").textContent);
  b.title=b.getAttribute("aria-label");
  b.onclick=()=>{
    view=b.dataset.view;
    filter="all";
    replayFilter="all";
    compareActive=false;
    $("#search").value="";
    render();
    if (view === "replays") {
      readReplays().catch(err => showToast(err.message, true));
      readSkirmish().catch(() => {});
    }
  };
});
all("[data-filter]").forEach(b=>b.onclick=()=>{filter=b.dataset.filter;renderCards();});
all("[data-replay-filter]").forEach(b=>b.onclick=()=>{replayFilter=b.dataset.replayFilter;renderReplays();});
$("#search").oninput=renderCards;
$("#launch").onclick=()=>perform("launch");
$("#import").onclick=()=>perform("import");
$("#open-replays-folder").onclick=()=>perform("open-replays-folder");
$("#refresh").onclick=refresh;
$("#settings").setAttribute("aria-label","Settings");
$("#settings").title="Settings";
$("#settings").onclick=openSettings;
$(".dialog-x").onclick=()=>dialog.close();
dialog.onclick=e=>{if(e.target===dialog) {const b=dialog.getBoundingClientRect();if(e.clientX<b.left||e.clientX>b.right||e.clientY<b.top||e.clientY>b.bottom) dialog.close();}};
dialog.onclose=()=>{
  if (dialog.open) return;
  $("#dialog-body").replaceChildren();
  activeDialog=null;
  if (lastFocus && lastFocus.isConnected) lastFocus.focus();
  else if (lastFocus?.dataset.key) Array.from(cards.querySelectorAll(".details-link")).find(b=>b.dataset.key===lastFocus.dataset.key)?.focus();
};
window.addEventListener("keydown", e => {
  if (e.key === "Escape" && view === "replays" && compareActive && !dialog.open) {
    if (document.activeElement?.matches("select,input,textarea")) return;
    closeReplayCompare();
  }
});
const live = new EventSource("api/live");
live.onopen=()=>{$("#connection").textContent="Local connection";$("#connection-dot").classList.add("ok");};
live.onerror=()=>{$("#connection").textContent="Reconnecting…";$("#connection-dot").classList.remove("ok");};
readState().catch(err=>showToast(err.message,true));
readReplays().catch(()=>{});
readSkirmish().catch(()=>{});
