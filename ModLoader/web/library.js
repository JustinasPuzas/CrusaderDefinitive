"use strict";

const $ = selector => document.querySelector(selector);
const all = selector => Array.from(document.querySelectorAll(selector));
const illustrations = {
  captain: ["captain", "swords", "Game plugin", "Bring the Captain’s strategy controller into Steam lobbies and local skirmishes."],
  terrain: ["terrain", "map", "Editor plugin", "Paint grass and dirt across a 1,600-tile terrain project in the map editor."],
  "map-generator": ["terrain", "map", "Standalone tool", "Generate a seeded skirmish map for two, four, or six players."],
  "six-keeps": ["terrain", "flag", "Standalone tool", "Play solo or with a friend against four custom lords."],
  skirmish: ["skirmish", "flag", "Standalone tool", "Pit the Captain against the Iron Warden and watch the battle replay."],
};
const labels = {"play-wide":"Play 1600 map", generate:"Generate map",enable:"Enable mod", disable:"Disable mod", run:"Run skirmish", locations:"Show file locations", folder:"Choose game folder"};
let state = null;
let view = "library";
let filter = "all";
let busy = false;
let timer;
let activeDialog = null;
let lastFocus = null;
const dialog = $("#detail");
const cards = $("#cards");

function el(tag, cls, value) {
  const node = document.createElement(tag);
  if (cls) node.className = cls;
  if (value !== undefined) node.textContent = value;
  return node;
}
function icon(id) {
  const svg = document.createElementNS("http://www.w3.org/2000/svg","svg");
  const use = document.createElementNS(svg.namespaceURI,"use");
  use.setAttribute("href","#"+id);
  svg.setAttribute("aria-hidden","true");
  svg.append(use);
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
  btn.disabled = busy;
  btn.onclick = click;
  return btn;
}
function renderCards() {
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
  all("[data-view]").forEach(b => {
    b.classList.toggle("selected",b.dataset.view===view);
    if (b.dataset.view===view) b.setAttribute("aria-current","page"); else b.removeAttribute("aria-current");
  });
}
function render() {
  renderCards();
  $("#nav-total").textContent = state.mods.length;
  $("#nav-enabled").textContent = state.mods.filter(m=>m.status==="Enabled").length;
  for (const section of ["tools","plugins","lords"])
    $("#nav-"+section).textContent = state.mods.filter(m=>category(m)===section).length;
  document.querySelector("#game-tag span").textContent = state.valid ? "Game detected" : "Game folder needed";
  $("#game-tag").classList.toggle("ok",state.valid);
  $("#launch").disabled = busy || !state.valid;
  $("#import").disabled = $("#refresh").disabled = busy;
  cards.setAttribute("aria-busy",String(busy));
  const notices = $("#notices");
  notices.replaceChildren();
  function notice(message,btn) {
    const row = el("div","notice");
    row.append(el("span","",message));
    if (btn) row.append(btn);
    notices.append(row);
  }
  if (!state.valid) notice("Select your Crusader Definitive Edition installation.",button("Game folder","secondary",()=>perform("folder")));
  if (state.canRestore) notice("A synced session can be restored.",button("Restore my mods","secondary",()=>perform("restore")));
  state.issues.forEach(issue => notice(issue));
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
  pad.append(el("p","","Loader version "+state.loaderVersion));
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
async function perform(action,key,options={}) {
  if (busy) return;
  busy = true;
  const messages = {generate:"Building and testing the map in the Crusader engine…",launch:"Preparing Steam lobby sync and launching Crusader…",run:"Skirmish running…",
    enable:"Enabling mod…",disable:"Disabling mod…",restore:"Restoring your mods…",
    folder:"Choose the game folder in the file picker.",import:"Choose a mod package in the file picker.",
    "creator-guide":"Opening the bundled first AI guide…"};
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
  try { await readState(); showToast("Library refreshed."); }
  catch (err) { showToast(err.message,true); }
}
all("[data-view]").forEach(b=>{
  b.setAttribute("aria-label",b.querySelector("span").textContent);
  b.title=b.getAttribute("aria-label");
  b.onclick=()=>{view=b.dataset.view;filter="all";$("#search").value="";renderCards();};
});
all("[data-filter]").forEach(b=>b.onclick=()=>{filter=b.dataset.filter;renderCards();});
$("#search").oninput=renderCards;
$("#launch").onclick=()=>perform("launch");
$("#import").onclick=()=>perform("import");
$("#refresh").onclick=refresh;
$("#settings").setAttribute("aria-label","Settings");
$("#settings").title="Settings";
$("#settings").onclick=openSettings;
$("#creator-guide").onclick=()=>perform("creator-guide");
$(".dialog-x").onclick=()=>dialog.close();
dialog.onclick=e=>{if(e.target===dialog) {const b=dialog.getBoundingClientRect();if(e.clientX<b.left||e.clientX>b.right||e.clientY<b.top||e.clientY>b.bottom) dialog.close();}};
dialog.onclose=()=>{
  if (dialog.open) return;
  $("#dialog-body").replaceChildren();
  activeDialog=null;
  if (lastFocus && lastFocus.isConnected) lastFocus.focus();
  else if (lastFocus?.dataset.key) Array.from(cards.querySelectorAll(".details-link")).find(b=>b.dataset.key===lastFocus.dataset.key)?.focus();
};
const live = new EventSource("api/live");
live.onopen=()=>{$("#connection").textContent="Local connection";$("#connection-dot").classList.add("ok");};
live.onerror=()=>{$("#connection").textContent="Reconnecting…";$("#connection-dot").classList.remove("ok");};
readState().catch(err=>showToast(err.message,true));
